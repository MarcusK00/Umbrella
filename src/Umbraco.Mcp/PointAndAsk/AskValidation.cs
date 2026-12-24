using System.Text.RegularExpressions;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>What may be in a request and in an answer. Each check gives one sentence, or null when all is fine.</summary>
public static partial class AskValidation
{
    public const int MaxText = 2000;

    private const int MaxPlaces = 5;
    private const int MaxContains = 20;
    private const int MaxElementText = 200;
    private const int MaxAttribute = 500;
    private const int MaxStyles = 40;
    private const int MaxHtml = 4000;
    private const int MaxNear = 9;
    private const int MaxPixels = 1_000_000;
    private const int MaxPictures = 3;
    private const int MaxPictureBytes = 3 * 1024 * 1024;
    private const int MaxOptions = 4;
    private const int MaxControls = 8;
    private const int MaxChoices = 12;
    private const int MaxName = 50;
    private const int MaxCss = 20_000;
    private const int MaxOptionText = 500;

    private static readonly string[] ControlTypes = ["range", "color", "choice", "toggle"];

    public static string? Check(string? text, IReadOnlyList<AskPlace> places, IReadOnlyList<AskPicture> pictures, bool isReply)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText)
        {
            return "Write what you want, in 2,000 characters at most.";
        }

        if (places.Count > MaxPlaces || (places.Count == 0 && !isReply))
        {
            return "Point at between one and five places.";
        }

        if (places.Select(p => p.Number).Distinct().Count() != places.Count)
        {
            return "Two places have the same number.";
        }

        if (places.Select(Place).FirstOrDefault(problem => problem is not null) is { } place)
        {
            return place;
        }

        if (pictures.Count > MaxPictures)
        {
            return "There can be three pictures at most.";
        }

        return pictures.Any(p => p.Data.Length > MaxPictureBytes) ? "A picture can be 3 MB at most." : null;
    }

    public static string? Options(IReadOnlyList<AskOption>? options)
    {
        if (options is not { Count: > 0 and <= MaxOptions })
        {
            return "Send between one and four options.";
        }

        if (options.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() != options.Count)
        {
            return "Two options have the same name.";
        }

        return options.Select(Option).FirstOrDefault(problem => problem is not null);
    }

    /// <summary>The picture's type from its first bytes, whatever the browser says it is. Null when it isn't one we take.</summary>
    public static string? PictureType(ReadOnlySpan<byte> data) => data switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };

    private static string? Place(AskPlace place)
    {
        if (place.Number is < 1 or > 99 || !Fits(place.Title, MaxElementText) || !Fits(place.Culture, MaxName))
        {
            return "A place has a number, title or language that can't be used.";
        }

        // A path on this site: the AI tool opens it.
        if (!place.PageUrl.StartsWith('/') || place.PageUrl.StartsWith("//", StringComparison.Ordinal)
            || place.PageUrl.Contains('\\') || place.PageUrl.Length > MaxText)
        {
            return "A place is not on a page of this site.";
        }

        if (place.Contains.Count > MaxContains)
        {
            return "An area can hold 20 sections at most. Pick a smaller one.";
        }

        if (place.Element is { } element && !Fits(element))
        {
            return "The element holds more than can be sent.";
        }

        return Fits(place.Html, MaxHtml)
            && (place.Area is not { } area || Fits(area))
            && (place.Near ?? []) is { Count: <= MaxNear } near && near.All(n => n.Distance is >= 0 and <= MaxPixels && Fits(n.Element))
                ? null
                : "The place holds more than can be sent.";
    }

    private static bool Fits(AskElement element) =>
        Fits(element.Tag, MaxName) && Fits(element.Id, MaxAttribute) && Fits(element.Classes, MaxAttribute)
        && Fits(element.Label, MaxElementText) && Fits(element.Text, MaxElementText)
        && element.Styles.Count <= MaxStyles && element.Styles.All(s => Fits(s.Key, MaxName) && Fits(s.Value, MaxElementText));

    private static bool Fits(AskArea area) =>
        area is { X: >= 0 and <= MaxPixels, Y: >= 0 and <= MaxPixels }
        && area is { Width: > 0 and <= MaxPixels, Height: > 0 and <= MaxPixels, PageWidth: > 0 and <= MaxPixels };

    private static string? Option(AskOption option)
    {
        if (string.IsNullOrWhiteSpace(option.Name) || option.Name.Length > MaxName || !Fits(option.Note, MaxElementText))
        {
            return "An option needs a name of 50 characters at most, and a note of 200 at most.";
        }

        if (string.IsNullOrWhiteSpace(option.Css) && string.IsNullOrWhiteSpace(option.Text))
        {
            return $"The option {option.Name} changes nothing: it needs css or text.";
        }

        if (!Fits(option.Css, MaxCss) || !Fits(option.Text, MaxOptionText))
        {
            return $"The option {option.Name} is too long: 20,000 characters of css and 500 of text at most.";
        }

        if (option.Controls.Count > MaxControls || option.Controls.Select(c => c.Key).Distinct().Count() != option.Controls.Count)
        {
            return $"The option {option.Name} can have eight controls at most, each with its own key.";
        }

        return option.Controls.Any(c => !IsControl(c))
            ? $"The option {option.Name} has a control that can't be used. A key is lowercase letters, digits and dashes; "
                + "a type is range (with min below max), color, choice (with choices) or toggle."
            : null;
    }

    private static bool IsControl(AskControl control) =>
        ControlKey().IsMatch(control.Key)
        && !string.IsNullOrWhiteSpace(control.Label) && control.Label.Length <= MaxName
        && ControlTypes.Contains(control.Type)
        && control.Value.Length <= MaxElementText && Fits(control.Unit, 10)
        && (control.Type != "range" || (control.Min < control.Max && control.Step is null or > 0))
        && (control.Type != "choice" || control.Choices is { Count: > 0 and <= MaxChoices })
        && (control.Choices ?? []).All(c => c.Label.Length <= MaxName && c.Value.Length <= MaxElementText);

    private static bool Fits(string? text, int length) => text is null || text.Length <= length;

    [GeneratedRegex(@"\A[a-z][a-z0-9-]{0,30}\z")]
    private static partial Regex ControlKey();
}
