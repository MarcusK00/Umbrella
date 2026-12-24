using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.PointAndAsk;

public interface IPointAndAskRulesStore
{
    /// <summary><see cref="PointAndAskRules.Starters"/> until somebody has saved the rules.</summary>
    PointAndAskRules Get();

    void Save(PointAndAskRules rules);

    /// <summary>A person's own shortcuts, which only they see.</summary>
    IReadOnlyList<AskShortcut> GetOwn(Guid userKey);

    void SaveOwn(Guid userKey, IReadOnlyList<AskShortcut> shortcuts);
}

/// <summary>
/// Keeps the rules in Umbraco's key/value table (<c>umbracoKeyValue</c>): one row for the site and one per person with
/// shortcuts of their own. A row that can't be read counts as never saved.
/// </summary>
public sealed class KeyValuePointAndAskRulesStore(IKeyValueService keyValues) : IPointAndAskRulesStore
{
    internal const string RulesKey = "Umbraco.Mcp.PointAndAskRules";
    internal const string OwnKeyPrefix = "Umbraco.Mcp.PointAndAskShortcuts.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public PointAndAskRules Get() => Read<PointAndAskRules>(RulesKey) ?? PointAndAskRules.Starters;

    public void Save(PointAndAskRules rules) => keyValues.SetValue(RulesKey, JsonSerializer.Serialize(rules, Json));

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
