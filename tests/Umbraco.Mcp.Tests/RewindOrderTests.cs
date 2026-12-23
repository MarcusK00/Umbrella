using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Strings;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

/// <summary>
/// Writes commit one at a time, but their callbacks run whenever they like. Every order is tried here and checked
/// against what really happened to the item.
/// </summary>
public class RewindOrderTests
{
    private const string AiName = "MCP API User";
    private const string PersonName = "Anna";

    private static readonly Guid Page = Guid.NewGuid();
    private static readonly RewindCaller SessionX = new(Guid.NewGuid(), 1, Guid.NewGuid(), "claude-code");

    // Another client session of the same API user.
    private static readonly RewindCaller SessionY = SessionX with { ClientSessionId = Guid.NewGuid() };

    private static readonly ContentType PageType =
        new(new DefaultShortStringHelper(new DefaultShortStringHelperConfig()), -1) { Alias = "page" };

    public enum Who
    {
        X,
        Y,
        P,
    }

    public enum Does
    {
        // These write the item and sign it.
        New,
        Same,
        Back,

        // Announced and committed, but nothing is stored: a sibling a sort leaves where it is, a save that was cancelled.
        Nothing,

        // A media sort: the item gets a new date and keeps its writer.
        Sorted,

        // A content sort: the item moves among its siblings and is signed, which Rewind doesn't record as a write.
        ContentSorted,

        // Announced, and then the transaction is rolled back.
        RolledBack,
    }

    private sealed record Step(Who Who, Does Does);

    private enum Kind
    {
        Commit,
        Callback,
        Later,
    }

    /// <summary>Commit write number <paramref name="Value"/>, run its callback, or let that many minutes pass.</summary>
    private sealed record Event(Kind Kind, int Value);

    private sealed record Done(Who Who, Does Does, string Before, string After)
    {
        public bool Signed => Does is Does.New or Does.Same or Does.Back;

        public bool Changes => Before != After;
    }

    private static readonly Step[] Steps = Enum.GetValues<Who>()
        .SelectMany(who => Enum.GetValues<Does>()
            .Where(does => who != Who.P || does is Does.New or Does.Same or Does.Back or Does.ContentSorted)
            .Select(does => new Step(who, does)))
        .ToArray();

    [Test]
    public void No_order_of_writes_and_callbacks_loses_a_persons_edit()
    {
        var failures = new Failures();
        foreach (Step first in Steps)
        {
            foreach (Step second in Steps)
            {
                foreach (Step third in Steps)
                {
                    Step[] sequence = [first, second, third];
                    foreach (List<Event> order in Orders(sequence))
                    {
                        Check(sequence, order, existingEntry: false, forgetAt: null, failures);
                        Check(sequence, order, existingEntry: true, forgetAt: null, failures);
                    }
                }
            }
        }

        failures.Assert();
    }

    [Test]
    public void No_random_order_of_five_writes_loses_a_persons_edit()
    {
        var failures = new Failures();
        var random = new Random(20261223);
        for (var run = 0; run < 6000; run++)
        {
            Step[] sequence = Enumerable.Range(0, 5).Select(_ => Steps[random.Next(Steps.Length)]).ToArray();

            var order = new List<Event>();
            var waiting = new List<int>();
            var next = 0;
            var quiet = new List<int>();
            while (next < sequence.Length || waiting.Count > 0)
            {
                // Time passes now and then, whether or not a callback is waiting: sessions end and memory expires.
                if (order.Count > 0 && run % 3 == 0 && random.Next(8) == 0)
                {
                    order.Add(new Event(Kind.Later, random.Next(2) == 0 ? 11 : 31));
                }

                if (next < sequence.Length && (waiting.Count == 0 || random.Next(2) == 0))
                {
                    order.Add(new Event(Kind.Commit, next));
                    if (Waits(sequence[next]))
                    {
                        waiting.Add(next);
                    }

                    next++;
                }
                else
                {
                    var pick = random.Next(waiting.Count);
                    order.Add(new Event(Kind.Callback, waiting[pick]));
                    waiting.RemoveAt(pick);
                }

                if (waiting.Count == 0)
                {
                    quiet.Add(order.Count);
                }
            }

            // Every other run restarts at a moment when no callback is waiting.
            int? forgetAt = run % 2 == 0 && quiet.Count > 0 ? quiet[random.Next(quiet.Count)] : null;
            Check(sequence, order, existingEntry: random.Next(2) == 0, forgetAt, failures);
        }

        failures.Assert();
    }

