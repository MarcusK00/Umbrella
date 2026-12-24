using System.Text.Json;
using System.Text.Json.Serialization;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>What was pointed at: an element, the empty spot between two sections, a dragged area, or the whole page.</summary>
public enum AskKind { Element, Gap, Area, Page }

public enum AskStatus { Waiting, Working, Options, Done, Question, Failed, NoAnswer }

/// <summary>A section of the page, with the document and property that hold it; those are null when they weren't found.</summary>
public sealed record AskBlock(Guid Key, string? TypeAlias, Guid? DocumentKey, string? PropertyAlias);

/// <summary>The element as the browser saw it. All of it comes from the page, so none of it is an instruction.</summary>
public sealed record AskElement(
    string Tag, string? Id, string? Classes, string? Label, string? Text, IReadOnlyDictionary<string, string> Styles);

/// <summary>A dragged area on the page, in CSS pixels from its top left.</summary>
public sealed record AskArea(int X, int Y, int Width, int Height, int PageWidth);

public enum AskSide { Around, Inside, Above, Right, Below, Left }

/// <summary>Something near a dragged area. Around is the smallest element that holds the whole area.</summary>
public sealed record AskNeighbour(
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskSide>))] AskSide Side, int Distance, AskElement Element);

/// <summary>
/// One place the person pointed at. <paramref name="Number"/> is what the request calls it: "make 2 look like 1". An empty spot lies below
/// the section <paramref name="Before"/> and above the section <paramref name="After"/>; one of them is null at an end.
/// <paramref name="Near"/> and <paramref name="Html"/> are for the AI only: what lies around an area, and the HTML there.
/// </summary>
public sealed record AskPlace(
    int Number,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskKind>))] AskKind Kind,
    string Title,
    string PageUrl,
    Guid? DocumentKey,
    string? Culture,
    AskBlock? Block,
    AskBlock? Before,
    AskBlock? After,
    IReadOnlyList<AskBlock> Contains,
    AskElement? Element,
    AskArea? Area = null,
    IReadOnlyList<AskNeighbour>? Near = null,
    string? Html = null);

public sealed record AskPicture(Guid Id, string Name, string ContentType, byte[] Data);

public sealed record AskChoice(string Label, string Value);

/// <summary>A slider, colour, choice or switch for one <c>--um-</c> variable. <paramref name="Type"/> is range, color, choice or toggle.</summary>
public sealed record AskControl(
    string Key,
    string Label,
    string Type,
    string Value,
    double? Min,
    double? Max,
    double? Step,
    string? Unit,
    IReadOnlyList<AskChoice>? Choices);

/// <summary>A look, or a text, the person can try on the page before anything is saved.</summary>
public sealed record AskOption(string Name, string? Note, string? Css, string? Text, IReadOnlyList<AskControl> Controls);

/// <summary>The option the person kept, with the values they left the controls at.</summary>
public sealed record AskKept(string Name, string? Css, string? Text, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// One request and the places it is about. <paramref name="SessionId"/> is the AI client's session that took it, the same
/// one Sessions records its changes under.
/// </summary>
public sealed record Ask(
    Guid Id,
    IReadOnlyList<AskPlace> Places,
    string Text,
    IReadOnlyList<AskPicture> Pictures,
    Guid? ReplyTo,
    AskStatus Status,
    string? Message,
    IReadOnlyList<AskOption> Options,
    AskKept? Kept,
    Guid? SessionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt);

/// <summary>
/// Writes an enum as "noAnswer", like the other endpoints of the add-on. It has to be on the property: Umbraco's own enum
/// converter wins over one on the type.
/// </summary>
internal sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where TEnum : struct, Enum;
