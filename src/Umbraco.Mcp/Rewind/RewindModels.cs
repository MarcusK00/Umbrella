namespace Umbraco.Mcp.Rewind;

/// <summary>The kinds of item Rewind records.</summary>
public enum RewindItemType { Document, Element, Media, DocumentType, MediaType, DataType, Template, DictionaryItem, ElementFolder }

/// <summary>What happened to an item. One change can do several of these, for example save and publish.</summary>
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
