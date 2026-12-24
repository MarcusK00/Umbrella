using NPoco;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Persistence.SqlSyntax;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Rewind's tables. Every member uses its own scope, which joins the caller's transaction when there is one, so a member
/// that throws inside another scope rolls that scope back too. No notifications are raised.
/// </summary>
public sealed class RewindRepository(IScopeProvider scopes) : IRewindRepository
{
    private const int ForgetBatchSize = 1000;

    private volatile bool _ready;

    // Only a yes is remembered: the tables appear while the site runs, when the migration has run.
    public bool IsReady
    {
        get
        {
            if (_ready)
            {
                return true;
            }

            try
            {
                // Completes itself, so a failed look can't roll back a caller's scope.
                using IScope scope = scopes.CreateScope(autoComplete: true);
                _ready = scope.SqlContext.SqlSyntax.DoesTableExist(scope.Database, RewindSessionDto.Table)
                    && scope.SqlContext.SqlSyntax.DoesTableExist(scope.Database, RewindChangeDto.Table)
                    // The last migration's: without it, nothing can be read or stored.
                    && scope.SqlContext.SqlSyntax.GetColumnsInSchema(scope.Database).Any(column =>
                        column.TableName.InvariantEquals(RewindChangeDto.Table)
                        && column.ColumnName.InvariantEquals(RewindChangeDto.DetailColumn));
            }
            catch (Exception)
            {
                // No database yet, or one that can't be reached: ask again next time.
                return false;
            }

            return _ready;
        }
    }

    public RewindSession? GetSession(Guid id) =>
        Read(scope => scope.Database
            .Fetch<RewindSessionDto>(Sessions(scope).Where<RewindSessionDto>(x => x.Id == id))
            .Select(ToSession)
            .FirstOrDefault());

    public RewindSession? FindLatestSession(Guid userKey, Guid? clientSessionId, bool anyClient) =>
        Read(scope =>
        {
            Sql<ISqlContext> sql = Sessions(scope).Where<RewindSessionDto>(x => x.UserKey == userKey);
            if (!anyClient)
            {
                // A null parameter would be compared with "=", which matches nothing.
                sql = clientSessionId is { } id
                    ? sql.Where<RewindSessionDto>(x => x.ClientSessionId == id)
                    : sql.Where<RewindSessionDto>(x => x.ClientSessionId == null);
            }

            return scope.Database
                .SkipTake<RewindSessionDto>(0, 1, NewestFirst(sql))
                .Select(ToSession)
                .FirstOrDefault();
        });

    public void SaveSession(RewindSession session)
    {
        var dto = new RewindSessionDto
        {
            Id = session.Id,
            UserKey = session.UserKey,
            ClientSessionId = session.ClientSessionId,
            ClientName = Cut(session.ClientName),
            FirstChange = session.FirstChange,
            LastChange = session.LastChange,
            Closed = session.Closed,
            Incomplete = session.Incomplete,
        };

        Write(scope =>
        {
            if (scope.Database.Update(dto) == 0)
            {
                scope.Database.Insert(dto);
            }
        });
    }

    public RewindChange? FindChange(Guid sessionId, RewindItemType type, Guid itemKey)
    {
        int itemType = (int)type;

        return Read(scope => scope.Database
            .Fetch<RewindChangeDto>(Changes(scope)
                .Where<RewindChangeDto>(x => x.SessionId == sessionId && x.ItemType == itemType && x.ItemKey == itemKey))
            .Select(ToChange)
            .FirstOrDefault());
    }

    public RewindChange? GetChange(Guid sessionId, Guid changeId) =>
        Read(scope => scope.Database
            .Fetch<RewindChangeDto>(Changes(scope)
                .Where<RewindChangeDto>(x => x.Id == changeId && x.SessionId == sessionId))
            .Select(ToChange)
            .FirstOrDefault());

    public IReadOnlyList<RewindChange> GetChanges(Guid sessionId) =>
        Read(scope => scope.Database
            .Fetch<RewindChangeDto>(Changes(scope)
                .Where<RewindChangeDto>(x => x.SessionId == sessionId)
                .OrderBy<RewindChangeDto>(x => x.FirstAt, x => x.Id))
            .Select(ToChange)
            .ToList());

