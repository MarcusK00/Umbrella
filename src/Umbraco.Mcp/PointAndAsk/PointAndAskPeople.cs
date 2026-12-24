using System.Text.RegularExpressions;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;
using Umbraco.Mcp.ApiUser;

namespace Umbraco.Mcp.PointAndAsk;

public enum PointAndAskSaveResult { Saved, PersonNotFound, ApiUserNotFound, ApiUserTaken }

/// <summary>What a person gets: everything, an explanation of what is missing, or nothing.</summary>
public enum AskerState { Ready, NotAllowedHere, NotLinked, SwitchedOff }

/// <summary>
/// A linked person. <paramref name="ExtraRights"/> names what the MCP user may do and the person may not: whoever asks
/// can do it through the MCP user.
/// </summary>
public sealed record PointAndAskPersonInfo(
    Guid Key, string Name, Guid ApiUserKey, string ApiUserName, bool Enabled, IReadOnlyList<string> ExtraRights);

/// <summary>Who may use Point &amp; ask, and whose requests an MCP user gets.</summary>
public interface IPointAndAskPeople
{
    /// <summary>The linked people whose own user and MCP user both still exist, by name.</summary>
    Task<IReadOnlyList<PointAndAskPersonInfo>> GetAllAsync();

    /// <summary>The person's link, on or off, while both users exist.</summary>
    Task<PointAndAskPersonInfo?> GetAsync(Guid userKey);

    /// <summary>What linking the two would give. Null when the person is linked, switched off or can't use it here.</summary>
    Task<PointAndAskPersonInfo?> PreviewAsync(Guid userKey, Guid apiUserKey);

    Task<PointAndAskSaveResult> SaveAsync(Guid userKey, Guid apiUserKey, bool enabled);

    /// <summary>Ends the person's own link. Gives the link that ended, or null unless they are <see cref="AskerState.Ready"/>.</summary>
    Task<PointAndAskPerson?> DisconnectAsync(IUser user);

    /// <summary>Switches an existing link on or off. Null when there is none.</summary>
    Task<PointAndAskPerson?> SetEnabledAsync(Guid userKey, bool enabled);

    /// <summary>Removes a link, on or off. Gives the link that ended, or null when there was none.</summary>
    Task<PointAndAskPerson?> RemoveAsync(Guid userKey);

    Task<AskerState> StateOfAsync(IUser user);

    /// <summary>The one person whose requests this MCP user gets. Null unless that person is <see cref="AskerState.Ready"/>.</summary>
    Task<PointAndAskPersonInfo?> AskerForApiUserAsync(Guid apiUserKey);
}

public sealed partial class PointAndAskPeople(IPointAndAskPeopleStore store, IUserService users, IPointAndAskGate gate) : IPointAndAskPeople
{
    private const string DocumentPermission = "Umb.Document.";

    // Every change checks the links first, so two changes must not run at once: a switch-off would get lost.
    private readonly SemaphoreSlim _saving = new(1, 1);

