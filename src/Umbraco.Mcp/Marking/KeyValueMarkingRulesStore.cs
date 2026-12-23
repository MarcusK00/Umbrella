using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.Marking;

public interface IMarkingRulesStore
{
    /// <summary><see cref="MarkingRules.Starters"/> until somebody has saved the rules.</summary>
    MarkingRules Get();

    void Save(MarkingRules rules);

    /// <summary>A person's own shortcuts, which only they see.</summary>
    IReadOnlyList<MarkShortcut> GetOwn(Guid userKey);

    void SaveOwn(Guid userKey, IReadOnlyList<MarkShortcut> shortcuts);
}

/// <summary>
/// Keeps the rules in Umbraco's key/value table (<c>umbracoKeyValue</c>): one row for the site and one per person with
/// shortcuts of their own. A row that can't be read counts as never saved.
/// </summary>
public sealed class KeyValueMarkingRulesStore(IKeyValueService keyValues) : IMarkingRulesStore
{
    internal const string RulesKey = "Umbraco.Mcp.MarkingRules";
    internal const string OwnKeyPrefix = "Umbraco.Mcp.MarkingShortcuts.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public MarkingRules Get() => Read<MarkingRules>(RulesKey) ?? MarkingRules.Starters;

    public void Save(MarkingRules rules) => keyValues.SetValue(RulesKey, JsonSerializer.Serialize(rules, Json));

    public IReadOnlyList<MarkShortcut> GetOwn(Guid userKey) => Read<List<MarkShortcut>>(OwnKey(userKey)) ?? [];

    public void SaveOwn(Guid userKey, IReadOnlyList<MarkShortcut> shortcuts) =>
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
