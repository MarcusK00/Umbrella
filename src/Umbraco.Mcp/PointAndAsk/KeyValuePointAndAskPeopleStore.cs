using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>
/// Keeps the links in Umbraco's key/value table (<c>umbracoKeyValue</c>), one row per person. A row that can't be read
/// counts as no link, so a broken one never lets anybody in.
/// </summary>
public sealed class KeyValuePointAndAskPeopleStore(IKeyValueService keyValues) : IPointAndAskPeopleStore
{
    internal const string KeyPrefix = "Umbraco.Mcp.PointAndAsk.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public PointAndAskPerson? Get(Guid userKey) => Parse(userKey, keyValues.GetValue(Key(userKey)));

    public IReadOnlyList<PointAndAskPerson> GetAll()
    {
        var result = new List<PointAndAskPerson>();
        foreach ((string key, string? value) in keyValues.FindByKeyPrefix(KeyPrefix) ?? new Dictionary<string, string?>())
        {
            if (Guid.TryParse(key[KeyPrefix.Length..], out Guid userKey) && Parse(userKey, value) is { } person)
            {
                result.Add(person);
            }
        }

        return result;
    }

    public void Save(PointAndAskPerson person) =>
        keyValues.SetValue(Key(person.UserKey), JsonSerializer.Serialize(new Row(person.ApiUserKey, person.Enabled), Json));

    /// <summary>IKeyValueService has no delete, so the row is blanked.</summary>
    public void Remove(Guid userKey)
    {
        if (!string.IsNullOrEmpty(keyValues.GetValue(Key(userKey))))
        {
            keyValues.SetValue(Key(userKey), "");
        }
    }

    private static string Key(Guid userKey) => KeyPrefix + userKey.ToString("D");

    private static PointAndAskPerson? Parse(Guid userKey, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Row>(value, Json) is { } row && row.ApiUserKey != Guid.Empty
                ? new PointAndAskPerson(userKey, row.ApiUserKey, row.Enabled)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Row(Guid ApiUserKey, bool Enabled);
}
