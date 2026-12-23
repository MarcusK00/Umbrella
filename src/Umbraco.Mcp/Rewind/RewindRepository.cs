using NPoco;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Rewind's tables. Every member uses its own scope, which joins the caller's transaction when there is one, so a member
/// that throws inside another scope rolls that scope back too. No notifications are raised.
/// </summary>
public sealed class RewindRepository(IScopeProvider scopes) : IRewindRepository
{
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
                    && scope.SqlContext.SqlSyntax.DoesTableExist(scope.Database, RewindChangeDto.Table);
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
        };

        Write(scope =>
        {
            if (scope.Database.Update(dto) == 0)
            {
                scope.Database.Insert(dto);
            }
        });
    }

    public (IReadOnlyList<(RewindSession Session, int Changes)> Items, int Total) GetSessions(int skip, int take, Guid? userKey) =>
        Read<(IReadOnlyList<(RewindSession, int)>, int)>(scope =>
        {
            Sql<ISqlContext> count = scope.SqlContext.Sql().SelectCount().From<RewindSessionDto>();
            Sql<ISqlContext> page = Sessions(scope);
            if (userKey is { } user)
            {
                count = count.Where<RewindSessionDto>(x => x.UserKey == user);
                page = page.Where<RewindSessionDto>(x => x.UserKey == user);
            }

            int total = scope.Database.ExecuteScalar<int>(count);
            List<RewindSessionDto> sessions = take > 0
                ? scope.Database.SkipTake<RewindSessionDto>(Math.Max(0, skip), take, NewestFirst(page))
                : [];
            if (sessions.Count == 0)
            {
                return ([], total);
            }

            // Only the session ids are read, so no snapshot is loaded to be counted.
            List<Guid> ids = sessions.Select(x => x.Id).ToList();
            ILookup<Guid, RewindChangeDto> changes = scope.Database
                .Fetch<RewindChangeDto>(scope.SqlContext.Sql()
                    .Select<RewindChangeDto>(x => x.SessionId)
                    .From<RewindChangeDto>()
                    .WhereIn<RewindChangeDto>(x => x.SessionId, ids))
                .ToLookup(x => x.SessionId);

            return (sessions.Select(x => (ToSession(x), changes[x.Id].Count())).ToList(), total);
        });

    public void ForgetItem(RewindItemType type, Guid itemKey)
    {
        int itemType = (int)type;

        Write(scope =>
        {
            List<RewindChangeDto> changes = scope.Database.Fetch<RewindChangeDto>(
                Changes(scope).Where<RewindChangeDto>(x => x.ItemType == itemType && x.ItemKey == itemKey));
            foreach (RewindChangeDto change in changes)
            {
                change.Snapshot = null;
                change.What |= (int)RewindWhat.Deleted;
                scope.Database.Update(change);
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
            dto.UndoneBy);

    // The columns carry no time zone, and everything written to them is UTC.
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
