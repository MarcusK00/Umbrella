using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Umbraco.Mcp.Client;

namespace Umbraco.Mcp.Tests;

/// <summary>
/// Umbraco's telemetry and the Marketplace count installs by the id and version in <c>umbraco-package.json</c>.
/// </summary>
[TestFixture]
public class PackageManifestContractTests
{
    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Umbraco.Mcp.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.That(dir, Is.Not.Null, "Could not find the repository root.");
        return dir!.FullName;
    }

    private static JsonElement ReadManifest() => JsonDocument.Parse(File.ReadAllText(Path.Combine(
        RepositoryRoot(), "src", "Umbraco.Mcp", "wwwroot", "App_Plugins", "Umbrella", "umbraco-package.json"))).RootElement;

    private static string? Text(string property) =>
        ReadManifest().TryGetProperty(property, out JsonElement value) ? value.GetString() : null;

    [Test]
    public void Id_is_the_nuget_package_id()
    {
        XDocument project = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Umbraco.Mcp", "Umbraco.Mcp.csproj"));

        Assert.That(Text("id"), Is.EqualTo(project.Descendants("PackageId").Single().Value));
    }

    [Test]
    public void Version_matches_the_addon_version()
    {
        Assert.That(Text("version"), Is.EqualTo(McpAddon.Version));
    }

    /// <summary>
    /// With a version, Umbraco adds it to the address of each file named in the manifest. The modules import each other
    /// without one, so the browser would load such a file twice, and defining its custom element again throws.
    /// </summary>
    [Test]
    public void Umbraco_does_not_change_the_addresses_of_the_modules()
    {
        Assert.That(ReadManifest().TryGetProperty("allowCacheBusting", out JsonElement value) && value.ValueKind == JsonValueKind.False, Is.True);
    }
}