    // Persons are not recorded, and a transaction that is rolled back calls nothing back.
    private static bool Waits(Step step) => step.Who != Who.P && step.Does != Does.RolledBack;

    // Every order of commits and callbacks: the writes commit in turn, a callback any time after its own commit.
    private static IEnumerable<List<Event>> Orders(Step[] sequence)
    {
        IEnumerable<List<Event>> From(List<Event> order, int next, List<int> waiting)
        {
            if (next == sequence.Length && waiting.Count == 0)
            {
                yield return order;
                yield break;
            }

            if (next < sequence.Length)
            {
                List<int> still = Waits(sequence[next]) ? [.. waiting, next] : waiting;
                foreach (List<Event> done in From([.. order, new Event(Kind.Commit, next)], next + 1, still))
                {
                    yield return done;
                }
            }

            foreach (var write in waiting)
            {
                foreach (List<Event> done in From(
                    [.. order, new Event(Kind.Callback, write)], next, waiting.Where(w => w != write).ToList()))
                {
                    yield return done;
                }
            }
        }

        return From([], 0, []);
    }

    private static void Check(Step[] sequence, List<Event> order, bool existingEntry, int? forgetAt, Failures failures)
    {
        var repository = new FakeRewindRepository();
        var content = new FakeRewindContentAccess();
        var scope = new FakeRewindScope();
        var callers = new FakeRewindCallerProvider();
        var clock = new FakeClock();
        RewindRecorder NewRecorder() => new(
            repository, content, scope, callers, Options.Create(new RewindOptions()), clock,
            NullLogger<RewindRecorder>.Instance);
        var recorder = NewRecorder();

        var title = "s0";
        var writer = AiName;
        var date = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        content.Items[(RewindItemType.Document, Page)] = Current(title, writer);
        var states = 0;

        // Announces the write, does to a real entity what Umbraco's repository does, and ends the transaction.
        Action Write(Who who, Does does, Func<string, string> to, out Done done)
        {
            var before = title;
            var instance = new Content("Page", -1, PageType)
            {
                Key = Page,
                Name = before,
                WriterId = Id(writer),
                UpdateDate = date,
                SortOrder = 1,
            };
            instance.ResetDirtyProperties(false);
            callers.Caller = who switch { Who.X => SessionX, Who.Y => SessionY, _ => null };
            if (who != Who.P)
            {
                recorder.Touching(RewindItemType.Document, [Page], [], stored: Stored(instance));
            }

            if (does is Does.Nothing or Does.RolledBack)
            {
                done = new Done(who, does, before, before);
            }
            else
            {
                if (does == Does.Sorted)
                {
                    instance.SortOrder++;
                }
                else
                {
                    title = to(before);
                    writer = who == Who.P ? PersonName : AiName;
                    instance.Name = title;
                    instance.WriterId = Id(writer);
                    if (does == Does.ContentSorted)
                    {
                        instance.SortOrder++;
                    }
                }

                date = date.AddSeconds(1);
                instance.UpdateDate = date;
                instance.ResetDirtyProperties();
                content.Items[(RewindItemType.Document, Page)] = Current(title, writer);
                done = new Done(who, does, before, title);
            }

            if (does == Does.RolledBack)
            {
                scope.RollBack();
                return () => { };
            }

            return scope.Detach();
        }

        if (existingEntry)
        {
            Write(Who.X, Does.New, _ => $"s{++states}", out _)();
        }

        RewindSession? Latest() => repository.Sessions.Values
            .Where(s => s.ClientSessionId == SessionX.ClientSessionId)
            .MaxBy(s => s.LastChange);
        Guid? earlier = Latest()?.Id;

        var original = title;
        var writes = new List<Done>();
        var callbacks = new Dictionary<int, Action>();
        var positions = new Dictionary<(Kind, int), int>();
        // The session each of X's writes is recorded in: the one that is going at its callback, else the next to start.
        var sessionOf = new Dictionary<int, Guid>();
        var unsaved = new List<int>();
        for (var at = 0; at < order.Count; at++)
        {
            Event next = order[at];
            if (next.Kind == Kind.Later)
            {
                clock.Now = clock.Now.AddMinutes(next.Value);
            }
            else
            {
                positions[(next.Kind, next.Value)] = at;
                if (next.Kind == Kind.Callback)
                {
                    // The callback's own request is the caller's; who is signed in does not matter to it.
                    callbacks[next.Value]();
                    if (sequence[next.Value].Who == Who.X)
                    {
                        unsaved.Add(next.Value);
                        if (Latest() is { } session && clock.Now.UtcDateTime - session.LastChange <= TimeSpan.FromMinutes(30))
                        {
                            foreach (var write in unsaved)
                            {
                                sessionOf[write] = session.Id;
                            }

                            unsaved.Clear();
                        }
                    }
                }
                else
                {
                    Step step = sequence[next.Value];
                    callbacks[next.Value] = Write(
                        step.Who,
                        step.Does,
                        now => step.Does switch
                        {
                            Does.New => $"s{++states}",
                            Does.Same or Does.ContentSorted => now,
                            _ => original,
                        },
                        out Done done);
                    writes.Add(done);
                }
            }

            if (forgetAt == at + 1)
            {
                recorder = NewRecorder();
            }
        }

        string Describe() =>
            $"{(existingEntry ? "with entry" : "no entry")}; "
            + string.Join(" ", writes.Select((w, i) => $"{i + 1}:{w.Who}.{w.Does} {w.Before}>{w.After}"))
            + " | " + string.Join(" ", order.Select(e => e.Kind switch
            {
                Kind.Commit => $"commit{e.Value + 1}",
                Kind.Callback => $"back{e.Value + 1}",
                _ => $"+{e.Value}min",
            }))
            + (forgetAt is null ? string.Empty : $" | restart after event {forgetAt}");

        var final = title;
        var finalFingerprint = Current(final, AiName).State.Fingerprint();
        RewindChange[] entries = repository.Changes.Values
            .Where(c => repository.Sessions[c.SessionId].ClientSessionId == SessionX.ClientSessionId)
            .ToArray();

        static string? Snapshot(RewindChange entry) =>
            entry.Snapshot is null ? null : RewindState.FromJson(entry.Snapshot)!.Values.Single().Draft;

        string Show(RewindChange? entry) => entry is null
            ? "none"
            : $"snapshot={Snapshot(entry)} flag={entry.EditedInBetweenBy ?? "-"} matches={entry.Fingerprint == finalFingerprint}";

        // A write that wrote nothing never makes an entry, a flag or a snapshot by itself.
        if (writes.Where(w => w.Who == Who.X).All(w => !w.Signed))
        {
            var untouched = existingEntry
                ? entries is [{ EditedInBetweenBy: null } only]
                    && Snapshot(only) == "s0"
                    && only.Fingerprint == Current(original, AiName).State.Fingerprint()
                : entries.Length == 0;
            if (!untouched)
            {
                failures.Add("wrote nothing", $"{Describe()}\n      entries: {string.Join("; ", entries.Select(Show))}");
            }
        }

        // The rules hold for each of the session's entries, with the writes recorded in it.
        var ids = entries.Select(e => e.SessionId)
            .Concat(sessionOf.Values)
            .Concat(earlier is { } first ? [first] : [])
            .Distinct()
            .ToList();
        foreach (Guid id in ids)
        {
            RewindChange? entry = entries.SingleOrDefault(e => e.SessionId == id);
            var before = id == earlier;
            var mine = Enumerable.Range(0, writes.Count)
                .Where(i => writes[i].Who == Who.X && sessionOf.GetValueOrDefault(i) == id)
                .ToList();
            CheckEntry(entry, before, mine);
        }

        // Writes recorded in no session made no entry: there is nothing to check for them but that they changed nothing.
        foreach (var i in Enumerable.Range(0, writes.Count).Where(i => writes[i].Who == Who.X && writes[i].Changes))
        {
            if (!sessionOf.ContainsKey(i) && final != writes[i].Before)
            {
                failures.Add("snapshot", $"{Describe()}\n      write {i + 1} changed something and is in no session");
            }
        }

        // No false flag.
        if (sequence.All(s => s.Who == Who.X))
        {
            if (entries.Any(e => e.EditedInBetweenBy is not null))
            {
                failures.Add("false flag", $"{Describe()}\n      only X wrote: {string.Join("; ", entries.Select(Show))}");
            }

            var last = writes.FindLastIndex(w => w.Changes);
            RewindChange? latest = last >= 0 && sessionOf.TryGetValue(last, out Guid its)
                ? entries.SingleOrDefault(e => e.SessionId == its)
                : null;
            if (latest is null ? final != original : latest.Fingerprint != finalFingerprint)
            {
                failures.Add(
                    "false flag",
                    $"{Describe()}\n      only X wrote, so its last change should match the item: {Show(latest)}, final={final}");
            }
        }

        void CheckEntry(RewindChange? entry, bool fromBefore, List<int> mine)
        {
            var found = $"entry: {Show(entry)}, final={final}";

            void Fail(string rule, string expected) => failures.Add(rule, $"{Describe()}\n      {found}; {expected}");

            // Right snapshot. The writes are numbered from 0, and -1 is the write before them all, of the earlier entry.
            var changing = mine.Where(i => writes[i].Changes).Cast<int?>().FirstOrDefault();
            int? from = fromBefore ? -1 : changing;
            var expected = fromBefore ? "s0" : changing is { } c ? writes[c].Before : null;
            var snapshot = entry is null ? null : Snapshot(entry);

            // A save that wrote but changed nothing, with a person's save right after it and before its callback, looks
            // exactly like a save that changed something the person then changed again.
            bool LooksChanged(int i) =>
                writes[i].Signed
                && !writes[i].Changes
                && i + 1 < writes.Count
                && writes[i + 1].Who == Who.P
                && positions[(Kind.Commit, i + 1)] < positions[(Kind.Callback, i)];

            var guessed = !fromBefore
                && entry is not null
                && snapshot != expected
                && mine.Where(i => changing is null || i < changing).Any(i => LooksChanged(i) && writes[i].Before == snapshot);

            if (entry is not null && snapshot != expected && !(guessed && entry.EditedInBetweenBy is not null))
            {
                Fail("snapshot", $"snapshot should be {expected ?? "none (no entry)"}");
            }

            if (entry is null && expected is not null && final != expected)
            {
                Fail("snapshot", $"there should be an entry with snapshot {expected}");
            }

            // Nothing lost silently: an entry without a flag that still matches the item, so that undo goes ahead quietly.
            if (entry is not { EditedInBetweenBy: null } || entry.Fingerprint != finalFingerprint || from is not { } start)
            {
                return;
            }

            // Where the item was before persons started changing it, and the write that did, while it has not been put
            // back there.
            string? untouched = null;
            var since = 0;
            var builtOn = false;
            var restarted = false;

            // A restart forgets who was there. If the item was then exactly as the entry could describe it, nothing is
            // left to tell that persons had been.
            void Restart(int at)
            {
                if (!restarted && forgetAt is { } restart && restart <= at)
                {
                    restarted = true;
                    if (AsSeen(StateAfter(restart - 1), restart))
                    {
                        untouched = null;
                    }
                }
            }

            for (var i = start + 1; i < writes.Count; i++)
            {
                Restart(positions[(Kind.Commit, i)]);
                Done write = writes[i];
                if (!write.Changes)
                {
                    continue;
                }

                if (write.Who == Who.P && untouched is null)
                {
                    untouched = write.Before;
                    since = i;
                }

                if (write.After == untouched || write.After == expected)
                {
                    untouched = null;
                }
                else if (mine.Contains(i) && untouched is not null)
                {
                    // The session built on what a person had done.
                    builtOn = true;
                }
            }

            Restart(order.Count);
            if (builtOn || (untouched is not null && !AsSeenBefore(since)))
            {
                Fail("lost", "a person's edit would be undone without a warning");
            }

            // Whether the entry's fingerprint is of that state at that moment, with every change of the session's
            // recorded by then. The fingerprint is what the last callback read that set it: one of a change, or a later
            // one while some write was still waiting since a change was recorded.
            bool AsSeen(string state, int moment)
            {
                var changes = mine.Where(i => writes[i].Changes && positions[(Kind.Commit, i)] < moment).ToList();
                if (changes.Any(i => positions[(Kind.Callback, i)] > moment))
                {
                    return false;
                }

                int? set = null;
                var open = false;
                var waiting = 0;
                for (var at = 0; at < moment && at < order.Count; at++)
                {
                    Event e = order[at];
                    if (e.Kind == Kind.Commit)
                    {
                        waiting += Waits(sequence[e.Value]) ? 1 : 0;
                    }
                    else if (e.Kind == Kind.Callback)
                    {
                        waiting--;
                        open |= changes.Contains(e.Value);
                        // A write that stored nothing reads the item too, but never sets the fingerprint.
                        if (mine.Contains(e.Value) && writes[e.Value].Signed && open)
                        {
                            set = at;
                        }

                        open &= waiting > 0;
                    }
                }

                return state == (set is { } read ? StateAfter(read) : fromBefore ? original : null);
            }

            // Nothing of a person's is in the item when it is as the session saw it before they came, and the session has
            // changed nothing since.
            bool AsSeenBefore(int person)
            {
                var changedSince = mine.Any(i => i > person && writes[i].Changes);

                return !changedSince && AsSeen(final, positions[(Kind.Commit, person)]);
            }

            // The item's state once everything up to that event has happened.
            string StateAfter(int at)
            {
                var written = order.Take(at + 1).Count(e => e.Kind == Kind.Commit);
                return written == 0 ? original : writes[written - 1].After;
            }
        }
    }

