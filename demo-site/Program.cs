
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

#if DEBUG
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
// The v19 line's own overrides, for example a separate database, so a checkout that switches between the lines'
// branches never runs one major's migrations on the other's data (docs/development.md).
builder.Configuration.AddJsonFile("appsettings.Local.v19.json", optional: true, reloadOnChange: true);

// appsettings.Local.json is shared by all lines. If it names the database and nothing overrides it here, the v19 site
// would migrate an older line's database, which that line's Umbraco can't open afterwards. Stop before Umbraco touches it.
string? sharedDsn = new ConfigurationBuilder()
    .SetBasePath(builder.Environment.ContentRootPath)
    .AddJsonFile("appsettings.Local.json", optional: true)
    .Build()
    .GetConnectionString("umbracoDbDSN");
if (!string.IsNullOrEmpty(sharedDsn) && builder.Configuration.GetConnectionString("umbracoDbDSN") == sharedDsn)
{
    throw new InvalidOperationException(
        "appsettings.Local.json sets ConnectionStrings:umbracoDbDSN, which the v17 and v18 lines use too. Put this line's own " +
        "connection string in demo-site/appsettings.Local.v19.json (docs/development.md) so the Umbraco 19 site doesn't " +
        "migrate an older Umbraco's database.");
}
#endif

builder.CreateUmbracoBuilder()
    .AddBackOffice()
    .AddWebsite()
    .AddComposers()
    .Build();

WebApplication app = builder.Build();


await app.BootUmbracoAsync();


app.UseUmbraco()
    .WithMiddleware(u =>
    {
        u.UseBackOffice();
        u.UseWebsite();
    })
    .WithEndpoints(u =>
    {
        u.UseBackOfficeEndpoints();
        u.UseWebsiteEndpoints();
    });

await app.RunAsync();
