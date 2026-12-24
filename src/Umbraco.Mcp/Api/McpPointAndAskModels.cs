using System.Text.Json.Serialization;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Api;

/// <param name="Allowed">False on a live site, and until the setting is on. Everything else is empty then.</param>
/// <param name="LiveSite">True when it is not the setting that is missing: Point &amp; ask never works on a live site.</param>
public sealed record McpPointAndAskResponse(
    bool Allowed,
    IReadOnlyList<PointAndAskPersonInfo> People,
    PointAndAskRules? Rules,
    bool LiveSite = false);

public sealed record PointAndAskUserName(Guid Key, string Name);

/// <summary>Switches a link off or on. Only the person can make one, with a code from the chat on the site.</summary>
public sealed record PointAndAskPersonRequest(bool Enabled);

/// <param name="ValidSeconds">How long it still works. Not a time, as the browser's clock may be wrong.</param>
public sealed record PointAndAskCodeResponse(string Code, int ValidSeconds)
{
    internal static PointAndAskCodeResponse From(PointAndAskCode code, DateTimeOffset now) =>
        new(code.Code, (int)Math.Ceiling((code.ExpiresAt - now).TotalSeconds));
}

/// <param name="Confirm">False only asks whose code it is.</param>
public sealed record PointAndAskConnectRequest(string? Code, bool Confirm = false);

/// <param name="ExtraRights">What the API user may do and the person may not.</param>
public sealed record PointAndAskConnectResponse(bool Connected, PointAndAskUserName Person, IReadOnlyList<string> ExtraRights);

public sealed record PointAndAskConnection(string ApiUserName, IReadOnlyList<string> ExtraRights);

public sealed record AskShortcutsRequest(IReadOnlyList<AskShortcut> Shortcuts);

/// <param name="Listening">Whether the person's AI tool is waiting for requests, or working on one.</param>
/// <param name="Shortcuts">Everyone's shortcuts.</param>
/// <param name="OwnShortcuts">The shortcuts only this person has.</param>
/// <param name="Connection">What the person's AI tool signs in as. Null unless they are ready.</param>
/// <param name="Code">
/// The code to connect with, while the person isn't linked. Null when it was used, ran out or was lost in a restart, so
/// the chat never goes on showing one that doesn't work.
/// </param>
public sealed record AsksResponse(
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskerState>))] AskerState State,
    bool Listening,
    IReadOnlyList<AskResponse> Asks,
    IReadOnlyList<AskShortcut> Shortcuts,
    IReadOnlyList<AskShortcut> OwnShortcuts,
    PointAndAskConnection? Connection = null,
    PointAndAskCodeResponse? Code = null);

/// <summary>A request, with the pictures as names only.</summary>
public sealed record AskResponse(
    Guid Id,
    IReadOnlyList<AskPlace> Places,
    string Text,
    IReadOnlyList<AskPictureName> Pictures,
    Guid? ReplyTo,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskStatus>))] AskStatus Status,
    string? Message,
    IReadOnlyList<AskOption> Options,
    AskKept? Kept,
    Guid? SessionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt)
{
    /// <summary>For the browser, which asks for the list all the time: without what only the AI needs.</summary>
    public static AskResponse From(Ask ask) =>
        ForAi(ask, ask.Places.Select(p => p with { Near = null, Html = null }).ToList());

    /// <summary>For the AI. The places can be those of the request that this one answers.</summary>
    public static AskResponse ForAi(Ask ask, IReadOnlyList<AskPlace> places) => new(
        ask.Id,
        places,
        ask.Text,
        ask.Pictures.Select(p => new AskPictureName(p.Id, p.Name, p.ContentType)).ToList(),
        ask.ReplyTo,
        ask.Status,
        ask.Message,
        ask.Options,
        ask.Kept,
        ask.SessionId,
        ask.CreatedAt,
        ask.ChangedAt);
}

public sealed record AskPictureName(Guid Id, string Name, string ContentType);

/// <summary>A new request. It says nothing about which document holds a section: the site works that out itself.</summary>
public sealed record AskRequest(
    string? Text,
    IReadOnlyList<AskPlaceRequest>? Places,
    IReadOnlyList<AskPictureRequest>? Pictures = null,
    Guid? ReplyTo = null);

public sealed record AskPlaceRequest(
    int Number,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskKind>))] AskKind Kind,
    string? Title,
    string? PageUrl,
    Guid? DocumentKey = null,
    string? Culture = null,
    AskBlockRequest? Block = null,
    AskBlockRequest? Before = null,
    AskBlockRequest? After = null,
    IReadOnlyList<AskBlockRequest>? Contains = null,
    AskElementRequest? Element = null,
    AskArea? Area = null,
    IReadOnlyList<AskNeighbourRequest>? Near = null,
    string? Html = null);

public sealed record AskNeighbourRequest(
    [property: JsonConverter(typeof(CamelCaseEnumConverter<AskSide>))] AskSide Side, int Distance, AskElementRequest? Element);

public sealed record AskBlockRequest(Guid Key, string? TypeAlias = null);

public sealed record AskElementRequest(
    string? Tag,
    string? Id = null,
    string? Classes = null,
    string? Label = null,
    string? Text = null,
    IReadOnlyDictionary<string, string>? Styles = null);

/// <param name="Data">Base64.</param>
public sealed record AskPictureRequest(string? Name, byte[]? Data);

/// <param name="Option">The name of the option to keep.</param>
/// <param name="Values">Where the person left the controls. A control that is missing keeps the value it came with.</param>
public sealed record AskKeepRequest(string? Option, IReadOnlyDictionary<string, string>? Values = null);

public sealed record AskCommentRequest(string? Comment = null);

/// <summary>A request's picture as JSON (base64): the AI tool's client can't read a file response.</summary>
public sealed record AskPictureResponse(string ContentType, byte[] Data);

/// <param name="SectionNotes">The notes for the types of the sections pointed at only.</param>
public sealed record NextAskResponse(
    PointAndAskUserName From, AskResponse Ask, string HouseRules, IReadOnlyDictionary<string, string> SectionNotes);

/// <param name="Status">"working" (a progress message), "done", "question" or "failed".</param>
public sealed record AskAnswerRequest(string? Status, string? Message);

public sealed record AskOptionsRequest(IReadOnlyList<AskOptionRequest>? Options);

public sealed record AskOptionRequest(
    string? Name, string? Note = null, string? Css = null, string? Text = null, IReadOnlyList<AskControlRequest>? Controls = null);

public sealed record AskControlRequest(
    string? Key,
    string? Label,
    string? Type,
    string? Value,
    double? Min = null,
    double? Max = null,
    double? Step = null,
    string? Unit = null,
    IReadOnlyList<AskChoice>? Choices = null);
