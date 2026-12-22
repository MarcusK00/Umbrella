using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Mcp.ToolSettings;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class KeyValueMcpToolSettingsStoreTests
{
    private static readonly DateTimeOffset First = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private static KeyValueMcpToolSettingsStore Store(FakeKeyValueService values) =>
        new(values, NullLogger<KeyValueMcpToolSettingsStore>.Instance);

    private static McpModuleReport Module(string id, params string[] collections) =>
        new(id, collections.Select(c => new McpCollectionInfo(c, 3)).ToList());

    [Test]
    public void Nothing_stored_means_nothing_disabled_and_nothing_reported()
    {
        var store = Store(new FakeKeyValueService());

        Assert.That(store.GetDisabledCollections(), Is.Empty);
        Assert.That(store.GetReadOnlyModules(), Is.Empty);
        Assert.That(store.GetCatalogue().Modules, Is.Empty);
        Assert.That(store.GetCatalogue().UmbrellaVersion, Is.Null);
    }

    [Test]
    public void Read_only_modules_round_trip_in_their_own_row()
    {
        var values = new FakeKeyValueService();
        var store = Store(values);

        store.SetReadOnlyModules(["forms", "cms"]);

        Assert.That(store.GetReadOnlyModules(), Is.EqualTo(new[] { "forms", "cms" }));
        Assert.That(values.Values[KeyValueMcpToolSettingsStore.ReadOnlyKey], Is.EqualTo("[\"forms\",\"cms\"]"));
        Assert.That(values.Values.ContainsKey(KeyValueMcpToolSettingsStore.SettingsKey), Is.False);
    }

    [Test]
    public void No_destructive_modules_round_trip()
    {
        var values = new FakeKeyValueService();
        var store = Store(values);

        store.SetNoDestructiveModules(["forms", "cms"]);

        Assert.That(store.GetNoDestructiveModules(), Is.EqualTo(new[] { "forms", "cms" }));
        Assert.That(values.Values[KeyValueMcpToolSettingsStore.NoDestructiveKey], Is.EqualTo("[\"forms\",\"cms\"]"));
        Assert.That(store.GetReadOnlyModules(), Is.Empty);
    }

    [Test]
    public void Off_modules_round_trip()
    {
        var values = new FakeKeyValueService();

        Store(values).SetOffModules(["forms"]);

        Assert.That(Store(values).GetOffModules(), Is.EqualTo(new[] { "forms" }));
        Assert.That(values.Values[KeyValueMcpToolSettingsStore.OffKey], Is.EqualTo("[\"forms\"]"));
        Assert.That(KeyValueMcpToolSettingsStore.OffKey, Is.EqualTo("Umbraco.Mcp.OffModules"));
    }

    [Test]
    public void Off_modules_default_to_empty()
    {
        var values = new FakeKeyValueService();
        Assert.That(Store(values).GetOffModules(), Is.Empty);
        values.SetValue(KeyValueMcpToolSettingsStore.OffKey, "");
        Assert.That(Store(values).GetOffModules(), Is.Empty);
    }

    [Test]
    public void No_destructive_modules_empty_when_nothing_stored()
    {
        Assert.That(Store(new FakeKeyValueService()).GetNoDestructiveModules(), Is.Empty);
    }

    [Test]
    public void Catalogue_round_trips_disabledByDefault()
    {
        var values = new FakeKeyValueService();
        Store(values).MergeCatalogue(new McpCatalogueReport("1.0.0", [new McpModuleReport("forms", [new McpCollectionInfo("umbraco-server", 1, 1, true)])]), First);

        Assert.That(Store(values).GetCatalogue().Modules["forms"].Collections.Single().DisabledByDefault, Is.True);
    }

    [Test]
    public void The_catalogue_stores_read_only_tool_counts()
    {
        var values = new FakeKeyValueService();
        Store(values).MergeCatalogue(new McpCatalogueReport("1.0.0", [new McpModuleReport("forms", [new McpCollectionInfo("form", 9, 4)])]), First);

        Assert.That(values.Values[KeyValueMcpToolSettingsStore.CatalogueKey], Does.Contain("\"readOnlyToolCount\":4"));
        Assert.That(Store(values).GetCatalogue().Modules["forms"].Collections.Single(), Is.EqualTo(new McpCollectionInfo("form", 9, 4)));
    }

    [Test]
    public void Disabled_collections_round_trip_as_camel_case_json()
    {
        var values = new FakeKeyValueService();
        var store = Store(values);

        store.SetDisabledCollections(new Dictionary<string, IReadOnlyList<string>>
        {
            ["forms"] = ["prevalue-source"],
            ["cms"] = ["log-viewer", "models-builder"],
        });

        Assert.That(store.GetDisabledCollections()["forms"], Is.EqualTo(new[] { "prevalue-source" }));
        Assert.That(store.GetDisabledCollections()["cms"], Is.EqualTo(new[] { "log-viewer", "models-builder" }));
        Assert.That(values.Values[KeyValueMcpToolSettingsStore.SettingsKey], Does.Contain("\"forms\":[\"prevalue-source\"]"));
    }

    // Review Focus 5: a module that failed to load on one start keeps its last entry.
    [Test]
    public void A_report_overwrites_the_modules_it_contains_and_keeps_the_others()
    {
        var store = Store(new FakeKeyValueService());
        store.MergeCatalogue(new McpCatalogueReport("17.0.0-alpha.1", [Module("forms", "form", "prevalue-source"), Module("engage", "persona")]), First);

        store.MergeCatalogue(new McpCatalogueReport("17.0.0-alpha.2", [Module("forms", "form")]), First.AddHours(1));

        McpToolCatalogue catalogue = store.GetCatalogue();
        Assert.That(catalogue.UmbrellaVersion, Is.EqualTo("17.0.0-alpha.2"));
        Assert.That(catalogue.Modules["forms"].ReportedAt, Is.EqualTo(First.AddHours(1)));
        Assert.That(catalogue.Modules["forms"].Collections.Select(c => c.Name), Is.EqualTo(new[] { "form" }));
        Assert.That(catalogue.Modules["engage"].ReportedAt, Is.EqualTo(First));
        Assert.That(catalogue.Modules["engage"].Collections.Single(), Is.EqualTo(new McpCollectionInfo("persona", 3)));
    }

    [Test]
    public void A_merge_with_known_ids_drops_stored_modules_that_are_not_detected_products()
    {
        var store = Store(new FakeKeyValueService());
        store.MergeCatalogue(new McpCatalogueReport("17.0.0", [Module("forms", "form"), Module("junk-1", "x"), Module("engage", "persona")]), First);

        store.MergeCatalogue(new McpCatalogueReport("17.0.0", [Module("forms", "form"), Module("junk-2", "x")]), First.AddHours(1), new HashSet<string> { "cms", "forms", "engage" });

        Assert.That(store.GetCatalogue().Modules.Keys, Is.EquivalentTo(new[] { "forms", "engage" }));
    }

    [Test]
    public void The_catalogue_is_stored_as_camel_case_json()
    {
        var values = new FakeKeyValueService();
        Store(values).MergeCatalogue(new McpCatalogueReport("1.0.0", [Module("forms", "prevalue-source")]), First);

        string json = values.Values[KeyValueMcpToolSettingsStore.CatalogueKey]!;
        Assert.That(json, Does.Contain("\"umbrellaVersion\":\"1.0.0\""));
        Assert.That(json, Does.Contain("\"toolCount\":3"));
    }

    [Test]
    public void Reads_a_catalogue_row_written_by_17_0()
    {
        var values = new FakeKeyValueService();
        values.SetValue(
            KeyValueMcpToolSettingsStore.CatalogueKey,
            """{"umbrellaVersion":"17.0.2","modules":{"forms":{"reportedAt":"2026-11-01T00:00:00+00:00","siteSettingsIgnored":true,"collections":[{"name":"form","toolCount":3}]}}}""");

        McpToolCatalogue catalogue = Store(values).GetCatalogue();

        Assert.That(catalogue.Modules, Has.Count.EqualTo(1));
        McpCollectionInfo collection = catalogue.Modules["forms"].Collections.Single();
        Assert.That(collection.Name, Is.EqualTo("form"));
        Assert.That(collection.Tools, Is.Null);
    }

    [Test]
    public void Corrupt_rows_read_as_empty()
    {
        var values = new FakeKeyValueService();
        values.SetValue(KeyValueMcpToolSettingsStore.SettingsKey, "{not json");
        values.SetValue(KeyValueMcpToolSettingsStore.CatalogueKey, "[1,2,3]");
        values.SetValue(KeyValueMcpToolSettingsStore.ReadOnlyKey, "{\"forms\":true}");
        var store = Store(values);

        Assert.That(store.GetDisabledCollections(), Is.Empty);
        Assert.That(store.GetReadOnlyModules(), Is.Empty);
        Assert.That(store.GetCatalogue().Modules, Is.Empty);
    }

    private static readonly Guid UserA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid UserB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Test]
    public void User_overrides_round_trip()
    {
        var store = Store(new FakeKeyValueService());
        var overrides = new Dictionary<string, McpProductOverride>
        {
            ["cms"] = new(["media"], McpToolLevel.ReadOnly),
            ["forms"] = new([], McpToolLevel.Full),
        };

        store.SetUserOverrides(UserA, overrides);

        IReadOnlyDictionary<string, McpProductOverride> read = store.GetUserOverrides(UserA);
        Assert.That(read.Keys, Is.EquivalentTo(new[] { "cms", "forms" }));
        Assert.That(read["cms"].DisabledCollections, Is.EqualTo(new[] { "media" }));
        Assert.That(read["cms"].Level, Is.EqualTo(McpToolLevel.ReadOnly));
        Assert.That(read["forms"].DisabledCollections, Is.Empty);
        Assert.That(read["forms"].Level, Is.EqualTo(McpToolLevel.Full));
        Assert.That(store.GetUserOverrides(UserB), Is.Empty);
    }

    [Test]
    public void Empty_user_overrides_blank_the_row()
    {
        var values = new FakeKeyValueService();
        var store = Store(values);
        store.SetUserOverrides(UserA, new Dictionary<string, McpProductOverride> { ["cms"] = new([], McpToolLevel.Full) });

        store.SetUserOverrides(UserA, new Dictionary<string, McpProductOverride>());

        Assert.That(values.Values[KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + UserA.ToString("D")], Is.EqualTo(""));
        Assert.That(store.GetUserOverrides(UserA), Is.Empty);
    }

    [Test]
    public void Get_all_user_overrides_skips_blank_invalid_and_non_guid_rows()
    {
        var values = new FakeKeyValueService();
        var store = Store(values);
        values.SetValue(KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + UserA.ToString("D"), "");
        values.SetValue(KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + UserB.ToString("D"), "{not json");
        values.SetValue(KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + "not-a-guid", "{\"cms\":{\"disabledCollections\":[],\"level\":\"full\"}}");
        Guid valid = Guid.Parse("33333333-3333-3333-3333-333333333333");
        store.SetUserOverrides(valid, new Dictionary<string, McpProductOverride> { ["cms"] = new(["media"], McpToolLevel.NoDestructive) });

        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, McpProductOverride>> all = store.GetAllUserOverrides();

        Assert.That(all.Keys, Is.EqualTo(new[] { valid }));
        Assert.That(all[valid]["cms"].Level, Is.EqualTo(McpToolLevel.NoDestructive));
    }

    [Test]
    public void User_catalogue_is_replaced_not_merged()
    {
        var store = Store(new FakeKeyValueService());
        store.SetUserCatalogue(UserA, new McpCatalogueReport("17.0.0-alpha.1", [Module("forms", "form")]), First);

        store.SetUserCatalogue(UserA, new McpCatalogueReport("17.0.0-alpha.2", [Module("cms", "document")]), First.AddHours(1));

        McpToolCatalogue? catalogue = store.GetUserCatalogue(UserA);
        Assert.That(catalogue, Is.Not.Null);
        Assert.That(catalogue!.Modules.Keys, Is.EqualTo(new[] { "cms" }));
        Assert.That(catalogue.UmbrellaVersion, Is.EqualTo("17.0.0-alpha.2"));
        Assert.That(catalogue.Modules["cms"].ReportedAt, Is.EqualTo(First.AddHours(1)));
        Assert.That(store.GetAllUserCatalogues().Keys, Is.EqualTo(new[] { UserA }));
        Assert.That(store.GetUserCatalogue(UserB), Is.Null);
    }

    [Test]
    public void Clear_user_catalogue_blanks_it()
    {
        var store = Store(new FakeKeyValueService());
        store.SetUserCatalogue(UserA, new McpCatalogueReport("1.0.0", [Module("cms", "document")]), First);

        store.ClearUserCatalogue(UserA);

        Assert.That(store.GetUserCatalogue(UserA), Is.Null);
        Assert.That(store.GetAllUserCatalogues().ContainsKey(UserA), Is.False);
    }

    [Test]
    public void User_rows_do_not_touch_the_shared_rows()
    {
        var store = Store(new FakeKeyValueService());

        store.SetUserOverrides(UserA, new Dictionary<string, McpProductOverride> { ["cms"] = new(["media"], McpToolLevel.Full) });
        store.SetUserCatalogue(UserA, new McpCatalogueReport("1.0.0", [Module("cms", "document")]), First);

        Assert.That(store.GetCatalogue(), Is.EqualTo(McpToolCatalogue.Empty));
        Assert.That(store.GetDisabledCollections(), Is.Empty);
        Assert.That(store.GetAllUserOverrides().Keys, Is.EqualTo(new[] { UserA }));
    }

    [Test]
    public void Disabled_tools_round_trip_in_their_own_row()
    {
        var values = new FakeKeyValueService();

        Store(values).SetDisabledTools(new Dictionary<string, IReadOnlyList<string>> { ["automate"] = ["publish-automation"] });

        Assert.That(Store(values).GetDisabledTools()["automate"], Is.EqualTo(new[] { "publish-automation" }));
        Assert.That(KeyValueMcpToolSettingsStore.DisabledToolsKey, Is.EqualTo("Umbraco.Mcp.DisabledTools"));
        Assert.That(Store(new FakeKeyValueService()).GetDisabledTools(), Is.Empty);
    }

    [Test]
    public void An_override_row_without_disabledTools_reads_as_none()
    {
        var values = new FakeKeyValueService();
        values.SetValue(KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + UserA.ToString("D"), "{\"cms\":{\"disabledCollections\":[],\"level\":\"full\"}}");

        Assert.That(Store(values).GetUserOverrides(UserA)["cms"].DisabledTools, Is.Empty);
    }

    [TestCase("[\"indexer\"]")]
    [TestCase("[\"searcher\"]")]
    [TestCase("[\"indexer\",\"searcher\",\"search\"]")]
    public void Old_cms_search_groups_read_as_search(string stored)
    {
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.SettingsKey] = "{\"cms\":" + stored + ",\"forms\":[\"indexer\"]}";

        var disabled = Store(values).GetDisabledCollections();

        Assert.That(disabled["cms"], Is.EqualTo(new[] { "search" }));
        Assert.That(disabled["forms"], Is.EqualTo(new[] { "indexer" }));
    }

    [Test]
    public void Old_cms_search_tools_read_as_their_new_names()
    {
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.DisabledToolsKey] =
            "{\"cms\":[\"get-indexer\",\"get-indexer-by-index-name\",\"post-indexer-by-index-name-rebuild\",\"get-searcher\",\"get-searcher-by-searcher-name-query\",\"delete-document\"]}";

        Assert.That(Store(values).GetDisabledTools()["cms"], Is.EqualTo(new[]
            { "get-search-indexes", "get-search-index", "rebuild-search-index", "search-indexed-content", "delete-document" }));
    }

    [Test]
    public void Old_cms_names_in_a_users_own_settings_read_as_the_new_ones()
    {
        var user = Guid.NewGuid();
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.UserOverridesKeyPrefix + user.ToString("D")] =
            "{\"cms\":{\"disabledCollections\":[\"searcher\"],\"level\":\"full\",\"disabledTools\":[\"get-indexer\"]}}";

        McpProductOverride cms = Store(values).GetUserOverrides(user)["cms"];

        Assert.That(cms.DisabledCollections, Is.EqualTo(new[] { "search" }));
        Assert.That(cms.DisabledTools, Is.EqualTo(new[] { "get-search-indexes" }));
    }

    [Test]
    public void Search_stays_on_once_an_administrator_switched_it_back_on()
    {
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.SettingsKey] = "{\"cms\":[\"indexer\",\"document\"]}";
        var store = Store(values);

        store.SetDisabledCollections(new Dictionary<string, IReadOnlyList<string>>
        {
            ["cms"] = store.GetDisabledCollections()["cms"].Where(n => n != "search").ToList(),
        });

        Assert.That(store.GetDisabledCollections()["cms"], Is.EqualTo(new[] { "document" }));
    }

    [Test]
    public void Catalogues_reported_before_Umbraco_19_no_longer_list_the_replaced_cms_groups()
    {
        const string stale =
            "{\"umbrellaVersion\":\"18.1.6\",\"modules\":{"
            + "\"cms\":{\"reportedAt\":\"2026-12-01T00:00:00Z\",\"collections\":[{\"name\":\"document\",\"toolCount\":30},{\"name\":\"indexer\",\"toolCount\":3},{\"name\":\"searcher\",\"toolCount\":2}]},"
            + "\"forms\":{\"reportedAt\":\"2026-12-01T00:00:00Z\",\"collections\":[{\"name\":\"indexer\",\"toolCount\":1}]}}}";
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.CatalogueKey] = stale;
        values.Values[KeyValueMcpToolSettingsStore.UserCatalogueKeyPrefix + UserA.ToString("D")] = stale;
        KeyValueMcpToolSettingsStore store = Store(values);

        foreach (McpToolCatalogue catalogue in new[] { store.GetCatalogue(), store.GetUserCatalogue(UserA)!, store.GetAllUserCatalogues()[UserA] })
        {
            Assert.That(catalogue.UmbrellaVersion, Is.EqualTo("18.1.6"));
            Assert.That(catalogue.Modules["cms"].Collections.Select(c => c.Name), Is.EqualTo(new[] { "document" }));
            Assert.That(catalogue.Modules["forms"].Collections.Select(c => c.Name), Is.EqualTo(new[] { "indexer" }));
        }
    }

    [Test]
    public void A_stored_catalogue_with_the_search_group_keeps_it()
    {
        var values = new FakeKeyValueService();
        values.Values[KeyValueMcpToolSettingsStore.CatalogueKey] =
            "{\"umbrellaVersion\":\"19.0.0\",\"modules\":{\"cms\":{\"reportedAt\":\"2026-12-22T00:00:00Z\",\"collections\":[{\"name\":\"search\",\"toolCount\":4}]}}}";

        Assert.That(Store(values).GetCatalogue().Modules["cms"].Collections.Single().Name, Is.EqualTo("search"));
    }
}