    public void SaveChange(RewindChange change)
    {
        var dto = new RewindChangeDto
        {
            Id = change.Id,
            SessionId = change.SessionId,
            ItemType = (int)change.ItemType,
            ItemKey = change.ItemKey,
            Name = Cut(change.Name)!,
            What = (int)change.What,
            EditedInBetweenBy = Cut(change.EditedInBetweenBy),
            Snapshot = change.Snapshot,
            TooLarge = change.TooLarge,
            Fingerprint = change.Fingerprint,
            FirstAt = change.FirstAt,
            LastAt = change.LastAt,
            UndoneAt = change.UndoneAt,
            UndoneBy = Cut(change.UndoneBy),
            Detail = change.Detail,
        };

        Write(scope =>
        {
            if (scope.Database.Update(dto) == 0)
            {
                scope.Database.Insert(dto);
            }
        });
    }

    public (IReadOnlyList<RewindSession> Sessions, IReadOnlyList<RewindActivityChange> Changes) GetActivity() =>
        Read<(IReadOnlyList<RewindSession>, IReadOnlyList<RewindActivityChange>)>(scope => (
            scope.Database.Fetch<RewindSessionDto>(Sessions(scope)).Select(ToSession).ToList(),
            // Without the names and the snapshots.
            scope.Database
                .Fetch<RewindChangeDto>(scope.SqlContext.Sql()
                    .Select<RewindChangeDto>(x => x.SessionId, x => x.What, x => x.LastAt)
                    .From<RewindChangeDto>())
                .Select(x => new RewindActivityChange(x.SessionId, (RewindWhat)x.What, Utc(x.LastAt)))
                .ToList()));

    public (IReadOnlyList<RewindSessionRow> Items, int Total) GetSessions(int skip, int take, RewindSessionFilter filter) =>
        Read<(IReadOnlyList<RewindSessionRow>, int)>(scope =>
        {
            int total = scope.Database.ExecuteScalar<int>(
                Matching(scope, scope.SqlContext.Sql().SelectCount().From<RewindSessionDto>(), filter));
            List<RewindSessionDto> sessions = take > 0
                ? scope.Database.SkipTake<RewindSessionDto>(
                    Math.Max(0, skip), take, NewestFirst(Matching(scope, Sessions(scope), filter)))
                : [];
            if (sessions.Count == 0)
            {
                return ([], total);
            }

            // One query for the whole page, without the snapshots.
            List<Guid> ids = sessions.Select(x => x.Id).ToList();
            ILookup<Guid, RewindChangeDto> changes = scope.Database
                .Fetch<RewindChangeDto>(scope.SqlContext.Sql()
                    .Select<RewindChangeDto>(
                        x => x.SessionId, x => x.ItemType, x => x.ItemKey, x => x.Name, x => x.What, x => x.UndoneAt)
                    .From<RewindChangeDto>()
                    .WhereIn<RewindChangeDto>(x => x.SessionId, ids)
                    .OrderBy<RewindChangeDto>(x => x.FirstAt, x => x.Id))
                .ToLookup(x => x.SessionId);

            return (
                sessions
                    .Select(x => RewindSessionRow.Of(
                        ToSession(x),
                        changes[x.Id].Select(c => new RewindRowChange(
                            (RewindItemType)c.ItemType, c.ItemKey, c.Name, (RewindWhat)c.What, c.UndoneAt is not null))))
                    .ToList(),
                total);
        });

    // Narrows a query of sessions to the ones the filter asks for, the changes through a subquery.
    private static Sql<ISqlContext> Matching(IScope scope, Sql<ISqlContext> sql, RewindSessionFilter filter)
    {
        ISqlSyntaxProvider syntax = scope.SqlContext.SqlSyntax;
        string Column(string name) => syntax.GetQuotedColumnName(name);
        var session = $"{syntax.GetQuotedTableName(RewindSessionDto.Table)}.{Column("id")}";
        var changes = $"SELECT {Column("sessionId")} FROM {syntax.GetQuotedTableName(RewindChangeDto.Table)} WHERE";

        if (filter.UserKey is { } user)
        {
            sql = sql.Where<RewindSessionDto>(x => x.UserKey == user);
        }

        // One subquery, so that one change has to match all of these.
        var conditions = new List<string>();
        var values = new List<object>();
        void Condition(Func<string, string> condition, object value)
        {
            conditions.Add(condition($"@{values.Count}"));
            values.Add(value);
        }

        if (filter.Kind is { } kind)
        {
            Condition(at => $"({Column("what")} & {at}) <> 0", (int)RewindKinds.Flags(kind));
        }

        if (filter.Search is { } search)
        {
            Condition(at => $"{Column("name")} LIKE {at} ESCAPE '\\'", RewindSearch.Pattern(search));
        }

        if (filter.From is { } from)
        {
            Condition(at => $"{Column("lastAt")} >= {at}", from);
        }

        if (filter.To is { } to)
        {
            Condition(at => $"{Column("lastAt")} < {at}", to);
        }

        if (conditions.Count > 0)
        {
            sql = sql.Where($"{session} IN ({changes} {string.Join(" AND ", conditions)})", values.ToArray());
        }

        var undone = $"{session} IN ({changes} {Column("undoneAt")} IS NOT NULL)";
        var left = $"{session} IN ({changes} {Column("undoneAt")} IS NULL)";

        return filter.State switch
        {
            RewindUndoState.NotUndone => sql.Where($"NOT {undone}"),
            RewindUndoState.PartlyUndone => sql.Where($"{undone} AND {left}"),
            RewindUndoState.Undone => sql.Where($"{undone} AND NOT {left}"),
            _ => sql,
        };
    }

