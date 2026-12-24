namespace Umbraco.Mcp.UmbrellaAi;

/// <summary>A person's link to the MCP user their AI tool signs in as, and whether they may use Umbrella AI.</summary>
public sealed record UmbrellaAiPerson(Guid UserKey, Guid ApiUserKey, bool Enabled);

/// <summary>Who may use Umbrella AI, with which MCP user. Says nothing about whether the users still exist.</summary>
public interface IUmbrellaAiPeopleStore
{
    UmbrellaAiPerson? Get(Guid userKey);

    IReadOnlyList<UmbrellaAiPerson> GetAll();

    void Save(UmbrellaAiPerson person);

    void Remove(Guid userKey);
}
