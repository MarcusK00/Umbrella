namespace Umbraco.Mcp.Marking;

/// <summary>A person's link to the MCP user their AI tool signs in as, and whether they may mark.</summary>
public sealed record MarkingPerson(Guid UserKey, Guid ApiUserKey, bool Enabled);

/// <summary>Who may mark, with which MCP user. Says nothing about whether the users still exist.</summary>
public interface IMarkingPeopleStore
{
    MarkingPerson? Get(Guid userKey);

    IReadOnlyList<MarkingPerson> GetAll();

    void Save(MarkingPerson person);

    void Remove(Guid userKey);
}
