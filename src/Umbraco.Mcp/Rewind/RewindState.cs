using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Umbraco.Cms.Core.Models;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// One content item as it was at one moment: what Rewind stores, compares and restores from. It keeps the exact values,
/// so a restore loses nothing; <see cref="Fingerprint"/> and <see cref="Compare"/> read them as the database keeps them,
/// so an item from Umbraco's cache and the same item read back later don't differ. Sort order is left out, as moving a
/// sibling is not a change to the item. The dictionaries and lists are compared by reference when two records are
/// compared with <c>==</c>; use <see cref="Compare"/> or <see cref="Fingerprint"/>. <paramref name="UpdatedAt"/> is when
/// the item was last written; it is no part of what the item is, so no comparison reads it.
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
    IReadOnlyList<RewindValue> Values,
    int? PublishedTemplateId = null,
    DateTime? UpdatedAt = null)
{
    // A stored row with a part missing is unreadable; restoring from a half-read state would empty the item.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// Describes <paramref name="item"/>. The caller passes the key of its parent, or the recycle bin's key for an item
    /// directly in the bin, and the template of the published page, which the item itself doesn't reliably carry (see
    /// <see cref="RewindContentAccess.PublishedTemplate"/>).
    /// </summary>
    public static RewindState From(IContentBase item, Guid? parentKey, int? publishedTemplateId = null)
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
            .OfType<RewindValue>();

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
            Sorted(values),
            published ? publishedTemplateId : null,
            item.UpdateDate);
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
    /// SHA-256 over the comparable form. <see cref="Trashed"/> is left out: whether an item is in the bin because of an
    /// ancestor says nothing about the item itself, and being put there directly changes <see cref="ParentKey"/>. For an
    /// item directly in the bin, what was published is left out too: nothing there is live or can be published, so an
    /// undo that puts an item back in the bin can't give it those marks again.
    /// </summary>
    public string Fingerprint()
    {
        RewindState state = Comparable() with { Trashed = false };
        if (RewindUndoPlanner.IsBin(ParentKey))
        {
            state = state with
            {
                Published = false,
                PublishedName = null,
                PublishedCultureNames = new Dictionary<string, string>(),
                PublishedTemplateId = null,
                Edited = false,
                Values = state.Values
                    .Where(value => value.Draft is not null)
                    .Select(value => value with { Published = null })
                    .ToArray(),
            };
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state.ToJson())));
    }

    /// <summary>What happened between two states of one item. Creating and deleting have only one state, so never appear.</summary>
    public static RewindWhat Compare(RewindState before, RewindState after)
    {
        var what = RewindWhat.None;

        if (!before.DraftPartEquals(after))
        {
            what |= RewindWhat.Edited;
        }

        if (PublishedSomething(before.Comparable(), after.Comparable()))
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

    // Whether something went live: taking a culture offline changes what visitors see, but publishes nothing. Both states
    // are in the comparable form.
    private static bool PublishedSomething(RewindState before, RewindState after)
    {
        if (!after.Published)
        {
            return false;
        }

        if (!before.Published || before.PublishedTemplateId != after.PublishedTemplateId)
        {
            return true;
        }

        var cultures = after.PublishedCultureNames;
        var earlier = before.PublishedCultureNames;
        if (cultures.Any(culture => !earlier.TryGetValue(culture.Key, out var name) || name != culture.Value))
        {
            return true;
        }

        // With cultures, the item's own published name follows them, also when one is taken offline.
        if (cultures.Count == 0 && earlier.Count == 0 && before.PublishedName != after.PublishedName)
        {
            return true;
        }

        bool StillLive(RewindValue value) =>
            value.Culture is null || (earlier.ContainsKey(value.Culture) && cultures.ContainsKey(value.Culture));

        return !Side(before.Values.Where(StillLive), value => value.Published)
            .SequenceEqual(Side(after.Values.Where(StillLive), value => value.Published));
    }

    /// <summary>Whether what visitors see is the same in both states.</summary>
    public bool PublishedPartEquals(RewindState other)
    {
        var (first, second) = (Comparable(), other.Comparable());

        return first.Published == second.Published
            && first.PublishedName == second.PublishedName
            && first.PublishedTemplateId == second.PublishedTemplateId
            && first.PublishedCultureNames.SequenceEqual(second.PublishedCultureNames)
            && Side(first.Values, value => value.Published).SequenceEqual(Side(second.Values, value => value.Published));
    }

    /// <summary>Whether what editors are working on is the same in both states.</summary>
    public bool DraftPartEquals(RewindState other)
    {
        var (first, second) = (Comparable(), other.Comparable());

        return first.Name == second.Name
            && first.TemplateId == second.TemplateId
            && first.CultureNames.SequenceEqual(second.CultureNames)
            && Side(first.Values, value => value.Draft).SequenceEqual(Side(second.Values, value => value.Draft));
    }

    private static IEnumerable<(string, string?, string?, string, string)> Side(
        IEnumerable<RewindValue> values,
        Func<RewindValue, string?> side) =>
        from value in values
        let text = side(value)
        where text is not null
        select (value.Alias, value.Culture, value.Segment, value.Kind, text);

    // The one form every comparison and the fingerprint read, so they can't disagree. It drops what a trip through the
    // database changes: Umbraco ignores case in culture codes, aliases and segments and gives back its own casing, stores
    // a date without its fraction of a second, rounds a decimal to its column and reads an empty text back as no value.
    private RewindState Comparable() => this with
    {
        UpdatedAt = null,
        CultureNames = Comparable(CultureNames),
        PublishedCultureNames = Comparable(PublishedCultureNames),
        Values = Sorted(Values
            .Select(value => value with
            {
                Alias = value.Alias.ToUpperInvariant(),
                Culture = value.Culture?.ToUpperInvariant(),
                Segment = value.Segment?.ToUpperInvariant(),
                Draft = Comparable(value.Kind, value.Draft),
                Published = Comparable(value.Kind, value.Published),
            })
            .Where(value => value.Draft is not null || value.Published is not null)),
    };

    private static SortedDictionary<string, string> Comparable(IReadOnlyDictionary<string, string> names) =>
        new(names.ToDictionary(name => name.Key.ToUpperInvariant(), name => name.Value), StringComparer.Ordinal);

    /// <summary>A value of this kind as it is compared; null for no value.</summary>
    internal static string? Comparable(string kind, string? text)
    {
        var invariant = CultureInfo.InvariantCulture;

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (kind == "date" && DateTime.TryParse(text, invariant, DateTimeStyles.RoundtripKind, out var date))
        {
            return (date.Ticks / TimeSpan.TicksPerSecond).ToString(invariant);
        }

        if (kind == "decimal" && decimal.TryParse(text, NumberStyles.Number, invariant, out var number))
        {
            return Math.Round(number, 6, MidpointRounding.AwayFromZero).ToString("0.######", invariant);
        }

        return text;
    }

    private static RewindValue[] Sorted(IEnumerable<RewindValue> values) =>
        values
            .OrderBy(value => value.Alias, StringComparer.Ordinal)
            .ThenBy(value => value.Culture, StringComparer.Ordinal)
            .ThenBy(value => value.Segment, StringComparer.Ordinal)
            .ToArray();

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
}
