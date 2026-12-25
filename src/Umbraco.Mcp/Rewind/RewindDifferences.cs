namespace Umbraco.Mcp.Rewind;

/// <summary>
/// One field that differs between a snapshot and the item now. <paramref name="Part"/> is "draft" or "published".
/// <paramref name="Field"/> is a property alias when <paramref name="IsProperty"/>, else "name", "template", "parent" or
/// "published": a property can have one of those aliases too. A value that is null is empty or not there. <paramref name="Truncated"/> says a value was cut.
/// </summary>
public sealed record RewindDifference(
    string Part,
    string Field,
    bool IsProperty,
    string? Culture,
    string? Segment,
    string? Before,
    string? Now,
    bool Truncated);

/// <summary>
/// The fields that differ between two states of one item, told apart as <see cref="RewindState.Fingerprint"/> tells them,
/// with the values as they were kept. Reads and writes nothing.
/// </summary>
internal static class RewindDifferences
{
    public const int MaxLength = 20_000;

    private const string Draft = "draft";
    private const string Published = "published";

    /// <summary>
    /// The draft side first, then the published side, which is left out when neither state was published.
    /// <paramref name="template"/> and <paramref name="parent"/> give what to show for a template or a parent; a parent
    /// without a name is shown by its key.
    /// </summary>
    public static IReadOnlyList<RewindDifference> Between(
        RewindState before,
        RewindState now,
        Func<int, string> template,
        Func<Guid, string?> parent)
    {
        var differences = new List<RewindDifference>();

        void Add(
            string part,
            string field,
            string? was,
            string? @is,
            string? culture = null,
            string? segment = null,
            bool isProperty = false)
        {
            (string? first, bool cutFirst) = Cut(was);
            (string? second, bool cutSecond) = Cut(@is);
            differences.Add(
                new RewindDifference(part, field, isProperty, culture, segment, first, second, cutFirst || cutSecond));
        }

        void Names(
            string part,
            IReadOnlyDictionary<string, string> wasByCulture,
            IReadOnlyDictionary<string, string> isByCulture,
            string? was,
            string? @is)
        {
            // With languages, the item's own name only repeats one of them.
            if (wasByCulture.Count == 0 && isByCulture.Count == 0)
            {
                if (Empty(was) != Empty(@is))
                {
                    Add(part, "name", Empty(was), Empty(@is));
                }

                return;
            }

            foreach ((string culture, string? first, string? second) in ByCulture(wasByCulture, isByCulture))
            {
                if (Empty(first) != Empty(second))
                {
                    Add(part, "name", Empty(first), Empty(second), culture);
                }
            }
        }

        void Template(string part, int? was, int? @is)
        {
            if (was != @is)
            {
                Add(part, "template", was is { } first ? template(first) : null, @is is { } second ? template(second) : null);
            }
        }

        string? Parent(Guid? key) => key switch
        {
            null => null,
            _ when RewindUndoPlanner.IsBin(key) => "Recycle bin",
            { } found => parent(found) ?? found.ToString(),
        };

        void Values(string part, Func<RewindValue, string?> side)
        {
            static (string, string?, string?) Slot(RewindValue value) =>
                (value.Alias.ToUpperInvariant(), value.Culture?.ToUpperInvariant(), value.Segment?.ToUpperInvariant());

            Dictionary<(string, string?, string?), RewindValue> was = before.Values.ToDictionary(Slot);
            Dictionary<(string, string?, string?), RewindValue> @is = now.Values.ToDictionary(Slot);
            foreach ((string, string?, string?) slot in was.Keys
                .Union(@is.Keys)
                .OrderBy(slot => slot.Item1, StringComparer.Ordinal)
                .ThenBy(slot => slot.Item2, StringComparer.Ordinal)
                .ThenBy(slot => slot.Item3, StringComparer.Ordinal))
            {
                RewindValue? first = was.GetValueOrDefault(slot);
                RewindValue? second = @is.GetValueOrDefault(slot);
                string? old = Empty(first is null ? null : side(first));
                string? current = Empty(second is null ? null : side(second));
                if (Compared(first, old) != Compared(second, current))
                {
                    RewindValue named = (second ?? first)!;
                    Add(part, named.Alias, old, current, named.Culture, named.Segment, isProperty: true);
                }
            }
        }

        Names(Draft, before.CultureNames, now.CultureNames, before.Name, now.Name);
        Template(Draft, before.TemplateId, now.TemplateId);
        if (before.ParentKey != now.ParentKey)
        {
            Add(Draft, "parent", Parent(before.ParentKey), Parent(now.ParentKey));
        }

        Values(Draft, value => value.Draft);

        if (!before.Published && !now.Published)
        {
            return differences;
        }

        if (before.PublishedCultureNames.Count == 0 && now.PublishedCultureNames.Count == 0)
        {
            if (before.Published != now.Published)
            {
                Add(Published, "published", Flag(before.Published), Flag(now.Published));
            }
        }
        else
        {
            foreach ((string culture, string? first, string? second) in
                ByCulture(before.PublishedCultureNames, now.PublishedCultureNames))
            {
                if (first is null != second is null)
                {
                    Add(Published, "published", Flag(first is not null), Flag(second is not null), culture);
                }
            }
        }

        Names(Published, before.PublishedCultureNames, now.PublishedCultureNames, before.PublishedName, now.PublishedName);
        Template(Published, before.PublishedTemplateId, now.PublishedTemplateId);
        Values(Published, value => value.Published);

        return differences;
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static string? Empty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // What two values are told apart by; null for no value, whatever kind it would have been.
    private static (string, string)? Compared(RewindValue? value, string? text) =>
        value is not null && RewindState.Comparable(value.Kind, text) is { } comparable ? (value.Kind, comparable) : null;

    private static IEnumerable<(string Culture, string? Was, string? Is)> ByCulture(
        IReadOnlyDictionary<string, string> was,
        IReadOnlyDictionary<string, string> @is)
    {
        var first = new Dictionary<string, string>(was, StringComparer.OrdinalIgnoreCase);
        var second = new Dictionary<string, string>(@is, StringComparer.OrdinalIgnoreCase);

        return second.Keys
            .Union(first.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(culture => culture, StringComparer.OrdinalIgnoreCase)
            .Select(culture => (culture, first.GetValueOrDefault(culture), second.GetValueOrDefault(culture)));
    }

    private static (string? Text, bool Truncated) Cut(string? text)
    {
        if (text is null || text.Length <= MaxLength)
        {
            return (text, false);
        }

        // Not through a surrogate pair.
        return (text[..(char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength)], true);
    }
}
