using System.Text.Json;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Api;

/// <summary>One page of Rewind's sessions. Not ready means its tables aren't there yet. Times are UTC.</summary>
public sealed record McpSessionList(
    bool Ready,
    bool Enabled,
    int RetentionDays,
    int Total,
    IReadOnlyList<McpSessionSummary> Items);

/// <summary>
/// What Rewind has stored, summed up. <paramref name="Users"/> are the API users to filter by, and <paramref name="Hours"/>
/// the changes per UTC hour, for the dashboard to make days of. Not ready means the tables aren't there yet.
/// </summary>
public sealed record McpSessionActivity(
    bool Ready,
    bool Enabled,
    int RetentionDays,
    int Sessions,
    int Changes,
    McpLatestSession? Latest,
    RewindKinds Kinds,
    IReadOnlyList<McpSessionUser> Users,
    IReadOnlyList<RewindHour> Hours);

/// <summary>An API user that has sessions, or could have.</summary>
public sealed record McpSessionUser(Guid Key, string Name);

/// <summary>The session with the newest change.</summary>
public sealed record McpLatestSession(string UserName, string? ClientName, DateTime At);

/// <summary>
/// A session in the list, with its number of changes and of distinct items, the names of at most three of those, first
/// changed first, its changes of each kind and how many are undone. An item without a name isn't named.
/// </summary>
public sealed record McpSessionSummary(
    Guid Id,
    Guid UserKey,
    string UserName,
    string? ClientName,
    DateTime FirstChange,
    DateTime LastChange,
    int Changes,
    bool Incomplete,
    int Items,
    IReadOnlyList<string> Names,
    RewindKinds Kinds,
    int Undone);

/// <summary>A session with its changes, oldest first.</summary>
public sealed record McpSessionDetails(
    Guid Id,
    Guid UserKey,
    string UserName,
    string? ClientName,
    DateTime FirstChange,
    DateTime LastChange,
    bool Incomplete,
    IReadOnlyList<McpSessionChange> Changes);

/// <summary>
/// What a session did to one item, and whether that can be undone now. <paramref name="ByIsSession"/> says
/// <paramref name="By"/> is the session's own API user, not somebody else. <paramref name="LaterBy"/> is who wrote the
/// item last, where <paramref name="By"/> only says who edited it during the session: empty for a writer without a name,
/// null when it wasn't written since. <paramref name="Live"/> lists what undoing does to the live site. It never holds the
/// item's content: <paramref name="StateHash"/> is only a hash of it, to send back with a forced undo, and is only given
/// to somebody who may read the item. A "tool" change has the <paramref name="Product"/>'s name and the
/// <paramref name="Tools"/> that made it; a "mark" has the <paramref name="Page"/> that was marked and the AI's own
/// <paramref name="Answer"/>, which the site can't check.
/// </summary>
public sealed record McpSessionChange(
    Guid Id,
    string ItemType,
    Guid ItemKey,
    string Name,
    IReadOnlyList<string> What,
    DateTime At,
    string Block,
    bool CanForce,
    string? By,
    bool ByIsSession,
    IReadOnlyList<string> Live,
    DateTime? UndoneAt,
    string? UndoneBy,
    string? Error,
    string? StateHash = null,
    string? LaterBy = null,
    bool LaterByIsSession = false,
    string? Product = null,
    IReadOnlyList<string>? Tools = null,
    string? Page = null,
    string? Answer = null)
{
    /// <param name="status">The change, and whether it can be undone.</param>
    /// <param name="sessionUser">The session's API user, null when it is gone.</param>
    /// <param name="productName">A product's name by its id, null for one the site doesn't know any more.</param>
    internal static McpSessionChange From(RewindStatus status, McpApiUserInfo? sessionUser, Func<string, string?> productName)
    {
        RewindChange change = status.Change;
        RewindToolDetail? tool = change.ItemType == RewindItemType.Tool ? RewindToolDetail.FromJson(change.Detail) : null;
        RewindMarkDetail? mark = change.ItemType == RewindItemType.Mark ? RewindMarkDetail.FromJson(change.Detail) : null;

        return new McpSessionChange(
            change.Id,
            McpSessionText.CamelCase(change.ItemType),
            change.ItemKey,
            change.Name,
            McpSessionText.Flags(change.What),
            change.LastAt,
            McpSessionText.CamelCase(status.Block),
            RewindUndoPlanner.CanForce(status.Block),
            status.By,
            McpSessionText.IsSessionUser(status.Block, status.By, status.ByUserId, sessionUser),
            McpSessionText.Flags(status.Live),
            change.UndoneAt,
            change.UndoneBy,
            status.Error,
            status.StateHash,
            status.LaterBy,
            McpSessionText.IsSessionUser(status.LaterByUserId, sessionUser),
            tool is null ? null : productName(tool.Product) ?? tool.Product,
            tool?.Tools,
            mark?.Page,
            mark?.Answer);
    }
}

