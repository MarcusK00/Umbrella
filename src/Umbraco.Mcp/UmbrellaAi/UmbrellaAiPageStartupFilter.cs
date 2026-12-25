using System.Globalization;
using System.Net;
using System.Net.Mime;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Preview;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Routing;
using Umbraco.Extensions;

namespace Umbraco.Mcp.UmbrellaAi;

/// <summary>
/// Puts the chat on the site's own pages, for a signed-in backoffice user who may use Umbrella AI. That person also sees their
/// drafts, as in Umbraco's preview, so a change shows before it is published. Everybody else gets the page as it is.
/// A startup filter, so it runs before the site's caches and compression and changes what comes out of them.
/// </summary>
internal sealed partial class UmbrellaAiPageStartupFilter : IStartupFilter
{
    private const string ScriptPath = "/App_Plugins/Umbrella/page/umbrella-page.js";

    /// <summary>
    /// Umbraco's sign-in for the site's own pages, renewed for as long as the person works in the backoffice. The sign-in
    /// of the backoffice itself ends a fixed time after the login, so it only stands in where this one isn't there: over
    /// plain HTTP, and before Umbraco 17.1, which added it. The add-on is built for 17.0, so its name is written out here.
    /// </summary>
    private static readonly string[] SignIns = ["UmbracoBackOfficeExposed", Constants.Security.BackOfficeAuthenticationType];

    /// <summary>Umbraco's ICspNonceService, which came after 17.0: null on a site without it.</summary>
    private static readonly MethodInfo? CspNonce =
        typeof(Constants).Assembly.GetType("Umbraco.Cms.Core.Security.ICspNonceService")?.GetMethod("GetNonce", Type.EmptyTypes);

