using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// A change an AI tool made through one request, worked out from the request and its answer alone, so that it takes no
/// dependency on any product. <paramref name="Name"/> is the item's, null when the request doesn't tell, and
/// <paramref name="Label"/> what to call it then. <paramref name="MayName"/> is false for people and what they sent in: their
/// names are not kept.
/// </summary>
public sealed partial record RewindToolChange(
    string Product, string Tool, Guid Key, string? Name, string Label, RewindWhat What, bool MayName)
{
    private const int MaxToolName = 100;
    private const string Cms = "cms";

    // Runs in the background, where the recorder follows it.
    private const string PublishBranch = "publish-document-with-descendants";

    // What a tool sends along the way, or to check something. The last three only count at the end of an address.
    private const string TemporaryFile = "temporary-file";
    private static readonly string[] Checks = ["validate", "validate-settings", "test"];

    private static readonly string[] Personal = ["member", "user", "record", "entries"];
    private static readonly string[] IdNames = ["id", "key", "unique", "path", "isoCode"];

    /// <summary>
    /// The change, or null when there is nothing to list. <paramref name="header"/> is the tool's registered name, for
    /// example "forms--update-form", and <paramref name="followed"/> says that the CMS's notifications already told the
    /// recorder about this request. <paramref name="generated"/> is the id of a new item when the answer has it in a header,
    /// as the CMS's do, and <paramref name="sent"/> the <see cref="SentIds"/> from before the action, which can set them.
    /// </summary>
    public static RewindToolChange? Of(
        string? header,
        string method,
        string path,
        IReadOnlyDictionary<string, object?> arguments,
        IActionResult? result,
        bool followed,
        string? generated = null,
        IReadOnlyCollection<string>? sent = null)
    {
        if (Parse(header) is not var (product, tool)
            || method.ToUpperInvariant() is not ("POST" or "PUT" or "PATCH" or "DELETE")
            || !Succeeded(result))
        {
            return null;
        }

        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Contains(TemporaryFile) || Checks.Contains(segments[^1]))
        {
            return null;
        }

        string[] words = tool.Split('-');
        if (product == Cms && (tool == PublishBranch || (followed && words[0] != "sort")))
        {
            return null;
        }

        object? body = Body(arguments.Values);
        object? answer = (result as ObjectResult)?.Value;
        List<string> asked = arguments.Where(IsId).Select(argument => IdText(argument.Value)).OfType<string>().ToList();
        IReadOnlyCollection<string> own = sent ?? Ids(body);
        List<string> given = (IdText(generated) ?? ResultId(result)) is { } resultId ? [resultId] : Ids(answer);
        if (given.Count == 0 && sent is not null)
        {
            // The action can also set the new id on what was sent, and answer with that inside something else.
            given = Ids(body).Except(sent).ToList();
        }

        var answered = given.FirstOrDefault();

        var created = method.Equals("POST", StringComparison.OrdinalIgnoreCase)
            && (generated is not null
                || (result as IStatusCodeActionResult)?.StatusCode == 201
                || (answered is not null
                    && !asked.Intersect(given).Any()
                    && (asked.Count == 0 ? !own.Intersect(given).Any() : words[0] is "create" or "copy" or "import")));
        // An item can have a number as well as a GUID, and be deleted by the GUID alone.
        List<string> either = [.. own, .. given];
        var id = (created ? answered : null)
            ?? asked.LastOrDefault()
            ?? either.FirstOrDefault(known => Guid.TryParse(known, out _))
            ?? either.FirstOrDefault();
        var mayName = !segments.Any(Personal.Contains);

        return new RewindToolChange(
            product,
            tool,
            KeyOf(product, id is null ? tool : Scope(segments), id),
            mayName ? NameOf(created ? answer : null) ?? NameOf(body) ?? NameOf(answer) ?? FileName(id) : null,
            LabelOf(words),
            created ? RewindWhat.Created : Done(method, words, segments, asked),
            mayName);
    }

    /// <summary>The product's id and the tool's own name; null for anything else than a tool's registered name.</summary>
    public static (string Product, string Tool)? Parse(string? header) =>
        header is { Length: <= MaxToolName } && ToolName().Match(header) is { Success: true } match
            ? (match.Groups["product"].Value, match.Groups["tool"].Value)
            : null;

    /// <summary>The ids in the request's body.</summary>
    public static IReadOnlyCollection<string> SentIds(IEnumerable<KeyValuePair<string, object?>> arguments) =>
        Ids(Body(arguments.Select(argument => argument.Value)));

    /// <summary>The item the request is about, when that has a GUID: what to look its name up by before it changes.</summary>
    public static Guid? ItemKey(IEnumerable<KeyValuePair<string, object?>> arguments) =>
        Guid.TryParse(arguments.Where(IsId).Select(argument => IdText(argument.Value)).LastOrDefault(id => id is not null), out Guid key)
            ? key
            : null;

    private static RewindWhat Done(string method, string[] words, string[] segments, List<string> asked)
    {
        if (method.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            // Something of the item, such as its public access, and not the item.
            var last = Uri.UnescapeDataString(segments[^1]);
            var partOfItem = asked.Any(id => segments.Contains(id, StringComparer.OrdinalIgnoreCase))
                && !asked.Contains(last, StringComparer.OrdinalIgnoreCase)
                && last != "permanent";
            return partOfItem ? RewindWhat.Edited : RewindWhat.Deleted;
        }

        return words[0] switch
        {
            "publish" => RewindWhat.Published,
            "unpublish" => RewindWhat.Unpublished,
            "move" or "restore" => RewindWhat.Moved,
            _ => RewindWhat.Edited,
        };
    }

    private static object? Body(IEnumerable<object?> arguments) =>
        arguments.FirstOrDefault(value => value is not null && !IsSimple(value));

    private static bool Succeeded(IActionResult? result)
    {
        var status = (result as IStatusCodeActionResult)?.StatusCode
            ?? ((result as ObjectResult)?.Value as ProblemDetails)?.Status
            ?? 200;
        return status is >= 200 and < 300;
    }

    // An argument that says which item it is, not where it goes.
    private static bool IsId(KeyValuePair<string, object?> argument) =>
        argument.Value is not null
        && IsSimple(argument.Value)
        && !argument.Key.StartsWith("parent", StringComparison.OrdinalIgnoreCase)
        && !argument.Key.StartsWith("target", StringComparison.OrdinalIgnoreCase)
        && (IdNames.Contains(argument.Key, StringComparer.OrdinalIgnoreCase)
            || argument.Key.EndsWith("Id", StringComparison.Ordinal)
            || argument.Key.EndsWith("Key", StringComparison.Ordinal));

    // A file goes by its path, which can be escaped, and start with a slash or not.
    private static string? IdText(object? value) =>
        value is string ? Text(Uri.UnescapeDataString((string)value).TrimStart('/')) : Text(value);

    private static bool IsSimple(object value) =>
        value is string or Guid or CancellationToken || value.GetType().IsPrimitive || value.GetType().IsEnum;

    // Null for an id that isn't set, as in the body of an item to create.
    private static string? Text(object? value) => value switch
    {
        Guid key => key == Guid.Empty ? null : key.ToString(),
        string text => string.IsNullOrWhiteSpace(text) ? null : text,
        int or long or short => Convert.ToInt64(value, CultureInfo.InvariantCulture) is > 0 and var number
            ? number.ToString(CultureInfo.InvariantCulture)
            : null,
        _ => null,
    };

    private static string? ResultId(IActionResult? result) => result switch
    {
        CreatedAtActionResult { RouteValues: { } values } => Last(values),
        CreatedAtRouteResult { RouteValues: { } values } => Last(values),
        ObjectResult { Value: Guid key } => IdText(key),
        _ => null,
    };

    private static string? Last(IEnumerable<KeyValuePair<string, object?>> values) =>
        values.Where(IsId).Select(value => IdText(value.Value)).LastOrDefault(id => id is not null);

    private static string? NameOf(object? item) => Read(item, ["name", "title"])?.Trim();

    // Only a file is named by its id, and a language by its code.
    private static string? FileName(string? id) =>
        id is null || Guid.TryParse(id, out _) || long.TryParse(id, out _) ? null : id;

    // An item's ids, a GUID first.
    private static List<string> Ids(object? item) =>
        ReadAll(item, IdNames).Select(IdText).OfType<string>().OrderBy(id => Guid.TryParse(id, out _) ? 0 : 1).ToList();

    // The first of these properties that says something.
    private static string? Read(object? item, IEnumerable<string> properties) => ReadAll(item, properties).FirstOrDefault();

    private static IEnumerable<string> ReadAll(object? item, IEnumerable<string> properties)
    {
        if (item is null || IsSimple(item))
        {
            return [];
        }

        Type type = item.GetType();
        return properties
            .Select(name => type.GetProperties()
                .FirstOrDefault(property => property.CanRead
                    && property.GetIndexParameters().Length == 0
                    && property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .Select(property => Text(property?.GetValue(item)))
            .OfType<string>();
    }

    // What a number is counted in, "persona" for example: the part of the address after the version.
    private static string Scope(string[] segments)
    {
        var version = Array.FindIndex(segments, segment => VersionSegment().IsMatch(segment));
        return version >= 0 && version + 1 < segments.Length ? segments[version + 1] : string.Join('/', segments);
    }

    private static Guid KeyOf(string product, string scope, string? id) =>
        Guid.TryParse(id, out Guid key)
            ? key
            : new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{product}\n{scope}\n{id}"))[..16]);

    // "delete-form-field" is about a "Form field".
    private static string LabelOf(string[] words)
    {
        var label = string.Join(' ', words.Length > 1 ? words[1..] : words);
        return char.ToUpperInvariant(label[0]) + label[1..];
    }

    [GeneratedRegex("^(?<product>[a-z0-9]+)--(?<tool>[a-z0-9]+(-[a-z0-9]+)*)$")]
    private static partial Regex ToolName();

    [GeneratedRegex("^v[0-9]")]
    private static partial Regex VersionSegment();
}
