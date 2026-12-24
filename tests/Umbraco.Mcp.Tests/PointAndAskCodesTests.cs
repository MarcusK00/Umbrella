using NUnit.Framework;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class PointAndAskCodesTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid Mcp = Guid.Parse("11111111-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid OtherMcp = Guid.Parse("22222222-aaaa-4c28-8e5a-71f2c6b4d093");

    private FakeClock _clock = null!;
    private PointAndAskCodes _codes = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeClock();
        _codes = new PointAndAskCodes(_clock);
    }

    [Test]
    public void A_code_is_six_characters_without_look_alikes()
    {
        PointAndAskCode code = _codes.GetOrCreate(Anna);

        Assert.That(code.Code, Does.Match("^[ACDEFGHJKMNPQRTUVWXY234679]{3}-[ACDEFGHJKMNPQRTUVWXY234679]{3}$"));
        Assert.That(code.ExpiresAt, Is.EqualTo(_clock.Now.AddMinutes(10)));
    }

    [Test]
    public void Asking_again_gives_the_same_code_until_it_expires()
    {
        PointAndAskCode first = _codes.GetOrCreate(Anna);

        _clock.Now += TimeSpan.FromMinutes(9);
        Assert.That(_codes.GetOrCreate(Anna), Is.EqualTo(first));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.That(_codes.GetOrCreate(Anna).Code, Is.Not.EqualTo(first.Code));
    }

    [Test]
    public void Looking_up_a_code_makes_none_and_forgets_a_used_one()
    {
        Assert.That(_codes.Get(Anna), Is.Null);

        PointAndAskCode code = _codes.GetOrCreate(Anna);
        Assert.That(_codes.Get(Anna), Is.EqualTo(code));
        Assert.That(_codes.Get(Bo), Is.Null);

        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.That(_codes.Get(Anna), Is.Null);

        _codes.Take(_codes.GetOrCreate(Anna).Code, Anna);
        Assert.That(_codes.Get(Anna), Is.Null);
    }

    [Test]
    public void Each_person_has_their_own_code()
    {
        string annas = _codes.GetOrCreate(Anna).Code;
        string bos = _codes.GetOrCreate(Bo).Code;

        Assert.That((Find(Mcp, annas), Find(Mcp, bos)), Is.EqualTo(((PointAndAskCodeResult.Found, Anna), (PointAndAskCodeResult.Found, Bo))));
    }

    [Test]
    public void A_code_is_found_however_it_is_typed()
    {
        string code = _codes.GetOrCreate(Anna).Code;

        foreach (string typed in new[] { code.ToLowerInvariant(), $"  {code} ", code.Replace("-", ""), code.Replace("-", " ") })
        {
            Assert.That(Find(Mcp, typed), Is.EqualTo((PointAndAskCodeResult.Found, Anna)), typed);
        }
    }

    [Test]
    public void An_expired_code_is_unknown_and_cannot_be_taken()
    {
        string code = _codes.GetOrCreate(Anna).Code;
        _clock.Now += TimeSpan.FromMinutes(10);

        Assert.That(_codes.Take(code, Anna), Is.False);
        Assert.That(Find(Mcp, code).Result, Is.EqualTo(PointAndAskCodeResult.Unknown));
    }

    [Test]
    public async Task A_code_can_be_taken_once()
    {
        string code = _codes.GetOrCreate(Anna).Code;

        bool[] taken = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => _codes.Take(code, Anna))));

        Assert.That(taken.Count(t => t), Is.EqualTo(1));
        Assert.That(Find(Mcp, code).Result, Is.EqualTo(PointAndAskCodeResult.Unknown));
    }

    [Test]
    public void A_code_cannot_be_taken_for_somebody_else()
    {
        string code = _codes.GetOrCreate(Anna).Code;

        Assert.That(_codes.Take(code, Bo), Is.False);
        Assert.That(_codes.Take(code, Anna), Is.True);
    }

    [Test]
    public void Five_wrong_codes_block_that_api_user_only()
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.That(Find(Mcp, "nope").Result, Is.EqualTo(PointAndAskCodeResult.Unknown));
            _clock.Now += TimeSpan.FromMinutes(1);
        }

        string code = _codes.GetOrCreate(Anna).Code;
        Assert.That(Find(Mcp, code).Result, Is.EqualTo(PointAndAskCodeResult.Blocked));
        Assert.That(Find(OtherMcp, code).Result, Is.EqualTo(PointAndAskCodeResult.Found));

        _clock.Now += TimeSpan.FromMinutes(5);
        Assert.That(Find(Mcp, code).Result, Is.EqualTo(PointAndAskCodeResult.Found));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("---")]
    public void An_empty_code_is_unknown(string? code)
    {
        _codes.GetOrCreate(Anna);

        Assert.That(Find(Mcp, code), Is.EqualTo((PointAndAskCodeResult.Unknown, Guid.Empty)));
    }

    private (PointAndAskCodeResult Result, Guid Person) Find(Guid apiUser, string? code) =>
        (_codes.Find(apiUser, code, out Guid person), person);
}
