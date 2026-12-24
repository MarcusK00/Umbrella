using System.Text.Json.Serialization;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Api;

/// <param name="Allowed">False on a live site, and until the setting is on. Everything else is empty then.</param>
/// <param name="LiveSite">True when it is not the setting that is missing: marking never works on a live site.</param>
public sealed record McpMarkingResponse(
    bool Allowed,
    IReadOnlyList<MarkingPersonInfo> People,
    MarkingRules? Rules,
    bool LiveSite = false);

public sealed record MarkingUserName(Guid Key, string Name);

/// <summary>Switches a link off or on. Only the person can make one, with a code from the chat on the site.</summary>
public sealed record MarkingPersonRequest(bool Enabled);

/// <param name="ValidSeconds">How long it still works. Not a time, as the browser's clock may be wrong.</param>
public sealed record MarkCodeResponse(string Code, int ValidSeconds)
{
    internal static MarkCodeResponse From(MarkingCode code, DateTimeOffset now) =>
        new(code.Code, (int)Math.Ceiling((code.ExpiresAt - now).TotalSeconds));
}

/// <param name="Confirm">False only asks whose code it is.</param>
public sealed record MarkConnectRequest(string? Code, bool Confirm = false);

/// <param name="ExtraRights">What the API user may do and the person may not.</param>
public sealed record MarkConnectResponse(bool Connected, MarkingUserName Person, IReadOnlyList<string> ExtraRights);

public sealed record MarkConnection(string ApiUserName, IReadOnlyList<string> ExtraRights);

public sealed record MarkShortcutsRequest(IReadOnlyList<MarkShortcut> Shortcuts);

/// <param name="Listening">Whether the person's AI tool is waiting for marks, or working on one.</param>
/// <param name="Shortcuts">Everyone's shortcuts.</param>
/// <param name="OwnShortcuts">The shortcuts only this person has.</param>
/// <param name="Connection">What the person's AI tool signs in as. Null unless they are ready.</param>
/// <param name="Code">
/// The code to connect with, while the person isn't linked. Null when it was used, ran out or was lost in a restart, so
/// the chat never goes on showing one that doesn't work.
/// </param>
public sealed record MarksResponse(
    [property: JsonConverter(typeof(CamelCaseEnumConverter<MarkerState>))] MarkerState State,
    bool Listening,
    IReadOnlyList<MarkResponse> Marks,
    IReadOnlyList<MarkShortcut> Shortcuts,
    IReadOnlyList<MarkShortcut> OwnShortcuts,
    MarkConnection? Connection = null,
    MarkCodeResponse? Code = null);

/// <summary>A mark, with the pictures as names only.</summary>
public sealed record MarkResponse(
    Guid Id,
    IReadOnlyList<MarkPlace> Places,
    string Wish,
    IReadOnlyList<MarkPictureName> Pictures,
    Guid? ReplyTo,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<MarkStatus>))] MarkStatus Status,
    string? Message,
    IReadOnlyList<MarkOption> Options,
    MarkKept? Kept,
    Guid? SessionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt)
{
    public static MarkResponse From(Mark mark) => new(
        mark.Id,
        mark.Places,
        mark.Wish,
        mark.Pictures.Select(p => new MarkPictureName(p.Id, p.Name, p.ContentType)).ToList(),
        mark.ReplyTo,
        mark.Status,
        mark.Message,
        mark.Options,
        mark.Kept,
        mark.SessionId,
        mark.CreatedAt,
        mark.ChangedAt);
}

public sealed record MarkPictureName(Guid Id, string Name, string ContentType);

/// <summary>A new mark. It says nothing about which document holds a section: the site works that out itself.</summary>
public sealed record MarkRequest(
    string? Wish,
    IReadOnlyList<MarkPlaceRequest>? Places,
    IReadOnlyList<MarkPictureRequest>? Pictures = null,
    Guid? ReplyTo = null);

public sealed record MarkPlaceRequest(
    int Number,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<MarkKind>))] MarkKind Kind,
    string? Title,
    string? PageUrl,
    Guid? DocumentKey = null,
    string? Culture = null,
    MarkBlockRequest? Block = null,
    MarkBlockRequest? Before = null,
    MarkBlockRequest? After = null,
    IReadOnlyList<MarkBlockRequest>? Contains = null,
    MarkElementRequest? Element = null);

public sealed record MarkBlockRequest(Guid Key, string? TypeAlias = null);

public sealed record MarkElementRequest(
    string? Tag,
    string? Id = null,
    string? Classes = null,
    string? Label = null,
    string? Text = null,
    IReadOnlyDictionary<string, string>? Styles = null);

/// <param name="Data">Base64.</param>
public sealed record MarkPictureRequest(string? Name, byte[]? Data);

/// <param name="Option">The name of the option to keep.</param>
/// <param name="Values">Where the person left the controls. A control that is missing keeps the value it came with.</param>
public sealed record MarkKeepRequest(string? Option, IReadOnlyDictionary<string, string>? Values = null);

public sealed record MarkCommentRequest(string? Comment = null);

/// <summary>A mark's picture as JSON (base64): the AI tool's client can't read a file response.</summary>
public sealed record MarkPictureResponse(string ContentType, byte[] Data);

/// <param name="SectionNotes">The notes for the types of the marked sections only.</param>
public sealed record NextMarkResponse(
    MarkingUserName From, MarkResponse Mark, string HouseRules, IReadOnlyDictionary<string, string> SectionNotes);

/// <param name="Status">"working" (a progress message), "done", "question" or "failed".</param>
public sealed record MarkAnswerRequest(string? Status, string? Message);

public sealed record MarkOptionsRequest(IReadOnlyList<MarkOptionRequest>? Options);

public sealed record MarkOptionRequest(
    string? Name, string? Note = null, string? Css = null, string? Text = null, IReadOnlyList<MarkControlRequest>? Controls = null);

public sealed record MarkControlRequest(
    string? Key,
    string? Label,
    string? Type,
    string? Value,
    double? Min = null,
    double? Max = null,
    double? Step = null,
    string? Unit = null,
    IReadOnlyList<MarkChoice>? Choices = null);
