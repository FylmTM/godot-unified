using System.Diagnostics;
using Unified;
using Unified.Net;
using Unified.Testing;
using static Unified.Tests.Assertions;

namespace Toy;

[GameInput]
internal readonly partial record struct Stroll([InputRange(-1, 1)] sbyte Step, [OneShot] bool Shout = false);

// The scenario harness on a small drop-in game, and a room that keeps playing past a late player.
internal static class ScenarioChecks {
    private struct Walker {
        public int X;
        public int Shouts;
    }

    private struct Yard {
        public Members<Walker> Walkers;
        public int Shouts;
    }

    private readonly record struct Shouted(PlayerRef Player, int X);

    private const int Hz = 60;
    private static readonly Protocol<Stroll> Rules = new("Toy yard", "1", Hz, 4);
    private static int _outside;

    internal static void Run() {
        var yard = new Scenario<Yard, Stroll>(() => Start(Update), Rules, Play) { Ticks = 180 };
        var rollback = yard.Rollback();
        Check(rollback.Replayed > 0);
        var online = yard.Online(2);
        Check(online.Joins == 2);
        var churn = yard.Churn(2);
        Check(churn.Leaves >= 1 && churn.Joins >= 4);
        var late = yard.LateJoin(2, at: 90);
        Check(late.Joins == 3 && late.Stall < TimeSpan.FromMilliseconds(400));

        string path = Path.Combine(Path.GetTempPath(), $"unified-yard-{Guid.NewGuid():n}.replay");
        try {
            Check(yard.Replay(path).Name == "Replay recorded");
            Check(yard.Replay(path).Digest == rollback.Digest);
            var changed = new Scenario<Yard, Stroll>(() => Start(Faster), Rules, Play) { Ticks = 180 };
            Throws<ScenarioException>(() => changed.Replay(path));
        } finally {
            File.Delete(path);
        }

        var leaky = new Scenario<Yard, Stroll>(() => Start(Leaky), Rules, Play) { Ticks = 60 };
        Throws<ScenarioException>(() => leaky.Rollback());
        LatePlayer();
    }

    private static Match<Yard, Stroll> Start(Action<GameFrame<Yard, Stroll>> update) =>
        new([new PlayerRef(1), new PlayerRef(2), default, default], frame => {
            frame.State.Walkers = frame.CreateMembers<Walker>(8);
        }, update);

    private static Stroll Play(int tick, PlayerRef player) {
        int phase = (tick / 7 + player.Id * 3) % 5;
        return new((sbyte)(phase - 2 is < -1 ? -1 : phase - 2 > 1 ? 1 : phase - 2), (tick + player.Id) % 23 == 0);
    }

    private static void Update(GameFrame<Yard, Stroll> game) => Walk(game, 1);

    private static void Faster(GameFrame<Yard, Stroll> game) => Walk(game, 2);

    private static void Leaky(GameFrame<Yard, Stroll> game) {
        Walk(game, 1);
        // Mutable state outside the frame: a replay sees a different value.
        game.State.Shouts += _outside++ % 2;
    }

    private static void Walk(GameFrame<Yard, Stroll> game, int speed) {
        ref var yard = ref game.State;
        var walkers = game.Edit(yard.Walkers);
        foreach (var player in game.Joined) {
            walkers.GetOrAdd(player);
        }
        foreach (var player in game.Players) {
            var input = game.Input(player);
            ref var walker = ref walkers.Edit(player);
            walker.X += input.Step * speed;
            if (input.Shout) {
                walker.Shouts++;
                yard.Shouts++;
                game.Emit(new Shouted(player, walker.X));
            }
        }
    }

    // One player stops sending for half a second. The room keeps its pace with predicted input,
    // the player catches up and both peers still agree.
    private static void LatePlayer() {
        using var referee = Start(Update);
        using var room = new LocalServer<Stroll>(referee.Session, Rules, options: new() { MinimumPlayers = 2 });
        using var first = Start(Update);
        using var second = Start(Update);
        using var a = new LocalClient<Stroll>(first.Session, Rules);
        using var b = new LocalClient<Stroll>(second.Session, Rules);
        a.Connect(room.Port);
        b.Connect(room.Port);
        long period = Stopwatch.Frequency / Hz;
        long next = Stopwatch.GetTimestamp();
        long hitch = 0;
        long longest = 0;
        long last = 0;
        const int ticks = 120;
        var timeout = Stopwatch.StartNew();
        while (referee.Session.Verified.Tick < ticks || first.Session.Verified.Tick < ticks || second.Session.Verified.Tick < ticks) {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(20));
            long now = Stopwatch.GetTimestamp();
            room.Pump();
            if (room.Tick < ticks && now >= next && room.Step()) {
                if (last != 0) {
                    longest = Math.Max(longest, now - last);
                }
                last = now;
                next = Math.Max(next + period, now);
                if (room.Tick == 40) {
                    hitch = now + Stopwatch.Frequency / 2;
                }
            }
            a.Pump();
            if (a.Connected && a.CanAdvance && a.InputTick < ticks && a.InputTick <= room.Tick + 2) {
                a.Advance(Play(a.InputTick + 1, a.Player));
            }
            if (now >= hitch) {
                b.Pump();
                if (b.Connected && b.CanAdvance && b.InputTick < ticks && b.InputTick <= room.Tick + 2) {
                    b.Advance(Play(b.InputTick + 1, b.Player));
                }
            }
            Thread.Sleep(1);
        }
        var stall = TimeSpan.FromSeconds((double)longest / Stopwatch.Frequency);
        Check(room.Replaced > 10 && b.Replaced > 0 && stall < TimeSpan.FromMilliseconds(250));
        Check(Rules.Digest(first.Session.Verified) == Rules.Digest(referee.Session.Verified));
        Check(Rules.Digest(second.Session.Verified) == Rules.Digest(referee.Session.Verified));
    }
}
