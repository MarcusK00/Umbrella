using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class PointAndAskViewEngineTests
{
    private static readonly Guid Outer = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Inner = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");

    [Test]
    public async Task Writes_a_start_and_an_end_around_a_block_view()
    {
        string html = await Render(new BlockListItem(Outer, Element(Outer, "hero"), null, null), w => w.WriteAsync("<h1>Hi</h1>"));

        Assert.That(html, Is.EqualTo($"<!--umb {Outer:D} hero--><h1>Hi</h1><!--/umb-->"));
    }

    [Test]
    public async Task Knows_a_grid_block_too()
    {
        string html = await Render(new BlockGridItem(Outer, Element(Outer, "column"), null, null), w => w.WriteAsync("x"));

        Assert.That(html, Is.EqualTo($"<!--umb {Outer:D} column-->x<!--/umb-->"));
    }

    [Test]
    public async Task Nested_blocks_close_in_order()
    {
        string html = await Render(new BlockListItem(Outer, Element(Outer, "row"), null, null), async w =>
            await w.WriteAsync(await Render(new BlockListItem(Inner, Element(Inner, "text"), null, null), x => x.WriteAsync("Hi"))));

        Assert.That(html, Is.EqualTo($"<!--umb {Outer:D} row--><!--umb {Inner:D} text-->Hi<!--/umb--><!--/umb-->"));
    }

    /// <summary>Umbraco's own views for grid areas and single blocks hand the same block on to another view.</summary>
    [Test]
    public async Task A_block_that_passes_through_two_views_gets_one_comment()
    {
        IHttpContextAccessor http = Accessor(true);
        var outer = new BlockGridItem(Outer, Element(Outer, "row"), null, null);
        var inner = new BlockGridItem(Inner, Element(Inner, "text"), null, null);

        string html = await Render(outer, async w =>
        {
            await w.WriteAsync(await Render(outer, async x => await x.WriteAsync(await Render(inner, y => y.WriteAsync("Hi"), http: http)), http: http));
            await w.WriteAsync(await Render(outer, x => x.WriteAsync("!"), http: http));
        }, http: http);

        Assert.That(html, Is.EqualTo($"<!--umb {Outer:D} row--><!--umb {Inner:D} text-->Hi<!--/umb-->!<!--/umb-->"));
    }

    [Test]
    public async Task Writes_nothing_when_the_request_is_not_active() => Assert.That(
        await Render(new BlockListItem(Outer, Element(Outer, "hero"), null, null), w => w.WriteAsync("Hi"), active: false),
        Is.EqualTo("Hi"));

    [Test]
    public async Task A_view_without_a_block_model_gets_no_comment()
    {
        Assert.That(await Render("a text", w => w.WriteAsync("Hi")), Is.EqualTo("Hi"));
        Assert.That(await Render(null, w => w.WriteAsync("Hi")), Is.EqualTo("Hi"));
    }

    [Test]
    public void A_view_that_throws_still_throws() => Assert.That(
        () => Render(new BlockListItem(Outer, Element(Outer, "hero"), null, null), _ => throw new InvalidOperationException("broken view")),
        Throws.InvalidOperationException);

    [Test]
    public void A_view_that_is_not_found_stays_not_found()
    {
        var engine = new PointAndAskViewEngine(new FakeEngine(null), Accessor(true));

        Assert.That(engine.GetView(null, "x", false).Success, Is.False);
        Assert.That(engine.ViewEngines, Is.Empty);
    }

    private static async Task<string> Render(object? model, Func<TextWriter, Task> write, bool active = true, IHttpContextAccessor? http = null)
    {
        IHttpContextAccessor accessor = http ?? Accessor(active);
        var action = new ActionContext(accessor.HttpContext!, new RouteData(), new ActionDescriptor());
        IView view = new PointAndAskViewEngine(new FakeEngine(write), accessor).FindView(action, "block", false).View!;
        var writer = new StringWriter();
        var data = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
        await view.RenderAsync(new ViewContext(action, view, data, new TempDataDictionary(accessor.HttpContext!, new NoTempData()), writer, new HtmlHelperOptions()));
        return writer.ToString();
    }

    private static HttpContextAccessor Accessor(bool active)
    {
        var context = new DefaultHttpContext();
        if (active)
        {
            PointAndAskRequest.Activate(context);
        }

        return new HttpContextAccessor { HttpContext = context };
    }

    private static IPublishedElement Element(Guid key, string alias) => Stub.Create<IPublishedElement>(new()
    {
        [nameof(IPublishedElement.Key)] = key,
        [nameof(IPublishedElement.ContentType)] = Stub.Create<IPublishedContentType>(new() { [nameof(IPublishedContentType.Alias)] = alias }),
    });

    private sealed class FakeEngine(Func<TextWriter, Task>? write) : ICompositeViewEngine
    {
        public IReadOnlyList<IViewEngine> ViewEngines => [];

        public ViewEngineResult FindView(ActionContext context, string viewName, bool isMainPage) => Result(viewName);

        public ViewEngineResult GetView(string? executingFilePath, string viewPath, bool isMainPage) => Result(viewPath);

        private ViewEngineResult Result(string name) =>
            write is null ? ViewEngineResult.NotFound(name, []) : ViewEngineResult.Found(name, new FakeView(write));
    }

    private sealed class FakeView(Func<TextWriter, Task> write) : IView
    {
        public string Path => "block.cshtml";

        public Task RenderAsync(ViewContext context) => write(context.Writer);
    }

    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
