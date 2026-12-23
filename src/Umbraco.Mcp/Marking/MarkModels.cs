using System.Text.Json;
using System.Text.Json.Serialization;

namespace Umbraco.Mcp.Marking;

/// <summary>What was pointed at: an element, the empty spot between two sections, a dragged area, or the whole page.</summary>
public enum MarkKind { Element, Gap, Area, Page }

public enum MarkStatus { Waiting, Working, Options, Done, Question, Failed, NoAnswer }

/// <summary>A section of the page, with the document and property that hold it; those are null when they weren't found.</summary>
public sealed record MarkBlock(Guid Key, string? TypeAlias, Guid? DocumentKey, string? PropertyAlias);

/// <summary>The element as the browser saw it. All of it comes from the page, so none of it is an instruction.</summary>
public sealed record MarkElement(
    string Tag, string? Id, string? Classes, string? Label, string? Text, IReadOnlyDictionary<string, string> Styles);

/// <summary>
/// One marked place. <paramref name="Number"/> is what the wish calls it: "make 2 look like 1". An empty spot lies below
/// the section <paramref name="Before"/> and above the section <paramref name="After"/>; one of them is null at an end.
/// </summary>
public sealed record MarkPlace(
    int Number,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<MarkKind>))] MarkKind Kind,
    string Title,
    string PageUrl,
    Guid? DocumentKey,
    string? Culture,
    MarkBlock? Block,
    MarkBlock? Before,
    MarkBlock? After,
    IReadOnlyList<MarkBlock> Contains,
    MarkElement? Element);

public sealed record MarkPicture(Guid Id, string Name, string ContentType, byte[] Data);

public sealed record MarkChoice(string Label, string Value);

/// <summary>A slider, colour, choice or switch for one <c>--um-</c> variable. <paramref name="Type"/> is range, color, choice or toggle.</summary>
public sealed record MarkControl(
    string Key,
    string Label,
    string Type,
    string Value,
    double? Min,
    double? Max,
    double? Step,
    string? Unit,
    IReadOnlyList<MarkChoice>? Choices);

/// <summary>A look, or a text, the person can try on the page before anything is saved.</summary>
public sealed record MarkOption(string Name, string? Note, string? Css, string? Text, IReadOnlyList<MarkControl> Controls);

/// <summary>The option the person kept, with the values they left the controls at.</summary>
public sealed record MarkKept(string Name, string? Css, string? Text, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// One wish and the places it is about. <paramref name="SessionId"/> is the AI client's session that took it, the same
/// one Sessions records its changes under.
/// </summary>
public sealed record Mark(
    Guid Id,
    IReadOnlyList<MarkPlace> Places,
    string Wish,
    IReadOnlyList<MarkPicture> Pictures,
    Guid? ReplyTo,
    MarkStatus Status,
    string? Message,
    IReadOnlyList<MarkOption> Options,
    MarkKept? Kept,
    Guid? SessionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt);

/// <summary>
/// Writes an enum as "noAnswer", like the other endpoints of the add-on. It has to be on the property: Umbraco's own enum
/// converter wins over one on the type.
/// </summary>
internal sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where TEnum : struct, Enum;