    private static readonly string[] FrameDestinations = ["iframe", "frame", "embed", "object"];

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(InvokeAsync);
            next(app);
        };

    private static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsPage(context.Request)
            || !context.RequestServices.GetRequiredService<IUmbrellaAiGate>().IsAllowed
            || await PersonAsync(context) is not ({ } principal, { } user, AskerState.Ready or AskerState.NotLinked) person)
        {
            await next(context);
            return;
        }

        // The answer is read and changed below, so it must be whole and not packed.
        IHeaderDictionary request = context.Request.Headers;
        request.Remove(HeaderNames.AcceptEncoding);
        request.Remove(HeaderNames.IfNoneMatch);
        request.Remove(HeaderNames.IfModifiedSince);
        if (person.State == AskerState.Ready)
        {
            await ShowDraftsAsync(context, principal, user);
        }

        Stream body = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context);
            await context.Response.BodyWriter.FlushAsync();
        }
        finally
        {
            context.Response.Body = body;
        }

        byte[] bytes = WithChat(context, buffer.ToArray());
        if (bytes.Length > 0)
        {
            await body.WriteAsync(bytes, context.RequestAborted);
        }
    }

    /// <summary>
    /// A browser opening a page, or the chat reading one again. A stream or a call from the site's own scripts doesn't ask
    /// for HTML, and a page in a frame, as in Umbraco's preview, is not the one the person is on.
    /// </summary>
    private static bool IsPage(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && !request.Path.StartsWithSegments("/umbraco", StringComparison.OrdinalIgnoreCase)
        && !Path.HasExtension(request.Path)
        && request.Headers.Accept.ToString().Contains(MediaTypeNames.Text.Html, StringComparison.OrdinalIgnoreCase)
        && !FrameDestinations.Contains(request.Headers["Sec-Fetch-Dest"].ToString());

    private static async Task<(ClaimsPrincipal? Principal, IUser? User, AskerState State)> PersonAsync(HttpContext context)
    {
        try
        {
            // Not Umbraco's AuthenticateBackOfficeAsync: that signs the person in, also when they turn out not to use Umbrella AI.
            var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
            foreach (string signIn in SignIns)
            {
                if (await schemes.GetSchemeAsync(signIn) is null)
                {
                    continue;
                }

                AuthenticateResult result = await context.AuthenticateAsync(signIn);
                if (result.Principal?.Identity?.GetUserKey() is { } key
                    && await context.RequestServices.GetRequiredService<IUserService>().GetAsync(key) is { } user)
                {
                    AskerState state = await context.RequestServices.GetRequiredService<IUmbrellaAiPeople>().StateOfAsync(user);
                    return (result.Principal, user, state);
                }
            }

            return default;
        }
        catch (Exception ex)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger<UmbrellaAiPageStartupFilter>()
                .LogWarning(ex, "Could not tell whether the visitor may use Umbrella AI. The page is shown without the chat.");
            return default;
        }
    }

    /// <summary>
    /// Umbraco shows drafts to somebody with its preview cookie, which holds a token for the user. This request gets one of
    /// its own, in place of any the browser has, as that can be another user's. The person is signed in for the whole
    /// request and nothing may be stored, or a page cache could keep the drafts and show them to visitors.
    /// </summary>
    private static async Task ShowDraftsAsync(HttpContext context, ClaimsPrincipal principal, IUser user)
    {
        UmbrellaAiRequest.Activate(context);
        context.User = principal;
        IHeaderDictionary headers = context.Request.Headers;
        headers.CacheControl = "no-cache, no-store";
        context.Response.Headers.CacheControl = "no-store";
        Attempt<string?> token = await context.RequestServices.GetRequiredService<IPreviewTokenGenerator>().GenerateTokenAsync(user.Key);
        if (token is { Success: true, Result: { } preview })
        {
            IEnumerable<string> cookies = headers.Cookie.ToString()
                .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(cookie => !cookie.StartsWith(Constants.Web.PreviewCookieName + "=", StringComparison.OrdinalIgnoreCase))
                .Append($"{Constants.Web.PreviewCookieName}={Uri.EscapeDataString(preview)}");
            headers.Cookie = string.Join("; ", cookies);
        }
    }

    private static byte[] WithChat(HttpContext context, byte[] bytes)
    {
        HttpResponse response = context.Response;
        if (!MediaTypeHeaderValue.TryParse(response.ContentType, out MediaTypeHeaderValue? type)
            || !type.MediaType.Equals(MediaTypeNames.Text.Html, StringComparison.OrdinalIgnoreCase)
            || !(type.Encoding ?? Encoding.UTF8).Equals(Encoding.UTF8)
            || response.Headers.ContentEncoding.Count > 0)
        {
            return bytes;
        }

        string html = Encoding.UTF8.GetString(bytes);
        if (UmbrellaAiRequest.IsActive(context))
        {
            html = WithoutPreviewBadge(html, context.RequestServices.GetRequiredService<IOptionsMonitor<ContentSettings>>().CurrentValue);
        }

        int end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            return bytes;
        }

        byte[] changed = Encoding.UTF8.GetBytes(html.Insert(end, Script(context)));
        response.Headers.CacheControl = "no-store";
        response.Headers.Remove(HeaderNames.ETag);
        response.Headers.Remove(HeaderNames.LastModified);
        response.ContentLength = changed.Length;
        return changed;
    }

    /// <summary>The chat's script, with the page it is on: the browser can't know which document that is.</summary>
    private static string Script(HttpContext context)
    {
        var script = new StringBuilder("<script type=\"module\" src=\"").Append(context.Request.PathBase).Append(ScriptPath).Append('"');
        IPublishedRequest? page = context.Features.Get<UmbracoRouteValues>()?.PublishedRequest;
        if (page?.PublishedContent is { } content)
        {
            Attribute("data-umbrella-page", ((IPublishedElement)content).Key.ToString("D"));
            Attribute("data-umbrella-culture", page.Culture);
        }

        // For a site whose content security policy only allows scripts that carry its nonce.
        Attribute("nonce", Nonce(context));
        return script.Append("></script>").ToString();

        void Attribute(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                script.Append(CultureInfo.InvariantCulture, $" {name}=\"{WebUtility.HtmlEncode(value)}\"");
            }
        }
    }

    private static string? Nonce(HttpContext context) =>
        CspNonce is { DeclaringType: { } type } && context.RequestServices.GetService(type) is { } service
            ? CspNonce.Invoke(service, null) as string
            : null;

    /// <summary>
    /// Umbraco adds a badge to a page with drafts, for leaving the preview. This isn't the preview, so it goes. The badge
    /// is a setting with placeholders in it, which can hold anything here.
    /// </summary>
    private static string WithoutPreviewBadge(string html, ContentSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.PreviewBadge))
        {
            return html;
        }

        IEnumerable<string> parts = Placeholder().Split(settings.PreviewBadge)
            .Select(part => Regex.Escape(part.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal)));
        return Regex.Replace(
            html, string.Join("[^<>]*?", parts), "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    [GeneratedRegex(@"\{[0-9]\}")]
    private static partial Regex Placeholder();
}
