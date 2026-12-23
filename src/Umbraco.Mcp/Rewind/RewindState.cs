using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Umbraco.Cms.Core.Models;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// One content item as it was at one moment: what Rewind stores, compares and restores from. The same content always
/// gives the same JSON, so <see cref="Fingerprint"/> tells whether an item has changed since it was recorded. Sort order
/// is left out, as moving a sibling is not a change to the item. The dictionaries and lists are compared by reference
/// when two records are compared with <c>==</c>; use <see cref="Compare"/> or <see cref="Fingerprint"/>.
/// </summary>
public sealed record RewindState(
    string? Name,
    IReadOnlyDictionary<string, string> CultureNames,
    bool Published,
    string? PublishedName,
    IReadOnlyDictionary<string, string> PublishedCultureNames,
    bool Edited,
    int? TemplateId,
    Guid? ParentKey,
    bool Trashed,
    IReadOnlyList<RewindValue> Values)
{
    // A stored row with a part missing is unreadable; restoring from a half-read state would empty the item.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// Describes <paramref name="item"/>. The caller passes the key of its parent, or the recycle bin's key for an item
    /// directly in the bin.
    /// </summary>
    public static RewindState From(IContentBase item, Guid? parentKey)
    {
        var publishable = item as IPublishableContentBase;
        var published = publishable?.Published == true;

        // Umbraco keeps the last published values after unpublishing; only what is live now counts as published.
        bool IsLive(string? culture) => published && (culture is null || publishable!.IsCulturePublished(culture));

        var values = item.Properties
            .SelectMany(property => property.Values.Select(value => ToValue(
                property.Alias,
                value.Culture,
                value.Segment,
                value.EditedValue,
                IsLive(value.Culture) ? value.PublishedValue : null)))
            .OfType<RewindValue>()
            .OrderBy(value => value.Alias, StringComparer.Ordinal)
            .ThenBy(value => value.Culture, StringComparer.Ordinal)
            .ThenBy(value => value.Segment, StringComparer.Ordinal)
            .ToArray();

        return new RewindState(
            item.Name,
            Names(item.CultureInfos),
            published,
            published ? publishable!.PublishName : null,
            Names(publishable?.PublishCultureInfos?.Values.Where(info => IsLive(info.Culture))),
            publishable?.Edited == true,
            (item as IContent)?.TemplateId,
            parentKey,
            item.Trashed,
            values);
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>The state in <paramref name="json"/>, or null when it can't be read.</summary>
    public static RewindState? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RewindState>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// SHA-256 over the JSON. <see cref="Trashed"/> is left out: whether an item is in the bin because of an ancestor
    /// says nothing about the item itself, and being put there directly changes <see cref="ParentKey"/>.
    /// </summary>
    public string Fingerprint() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((this with { Trashed = false }).ToJson())));

    /// <summary>What happened between two states of one item. Creating and deleting have only one state, so never appear.</summary>
    public static RewindWhat Compare(RewindState before, RewindState after)
    {
        var what = RewindWhat.None;

        if (!before.DraftPartEquals(after))
        {
            what |= RewindWhat.Edited;
        }

        if (after.Published && !before.PublishedPartEquals(after))
        {
            what |= RewindWhat.Published;
        }

        var lostCulture = before.PublishedCultureNames.Keys
            .Except(after.PublishedCultureNames.Keys, StringComparer.OrdinalIgnoreCase)
            .Any();
        if (before.Published && (!after.Published || lostCulture))
        {
            what |= RewindWhat.Unpublished;
        }

        if (!before.Trashed && after.Trashed)
        {
            what |= RewindWhat.Trashed;
        }
        else if (before.ParentKey != after.ParentKey)
        {
            what |= RewindWhat.Moved;
        }

        return what;
    }

    /// <summary>Whether what visitors see is the same in both states.</summary>
    public bool PublishedPartEquals(RewindState other) =>
        Published == other.Published
        && PublishedName == other.PublishedName
        && SameNames(PublishedCultureNames, other.PublishedCultureNames)
        && SameValues(Values, other.Values, value => value.Published);

    /// <summary>Whether what editors are working on is the same in both states.</summary>
    public bool DraftPartEquals(RewindState other) =>
        Name == other.Name
        && TemplateId == other.TemplateId
        && SameNames(CultureNames, other.CultureNames)
        && SameValues(Values, other.Values, value => value.Draft);

    private static SortedDictionary<string, string> Names(IEnumerable<ContentCultureInfos>? infos)
    {
        var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var info in infos ?? [])
        {
            names[info.Culture] = info.Name ?? string.Empty;
        }

        return names;
    }

    // A property never filled in and one that was emptied must look the same, so neither gives an entry.
    private static RewindValue? ToValue(string alias, string? culture, string? segment, object? draft, object? published)
    {
        var value = draft ?? published;
        if (value is null)
        {
            return null;
        }

        var kind = value switch
        {
            int => "int",
            decimal => "decimal",
            DateTime => "date",
            _ => "string",
        };

        return new RewindValue(alias, culture, segment, kind, Text(draft), Text(published));
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        // The database pads decimals with zeros, which must not read as a change.
        decimal number => number.ToString("0.############################", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    // Umbraco ignores case in culture codes, aliases and segments.
    private static bool SameNames(IReadOnlyDictionary<string, string> first, IReadOnlyDictionary<string, string> second)
    {
        static IEnumerable<(string, string)> Entries(IReadOnlyDictionary<string, string> names) =>
            names.Select(name => (name.Key.ToUpperInvariant(), name.Value));

        return Entries(first).ToHashSet().SetEquals(Entries(second));
    }

    private static bool SameValues(
        IReadOnlyList<RewindValue> first,
        IReadOnlyList<RewindValue> second,
        Func<RewindValue, string?> side)
    {
        IEnumerable<(string, string?, string?, string, string)> Entries(IReadOnlyList<RewindValue> values) =>
            from value in values
            let text = side(value)
            where text is not null
            select (value.Alias.ToUpperInvariant(), value.Culture?.ToUpperInvariant(), value.Segment?.ToUpperInvariant(), value.Kind, text);

        return Entries(first).ToHashSet().SetEquals(Entries(second));
    }
}
