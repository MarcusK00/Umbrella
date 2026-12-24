namespace Umbraco.Mcp.PointAndAsk;

/// <summary>
/// A ready-made request. <paramref name="Fits"/> is one of <see cref="PointAndAskRulesValidation.Fits"/>, and
/// <paramref name="SectionTypes"/> limits it to sections of these types when it isn't empty.
/// </summary>
public sealed record AskShortcut(
    Guid Id, string Name, string Icon, string Text, string Fits, IReadOnlyList<string> SectionTypes);

/// <summary>What the AI tool must always follow on this site, notes per section type, and everyone's shortcuts.</summary>
public sealed record PointAndAskRules(
    string HouseRules, IReadOnlyDictionary<string, string> SectionNotes, IReadOnlyList<AskShortcut> Shortcuts)
{
    /// <summary>What a site has until somebody saves its rules.</summary>
    public static PointAndAskRules Starters { get; } = new(
        "",
        new Dictionary<string, string>(),
        [
            Starter(1, "Three variations", "variations", "section", "Show me three clearly different versions of this."),
            Starter(2, "Let me tune it", "tune", "any", "Show this as one option with sliders for what matters most here."),
            Starter(3, "Match the rest of the site", "match", "any", "Make this match the rest of the site: fonts, colours and spacing."),
            Starter(4, "Fix it on phone", "phone", "section", "Make this work well on a phone, without changing how it looks on a computer."),
            Starter(5, "Shorter text", "text", "text", "Show me three shorter versions of this text, in the same language and tone."),
            Starter(6, "Put a form here", "form", "gap", "Put a contact form here with name, email and message."),
            Starter(7, "Put a section here", "section", "gap", "Suggest a section that fits here, and add it."),
        ]);

    private static AskShortcut Starter(int number, string name, string icon, string fits, string text) =>
        new(new Guid($"5b1f0a52-7c1e-4d0a-9e3b-{number:D12}"), name, icon, text, fits, []);
}

public static class PointAndAskRulesValidation
{
    public const int MaxText = 2000;

    private const int MaxHouseRules = 4000;
    private const int MaxNote = 500;
    private const int MaxNotes = 200;
    private const int MaxShortcuts = 50;
    private const int MaxName = 50;
    private const int MaxAlias = 255;

    public static IReadOnlyList<string> Fits { get; } = ["any", "section", "gap", "text", "picture", "form"];

    /// <summary>One sentence per problem, for the person who is saving. Empty when all is fine.</summary>
    public static IReadOnlyList<string> Check(PointAndAskRules rules)
    {
        var problems = new List<string>();
        if (rules.HouseRules.Length > MaxHouseRules)
        {
            problems.Add("The house rules can be 4,000 characters at most.");
        }

        if (rules.SectionNotes.Count > MaxNotes)
        {
            problems.Add("There can be notes for 200 section types at most.");
        }

        foreach ((string alias, string note) in rules.SectionNotes)
        {
            if (string.IsNullOrWhiteSpace(alias) || alias.Length > MaxAlias)
            {
                problems.Add("A note needs a section type.");
            }
            else if (note is null || note.Length > MaxNote)
            {
                problems.Add($"The note for {alias} can be 500 characters at most.");
            }
        }

        return [.. problems, .. CheckShortcuts(rules.Shortcuts)];
    }

    public static IReadOnlyList<string> CheckShortcuts(IReadOnlyList<AskShortcut> shortcuts)
    {
        if (shortcuts.Count > MaxShortcuts)
        {
            return ["There can be 50 shortcuts at most."];
        }

        // JSON can hold null where the type says it can't.
        if (shortcuts.Any(s => s is null))
        {
            return ["A shortcut is empty."];
        }

        var problems = new List<string>();
        if (shortcuts.Select(s => s.Id).Distinct().Count() != shortcuts.Count)
        {
            problems.Add("Two shortcuts have the same id.");
        }

        foreach (AskShortcut shortcut in shortcuts)
        {
            if (string.IsNullOrWhiteSpace(shortcut.Name) || shortcut.Name.Length > MaxName)
            {
                problems.Add("A shortcut needs a name of 50 characters at most.");
            }
            else if (string.IsNullOrWhiteSpace(shortcut.Text) || shortcut.Text.Length > MaxText)
            {
                problems.Add($"The shortcut {shortcut.Name} needs a text of 2,000 characters at most.");
            }
            else if (!Fits.Contains(shortcut.Fits))
            {
                problems.Add($"The shortcut {shortcut.Name} doesn't say where it fits.");
            }
            else if (shortcut.Icon.Length > MaxName
                || shortcut.SectionTypes.Count > MaxNotes
                || shortcut.SectionTypes.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > MaxAlias))
            {
                problems.Add($"The shortcut {shortcut.Name} has an icon or a section type that can't be used.");
            }
        }

        return problems;
    }
}
