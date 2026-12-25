using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindCallerProviderTests
{
    private static readonly Guid UserKey = Guid.NewGuid();
    private static readonly Guid ClientSession = Guid.NewGuid();
    private const int UserId = 7;

    private static IUser User(UserKind kind) =>
        Stub.Create<IUser>(new() { [nameof(IUser.Kind)] = kind, [nameof(IUser.Key)] = UserKey, [nameof(IUser.Id)] = UserId });

    private static RewindCallerProvider Provider(
        IUser? current,
        bool connected = false,
        string? session = null,
        string? client = null,
        IUser? writer = null)
    {
        var http = new DefaultHttpContext();
        if (session is not null)
        {
            http.Request.Headers["X-Umbrella-Session"] = session;
        }

        if (client is not null)
        {
            http.Request.Headers["X-Umbrella-Client"] = client;
        }

        var connections = new FakeConnectionStore();
        if (connected)
        {
            connections.Record(UserKey, DateTimeOffset.UtcNow);
        }

        return new RewindCallerProvider(
            new FakeBackOfficeSecurityAccessor(current),
            new HttpContextAccessor { HttpContext = http },
            connections,
            Stub.Create<IUserService>(new() { [nameof(IUserService.GetUserById)] = writer }),
            NullLogger<RewindCallerProvider>.Instance);
    }

    [Test]
    public void API_user_that_has_connected_is_recorded()
    {
        var caller = Provider(User(UserKind.Api), connected: true, client: "  claude-code  ").Current();

        Assert.That(caller, Is.EqualTo(new RewindCaller(UserKey, UserId, null, "claude-code")));
    }

    [Test]
    public void API_user_without_a_connection_is_recorded_when_it_sends_a_session()
    {
        var caller = Provider(User(UserKind.Api), session: ClientSession.ToString()).Current();

        Assert.That(caller, Is.EqualTo(new RewindCaller(UserKey, UserId, ClientSession, null)));
    }

    [Test]
    public void API_user_with_neither_is_not_recorded()
    {
        Assert.That(Provider(User(UserKind.Api)).Current(), Is.Null);
    }

    [Test]
    public void A_person_is_not_recorded_even_with_the_header()
    {
        var provider = Provider(User(UserKind.Default), connected: true, session: ClientSession.ToString());

        Assert.That(provider.Current(), Is.Null);
        Assert.That(provider.HasCurrentUser, Is.True);
    }

    [Test]
    public void A_header_that_is_not_a_GUID_is_left_out()
    {
        var caller = Provider(User(UserKind.Api), connected: true, session: "abc").Current();

        Assert.That(caller!.ClientSessionId, Is.Null);
        Assert.That(Provider(User(UserKind.Api), session: "abc").Current(), Is.Null);
    }

    [Test]
    public void A_long_client_name_is_cut_to_50_characters()
    {
        var caller = Provider(User(UserKind.Api), connected: true, client: new string('a', 80)).Current();

        Assert.That(caller!.ClientName, Is.EqualTo(new string('a', 50)));
    }

    [Test]
    public void Without_a_user_nobody_is_calling()
    {
        var provider = Provider(current: null);

        Assert.That(provider.HasCurrentUser, Is.False);
        Assert.That(provider.Current(), Is.Null);
    }

    [Test]
    public void FromWriter_gives_a_connected_API_user()
    {
        var caller = Provider(current: null, connected: true, writer: User(UserKind.Api)).FromWriter(UserId);

        Assert.That(caller, Is.EqualTo(new RewindCaller(UserKey, UserId, null, null)));
    }

    [Test]
    public void FromWriter_for_a_person_gives_null()
    {
        Assert.That(Provider(current: null, connected: true, writer: User(UserKind.Default)).FromWriter(-1), Is.Null);
    }
}
