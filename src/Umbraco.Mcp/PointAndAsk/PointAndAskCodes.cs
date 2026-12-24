using System.Security.Cryptography;

namespace Umbraco.Mcp.PointAndAsk;

/// <param name="Code">As people read it, for example "K7M-42Q".</param>
public sealed record PointAndAskCode(string Code, DateTimeOffset ExpiresAt);

public enum PointAndAskCodeResult { Found, Unknown, Blocked }

/// <summary>The one-time codes a person gives their AI tool, so that it can say whose chat it should be connected to.</summary>
public interface IPointAndAskCodes
{
    /// <summary>The person's code. The same one for as long as it is valid, so every open tab shows it.</summary>
    PointAndAskCode GetOrCreate(Guid person);

    /// <summary>The person's code, if there is one that still works. Makes none.</summary>
    PointAndAskCode? Get(Guid person);

    /// <summary>Whose code this is. Doesn't use it up, but a wrong one counts against the API user.</summary>
    PointAndAskCodeResult Find(Guid apiUserKey, string? code, out Guid person);

    /// <summary>Uses the person's code up. True for one caller only.</summary>
    bool Take(string code, Guid person);
}

/// <summary>
/// Kept in this process only, like the requests: a restart drops them. Nothing runs in the background, what has expired is
/// dropped when somebody calls. A code is never logged or stored.
/// </summary>
public sealed class PointAndAskCodes(TimeProvider clock) : IPointAndAskCodes
{
    // Without characters that are easily mistaken for another one.
    private const string Characters = "ACDEFGHJKMNPQRTUVWXY234679";
    private const int Length = 6;
    private const int MaxWrong = 5;

    private static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CountedFor = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, PointAndAskCode> _codes = new();
    private readonly Dictionary<Guid, (DateTimeOffset First, int Count)> _wrong = new();

    public PointAndAskCode GetOrCreate(Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            if (_codes.TryGetValue(person, out PointAndAskCode? current))
            {
                return current;
            }

            string code;
            do
            {
                code = RandomNumberGenerator.GetString(Characters, Length);
            }
            while (PersonOf(code) is not null);

            return _codes[person] = new PointAndAskCode($"{code[..3]}-{code[3..]}", clock.GetUtcNow() + ValidFor);
        }
    }

    public PointAndAskCode? Get(Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            return _codes.GetValueOrDefault(person);
        }
    }

    public PointAndAskCodeResult Find(Guid apiUserKey, string? code, out Guid person)
    {
        lock (_lock)
        {
            DropExpired();
            person = Guid.Empty;
            (DateTimeOffset First, int Count) wrong = _wrong.GetValueOrDefault(apiUserKey, (clock.GetUtcNow(), 0));
            if (wrong.Count >= MaxWrong)
            {
                return PointAndAskCodeResult.Blocked;
            }

            if (PersonOf(Plain(code)) is { } found)
            {
                person = found;
                return PointAndAskCodeResult.Found;
            }

            _wrong[apiUserKey] = wrong with { Count = wrong.Count + 1 };
            return PointAndAskCodeResult.Unknown;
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
        foreach ((Guid person, PointAndAskCode code) in _codes)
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