    public void ForgetItems(RewindItemType type, IReadOnlyCollection<Guid> itemKeys)
    {
        if (itemKeys.Count == 0)
        {
            return;
        }

        Write(scope =>
        {
            ISqlSyntaxProvider syntax = scope.SqlContext.SqlSyntax;
            string Column(string name) => syntax.GetQuotedColumnName(name);
            // In one statement per batch, without reading the rows and their snapshots.
            var update = $"UPDATE {syntax.GetQuotedTableName(RewindChangeDto.Table)} "
                + $"SET {Column("snapshot")} = NULL, {Column("what")} = {Column("what")} | @0 "
                + $"WHERE {Column("itemType")} = @1 AND {Column("itemKey")} IN (@2)";
            // SQL Server takes about 2100 parameters in a statement.
            foreach (Guid[] batch in itemKeys.Distinct().Chunk(ForgetBatchSize))
            {
                scope.Database.Execute(update, (int)RewindWhat.Deleted, (int)type, batch);
            }
        });
    }

    public int DeleteOlderThan(DateTime cutoffUtc)
    {
        int removed = 0;

        Write(scope =>
        {
            // The changes go first: they refer to their session.
            Sql<ISqlContext> old = scope.SqlContext.Sql()
                .Select<RewindSessionDto>(x => x.Id)
                .From<RewindSessionDto>()
                .Where<RewindSessionDto>(x => x.LastChange < cutoffUtc);
            scope.Database.Execute(scope.SqlContext.Sql()
                .Delete()
                .From<RewindChangeDto>()
                .WhereIn<RewindChangeDto>(x => x.SessionId, old));
            removed = scope.Database.Execute(scope.SqlContext.Sql()
                .Delete()
                .From<RewindSessionDto>()
                .Where<RewindSessionDto>(x => x.LastChange < cutoffUtc));
        });

        return removed;
    }

    private T Read<T>(Func<IScope, T> read)
    {
        using IScope scope = scopes.CreateScope();
        T result = read(scope);
        scope.Complete();
        return result;
    }

    private void Write(Action<IScope> write)
    {
        using IScope scope = scopes.CreateScope();
        write(scope);
        scope.Complete();
    }

    private static Sql<ISqlContext> Sessions(IScope scope) =>
        scope.SqlContext.Sql().Select<RewindSessionDto>().From<RewindSessionDto>();

    private static Sql<ISqlContext> Changes(IScope scope) =>
        scope.SqlContext.Sql().Select<RewindChangeDto>().From<RewindChangeDto>();

    // The id breaks ties, so pages don't overlap.
    private static Sql<ISqlContext> NewestFirst(Sql<ISqlContext> sql) =>
        sql.OrderByDescending<RewindSessionDto>(x => x.LastChange, x => x.Id);

    // Cut to the column rather than rejected: a long name must not lose the change. Not through a surrogate pair.
    private static string? Cut(string? text)
    {
        const int max = RewindSessionDto.TextLength;

        if (text is null || text.Length <= max)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
    }

    private static RewindSession ToSession(RewindSessionDto dto) =>
        new(dto.Id, dto.UserKey, dto.ClientSessionId, dto.ClientName, Utc(dto.FirstChange), Utc(dto.LastChange), dto.Closed, dto.Incomplete);

    private static RewindChange ToChange(RewindChangeDto dto) =>
        new(
            dto.Id,
            dto.SessionId,
            (RewindItemType)dto.ItemType,
            dto.ItemKey,
            dto.Name,
            (RewindWhat)dto.What,
            dto.EditedInBetweenBy,
            dto.Snapshot,
            dto.TooLarge,
            dto.Fingerprint,
            Utc(dto.FirstAt),
            Utc(dto.LastAt),
            dto.UndoneAt is { } at ? Utc(at) : null,
            dto.UndoneBy,
            dto.Detail);

    // The columns carry no time zone, and everything written to them is UTC.
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
