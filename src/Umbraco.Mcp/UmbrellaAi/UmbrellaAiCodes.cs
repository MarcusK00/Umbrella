using System.Security.Cryptography;

namespace Umbraco.Mcp.UmbrellaAi;

/// <param name="Code">As people read it, for example "K7M-42Q".</param>
public sealed record UmbrellaAiCode(string Code, DateTimeOffset ExpiresAt);

public enum UmbrellaAiCodeResult { Found, Unknown, Blocked }

/// <summary>The one-time codes a person gives their AI tool, so that it can say whose chat it should be connected to.</summary>
public interface IUmbrellaAiCodes
{
    /// <summary>The person's code. The same one for as long as it is valid, so every open tab shows it.</summary>
    UmbrellaAiCode GetOrCreate(Guid person);

    /// <summary>The person's code, if there is one that still works. Makes none.</summary>
    UmbrellaAiCode? Get(Guid person);

    /// <summary>Whose code this is. Doesn't use it up, but a wrong one counts against the API user.</summary>
    UmbrellaAiCodeResult Find(Guid apiUserKey, string? code, out Guid person);

    /// <summary>Uses the person's code up. True for one caller only.</summary>
    bool Take(string code, Guid person);
}

/// <summary>
/// Kept in this process only, like the requests: a restart drops them. Nothing runs in the background, what has expired is
/// dropped when somebody calls. A code is never logged or stored.
/// </summary>
public sealed class UmbrellaAiCodes(TimeProvider clock) : IUmbrellaAiCodes
{
    // Without characters that are easily mistaken for another one.
    private const string Characters = "ACDEFGHJKMNPQRTUVWXY234679";
    private const int Length = 6;
    private const int MaxWrong = 5;

    private static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CountedFor = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, UmbrellaAiCode> _codes = new();
    private readonly Dictionary<Guid, (DateTimeOffset First, int Count)> _wrong = new();

    public UmbrellaAiCode GetOrCreate(Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            if (_codes.TryGetValue(person, out UmbrellaAiCode? current))
            {
                return current;
            }

            string code;
            do
            {
                code = RandomNumberGenerator.GetString(Characters, Length);
            }
            while (PersonOf(code) is not null);

            return _codes[person] = new UmbrellaAiCode($"{code[..3]}-{code[3..]}", clock.GetUtcNow() + ValidFor);
        }
    }

    public UmbrellaAiCode? Get(Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            return _codes.GetValueOrDefault(person);
        }
    }

    public UmbrellaAiCodeResult Find(Guid apiUserKey, string? code, out Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            person = Guid.Empty;
            (DateTimeOffset First, int Count) wrong = _wrong.GetValueOrDefault(apiUserKey, (clock.GetUtcNow(), 0));
            if (wrong.Count >= MaxWrong)
            {
                return UmbrellaAiCodeResult.Blocked;
            }

            if (PersonOf(Plain(code)) is { } found)
            {
                person = found;
                return UmbrellaAiCodeResult.Found;
            }

            _wrong[apiUserKey] = wrong with { Count = wrong.Count + 1 };
            return UmbrellaAiCodeResult.Unknown;
        }
    }

    public bool Take(string code, Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            return PersonOf(Plain(code)) == person && _codes.Remove(person);
        }
    }

    private Guid? PersonOf(string plain)
    {
        foreach ((Guid person, UmbrellaAiCode code) in _codes)
        {
            if (Plain(code.Code) == plain)
            {
                return person;
            }
        }

        return null;
    }

    private void DropExpired()
    {
        DateTimeOffset now = clock.GetUtcNow();
        foreach (Guid person in _codes.Where(c => c.Value.ExpiresAt <= now).Select(c => c.Key).ToList())
        {
            _codes.Remove(person);
        }

        foreach (Guid apiUser in _wrong.Where(w => now - w.Value.First >= CountedFor).Select(w => w.Key).ToList())
        {
            _wrong.Remove(apiUser);
        }
    }

    private static string Plain(string? code) =>
        string.Concat((code ?? "").Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
}
