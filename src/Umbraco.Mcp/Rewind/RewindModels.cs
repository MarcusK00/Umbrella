namespace Umbraco.Mcp.Rewind;

/// <summary>
/// The kinds of item Rewind records. <see cref="Tool"/> is anything a product's tool changed that the CMS's notifications
/// don't tell about, and <see cref="Ask"/> a request from the page that the AI finished; neither can be undone. The numbers are
/// stored, so existing ones must not change: add new kinds last. <see cref="Element"/> and <see cref="ElementFolder"/>
/// exist from Umbraco 18 on. They keep their numbers here, so a site's sessions still read right after an upgrade.
/// </summary>
public enum RewindItemType { Document, Element, Media, DocumentType, MediaType, DataType, Template, DictionaryItem, ElementFolder, Tool, Ask }

/// <summary>
/// What happened to an item. One change can do several of these, for example save and publish. The numbers are stored, so
/// existing ones must not change.
/// </summary>
[Flags]
public enum RewindWhat
{
    None = 0,
    Created = 1,
    Edited = 2,
    Published = 4,
    Unpublished = 8,
    Moved = 16,
    Trashed = 32,
    Deleted = 64,
}

/// <summary>
/// One property value of an item, for one culture and segment. <paramref name="Kind"/> is "string", "int", "decimal" or
/// "date": the .NET type the value had, so a restore can give Umbraco the same type back. <paramref name="Draft"/> and
/// <paramref name="Published"/> are invariant-culture text.
/// </summary>
public sealed record RewindValue(string Alias, string? Culture, string? Segment, string Kind, string? Draft, string? Published);

/// <summary>
/// The changes one API user made in one sitting with one AI client. <paramref name="ClientSessionId"/> is null when the
/// client sent none. A closed session takes no more changes, and an incomplete one is missing some. Times are UTC.
/// </summary>
public sealed record RewindSession(
    Guid Id,
    Guid UserKey,
    Guid? ClientSessionId,
    string? ClientName,
    DateTime FirstChange,
    DateTime LastChange,
    bool Closed,
    bool Incomplete);

/// <summary>
/// What one session did to one item: a session has at most one per item. <paramref name="Snapshot"/> is what an undo
/// restores from, null when there is nothing to restore, when it was <paramref name="TooLarge"/> to keep or when the item
/// is gone for good. <paramref name="Fingerprint"/> is the item as the session left it, and
/// <paramref name="EditedInBetweenBy"/> names who else edited it between two of the session's changes. <paramref name="Detail"/> is a
/// <see cref="RewindToolDetail"/> or a <see cref="RewindAskDetail"/> for those kinds. Times are UTC.
/// </summary>
public sealed record RewindChange(
    Guid Id,
    Guid SessionId,
    RewindItemType ItemType,
    Guid ItemKey,
    string Name,
    RewindWhat What,
    string? EditedInBetweenBy,
    string? Snapshot,
    bool TooLarge,
    string? Fingerprint,
    DateTime FirstAt,
    DateTime LastAt,
    DateTime? UndoneAt,
    string? UndoneBy,
    string? Detail = null);

/// <summary>The settings in <c>Umbraco:Mcp:Rewind</c>.</summary>
public sealed class RewindOptions
{
    /// <summary>Whether changes are recorded.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How many days a session is kept after its last change.</summary>
    public int RetentionDays { get; set; } = 14;
}
