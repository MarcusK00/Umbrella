using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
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

    public enum Who
    {
        X,
        Y,
        P,
    }

    public enum Does
    {
        New,
        Same,
        Back,
    }

    private sealed record Step(Who Who, Does Does);

    /// <summary>Commit number <paramref name="Write"/>, or run its callback.</summary>
    private sealed record Event(bool Callback, int Write);

    private sealed record Done(Who Who, string Before, string After);

    [Test]
    public void No_order_of_writes_and_callbacks_loses_a_persons_edit()
    {
        var failures = new Failures();
        Step[] steps = Enum.GetValues<Who>()
            .SelectMany(who => Enum.GetValues<Does>().Select(does => new Step(who, does)))
            .ToArray();

        foreach (Step first in steps)
        {
            foreach (Step second in steps)
            {
                foreach (Step third in steps)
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
        for (var run = 0; run < 4000; run++)
        {
            Step[] sequence = Enumerable.Range(0, 5)
                .Select(_ => new Step((Who)random.Next(3), (Does)random.Next(3)))
                .ToArray();

            var order = new List<Event>();
            var waiting = new List<int>();
            var next = 0;
            var quiet = new List<int>();
            while (next < sequence.Length || waiting.Count > 0)
            {
                if (next < sequence.Length && (waiting.Count == 0 || random.Next(2) == 0))
                {
                    order.Add(new Event(false, next));
                    if (sequence[next].Who != Who.P)
                    {
                        waiting.Add(next);
                    }

                    next++;
                }
                else
                {
                    var pick = random.Next(waiting.Count);
                    order.Add(new Event(true, waiting[pick]));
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
                List<int> still = sequence[next].Who == Who.P ? waiting : [.. waiting, next];
                foreach (List<Event> done in From([.. order, new Event(false, next)], next + 1, still))
                {
                    yield return done;
                }
            }

            foreach (var write in waiting)
            {
                foreach (List<Event> done in From(
                    [.. order, new Event(true, write)], next, waiting.Where(w => w != write).ToList()))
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
        content.Items[(RewindItemType.Document, Page)] = Current(title, AiName);
        var states = 0;

        Action Write(Who who, Func<string, string> to, out Done done)
        {
            callers.Caller = who switch { Who.X => SessionX, Who.Y => SessionY, _ => null };
            if (who != Who.P)
            {
                recorder.Touching(RewindItemType.Document, [Page], []);
            }

            var before = title;
            title = to(before);
            content.Items[(RewindItemType.Document, Page)] = Current(title, who == Who.P ? PersonName : AiName);
            done = new Done(who, before, title);
            return scope.Detach();
        }

        if (existingEntry)
        {
            callers.Caller = SessionX;
            Write(Who.X, _ => $"s{++states}", out _)();
        }

        var original = title;
        var writes = new List<Done>();
        var callbacks = new Dictionary<int, Action>();
        var positions = new Dictionary<(bool, int), int>();
        for (var at = 0; at < order.Count; at++)
        {
            Event next = order[at];
            positions[(next.Callback, next.Write)] = at;
            if (next.Callback)
            {
                // The callback's own request is the caller's; who is signed in does not matter to it.
                callbacks[next.Write]();
            }
            else
            {
                Step step = sequence[next.Write];
                callbacks[next.Write] = Write(
                    step.Who,
                    now => step.Does switch { Does.New => $"s{++states}", Does.Same => now, _ => original },
                    out Done done);
                writes.Add(done);
            }

            if (forgetAt == at + 1)
            {
                recorder = NewRecorder();
            }
        }

        string Describe() =>
            $"{(existingEntry ? "with entry" : "no entry")}; "
            + string.Join(" ", writes.Select((w, i) => $"{i + 1}:{w.Who} {w.Before}>{w.After}"))
            + " | " + string.Join(" ", order.Select(e => $"{(e.Callback ? "back" : "commit")}{e.Write + 1}"))
            + (forgetAt is null ? string.Empty : $" | restart after event {forgetAt}");

        RewindChange? entry = repository.Changes.Values.SingleOrDefault(
            c => repository.Sessions[c.SessionId].ClientSessionId == SessionX.ClientSessionId);
        var final = title;
        var matches = entry?.Fingerprint == Current(final, AiName).State.Fingerprint();
        var snapshot = entry?.Snapshot is null ? null : RewindState.FromJson(entry.Snapshot)!.Values.Single().Draft;
        var flag = entry?.EditedInBetweenBy;
        var found = $"entry: {(entry is null ? "none" : $"snapshot={snapshot} flag={flag ?? "-"} matches={matches}")}, final={final}";

        void Fail(string rule, string expected) => failures.Add(rule, $"{Describe()}\n      {found}; {expected}");

        // Right snapshot. The writes are numbered from 0, and -1 is the write before them all, of the existing entry.
        var changing = Enumerable.Range(0, writes.Count)
            .Where(i => writes[i].Who == Who.X && writes[i].Before != writes[i].After)
            .Cast<int?>()
            .FirstOrDefault();
        int? from = existingEntry ? -1 : changing;
        var expected = existingEntry ? "s0" : changing is { } c ? writes[c].Before : null;

        // A save that changed nothing, with a person's save right after it and before its callback, looks exactly like a
        // save that changed something the person then changed again.
        bool LooksChanged(int i) =>
            writes[i].Who == Who.X
            && writes[i].Before == writes[i].After
            && i + 1 < writes.Count
            && writes[i + 1].Who == Who.P
            && positions[(false, i + 1)] < positions[(true, i)];

        var guessed = !existingEntry
            && entry is not null
            && snapshot != expected
            && Enumerable.Range(0, changing ?? writes.Count).Any(i => LooksChanged(i) && writes[i].Before == snapshot);

        if (entry is not null && snapshot != expected && !(guessed && flag is not null))
        {
            Fail("snapshot", $"snapshot should be {expected ?? "none (no entry)"}");
        }

        if (entry is null && expected is not null && final != expected)
        {
            Fail("snapshot", $"there should be an entry with snapshot {expected}");
        }

        // Nothing lost silently: an entry without a flag that still matches the item, so that undo goes ahead quietly.
        if (entry is not null && flag is null && matches && from is { } start)
        {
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
                Restart(positions[(false, i)]);
                Done write = writes[i];
                if (write.Before == write.After)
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
                else if (write.Who == Who.X && untouched is not null)
                {
                    // The session built on what a person had done.
                    builtOn = true;
                }
            }

            // Whether the entry's fingerprint can have been of that state at that moment, with every change of the
            // session's recorded by then.
            bool AsSeen(string state, int moment)
            {
                var changes = Enumerable.Range(0, writes.Count)
                    .Where(i => writes[i].Who == Who.X && writes[i].Before != writes[i].After
                        && positions[(false, i)] < moment)
                    .ToList();
                if (changes.Any(i => positions[(true, i)] > moment))
                {
                    return false;
                }

                // Read by the callback of the last change, or by a later one. With no change, the entry's own or what any
                // callback read.
                var from = changes.Count == 0 ? 0 : changes.Max(i => positions[(true, i)]);
                var seen = order
                    .Select((e, at) => (e, at))
                    .Where(x => x.e.Callback && writes[x.e.Write].Who == Who.X && x.at >= from && x.at < moment)
                    .Select(x => StateAfter(x.at));

                return seen.Contains(state) || (changes.Count == 0 && state == original);
            }

            // Nothing of a person's is in the item when it is as the session saw it before they came, and the session has
            // changed nothing since.
            bool AsSeenBefore(int person)
            {
                var came = positions[(false, person)];
                var changedSince = Enumerable.Range(person, writes.Count - person)
                    .Any(i => writes[i].Who == Who.X && writes[i].Before != writes[i].After);

                return !changedSince && AsSeen(final, came);
            }

            // The item's state once everything up to that event has happened.
            string StateAfter(int at)
            {
                var written = order.Take(at + 1).Count(e => !e.Callback);
                return written == 0 ? original : writes[written - 1].After;
            }

            Restart(order.Count);
            if (builtOn || (untouched is not null && !AsSeenBefore(since)))
            {
                Fail("lost", "a person's edit would be undone without a warning");
            }
        }

        // No false flag.
        if (sequence.All(s => s.Who == Who.X))
        {
            if (flag is not null)
            {
                Fail("false flag", "only X wrote");
            }

            if (entry is null ? final != original : !matches)
            {
                Fail("false flag", "only X wrote, so the entry should be there and match the item");
            }
        }
    }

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
