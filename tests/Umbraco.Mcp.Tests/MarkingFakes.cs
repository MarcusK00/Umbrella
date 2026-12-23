using System.Reflection;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Tests;

internal sealed class FakeMarkingGate(bool allowed = true) : IMarkingGate
{
    public bool IsAllowed { get; set; } = allowed;
}

/// <summary>An IUserService that only finds users by key.</summary>
internal class FakeUsers : DispatchProxy
{
    private readonly Dictionary<Guid, IUser> _users = new();

    public static IUserService Of(params IUser[] users)
    {
        IUserService service = Create<IUserService, FakeUsers>();
        foreach (IUser user in users)
        {
            ((FakeUsers)(object)service)._users[user.Key] = user;
        }

        return service;
    }

    public static void Delete(IUserService service, Guid key) => ((FakeUsers)(object)service)._users.Remove(key);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod!.Name == nameof(IUserService.GetAsync) && args![0] is Guid key
            ? Task.FromResult(_users.GetValueOrDefault(key))
            : throw new NotSupportedException($"FakeUsers has no answer for {targetMethod.Name}.");
}

internal static class MarkingUsers
{
    public static IUser Person(
        Guid key,
        string name,
        UserState state = UserState.Active,
        string group = "editor",
        string[]? sections = null,
        string[]? permissions = null) => User(key, name, UserKind.Default, state, group, sections, permissions);

    public static IUser Api(
        Guid key,
        string name,
        string group = "ai",
        string[]? sections = null,
        string[]? permissions = null) => User(key, name, UserKind.Api, UserState.Active, group, sections, permissions);

    private static IUser User(
        Guid key, string name, UserKind kind, UserState state, string group, string[]? sections, string[]? permissions) =>
        Stub.Create<IUser>(new()
        {
            [nameof(IUser.Key)] = key,
            [nameof(IUser.Name)] = name,
            [nameof(IUser.Username)] = name,
            [nameof(IUser.Kind)] = kind,
            [nameof(IUser.UserState)] = state,
            [nameof(IUser.AllowedSections)] = sections ?? ["content"],
            [nameof(IUser.Groups)] = new[]
            {
                Stub.Create<IReadOnlyUserGroup>(new()
                {
                    [nameof(IReadOnlyUserGroup.Alias)] = group,
                    [nameof(IReadOnlyUserGroup.Name)] = group,
                    [nameof(IReadOnlyUserGroup.Permissions)] =
                        (ISet<string>)new HashSet<string>(permissions ?? ["Umb.Document.Read"]),
                }),
            },
        });
}

internal sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
