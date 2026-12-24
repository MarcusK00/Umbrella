using System.Text.RegularExpressions;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;
using Umbraco.Mcp.ApiUser;

namespace Umbraco.Mcp.Marking;

public enum MarkingSaveResult { Saved, PersonNotFound, ApiUserNotFound, ApiUserTaken }

/// <summary>What a person gets: everything, an explanation of what is missing, or nothing.</summary>
public enum MarkerState { Ready, NotAllowedHere, NotLinked, SwitchedOff }

/// <summary>
/// A linked person. <paramref name="ExtraRights"/> names what the MCP user may do and the person may not: whoever marks
/// can do it through the MCP user.
/// </summary>
public sealed record MarkingPersonInfo(
    Guid Key, string Name, Guid ApiUserKey, string ApiUserName, bool Enabled, IReadOnlyList<string> ExtraRights);

/// <summary>Who may mark, and whose marks an MCP user gets.</summary>
public interface IMarkingPeople
{
    /// <summary>The linked people whose own user and MCP user both still exist, by name.</summary>
    Task<IReadOnlyList<MarkingPersonInfo>> GetAllAsync();

    /// <summary>The person's link, on or off, while both users exist.</summary>
    Task<MarkingPersonInfo?> GetAsync(Guid userKey);

    /// <summary>What linking the two would give. Null when the person is linked, switched off or can't mark here.</summary>
    Task<MarkingPersonInfo?> PreviewAsync(Guid userKey, Guid apiUserKey);

    Task<MarkingSaveResult> SaveAsync(Guid userKey, Guid apiUserKey, bool enabled);

    Task<MarkerState> StateOfAsync(IUser user);

    /// <summary>The one person whose marks this MCP user gets. Null unless that person is <see cref="MarkerState.Ready"/>.</summary>
    Task<MarkingPersonInfo?> MarkerForApiUserAsync(Guid apiUserKey);
}

public sealed partial class MarkingPeople(IMarkingPeopleStore store, IUserService users, IMarkingGate gate) : IMarkingPeople
{
    private const string DocumentPermission = "Umb.Document.";

    // Checking that an MCP user is free and taking it must not be done by two requests at once.
    private readonly SemaphoreSlim _saving = new(1, 1);

    public async Task<IReadOnlyList<MarkingPersonInfo>> GetAllAsync()
    {
        var result = new List<MarkingPersonInfo>();
        foreach (MarkingPerson link in store.GetAll())
        {
            if (await PersonAsync(link.UserKey) is { } person && await ApiUserAsync(link.ApiUserKey) is { } api)
            {
                result.Add(ToInfo(person, api, link.Enabled));
            }
        }

        return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<MarkingPersonInfo?> GetAsync(Guid userKey) =>
        store.Get(userKey) is { } link
            && await PersonAsync(userKey) is { } person
            && await ApiUserAsync(link.ApiUserKey) is { } api
                ? ToInfo(person, api, link.Enabled)
                : null;

    public async Task<MarkingPersonInfo?> PreviewAsync(Guid userKey, Guid apiUserKey) =>
        await PersonAsync(userKey) is { } person
            && await StateOfAsync(person) == MarkerState.NotLinked
            && await ApiUserAsync(apiUserKey) is { } api
                ? ToInfo(person, api, true)
                : null;

    public async Task<MarkingSaveResult> SaveAsync(Guid userKey, Guid apiUserKey, bool enabled)
    {
        await _saving.WaitAsync();
        try
        {
            if (await PersonAsync(userKey) is null)
            {
                return MarkingSaveResult.PersonNotFound;
            }

            if (await ApiUserAsync(apiUserKey) is null)
            {
                return MarkingSaveResult.ApiUserNotFound;
            }

            List<MarkingPerson> others = store.GetAll().Where(l => l.ApiUserKey == apiUserKey && l.UserKey != userKey).ToList();
            foreach (MarkingPerson other in others)
            {
                if (await PersonAsync(other.UserKey) is not null)
                {
                    return MarkingSaveResult.ApiUserTaken;
                }
            }

            // What is left belonged to people who are deleted.
            others.ForEach(other => store.Remove(other.UserKey));
            store.Save(new MarkingPerson(userKey, apiUserKey, enabled));
            return MarkingSaveResult.Saved;
        }
        finally
        {
            _saving.Release();
        }
    }

    public async Task<MarkerState> StateOfAsync(IUser user)
    {
        if (!gate.IsAllowed || user.Kind != UserKind.Default)
        {
            return MarkerState.NotAllowedHere;
        }

        // First, or deleting the API user would let somebody who is switched off connect again.
        MarkingPerson? link = store.Get(user.Key);
        if (link is { Enabled: false })
        {
            return MarkerState.SwitchedOff;
        }

        if (link is null || await ApiUserAsync(link.ApiUserKey) is null)
        {
            return MarkerState.NotLinked;
        }

        return user.UserState is not (UserState.Disabled or UserState.LockedOut)
            ? MarkerState.Ready
            : MarkerState.SwitchedOff;
    }

    public async Task<MarkingPersonInfo?> MarkerForApiUserAsync(Guid apiUserKey)
    {
        var claims = new List<(IUser Person, bool Enabled)>();
        foreach (MarkingPerson link in store.GetAll().Where(l => l.ApiUserKey == apiUserKey))
        {
            if (await PersonAsync(link.UserKey) is { } person)
            {
                claims.Add((person, link.Enabled));
            }
        }

        // Two servers sharing a database could both have saved a link. Then nobody's marks are handed out.
        return claims is [var only]
            && await StateOfAsync(only.Person) == MarkerState.Ready
            && await ApiUserAsync(apiUserKey) is { } api
                ? ToInfo(only.Person, api, only.Enabled)
                : null;
    }

    private async Task<IUser?> PersonAsync(Guid key) => await users.GetAsync(key) is { Kind: UserKind.Default } user ? user : null;

    private async Task<IUser?> ApiUserAsync(Guid key) => await users.GetAsync(key) is { Kind: UserKind.Api } user ? user : null;

    private static MarkingPersonInfo ToInfo(IUser person, IUser api, bool enabled) => new(
        person.Key, person.Name ?? person.Username, api.Key, api.Name ?? api.Username, enabled, ExtraRights(person, api));

    private static IReadOnlyList<string> ExtraRights(IUser person, IUser api)
    {
        if (person.IsAdmin())
        {
            return [];
        }

        IEnumerable<string> sections = Sections(api).Except(Sections(person)).Select(s => Words(s) + " section");
        IEnumerable<string> permissions = Permissions(api).Except(Permissions(person)).Select(Words);
        return
        [
            .. sections.Order(StringComparer.OrdinalIgnoreCase),
            .. permissions.Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static IEnumerable<string> Sections(IUser user) => ConnectedMcpApiUserProvider.ToSectionNames(user.AllowedSections);

    private static IEnumerable<string> Permissions(IUser user) =>
        user.Groups.SelectMany(g => g.Permissions).Where(p => p.StartsWith(DocumentPermission, StringComparison.Ordinal));

    /// <summary>"Umb.Document.PublicAccess" as "Public access".</summary>
    private static string Words(string name)
    {
        string words = WordStart().Replace(name[(name.LastIndexOf('.') + 1)..], " $0").Trim().ToLowerInvariant();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }

    [GeneratedRegex("(?<=[a-z])[A-Z]")]
    private static partial Regex WordStart();
}
