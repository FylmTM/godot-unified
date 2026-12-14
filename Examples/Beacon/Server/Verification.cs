using System.Diagnostics;
using Unified;
using Unified.Net;

namespace Beacon;

internal static class Verification {
    private const int Delay = 6;
    private static readonly PlayerRef Left = new(1), Right = new(2);

    internal static void Check() {
        CheckIdleDefeat();
        var rules = Rules.Standard;
        var protocol = Network.Protocol(rules);
        using var clean = Battle.Start(rules);
        using var delayed = Battle.Start(rules);
        delayed.Session.VerifyRollback = true;
        using var stream = new MemoryStream();
        var expected = new List<TickEvent<Effect>>();
        var actual = new List<TickEvent<Effect>>();
        var hashes = new ulong[rules.Duration + 1];
        var pending = new Dictionary<(int, int), Effect>();
        int cancellations = 0;
        clean.Session.Events<Effect>().Confirmed += expected.Add;
        clean.Session.Finalized += (frame, _) => hashes[frame.Tick] = StateHash.Match(frame);
        delayed.Session.Events<Effect>().Emitted += e => pending.Add((e.Tick, e.Index), e.Value);
        delayed.Session.Events<Effect>().Retracted += e => {
            Require(pending.Remove((e.Tick, e.Index), out var old) && old == e.Value);
            cancellations++;
        };
        delayed.Session.Events<Effect>().Confirmed += e => {
            Require(pending.Remove((e.Tick, e.Index), out var old) && old == e.Value);
            actual.Add(e);
        };
        delayed.Session.Finalized += (frame, _) => Require(hashes[frame.Tick] == StateHash.Match(frame));
        using (var record = new Recording<Controls>(stream, protocol)) {
            delayed.Session.Finalized += record.Append;
            for (int tick = 1; tick <= rules.Duration; tick++) {
                Drive(clean.Session, tick, 0, rules.Duration);
                Drive(delayed.Session, tick, Delay, rules.Duration);
            }
            for (int i = 1; i <= Delay; i++) {
                Drive(delayed.Session, rules.Duration + i, Delay, rules.Duration);
            }
            delayed.Session.Finalized -= record.Append;
        }
        Require(expected.SequenceEqual(actual) && pending.Count == 0);
        Require(actual.Count(n => n.Value.Kind is EffectKind.Defeat or EffectKind.Victory) == 1);
        Require(actual[^1].Value.Kind == EffectKind.Victory && clean.Verified.FinishedAt == rules.Duration);
        Require(clean.Verified.Defeated > 0 && delayed.Session.ReplayedTicks > 0 && cancellations > 0);

        stream.Position = 0;
        var replay = new Playback<Controls>(stream, protocol);
        using var played = Battle.Start(rules);
        var events = new List<TickEvent<Effect>>();
        played.Session.Events<Effect>().Confirmed += events.Add;
        while (replay.Step(played.Session)) { }
        Require(events.SequenceEqual(expected) && played.Session.Verified.Tick == rules.Duration);
        ulong trace = 0;
        foreach (var value in hashes) {
            trace = unchecked((trace ^ value) * 1099511628211UL);
        }
        Console.WriteLine($"Result at {clean.Verified.FinishedAt}, integrity {clean.Verified.Integrity}, defeated {clean.Verified.Defeated}.");
        Console.WriteLine($"Beacon {rules.Duration} ticks, {actual.Count} events, {cancellations} cancelled, " +
            $"{delayed.Session.ReplayedTicks} replayed, {stream.Length} bytes, trace={trace:x16}.");
    }

    private static void CheckIdleDefeat() {
        var rules = Rules.Standard;
        using var game = Battle.Start(rules);
        int defeats = 0;
        game.Session.Events<Effect>().Confirmed += notice => {
            if (notice.Value.Kind == EffectKind.Defeat) {
                defeats++;
            }
        };
        for (int tick = 1; tick <= rules.Duration; tick++) {
            game.Session.Submit(tick, 0, default);
            game.Session.Submit(tick, 1, default);
            Require(game.Session.Advance());
        }
        Require(defeats == 1 && game.Verified.Integrity == 0 && game.Verified.FinishedAt < rules.Duration);
    }

    private static void Drive(Session<Controls> session, int tick, int delay, int limit) {
        if (tick <= limit) {
            session.Submit(tick, 0, Controls.Companion(tick, Left));
        }
        if (tick > delay) {
            session.Submit(tick - delay, 1, Controls.Companion(tick - delay, Right));
        }
        if (tick <= limit) {
            Require(session.Advance());
        } else {
            session.Reconcile();
        }
    }

    internal static void Measure() {
        const int ticks = 1024;
        const int samples = 21;
        const int warmupMilliseconds = 1600;
        var rules = Rules.Standard with { Duration = ticks, SpawnInterval = 5, Integrity = 1000 };
        var times = new double[samples];
        long bytes = 0;
        ulong? digest = null;
        var warmup = Stopwatch.StartNew();
        int measured = 0;
        while (measured < samples) {
            bool ready = warmup.ElapsedMilliseconds >= warmupMilliseconds;
            using var game = Battle.Start(rules);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int tick = 1; tick <= ticks + Delay; tick++) {
                Drive(game.Session, tick, Delay, ticks);
            }
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (ready) {
                bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                times[measured++] = elapsed.TotalMicroseconds / ticks;
            }
            ulong current = StateHash.Match(game.Session.Verified);
            if (digest == null) {
                Console.WriteLine($"First batch {elapsed.TotalMicroseconds / ticks:F2} us/tick, {game.Session.ReplayedTicks} ticks replayed.");
                digest = current;
            }
            Require(digest == current && game.Verified.FinishedAt == ticks);
        }
        Array.Sort(times);
        int p95 = (int)Math.Ceiling(samples * 0.95) - 1;
        Console.WriteLine($"Beacon, {ticks} ticks, delay {Delay}, median {times[samples / 2]:F2} p95 {times[p95]:F2} us/tick, " +
            $"{bytes / samples} bytes/match including history growth, digest={digest:x16}.");
    }

    private static void Require(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? reason = null) {
        if (!ok) {
            throw new InvalidOperationException(reason);
        }
    }
}
