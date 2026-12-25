using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core.Configuration;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.Detection.Detectors;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindToolFilterTests
{
    private static readonly RewindCaller Ai = new(Guid.NewGuid(), 1, Guid.NewGuid(), "claude-code");
    private static readonly Guid Form = Guid.NewGuid();

    private readonly FakeRewindRepository _repository = new();
    private readonly FakeRewindCallerProvider _callers = new() { Caller = Ai };
    private readonly RewindOptions _options = new();
    private readonly DefaultHttpContext _http = new();

    private RewindRecorder Recorder() => new(
        _repository, new FakeRewindContentAccess(), new FakeRewindScope(), _callers, Options.Create(_options), new FakeClock(),
        NullLogger<RewindRecorder>.Instance);

    [SetUp]
    public void SetUp()
    {
        _repository.Sessions.Clear();
        _repository.Changes.Clear();
        _repository.ThrowOnSave = false;
        _callers.Person = false;
        _options.Enabled = true;
        _http.Items.Clear();
        _http.Request.Headers.Clear();
    }

    private async Task<bool> Call(
        string? tool,
        IActionResult? result = null,
        Exception? exception = null,
        Action? during = null,
        string? stored = null,
        string method = "DELETE",
        Dictionary<string, object?>? arguments = null,
        string? generated = null)
    {
        if (tool is not null)
        {
            _http.Request.Headers["X-Umbrella-Tool"] = tool;
        }

        _http.Request.Method = method;
        _http.Request.Path = $"/umbraco/forms/management/api/v1/form/{Form}";
        var action = new ActionContext(_http, new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?> { ["id"] = Form }, new object());
        var entities = Stub.Create<IEntityService>(new()
        {
            [nameof(IEntityService.Get)] = stored is null ? null : new EntitySlim { Name = stored },
        });
        IMcpProductDetector[] products = [new CmsDetector(Stub.Create<IUmbracoVersion>(new())), new FormsDetector(new FakeAssemblies(), new FakeApis())];
        var called = false;
        foreach ((var name, var value) in arguments ?? [])
        {
            executing.ActionArguments[name] = value;
        }

        if (arguments is not null)
        {
            executing.ActionArguments.Remove("id");
        }

        var filter = new RewindToolFilter(
            Recorder(), _callers, products, entities, Options.Create(_options), NullLogger<RewindToolFilter>.Instance);
        IActionResult answer = result ?? new OkResult();
        await filter.OnActionExecutionAsync(executing, () =>
            {
                called = true;
                during?.Invoke();
                return Task.FromResult(new ActionExecutedContext(action, [], new object()) { Result = answer, Exception = exception });
            });
        if (exception is null)
        {
            // As MVC does, also after a request the filter has nothing to do with.
            await filter.OnResultExecutionAsync(new ResultExecutingContext(action, [], answer, new object()), () =>
            {
                if (generated is not null)
                {
                    _http.Response.Headers["Umb-Generated-Resource"] = generated;
                }

                return Task.FromResult(new ResultExecutedContext(action, [], answer, new object()));
            });
        }

        return called;
    }

    [Test]
    public async Task Lists_the_tool_with_the_name_the_item_had()
    {
        await Call("forms--delete-form", stored: "Contact");

        RewindChange change = _repository.Changes.Values.Single();
        RewindToolDetail detail = RewindToolDetail.FromJson(change.Detail)!;
        Assert.That(
            (change.ItemType, change.ItemKey, change.Name, change.What, detail.Product),
            Is.EqualTo((RewindItemType.Tool, Form, "Contact", RewindWhat.Deleted, "forms")));
        Assert.That(detail.Tools, Is.EqualTo(new[] { "delete-form" }));
        Assert.That(_repository.Sessions.Values.Single().ClientSessionId, Is.EqualTo(Ai.ClientSessionId));
    }

    private sealed class Persona
    {
        public int Id { get; init; }
        public Guid Unique { get; set; }
        public string Title { get; init; } = "Buyer";
    }

    [Test]
    public async Task Finds_a_new_CMS_item_by_the_header_that_names_it()
    {
        var made = Guid.NewGuid();

        await Call(
            "cms--create-document-type-folder", method: "POST", stored: "Something else", arguments: new() { ["model"] = new Persona() },
            generated: made.ToString());

        RewindChange change = _repository.Changes.Values.Single();
        Assert.That((change.ItemKey, change.Name, change.What), Is.EqualTo((made, "Buyer", RewindWhat.Created)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task An_item_that_gets_its_id_during_the_call_is_new(bool wrapped)
    {
        var persona = new Persona();

        await Call(
            "forms--post-persona", method: "POST", arguments: new() { ["model"] = persona },
            during: () => persona.Unique = Form, result: new OkObjectResult(wrapped ? new { Persona = persona } : persona));

        RewindChange change = _repository.Changes.Values.Single();
        Assert.That((change.ItemKey, change.What), Is.EqualTo((Form, RewindWhat.Created)));
    }

    [Test]
    public async Task Lists_nothing_without_a_tool_for_a_person_for_an_unknown_product_or_when_switched_off()
    {
        Assert.That(await Call(null), Is.True);
        Assert.That(await Call("shop--delete-order"), Is.True);
        _callers.Person = true;
        Assert.That(await Call("forms--delete-form"), Is.True);
        _callers.Person = false;
        _options.Enabled = false;
        Assert.That(await Call("forms--delete-form"), Is.True);

        Assert.That(_repository.Changes, Is.Empty);
    }

    [Test]
    public async Task Lists_nothing_when_the_action_throws()
    {
        await Call("forms--delete-form", exception: new InvalidOperationException());

        Assert.That(_repository.Changes, Is.Empty);
    }

    [Test]
    public async Task A_call_goes_on_when_it_cannot_be_listed()
    {
        _repository.ThrowOnSave = true;

        Assert.That(await Call("forms--delete-form"), Is.True);
    }

    [Test]
    public async Task A_CMS_change_the_handlers_followed_is_left_to_them()
    {
        var handlers = new RewindNotificationHandlers(
            Recorder(), _callers, new HttpContextAccessor { HttpContext = _http }, NullLogger<RewindNotificationHandlers>.Instance);

        await Call(
            "cms--update-dictionary-item",
            during: () => handlers.Handle(new DictionaryItemSavedNotification(new DictionaryItem("Greeting"), new EventMessages())),
            method: "PUT");

        Assert.That(_repository.Changes.Values.Select(change => change.ItemType), Is.EqualTo(new[] { RewindItemType.DictionaryItem }));
    }
}
