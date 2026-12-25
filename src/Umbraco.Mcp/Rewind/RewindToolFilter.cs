using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Detection;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Lists what the tools of every product change, for what the CMS's notifications don't tell: it sees each request to a
/// controller, and lists one that names its tool and succeeded. Requests of anybody else pass after a look at one header. It
/// never fails a request.
/// </summary>
public sealed class RewindToolFilter(
    RewindRecorder recorder,
    IRewindCallerProvider callers,
    IEnumerable<IMcpProductDetector> products,
    IEntityService entities,
    IOptions<RewindOptions> options,
    ILogger<RewindToolFilter> logger) : IAsyncActionFilter, IAsyncResultFilter
{
    private const string ToolHeader = "X-Umbrella-Tool";

    // Set between the action and its result. MVC uses one filter for both, as it is made once per request.
    private Action<string?>? _list;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        HttpRequest request = context.HttpContext.Request;
        var tool = request.Headers[ToolHeader].ToString();
        if (tool.Length == 0 || HttpMethods.IsGet(request.Method) || !IsRecorded(tool))
        {
            await next();
            return;
        }

        // Before the action, as it can delete the item, and give a new one its id.
        var before = NameBefore(context.ActionArguments);
        IReadOnlyCollection<string>? sent = SentIds(context.ActionArguments);
        ActionExecutedContext executed = await next();
        if (executed.Exception is null && !executed.Canceled)
        {
            _list = generated => List(context, tool, executed.Result, before, sent, generated);
        }
    }

    // The CMS names a new item in a header, which is there once the answer is written.
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        try
        {
            await next();
        }
        finally
        {
            Action<string?>? list = _list;
            _list = null;
            list?.Invoke(context.HttpContext.Response.Headers[Constants.Headers.GeneratedResource]);
        }
    }

    private void List(
        ActionExecutingContext context,
        string tool,
        IActionResult? result,
        string? before,
        IReadOnlyCollection<string>? sent,
        string? generated)
    {
        try
        {
            HttpRequest request = context.HttpContext.Request;
            if (RewindToolChange.Of(
                tool,
                request.Method,
                request.Path.Value ?? string.Empty,
                context.ActionArguments.AsReadOnly(),
                result,
                RewindFollowed.Is(context.HttpContext),
                generated,
                sent) is { } change)
            {
                // The name from before belongs to what the request was about, which a copy isn't.
                var name = change.Name ?? (change.MayName && !change.What.HasFlag(RewindWhat.Created) ? before : null);
                recorder.Noted(
                    RewindItemType.Tool, change.Key, name, change.Label, change.What, RewindToolDetail.With(change.Product, change.Tool));
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not list a tool's change. {Failure}", RewindLog.Describe(ex));
        }
    }

    // As with the tool catalogue, only products the site knows, so that no API user can fill the list with others.
    private bool IsRecorded(string tool) =>
        options.Value.Enabled
        && RewindToolChange.Parse(tool) is var (product, _)
        && products.Any(known => known.Id == product)
        && callers.Current() is not null;

    private string? NameBefore(IDictionary<string, object?> arguments)
    {
        try
        {
            return RewindToolChange.ItemKey(arguments) is { } key && entities.Get(key)?.Name is { Length: > 0 } name ? name : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Rewind could not read an item's name. {Failure}", RewindLog.Describe(ex));
            return null;
        }
    }

    private IReadOnlyCollection<string>? SentIds(IDictionary<string, object?> arguments)
    {
        try
        {
            return RewindToolChange.SentIds(arguments);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Rewind could not read a request's ids. {Failure}", RewindLog.Describe(ex));
            return null;
        }
    }
}