    // What the notification handlers pass along: asked after the commit whether anything was written to the item.
    private static Dictionary<Guid, Func<bool>> Stored(IContentBase item) => new() { [item.Key] = RewindStored.Check(item) };

    private static int Id(string writer) => writer == AiName ? 1 : 2;

    private static RewindCurrent Current(string title, string writer) =>
        new(
            new RewindState(
                "Page",
                new Dictionary<string, string>(),
                false,
                null,
                new Dictionary<string, string>(),
                false,
                null,
                null,
                false,
                [new RewindValue("title", null, null, "string", title, null)]),
            "Page",
            writer == AiName ? 1 : -1,
            writer,
            1);

    private sealed class Failures
    {
        private readonly Dictionary<string, List<string>> _byRule = new();

        public void Add(string rule, string message)
        {
            if (!_byRule.TryGetValue(rule, out List<string>? messages))
            {
                _byRule[rule] = messages = new List<string>();
            }

            messages.Add(message);
        }

        // The shortest few of each rule, as they are the easiest to read.
        public void Assert()
        {
            if (_byRule.Count > 0)
            {
                NUnit.Framework.Assert.Fail(string.Join("\n", _byRule.Select(rule =>
                    $"{rule.Key}: {rule.Value.Count} runs\n    "
                    + string.Join("\n    ", rule.Value.OrderBy(m => m.Length).Take(6)))));
            }
        }
    }
}
