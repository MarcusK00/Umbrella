using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Marking;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Api;

/// <summary>
/// The marks. A person adds and decides about their own, from the chat on the page. The API user linked to that person
/// takes and answers them, for the AI tool. Neither can do the other's part, and nobody sees another person's marks.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public sealed class McpMarksController(
    IMarkingPeople people,
    IMarkQueue queue,
    IMarkingRulesStore rules,
    IMarkOwnerFinder owners,
    IMarkingAccess access,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    RewindRecorder recorder,
    IMarkingCodes codes,
    TimeProvider clock) : ManagementApiControllerBase
{
    private const string SessionHeader = "X-Umbrella-Session";
    private const int ListedWish = 100;
    private const string EmptyEntry = "A list in the request holds an empty entry.";

    private IUser? Caller => backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser;

    [HttpGet("marks")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(MarksResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMarks()
    {
        IUser? user = Caller;
        MarkerState state = user is null ? MarkerState.NotAllowedHere : await people.StateOfAsync(user);
        return Ok(state == MarkerState.Ready
            ? new MarksResponse(
                state,
                queue.IsListening(user!.Key),
                queue.GetAll(user.Key).Select(MarkResponse.From).ToList(),
                rules.Get().Shortcuts,
                rules.GetOwn(user.Key),
                await people.GetAsync(user.Key) is { } link ? new MarkConnection(link.ApiUserName, link.ExtraRights) : null)
            : new MarksResponse(
                state, false, [], [], [],
                Code: state == MarkerState.NotLinked && codes.Get(user!.Key) is { } code
                    ? MarkCodeResponse.From(code, clock.GetUtcNow())
                    : null));
    }

    [HttpPost("marks")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(MarkResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddMark(MarkRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        if (HasGap(request.Places, request.Pictures)
            || request.Places?.Any(p => HasGap(p.Contains, p.Element?.Styles?.Values)) == true)
        {
            return BadRequest(Problem(EmptyEntry));
        }

        List<MarkPlace> places = (request.Places ?? []).Select(ToPlace).ToList();
        var pictures = new List<MarkPicture>();
        foreach (MarkPictureRequest picture in request.Pictures ?? [])
        {
            if (MarkValidation.PictureType(picture.Data) is not { } type)
            {
                return BadRequest(Problem("A picture must be a PNG, JPG or WebP."));
            }

            string name = string.IsNullOrWhiteSpace(picture.Name) ? "picture" : picture.Name.Trim();
            pictures.Add(new MarkPicture(Guid.NewGuid(), name.Length > 100 ? name[..100] : name, type, picture.Data!));
        }

        if (MarkValidation.Mark(request.Wish, places, pictures, request.ReplyTo is not null) is { } problem)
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
            Mark mark = queue.Add(person, places.Select(WithOwners).ToList(), request.Wish!.Trim(), pictures, request.ReplyTo);
            return StatusCode(StatusCodes.Status201Created, MarkResponse.From(mark));
        }
        catch (InvalidOperationException full)
        {
            return Conflict(Problem(full.Message));
        }
    }

    [HttpPost("marks/{id:guid}/keep")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Keep(Guid id, MarkKeepRequest request)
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
        return Changed(queue.Keep(person, id, new MarkKept(option.Name, option.Css, option.Text, values)));
    }

    [HttpPost("marks/{id:guid}/none")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> NoneOfThese(Guid id, MarkCommentRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        string comment = request.Comment?.Trim() ?? "";
        return comment.Length > MarkValidation.MaxText
            ? BadRequest(Problem("A comment can be 2,000 characters at most."))
            : Changed(queue.NoneOfThese(person, id, comment));
    }

    [HttpPost("marks/{id:guid}/again")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendAgain(Guid id) =>
        await PersonAsync() is { } person ? Changed(queue.SendAgain(person, id)) : Refused();

    [HttpDelete("marks/{id:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveMark(Guid id) =>
        await PersonAsync() is { } person ? Changed(queue.Remove(person, id)) : Refused();

    [HttpPut("marks/shortcuts")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SaveShortcuts(MarkShortcutsRequest request)
    {
        if (await PersonAsync() is not { } person)
        {
            return Refused();
        }

        if (MarkingRulesValidation.CheckShortcuts(request.Shortcuts) is { Count: > 0 } problems)
        {
            return BadRequest(Problem(string.Join(" ", problems)));
        }

        rules.SaveOwn(person, request.Shortcuts);
        return NoContent();
    }

    /// <summary>The next waiting mark of the person linked to the calling API user. 204 when there is none.</summary>
    [HttpGet("marks/next")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(NextMarkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> TakeNext()
    {
        (MarkingPersonInfo? marker, IActionResult? refused) = await MarkerAsync();
        if (marker is null)
        {
            return refused!;
        }

        Guid? session = Guid.TryParse(Request.Headers[SessionHeader], out Guid id) ? id : null;
        if (queue.TakeNext(marker.Key, session) is not { } mark)
        {
            return NoContent();
        }

        MarkingRules site = rules.Get();
        HashSet<string> types = mark.Places
            .SelectMany(p => p.Contains.Append(p.Block).Append(p.Before).Append(p.After))
            .Select(b => b?.TypeAlias)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Ok(new NextMarkResponse(
            new MarkingUserName(marker.Key, marker.Name),
            MarkResponse.From(mark),
            site.HouseRules,
            site.SectionNotes.Where(n => types.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value)));
    }

    [HttpGet("marks/{id:guid}/pictures/{pictureId:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(MarkPictureResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetPicture(Guid id, Guid pictureId)
    {
        (MarkingPersonInfo? marker, IActionResult? refused) = await MarkerAsync();
        if (marker is null)
        {
            return refused!;
        }

        return queue.GetAll(marker.Key).FirstOrDefault(m => m.Id == id)?.Pictures.FirstOrDefault(p => p.Id == pictureId)
            is { } picture
                ? Ok(new MarkPictureResponse(picture.ContentType, picture.Data))
                : NotFound();
    }

    [HttpPost("marks/{id:guid}/answer")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Answer(Guid id, MarkAnswerRequest request)
    {
        (MarkingPersonInfo? marker, IActionResult? refused) = await MarkerAsync();
        if (marker is null)
        {
            return refused!;
        }

        MarkStatus? status = request.Status switch
        {
            "working" => MarkStatus.Working,
            "done" => MarkStatus.Done,
            "question" => MarkStatus.Question,
            "failed" => MarkStatus.Failed,
            _ => null,
        };
        if (status is null || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > MarkValidation.MaxText)
        {
            return BadRequest(Problem(
                "An answer needs a status (working, done, question or failed) and a message of 2,000 characters at most."));
        }

        var message = request.Message.Trim();
        var answered = queue.Answer(marker.Key, id, status.Value, message);
        if (answered && status == MarkStatus.Done && queue.GetAll(marker.Key).FirstOrDefault(m => m.Id == id) is { } mark)
        {
            List(mark, message);
        }

        return Changed(answered);
    }

    // Sessions lists a finished mark, as the AI may have edited files, which the site doesn't see.
    private void List(Mark mark, string answer)
    {
        var wish = string.Join(' ', mark.Wish.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (wish.Length > ListedWish)
        {
            wish = wish[..(char.IsHighSurrogate(wish[ListedWish - 1]) ? ListedWish - 1 : ListedWish)] + "…";
        }

        recorder.Noted(
            RewindItemType.Mark, mark.Id, wish, wish, RewindWhat.None,
            _ => new RewindMarkDetail(mark.Places.FirstOrDefault()?.PageUrl, answer).ToJson());
    }

    [HttpPost("marks/{id:guid}/options")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ShowOptions(Guid id, MarkOptionsRequest request)
    {
        (MarkingPersonInfo? marker, IActionResult? refused) = await MarkerAsync();
        if (marker is null)
        {
            return refused!;
        }

        if (HasGap(request.Options)
            || request.Options?.Any(o => HasGap(o.Controls) || o.Controls?.Any(c => HasGap(c.Choices)) == true) == true)
        {
            return BadRequest(Problem(EmptyEntry));
        }

        List<MarkOption> options = (request.Options ?? []).Select(ToOption).ToList();
        return MarkValidation.Options(options) is { } problem
            ? BadRequest(Problem(problem))
            : Changed(queue.ShowOptions(marker.Key, id, options));
    }

    private async Task<Guid?> PersonAsync() =>
        Caller is { } user && await people.StateOfAsync(user) == MarkerState.Ready ? user.Key : null;

    private async Task<(MarkingPersonInfo? Marker, IActionResult? Refused)> MarkerAsync()
    {
        if (Caller is not { Kind: UserKind.Api } user)
        {
            return (null, Refused());
        }

        return await people.MarkerForApiUserAsync(user.Key) is { } marker
            ? (marker, null)
            : (null, Conflict(Problem(
                "Nobody uses Point & Ask with this API user yet. Open the site while signed in to Umbraco, and give your AI tool the sentence with the code from the chat there.")));
    }

    private MarkPlace WithOwners(MarkPlace place)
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

    private MarkBlock? WithOwner(MarkBlock? block, Guid page) =>
        block is not null && owners.Find(block.Key, page) is { } owner
            ? block with { DocumentKey = owner.DocumentKey, PropertyAlias = owner.PropertyAlias }
            : block;

    private static MarkPlace ToPlace(MarkPlaceRequest place) => new(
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
        place.Element is not { } element
            ? null
            : new MarkElement(
                element.Tag ?? "",
                element.Id,
                element.Classes,
                element.Label,
                element.Text,
                element.Styles ?? new Dictionary<string, string>()));

    private static MarkBlock? ToBlock(MarkBlockRequest? block) =>
        block is null ? null : new MarkBlock(block.Key, block.TypeAlias is { Length: <= 255 } alias ? alias : null, null, null);

    private static MarkOption ToOption(MarkOptionRequest option) => new(
        option.Name ?? "",
        option.Note,
        option.Css,
        option.Text,
        (option.Controls ?? [])
            .Select(c => new MarkControl(
                c.Key ?? "", c.Label ?? "", c.Type ?? "", c.Value ?? "", c.Min, c.Max, c.Step, c.Unit, c.Choices))
            .ToList());

    /// <summary>JSON can hold null inside a list, whatever the type of the list says.</summary>
    private static bool HasGap(params IEnumerable<object?>?[] lists) => lists.Any(list => list?.Contains(null) == true);

    private IActionResult Changed(bool changed) => changed ? NoContent() : NotFound();

    private StatusCodeResult Refused() => StatusCode(StatusCodes.Status403Forbidden);

    private static ProblemDetails Problem(string detail) => new() { Title = "Marking", Detail = detail };
}
