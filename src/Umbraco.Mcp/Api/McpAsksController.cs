using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.PointAndAsk;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Api;

/// <summary>
/// The requests from Point &amp; ask. A person adds and decides about their own, from the chat on the page. The API user linked to that person
/// takes and answers them, for the AI tool. Neither can do the other's part, and nobody sees another person's requests.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public sealed class McpAsksController(
    IPointAndAskPeople people,
    IAskQueue queue,
    IPointAndAskRulesStore rules,
    IAskOwnerFinder owners,
    IPointAndAskAccess access,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    RewindRecorder recorder,
    IPointAndAskCodes codes,
    TimeProvider clock) : ManagementApiControllerBase
{
    private const string SessionHeader = "X-Umbrella-Session";
    private const int ListedText = 100;
    private const string EmptyEntry = "A list in the request holds an empty entry.";

    private IUser? Caller => backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser;

    [HttpGet("point-and-ask/requests")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(AsksResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsks()
    {
        IUser? user = Caller;
        AskerState state = user is null ? AskerState.NotAllowedHere : await people.StateOfAsync(user);
        return Ok(state == AskerState.Ready
            ? new AsksResponse(
                state,
                queue.IsListening(user!.Key),
                queue.GetAll(user.Key).Select(AskResponse.From).ToList(),
                rules.Get().Shortcuts,
                rules.GetOwn(user.Key),
                await people.GetAsync(user.Key) is { } link ? new PointAndAskConnection(link.ApiUserName, link.ExtraRights) : null)
            : new AsksResponse(
                state, false, [], [], [],
                Code: state == AskerState.NotLinked && codes.Get(user!.Key) is { } code
                    ? PointAndAskCodeResponse.From(code, clock.GetUtcNow())
                    : null));
    }

    [HttpPost("point-and-ask/requests")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(AskResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddAsk(AskRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        if (HasGap(request.Places, request.Pictures)
            || request.Places?.Any(p => HasGap(p.Contains, p.Near, p.Element?.Styles?.Values)
                || p.Near?.Any(n => n.Element is null || HasGap(n.Element.Styles?.Values)) == true) == true)
        {
            return BadRequest(Problem(EmptyEntry));
        }

        List<AskPlace> places = (request.Places ?? []).Select(ToPlace).ToList();
        var pictures = new List<AskPicture>();
        foreach (AskPictureRequest picture in request.Pictures ?? [])
        {
            if (AskValidation.PictureType(picture.Data) is not { } type)
            {
                return BadRequest(Problem("A picture must be a PNG, JPG or WebP."));
            }

            string name = string.IsNullOrWhiteSpace(picture.Name) ? "picture" : picture.Name.Trim();
            pictures.Add(new AskPicture(Guid.NewGuid(), name.Length > 100 ? name[..100] : name, type, picture.Data!));
        }

        if (AskValidation.Check(request.Text, places, pictures, request.ReplyTo is not null) is { } problem)
        {
            return BadRequest(Problem(problem));
        }

        foreach (Guid page in places.Select(p => p.DocumentKey).OfType<Guid>().Distinct())
        {
            if (!await access.MayOpenAsync(User, page))
            {
                return Refused();
            }
        }

        try
        {
            Ask ask = queue.Add(person, places.Select(WithOwners).ToList(), request.Text!.Trim(), pictures, request.ReplyTo);
            return StatusCode(StatusCodes.Status201Created, AskResponse.From(ask));
        }
        catch (InvalidOperationException full)
        {
            return Conflict(Problem(full.Message));
        }
    }

    [HttpPost("point-and-ask/requests/{id:guid}/keep")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Keep(Guid id, AskKeepRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        if (queue.GetAll(person).FirstOrDefault(m => m.Id == id)?.Options.FirstOrDefault(o => o.Name == request.Option)
            is not { } option)
        {
            return NotFound();
        }

        IReadOnlyDictionary<string, string> chosen = request.Values ?? new Dictionary<string, string>();
        if (chosen.Any(v => option.Controls.All(c => c.Key != v.Key) || v.Value is null or { Length: > 200 }))
        {
            return BadRequest(Problem("A value doesn't belong to this option."));
        }

        Dictionary<string, string> values = option.Controls.ToDictionary(c => c.Key, c => chosen.GetValueOrDefault(c.Key, c.Value));
        return Changed(queue.Keep(person, id, new AskKept(option.Name, option.Css, option.Text, values)));
    }

    [HttpPost("point-and-ask/requests/{id:guid}/none")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> NoneOfThese(Guid id, AskCommentRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        string comment = request.Comment?.Trim() ?? "";
        return comment.Length > AskValidation.MaxText
            ? BadRequest(Problem("A comment can be 2,000 characters at most."))
            : Changed(queue.NoneOfThese(person, id, comment));
    }

    [HttpPost("point-and-ask/requests/{id:guid}/again")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendAgain(Guid id) =>
        await PersonAsync() is { } person ? Changed(queue.SendAgain(person, id)) : Refused();

    [HttpDelete("point-and-ask/requests/{id:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAsk(Guid id) =>
        await PersonAsync() is { } person ? Changed(queue.Remove(person, id)) : Refused();

    [HttpPut("point-and-ask/requests/shortcuts")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SaveShortcuts(AskShortcutsRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        if (PointAndAskRulesValidation.CheckShortcuts(request.Shortcuts) is { Count: > 0 } problems)
        {
            return BadRequest(Problem(string.Join(" ", problems)));
        }

        rules.SaveOwn(person, request.Shortcuts);
        return NoContent();
    }

    /// <summary>The next waiting request of the person linked to the calling API user. 204 when there is none.</summary>
    [HttpGet("point-and-ask/requests/next")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(NextAskResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> TakeNext()
    {
        (PointAndAskPersonInfo? asker, IActionResult? refused) = await AskerAsync();
        if (asker is null)
        {
            return refused!;
        }

        Guid? session = Guid.TryParse(Request.Headers[SessionHeader], out Guid id) ? id : null;
        if (queue.TakeNext(asker.Key, session) is not { } ask)
        {
            return NoContent();
        }

        PointAndAskRules site = rules.Get();
        IReadOnlyList<AskPlace> places = PlacesOf(ask, queue.GetAll(asker.Key));
        HashSet<string> types = places
            .SelectMany(p => p.Contains.Append(p.Block).Append(p.Before).Append(p.After))
            .Select(b => b?.TypeAlias)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Ok(new NextAskResponse(
            new PointAndAskUserName(asker.Key, asker.Name),
            AskResponse.ForAi(ask, places),
            site.HouseRules,
            site.SectionNotes.Where(n => types.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value)));
    }

    [HttpGet("point-and-ask/requests/{id:guid}/pictures/{pictureId:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(AskPictureResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetPicture(Guid id, Guid pictureId)
    {
        (PointAndAskPersonInfo? asker, IActionResult? refused) = await AskerAsync();
        if (asker is null)
        {
            return refused!;
        }

        return queue.GetAll(asker.Key).FirstOrDefault(m => m.Id == id)?.Pictures.FirstOrDefault(p => p.Id == pictureId)
            is { } picture
                ? Ok(new AskPictureResponse(picture.ContentType, picture.Data))
                : NotFound();
    }

    [HttpPost("point-and-ask/requests/{id:guid}/answer")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Answer(Guid id, AskAnswerRequest request)
    {
        (PointAndAskPersonInfo? asker, IActionResult? refused) = await AskerAsync();
        if (asker is null)
        {
            return refused!;
        }

        AskStatus? status = request.Status switch
        {
            "working" => AskStatus.Working,
            "done" => AskStatus.Done,
            "question" => AskStatus.Question,
            "failed" => AskStatus.Failed,
            _ => null,
        };
        if (status is null || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > AskValidation.MaxText)
        {
            return BadRequest(Problem(
                "An answer needs a status (working, done, question or failed) and a message of 2,000 characters at most."));
        }

        var message = request.Message.Trim();
        var answered = queue.Answer(asker.Key, id, status.Value, message);
        if (answered && status == AskStatus.Done && queue.GetAll(asker.Key).FirstOrDefault(m => m.Id == id) is { } ask)
        {
            List(ask, PlacesOf(ask, queue.GetAll(asker.Key)), message);
        }

        return Changed(answered);
    }

    // Sessions lists a finished request, as the AI may have edited files, which the site doesn't see.
    private void List(Ask ask, IReadOnlyList<AskPlace> places, string answer)
    {
        var text = string.Join(' ', ask.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > ListedText)
        {
            text = text[..(char.IsHighSurrogate(text[ListedText - 1]) ? ListedText - 1 : ListedText)] + "…";
        }

        recorder.Noted(
            RewindItemType.Ask, ask.Id, text, text, RewindWhat.None,
            _ => new RewindAskDetail(places.FirstOrDefault()?.PageUrl, answer).ToJson());
    }

    [HttpPost("point-and-ask/requests/{id:guid}/options")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ShowOptions(Guid id, AskOptionsRequest request)
    {
        (PointAndAskPersonInfo? asker, IActionResult? refused) = await AskerAsync();
        if (asker is null)
        {
            return refused!;
        }

        if (HasGap(request.Options)
            || request.Options?.Any(o => HasGap(o.Controls) || o.Controls?.Any(c => HasGap(c.Choices)) == true) == true)
        {
            return BadRequest(Problem(EmptyEntry));
        }

        List<AskOption> options = (request.Options ?? []).Select(ToOption).ToList();
        return AskValidation.Options(options) is { } problem
            ? BadRequest(Problem(problem))
            : Changed(queue.ShowOptions(asker.Key, id, options));
    }

    private async Task<Guid?> PersonAsync() =>
        Caller is { } user && await people.StateOfAsync(user) == AskerState.Ready ? user.Key : null;

    private async Task<(PointAndAskPersonInfo? Asker, IActionResult? Refused)> AskerAsync()
    {
        if (Caller is not { Kind: UserKind.Api } user)
        {
            return (null, Refused());
        }

        return await people.AskerForApiUserAsync(user.Key) is { } asker
            ? (asker, null)
            : (null, Conflict(Problem(
                "Nobody uses Point & ask with this API user yet. Open the site while signed in to Umbraco, and give your AI tool the sentence with the code from the chat there.")));
    }

    /// <summary>An answer to the AI's question comes without places: it is about those of the request it answers.</summary>
    private static IReadOnlyList<AskPlace> PlacesOf(Ask ask, IReadOnlyList<Ask> all)
    {
        while (ask.Places.Count == 0 && all.FirstOrDefault(a => a.Id == ask.ReplyTo) is { } answered)
        {
            ask = answered;
        }

        return ask.Places;
    }

    private AskPlace WithOwners(AskPlace place)
    {
        if (place.DocumentKey is not { } page)
        {
            return place;
        }

        return place with
        {
            Block = WithOwner(place.Block, page),
            Before = WithOwner(place.Before, page),
            After = WithOwner(place.After, page),
            Contains = place.Contains.Select(b => WithOwner(b, page)!).ToList(),
        };
    }

    private AskBlock? WithOwner(AskBlock? block, Guid page) =>
        block is not null && owners.Find(block.Key, page) is { } owner
            ? block with { DocumentKey = owner.DocumentKey, PropertyAlias = owner.PropertyAlias }
            : block;

    private static AskPlace ToPlace(AskPlaceRequest place) => new(
        place.Number,
        place.Kind,
        place.Title ?? "",
        place.PageUrl ?? "",
        place.DocumentKey,
        place.Culture,
        ToBlock(place.Block),
        ToBlock(place.Before),
        ToBlock(place.After),
        (place.Contains ?? []).Select(b => ToBlock(b)!).ToList(),
        place.Element is { } element ? ToElement(element) : null,
        place.Area,
        place.Near?.Select(n => new AskNeighbour(n.Side, n.Distance, ToElement(n.Element!))).ToList(),
        place.Html);

    private static AskElement ToElement(AskElementRequest element) => new(
        element.Tag ?? "",
        element.Id,
        element.Classes,
        element.Label,
        element.Text,
        element.Styles ?? new Dictionary<string, string>());

    private static AskBlock? ToBlock(AskBlockRequest? block) =>
        block is null ? null : new AskBlock(block.Key, block.TypeAlias is { Length: <= 255 } alias ? alias : null, null, null);

    private static AskOption ToOption(AskOptionRequest option) => new(
        option.Name ?? "",
        option.Note,
        option.Css,
        option.Text,
        (option.Controls ?? [])
            .Select(c => new AskControl(
                c.Key ?? "", c.Label ?? "", c.Type ?? "", c.Value ?? "", c.Min, c.Max, c.Step, c.Unit, c.Choices))
            .ToList());

    /// <summary>JSON can hold null inside a list, whatever the type of the list says.</summary>
    private static bool HasGap(params IEnumerable<object?>?[] lists) => lists.Any(list => list?.Contains(null) == true);

    private IActionResult Changed(bool changed) => changed ? NoContent() : NotFound();

    private StatusCodeResult Refused() => StatusCode(StatusCodes.Status403Forbidden);

    private static ProblemDetails Problem(string detail) => new() { Title = "Point & ask", Detail = detail };
}