    public async Task<IReadOnlyList<PointAndAskPersonInfo>> GetAllAsync()
    {
        var result = new List<PointAndAskPersonInfo>();
        foreach (PointAndAskPerson link in store.GetAll())
        {
            if (await PersonAsync(link.UserKey) is { } person && await ApiUserAsync(link.ApiUserKey) is { } api)
            {
                result.Add(ToInfo(person, api, link.Enabled));
            }
        }

        return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<PointAndAskPersonInfo?> GetAsync(Guid userKey) =>
        store.Get(userKey) is { } link
            && await PersonAsync(userKey) is { } person
            && await ApiUserAsync(link.ApiUserKey) is { } api
                ? ToInfo(person, api, link.Enabled)
                : null;

    public async Task<PointAndAskPersonInfo?> PreviewAsync(Guid userKey, Guid apiUserKey) =>
        await PersonAsync(userKey) is { } person
            && await StateOfAsync(person) == AskerState.NotLinked
            && await ApiUserAsync(apiUserKey) is { } api
                ? ToInfo(person, api, true)
                : null;

    public async Task<PointAndAskSaveResult> SaveAsync(Guid userKey, Guid apiUserKey, bool enabled)
    {
        await _saving.WaitAsync();
        try
        {
            if (await PersonAsync(userKey) is null)
            {
                return PointAndAskSaveResult.PersonNotFound;
            }

            if (await ApiUserAsync(apiUserKey) is null)
            {
                return PointAndAskSaveResult.ApiUserNotFound;
            }

            List<PointAndAskPerson> others = store.GetAll().Where(l => l.ApiUserKey == apiUserKey && l.UserKey != userKey).ToList();
            foreach (PointAndAskPerson other in others)
            {
                if (await PersonAsync(other.UserKey) is not null)
                {
                    return PointAndAskSaveResult.ApiUserTaken;
                }
            }

            // What is left belonged to people who are deleted.
            others.ForEach(other => store.Remove(other.UserKey));
            store.Save(new PointAndAskPerson(userKey, apiUserKey, enabled));
            return PointAndAskSaveResult.Saved;
        }
        finally
        {
            _saving.Release();
        }
    }

    // Somebody who is switched off stays so: without the link they could connect again.
    public Task<PointAndAskPerson?> DisconnectAsync(IUser user) => ChangeAsync(user.Key, async link =>
    {
        if (await StateOfAsync(user) != AskerState.Ready)
        {
            return null;
        }

        store.Remove(user.Key);
        return link;
    });

    public Task<PointAndAskPerson?> SetEnabledAsync(Guid userKey, bool enabled) => ChangeAsync(userKey, link =>
    {
        PointAndAskPerson changed = link with { Enabled = enabled };
        store.Save(changed);
        return Task.FromResult<PointAndAskPerson?>(changed);
    });

    public Task<PointAndAskPerson?> RemoveAsync(Guid userKey) => ChangeAsync(userKey, link =>
    {
        store.Remove(userKey);
        return Task.FromResult<PointAndAskPerson?>(link);
    });

    private async Task<PointAndAskPerson?> ChangeAsync(Guid userKey, Func<PointAndAskPerson, Task<PointAndAskPerson?>> change)
    {
        await _saving.WaitAsync();
        try
        {
            return store.Get(userKey) is { } link ? await change(link) : null;
        }
        finally
        {
            _saving.Release();
        }
    }

    public async Task<AskerState> StateOfAsync(IUser user)
    {
        if (!gate.IsAllowed || user.Kind != UserKind.Default)
        {
            return AskerState.NotAllowedHere;
        }

        // First, or deleting the API user would let somebody who is switched off connect again.
        PointAndAskPerson? link = store.Get(user.Key);
        if (link is { Enabled: false })
        {
            return AskerState.SwitchedOff;
        }

        if (link is null || await ApiUserAsync(link.ApiUserKey) is null)
        {
            return AskerState.NotLinked;
        }

        return user.UserState is not (UserState.Disabled or UserState.LockedOut)
            ? AskerState.Ready
            : AskerState.SwitchedOff;
    }

    public async Task<PointAndAskPersonInfo?> AskerForApiUserAsync(Guid apiUserKey)
    {
        var claims = new List<(IUser Person, bool Enabled)>();
        foreach (PointAndAskPerson link in store.GetAll().Where(l => l.ApiUserKey == apiUserKey))
        {
            if (await PersonAsync(link.UserKey) is { } person)
            {
                claims.Add((person, link.Enabled));
            }
        }

        // Two servers sharing a database could both have saved a link. Then nobody's requests are handed out.
        return claims is [var only]
            && await StateOfAsync(only.Person) == AskerState.Ready
            && await ApiUserAsync(apiUserKey) is { } api
                ? ToInfo(only.Person, api, only.Enabled)
                : null;
    }

    private async Task<IUser?> PersonAsync(Guid key) => await users.GetAsync(key) is { Kind: UserKind.Default } user ? user : null;

    private async Task<IUser?> ApiUserAsync(Guid key) => await users.GetAsync(key) is { Kind: UserKind.Api } user ? user : null;

    private static PointAndAskPersonInfo ToInfo(IUser person, IUser api, bool enabled) => new(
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
