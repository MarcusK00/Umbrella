using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.UmbrellaAi;

public interface IUmbrellaAiRulesStore
{
    /// <summary><see cref="UmbrellaAiRules.Starters"/> until somebody has saved the rules.</summary>
    UmbrellaAiRules Get();

    void Save(UmbrellaAiRules rules);

    /// <summary>A person's own shortcuts, which only they see.</summary>
    IReadOnlyList<AskShortcut> GetOwn(Guid userKey);

    void SaveOwn(Guid userKey, IReadOnlyList<AskShortcut> shortcuts);
}

/// <summary>
/// Keeps the rules in Umbraco's key/value table (<c>umbracoKeyValue</c>): one row for the site and one per person with
/// shortcuts of their own. A row that can't be read counts as never saved.
/// </summary>
public sealed class KeyValueUmbrellaAiRulesStore(IKeyValueService keyValues) : IUmbrellaAiRulesStore
{
    internal const string RulesKey = "Umbraco.Mcp.UmbrellaAiRules";
    internal const string OwnKeyPrefix = "Umbraco.Mcp.UmbrellaAiShortcuts.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public UmbrellaAiRules Get() => Read<UmbrellaAiRules>(RulesKey) ?? UmbrellaAiRules.Starters;

    public void Save(UmbrellaAiRules rules) => keyValues.SetValue(RulesKey, JsonSerializer.Serialize(rules, Json));

    public IReadOnlyList<AskShortcut> GetOwn(Guid userKey) => Read<List<AskShortcut>>(OwnKey(userKey)) ?? [];

    public void SaveOwn(Guid userKey, IReadOnlyList<AskShortcut> shortcuts) =>
        keyValues.SetValue(OwnKey(userKey), JsonSerializer.Serialize(shortcuts, Json));

    private static string OwnKey(Guid userKey) => OwnKeyPrefix + userKey.ToString("D");

    private T? Read<T>(string key)
        where T : class
    {
        string? value = keyValues.GetValue(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(value, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
