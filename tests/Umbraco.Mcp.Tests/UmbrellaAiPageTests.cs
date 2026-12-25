using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Preview;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.UmbrellaAi;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UmbrellaAiPageTests
{
    private const string Html = "<html><body><p>Hi</p></body></html>";
    private const string Script = "<script type=\"module\" src=\"/App_Plugins/Umbrella/page/umbrella-page.js\"";

    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid Cy = Guid.Parse("77777777-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid AnnasMcp = Guid.Parse("11111111-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid BosMcp = Guid.Parse("22222222-aaaa-4c28-8e5a-71f2c6b4d093");

    private readonly FakeUmbrellaAiGate _gate = new();
    private readonly KeyValueUmbrellaAiPeopleStore _links = new(new FakeKeyValueService());
    private HttpContext? _seen;
    private string _cookies = "", _requestCache = "", _encoding = "";
    private bool _active, _signedIn;
    private string _scheme = "UmbracoBackOfficeExposed";
    private bool _exposed = true;

    public UmbrellaAiPageTests()
    {
        _links.Save(new UmbrellaAiPerson(Anna, AnnasMcp, true));
        _links.Save(new UmbrellaAiPerson(Bo, BosMcp, false));
    }

    [Test]
    public async Task A_visitor_gets_the_page_untouched()
    {
        HttpContext context = await Run(null);

        AssertUntouched(context);
    }

    [Test]
    public async Task A_person_who_may_use_it_gets_the_script_once_before_the_last_body()
    {
        const string page = "<body><pre>&lt;/body&gt;</pre><script>x='</body>'</script></BODY>";

        string body = Body(await Run(Anna, page: Answer(page)));

        Assert.That(body, Does.StartWith("<body><pre>&lt;/body&gt;</pre><script>x='</body>'</script>" + Script));
        Assert.That(body, Does.EndWith("</script></BODY>"));
        Assert.That(body.Split(Script), Has.Length.EqualTo(2));
    }

    [Test]
    public async Task A_person_who_may_use_it_sees_their_drafts_as_themselves()
    {
        await Run(Anna, r => r.Headers.Cookie = "consent=yes; lang=da");

        Assert.That(_cookies, Is.EqualTo($"consent=yes; lang=da; UMB_PREVIEW=token%2Ffor%2F{Anna}"));
        Assert.That(_active, Is.True);
        // A page cache asks this before it stores anything.
        Assert.That(_signedIn, Is.True);
        Assert.That(_requestCache, Does.Contain("no-store").And.Contain("no-cache"));
    }

    [Test]
    public async Task A_preview_cookie_that_is_there_can_be_another_users_and_is_replaced()
    {
        await Run(Anna, r => r.Headers.Cookie = "UMB_PREVIEW=older; lang=da");

        Assert.That(_cookies, Is.EqualTo($"lang=da; UMB_PREVIEW=token%2Ffor%2F{Anna}"));
    }

    [Test]
    public async Task The_backoffice_login_stands_in_where_the_sign_in_for_pages_is_missing()
    {
        _scheme = "UmbracoBackOffice";

        Assert.That(Body(await Run(Anna)), Does.Contain(Script));

        _scheme = "Identity.Application";

        Assert.That(Body(await Run(Anna)), Is.EqualTo(Html), "a member of the site");
    }

    [Test]
    public async Task Umbraco_17_0_has_no_sign_in_for_pages_and_is_not_asked_for_it()
    {
        (_scheme, _exposed) = ("UmbracoBackOffice", false);

        Assert.That(Body(await Run(Anna)), Does.Contain(Script));
    }

    [Test]
    public async Task A_person_who_is_switched_off_gets_the_page_untouched() => AssertUntouched(await Run(Bo));

    [Test]
    public async Task Someone_not_linked_gets_the_script_and_no_drafts()
    {
        HttpContext context = await Run(Cy);

        Assert.That(Body(context), Does.Contain(Script));
        Assert.That(_cookies, Is.Empty);
        Assert.That((_active, _signedIn), Is.EqualTo((false, false)));
        Assert.That(context.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
    }

    [Test]
    public async Task An_api_user_and_an_unknown_user_get_the_page_untouched()
    {
        AssertUntouched(await Run(AnnasMcp));
        AssertUntouched(await Run(Guid.NewGuid()));
    }

    [Test]
    public async Task Nothing_is_added_when_it_is_not_allowed()
    {
        _gate.IsAllowed = false;

        AssertUntouched(await Run(Anna));
    }

    [TestCase("/umbraco")]
    [TestCase("/umbraco/preview")]
    [TestCase("/Umbraco/management/api/v1/mcp/umbrella-ai/requests")]
    [TestCase("/media/photo.jpg")]
    [TestCase("/sitemap.xml")]
    public async Task Nothing_under_umbraco_and_no_file_is_touched(string path) =>
        AssertUntouched(await Run(Anna, r => r.Path = path));

    [Test]
    public async Task Only_a_browser_opening_a_page_gets_the_chat()
    {
        AssertUntouched(await Run(Anna, r => r.Method = "POST"));
        AssertUntouched(await Run(Anna, r => r.Method = "HEAD"));
        // A stream would hang if we waited for its end.
        AssertUntouched(await Run(Anna, r => r.Headers.Accept = "text/event-stream"));
        AssertUntouched(await Run(Anna, r => r.Headers.Accept = "*/*"));
        // The page inside Umbraco's preview window, for example.
        AssertUntouched(await Run(Anna, r => r.Headers["Sec-Fetch-Dest"] = "iframe"));
    }

    [TestCase("application/json", "{\"html\":\"</body>\"}")]
    [TestCase("image/svg+xml", "<svg></body></svg>")]
    [TestCase(null, "</body>")]
    public async Task Only_html_is_changed(string? type, string content) =>
        Assert.That(Body(await Run(Anna, page: Answer(content, type))), Is.EqualTo(content));

    [Test]
    public async Task An_answer_in_another_encoding_stays_byte_for_byte()
    {
        byte[] bytes = [.. Encoding.Latin1.GetBytes("<body>æøå</body>")];
        HttpContext latin = await Run(Anna, page: c => Write(c, bytes, "text/html; charset=iso-8859-1"));
        HttpContext packed = await Run(Anna, page: c =>
        {
            c.Response.Headers.ContentEncoding = "gzip";
            return Write(c, bytes, "text/html");
        });

        Assert.That(Bytes(latin), Is.EqualTo(bytes));
        Assert.That(Bytes(packed), Is.EqualTo(bytes));
    }

    [Test]
    public async Task A_page_without_a_body_end_is_left_alone() =>
        Assert.That(Body(await Run(Anna, page: Answer("<p>part of a page</p>"))), Is.EqualTo("<p>part of a page</p>"));

    [Test]
    public async Task The_answer_is_never_stored()
    {
        string? during = null;

        HttpContext context = await Run(Anna, page: c =>
        {
            during = c.Response.Headers.CacheControl;
            c.Response.Headers.CacheControl = "public, max-age=600";
            c.Response.Headers.ETag = "\"1\"";
            c.Response.ContentLength = Html.Length;
            return Answer(Html)(c);
        });

        Assert.That(during, Is.EqualTo("no-store"));
        Assert.That(context.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        Assert.That(context.Response.Headers.ContainsKey("ETag"), Is.False);
        Assert.That(context.Response.ContentLength, Is.EqualTo(Bytes(context).Length));
    }

    [Test]
    public async Task The_browser_cannot_be_told_to_use_its_older_copy()
    {
        string? asked = null;

        await Run(
            Anna,
            r =>
            {
                r.Headers.IfNoneMatch = "\"1\"";
                r.Headers.IfModifiedSince = "Wed, 23 Dec 2026 10:00:00 GMT";
                r.Headers.AcceptEncoding = "gzip, br";
            },
            c =>
            {
                asked = c.Request.Headers.IfNoneMatch.ToString() + c.Request.Headers.IfModifiedSince;
                return Answer(Html)(c);
            });

        Assert.That(asked, Is.Empty);
        Assert.That(_encoding, Is.Empty);
    }

    [Test]
    public void A_page_that_fails_still_fails()
    {
        var body = new MemoryStream();
        HttpContext? failed = null;

        Assert.That(
            () => Run(Anna, r => r.HttpContext.Response.Body = body, async c =>
            {
                failed = c;
                await c.Response.WriteAsync("half a page");
                throw new InvalidOperationException("broken view");
            }),
            Throws.InvalidOperationException.With.Message.EqualTo("broken view"));

        Assert.That(failed!.Response.Body, Is.SameAs(body));
        Assert.That(body.Length, Is.Zero);
    }

    [Test]
    public async Task A_redirect_and_an_empty_answer_pass_through()
    {
        HttpContext context = await Run(Anna, page: c =>
        {
            c.Response.Redirect("/other");
            return Task.CompletedTask;
        });

        Assert.That(context.Response.StatusCode, Is.EqualTo(302));
        Assert.That(Bytes(context), Is.Empty);
    }

    [Test]
    public async Task A_long_page_in_utf8_keeps_its_letters()
    {
        string text = string.Concat(Enumerable.Repeat("æøå 🎄 ", 20_000));

        string body = Body(await Run(Anna, page: Answer($"<body>{text}</body>")));

        Assert.That(body, Does.StartWith($"<body>{text}<script"));
    }

    [Test]
    public async Task Umbracos_preview_badge_is_taken_out()
    {
        string badge = string.Format(new ContentSettings().PreviewBadge, "/umbraco", "http://site/?a=1", Guid.NewGuid(), " nonce=\"n\"");

        string body = Body(await Run(Anna, page: Answer($"<body><p>Hi</p>{badge}</body>")));

        Assert.That(body, Does.StartWith("<body><p>Hi</p><script type=\"module\""));
        Assert.That(body, Does.Not.Contain("umb-website-preview").And.Not.Contain("preview.js"));
    }

    [Test]
    public async Task A_broken_user_lookup_gives_the_page_untouched() =>
        AssertUntouched(await Run(Anna, r => r.HttpContext.Items["break"] = true));

    private void AssertUntouched(HttpContext context)
    {
        Assert.That(Body(context), Is.EqualTo(Html));
        Assert.That(_cookies, Is.Empty);
        Assert.That((_active, _signedIn), Is.EqualTo((false, false)));
        Assert.That(context.Response.Headers.CacheControl.ToString(), Is.Empty);
    }

    private async Task<HttpContext> Run(Guid? user, Action<HttpRequest>? request = null, RequestDelegate? page = null)
    {
        IUserService users = FakeUsers.Of(
            UmbrellaAiUsers.Person(Anna, "Anna"),
            UmbrellaAiUsers.Person(Bo, "Bo"),
            UmbrellaAiUsers.Person(Cy, "Cy"),
            UmbrellaAiUsers.Api(AnnasMcp, "Anna's MCP"),
            UmbrellaAiUsers.Api(BosMcp, "Bo's MCP"));
        var schemes = new AuthenticationSchemeProvider(Options.Create(new AuthenticationOptions()));
        foreach (string name in _exposed ? new[] { "UmbracoBackOfficeExposed", "UmbracoBackOffice" } : ["UmbracoBackOffice"])
        {
            schemes.AddScheme(new AuthenticationScheme(name, null, typeof(IAuthenticationHandler)));
        }

        ServiceProvider services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(new SignedInAs(user, _scheme, schemes))
            .AddSingleton<IAuthenticationSchemeProvider>(schemes)
            .AddSingleton<IUmbrellaAiGate>(_gate)
            .AddSingleton<IUmbrellaAiPeople>(new UmbrellaAiPeople(_links, users, _gate))
            .AddSingleton(users)
            .AddSingleton<IPreviewTokenGenerator>(new PreviewTokens())
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddOptions()
            .BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        new UmbrellaAiPageStartupFilter().Configure(builder => builder.Run(context =>
        {
            _seen = context;
            _cookies = context.Request.Headers.Cookie.ToString();
            _requestCache = context.Request.Headers.CacheControl.ToString();
            _encoding = context.Request.Headers.AcceptEncoding.ToString();
            _active = UmbrellaAiRequest.IsActive(context);
            _signedIn = context.User.Identity?.IsAuthenticated == true;
            return (page ?? Answer(Html))(context);
        }))(app);

        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        context.Request.Method = "GET";
        context.Request.Path = "/";
        context.Request.Headers.Accept = "text/html,application/xhtml+xml,*/*;q=0.8";
        request?.Invoke(context.Request);
        await app.Build()(context);
        Assert.That(_seen, Is.SameAs(context));
        return context;
    }

    private static RequestDelegate Answer(string content, string? type = "text/html; charset=utf-8") =>
        context => Write(context, Encoding.UTF8.GetBytes(content), type);

    private static async Task Write(HttpContext context, byte[] bytes, string? type)
    {
        context.Response.ContentType = type;
        // In odd pieces, so a letter is cut in two somewhere.
        foreach (byte[] piece in bytes.Chunk(1021))
        {
            await context.Response.Body.WriteAsync(piece);
        }
    }

    private static byte[] Bytes(HttpContext context) => ((MemoryStream)context.Response.Body).ToArray();

    private static string Body(HttpContext context) => Encoding.UTF8.GetString(Bytes(context));

    private sealed class PreviewTokens : IPreviewTokenGenerator
    {
        public Task<Attempt<string?>> GenerateTokenAsync(Guid userKey) => Task.FromResult(Attempt.Succeed<string?>($"token/for/{userKey}"));

        public Task<Attempt<Guid?>> VerifyAsync(string token) => throw new NotSupportedException();
    }

    private sealed class SignedInAs(Guid? user, string signedInWith, AuthenticationSchemeProvider schemes) : IAuthenticationService
    {
        public async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
        {
            if (context.Items.ContainsKey("break"))
            {
                throw new InvalidOperationException("no database");
            }

            // As ASP.NET Core does.
            if (await schemes.GetSchemeAsync(scheme!) is null)
            {
                throw new InvalidOperationException($"No authentication handler is registered for the scheme '{scheme}'.");
            }

            return user is null || scheme != signedInWith
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user.Value.ToString())], scheme)), scheme));
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
    }
}
