namespace Umbraco.Mcp.PointAndAsk;

/// <summary>A person's link to the MCP user their AI tool signs in as, and whether they may use Point &amp; ask.</summary>
public sealed record PointAndAskPerson(Guid UserKey, Guid ApiUserKey, bool Enabled);

/// <summary>Who may use Point &amp; ask, with which MCP user. Says nothing about whether the users still exist.</summary>
public interface IPointAndAskPeopleStore
{
    PointAndAskPerson? Get(Guid userKey);

    IReadOnlyList<PointAndAskPerson> GetAll();

    void Save(PointAndAskPerson person);

    void Remove(Guid userKey);
}