/// <summary>The snapshot of an item set against the item now, field by field.</summary>
public sealed record McpComparison(string Name, IReadOnlyList<RewindDifference> Differences);

/// <summary>
/// What to undo: the changes with these ids, or the whole session without any. <paramref name="Force"/> undoes past other
/// people's edits, and takes exactly one id. With the change's <paramref name="StateHash"/> from the session's details, a
/// forced undo skips an item that was written since.
/// </summary>
public sealed record McpUndoRequest(IReadOnlyList<Guid>? ChangeIds = null, bool Force = false, string? StateHash = null);

/// <summary><see cref="RewindUndoResult"/> as the dashboard reads it.</summary>
public sealed record McpUndoResult(
    IReadOnlyList<McpUndoOutcome> Undone,
    IReadOnlyList<McpUndoOutcome> Skipped,
    IReadOnlyList<McpUndoOutcome> Failed)
{
    internal static McpUndoResult From(RewindUndoResult result, McpApiUserInfo? sessionUser)
    {
        List<McpUndoOutcome> All(IReadOnlyList<RewindOutcome> outcomes) =>
            outcomes.Select(outcome => McpUndoOutcome.From(outcome, sessionUser)).ToList();

        return new McpUndoResult(All(result.Undone), All(result.Skipped), All(result.Failed));
    }
}

/// <summary><see cref="RewindOutcome"/> as the dashboard reads it.</summary>
public sealed record McpUndoOutcome(
    Guid ChangeId,
    string Name,
    string Block,
    string? By,
    string? Error,
    IReadOnlyList<string> SkippedProperties,
    bool ByIsSession = false,
    string? LaterBy = null,
    bool LaterByIsSession = false)
{
    internal static McpUndoOutcome From(RewindOutcome outcome, McpApiUserInfo? sessionUser) => new(
        outcome.ChangeId,
        outcome.Name,
        McpSessionText.CamelCase(outcome.Block),
        outcome.By,
        outcome.Error,
        outcome.SkippedProperties,
        McpSessionText.IsSessionUser(outcome.Block, outcome.By, outcome.ByUserId, sessionUser),
        outcome.LaterBy,
        McpSessionText.IsSessionUser(outcome.LaterByUserId, sessionUser));
}

internal static class McpSessionText
{
    // Written here, not left to the serializer, so an enum is the same word wherever it is sent.
    public static string CamelCase<TEnum>(TEnum value)
        where TEnum : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>The words for the flags set in <paramref name="value"/>, without the empty one.</summary>
    public static IReadOnlyList<string> Flags<TEnum>(TEnum value)
        where TEnum : struct, Enum => Enum.GetValues<TEnum>()
            .Where(flag => Convert.ToInt32(flag) != 0 && value.HasFlag(flag))
            .Select(CamelCase)
            .ToList();

    /// <summary>Whether a writer read from an item is the session's own API user.</summary>
    public static bool IsSessionUser(int? writerId, McpApiUserInfo? user) => user is not null && writerId == user.Id;

    /// <summary>
    /// Whether <paramref name="by"/> is the session's own API user. Not for who undid it, which an API user can't.
    /// </summary>
    public static bool IsSessionUser(RewindBlock block, string? by, int? byUserId, McpApiUserInfo? user) =>
        by is not null && user is not null && block switch
        {
            RewindBlock.EditedSince or RewindBlock.HoldsOthersItems when byUserId is { } writer => writer == user.Id,
            // Only a name is stored for who edited in between, also when that is who holds an item, so names are
            // compared: a person with the API user's name passes for it.
            RewindBlock.EditedInBetween or RewindBlock.HoldsOthersItems => by == user.Name,
            _ => false,
        };
}
