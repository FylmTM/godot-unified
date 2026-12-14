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

    // Yard with one more field in each walker row.
    private readonly record struct Runner(int X, int Shouts, int Speed);
    private readonly record struct OtherYard(Members<Runner> Walkers, int Shouts);

    private const int Hz = 60;
    private static readonly Protocol<Stroll> Rules = new("Toy yard", "1", Hz, 4, state: typeof(Yard));
    private static int _outside;

    internal static void Run() {
        var yard = new Scenario<Yard, Stroll>(() => Start(Update), Rules, Play) { Ticks = 180 };
        var rollback = yard.Rollback();
        Check(rollback.Replayed > 0);
        var online = yard.Online(2);
        Check(online.Joins == 2);
        var churn = yard.Churn(2);
        Check(churn.Leaves >= 1 && churn.Joins >= 4);
        var late = yard.LateJoin(2, at: 150);
        Check(late.Joins == 3 && late.Stall < TimeSpan.FromMilliseconds(400));
        // Joining five times later costs about the same: the joiner loads state, it does not replay the match.
        var early = yard.LateJoin(2, at: 30);
        Check(late.Join < early.Join * 2 + TimeSpan.FromMilliseconds(100), $"join at 30: {early.Join}, at 150: {late.Join}");

        string path = Path.Combine(Path.GetTempPath(), $"unified-yard-{Guid.NewGuid():n}.replay");
        try {
            Throws<ScenarioException>(() => yard.Replay(path));
            Check(yard.Replay(path, bless: true).Name == "Replay recorded");
            Check(yard.Replay(path).Digest == rollback.Digest);
            var changed = new Scenario<Yard, Stroll>(() => Start(Faster), Rules, Play) { Ticks = 180 };
            Throws<ScenarioException>(() => changed.Replay(path));
        } finally {
            File.Delete(path);
        }

        // Drop-in yard with nobody seated at the start: local runs seat bots, and each player's side comes from their entry.
        var runs = new List<string>();
        var sides = new Scenario<Yard, Stroll>(StartEmpty, Rules, Play) {
            Ticks = 120,
            Players = 2,
            Entry = index => new Stroll((sbyte)(index % 2 == 0 ? -1 : 1), false),
            Finally = (name, referee) => {
                runs.Add(name);
                int left = 0;
                int right = 0;
                var walkers = referee.Session.Verified.Read(referee.Verified.Walkers);
                foreach (var player in walkers) {
                    int x = walkers.Read(player).X;
                    left += x < -500 ? 1 : 0;
                    right += x > 500 ? 1 : 0;
                }
                Check(left == 1 && right == 1, $"{name}: {left} on the left, {right} on the right");
            },
        };
        Check(sides.Rollback().Replayed > 0);
        sides.Online(2);
        Check(runs.SequenceEqual(["Rollback", "Online"]));

        var leaky = new Scenario<Yard, Stroll>(() => Start(Leaky), Rules, Play) { Ticks = 60 };
        Throws<ScenarioException>(() => leaky.Rollback());
        // A changed row type changes the fingerprint even when the version string stays the same.
        Check(Rules.Rules != new Protocol<Stroll>("Toy yard", "1", Hz, 4).Rules);
        Check(Rules.Rules != new Protocol<Stroll>("Toy yard", "1", Hz, 4, state: typeof(OtherYard)).Rules);
        Check(Rules.Rules == new Protocol<Stroll>("Toy yard", "1", Hz, 4, state: typeof(Yard)).Rules);
        // A new enum member changes the fingerprint, so an old recording is refused at its header.
        Check(
            new Protocol<Stroll>("Toy yard", "1", Hz, 4, state: typeof(Before.Arena)).Rules !=
            new Protocol<Stroll>("Toy yard", "1", Hz, 4, state: typeof(After.Arena)).Rules
        );
        HostSetup(joinAt: 0);
        HostSetup(joinAt: 20);
        HostSetup(joinAt: 20, large: true);
        LatePlayer(RoomTransport.Tcp, silent: false);
        LatePlayer(RoomTransport.Datagram, silent: false);
        LatePlayer(RoomTransport.Datagram, silent: true);
        SavedAbsence();
        ChosenBeforeJoining();
    }

    // Each player picks a side before joining. The room plays it as their first input, so every peer
    // places them the same way, even though the joiner is still loading on that tick.
    private static void ChosenBeforeJoining() {
        static void Place(GameFrame<Yard, Stroll> game) {
            var walkers = game.Edit(game.State.Walkers);
            foreach (var player in game.Joined) {
                walkers.GetOrAdd(player).X = 100 * game.Input(player).Step;
            }
        }
        using var referee = Start(Place);
        using var room = new LocalServer<Stroll>(referee.Session, Rules, options: new() { MinimumPlayers = 2 });
        using var first = Start(Place);
        using var second = Start(Place);
        using var a = new LocalClient<Stroll>(first.Session, Rules) { Entry = new Stroll(-1) };
        using var b = new LocalClient<Stroll>(second.Session, Rules) { Entry = new Stroll(1) };
        a.Connect(room.Port);
        b.Connect(room.Port);
        var timeout = Stopwatch.StartNew();
        while (first.Session.Verified.Tick < 4 || second.Session.Verified.Tick < 4) {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(10));
            room.Pump();
            room.Step();
            foreach (var client in new[] { a, b }) {
                client.Pump();
                if (client.Connected && client.CanAdvance && client.InputTick < 4) {
                    client.Advance(default);
                }
            }
            Thread.Sleep(1);
        }
        foreach (var match in new[] { referee, first, second }) {
            var walkers = match.Session.Verified.Read(match.Verified.Walkers);
            Check(walkers.Read(a.Player).X == -100 && walkers.Read(b.Player).X == 100);
        }
    }

    // A member who is away when the game is saved keeps their identity after loading, so no newcomer inherits it.
    private static void SavedAbsence() {
        using var match = Start(Update);
        var session = match.Session;
        var third = new PlayerRef(3);
        session.Submit(1, 0, new PlayerRef(1), default);
        session.Submit(1, 1, new PlayerRef(2), default);
        session.Submit(1, 2, third, default);
        session.Submit(1, 3, default, default);
        Check(session.Advance());
        session.Submit(2, 0, new PlayerRef(1), default);
        session.Submit(2, 1, new PlayerRef(2), default);
        session.Submit(2, 2, default, default);
        session.Submit(2, 3, default, default);
        Check(session.Advance());
        using var save = new MemoryStream();
        Snapshot.Save(save, session, Rules);
        save.Position = 0;
        using var loaded = Start(Update);
        Snapshot.Load(save, loaded.Session, Rules);
        Check(loaded.Session.HighestPlayer == 3 && loaded.Session.Verified.SlotOf(third) < 0);
        Check(loaded.Session.Verified.Read(loaded.Verified.Walkers).Contains(third));
    }

    private static Match<Yard, Stroll> Start(Action<GameFrame<Yard, Stroll>> update) =>
        new([new PlayerRef(1), new PlayerRef(2), default, default], frame => {
            frame.State.Walkers = frame.CreateMembers<Walker>(8);
        }, update);

    // The host picks the setup. A guest who starts from the defaults receives it with the state, before and after play.
    // A world too large to send reaches a guest with the same setup as a replay of the journal.
    private static void HostSetup(int joinAt, bool large = false) {
        int shouts = large ? 0 : 7;
        using var referee = new Match<Yard, Stroll>([new PlayerRef(1), new PlayerRef(2), default, default], frame => {
            frame.State.Walkers = frame.CreateMembers<Walker>(8);
            frame.State.Shouts = shouts;
        }, Update);
        int limit = Channel.MaxImage;
        using var room = new LocalServer<Stroll>(referee.Session, Rules, options: new() { MinimumPlayers = 1 });
        using var host = Start(Update);
        using var guest = Start(Update);
        using var a = new LocalClient<Stroll>(host.Session, Rules);
        using var b = new LocalClient<Stroll>(guest.Session, Rules);
        var timeout = Stopwatch.StartNew();
        a.Connect(room.Port);
        const int ticks = 60;
        bool joined = false;
        while (referee.Session.Verified.Tick < ticks || guest.Session.Verified.Tick < ticks) {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(20), $"host setup stalled at {room.Tick}");
            if (room.Tick == joinAt && !joined) {
                Channel.MaxImage = large ? 64 : limit;
                b.Connect(room.Port);
                joined = true;
            }
            room.Pump();
            if (room.Tick < ticks) {
                room.Step();
            }
            foreach (var client in joined ? new[] { a, b } : [a]) {
                client.Pump();
                if (client.Connected && client.CanAdvance && client.InputTick < ticks && client.InputTick <= room.Tick + 2) {
                    client.Advance(Play(client.InputTick + 1, client.Player));
                }
            }
            Thread.Sleep(1);
        }
        Channel.MaxImage = limit;
        Check(guest.Verified.Shouts >= shouts, $"guest saw {guest.Verified.Shouts} shouts");
        Check(Rules.Digest(guest.Session.Verified) == Rules.Digest(referee.Session.Verified));
    }

    private static class Before {
        public enum Kind : byte { Grunt, Brute }
        public record struct Arena(Kind Boss);
    }

    private static class After {
        public enum Kind : byte { Grunt, Brute, Splitter }
        public record struct Arena(Kind Boss);
    }

    private static Match<Yard, Stroll> StartEmpty() => new(new PlayerRef[4], frame => {
        frame.State.Walkers = frame.CreateMembers<Walker>(8);
    }, game => {
        var walkers = game.Edit(game.State.Walkers);
        foreach (var player in game.Joined) {
            walkers.GetOrAdd(player, default, out bool added).X = added ? 1000 * game.Input(player).Step : 0;
        }
        Walk(game, 1);
    });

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
    // One player's connection drops out at tick 40. They return after half a second, or never on UDP, where their
    // unacknowledged rows pile up. Either way the room keeps the tick rate and the others never wait for them.
    private static void LatePlayer(RoomTransport transport, bool silent) {
        using var referee = Start(Update);
        var options = new RoomOptions { MinimumPlayers = 2, Transport = transport };
        using var room = new LocalServer<Stroll>(referee.Session, Rules, options: options);
        using var first = Start(Update);
        using var second = Start(Update);
        using var a = new LocalClient<Stroll>(first.Session, Rules, transport: transport);
        using var b = new LocalClient<Stroll>(second.Session, Rules, transport: transport);
        a.Connect(room.Port);
        b.Connect(room.Port);
        long period = Stopwatch.Frequency / Hz;
        long next = 0;
        long hitch = long.MaxValue;
        long longest = 0;
        long last = 0;
        long lateStart = 0;
        long lateEnd = 0;
        const int ticks = 160;
        var timeout = Stopwatch.StartNew();
        // Each client samples on its own clock, as a host would, never by looking at the room.
        void Drive(LocalClient<Stroll> client, ref long due, long now) {
            client.Pump();
            if (client.Connected && due == 0) {
                due = now;
            }
            if (client.Connected && client.CanAdvance && client.InputTick < ticks && now >= due) {
                client.Advance(Play(client.InputTick + 1, client.Player));
                due += period;
            }
        }
        long dueA = 0;
        long dueB = 0;
        bool Done() => referee.Session.Verified.Tick >= ticks && first.Session.Verified.Tick >= ticks &&
            (silent || second.Session.Verified.Tick >= ticks);
        while (!Done()) {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(20), $"{transport} room stalled at {room.Tick}");
            long now = Stopwatch.GetTimestamp();
            room.Pump();
            if (room.Connected == 2 && next == 0) {
                next = now;
            }
            if (next != 0 && room.Tick < ticks && now >= next && room.Step()) {
                if (last != 0) {
                    longest = Math.Max(longest, now - last);
                }
                last = now;
                next = Math.Max(next + period, now);
                if (room.Tick == 40) {
                    hitch = silent ? long.MaxValue / 2 : now + Stopwatch.Frequency / 2;
                }
                lateStart = room.Tick == 50 ? now : lateStart;
                lateEnd = room.Tick == 150 ? now : lateEnd;
            }
            Drive(a, ref dueA, now);
            if (room.Tick < 40 || now >= hitch) {
                Drive(b, ref dueB, now);
            }
            Thread.Sleep(1);
        }
        var stall = TimeSpan.FromSeconds((double)longest / Stopwatch.Frequency);
        var pace = TimeSpan.FromSeconds((double)(lateEnd - lateStart) / Stopwatch.Frequency);
        // The player may predict the same inputs the room filled in, so only the room counts replacements reliably.
        Check(
            room.Replaced > 10 && stall < TimeSpan.FromMilliseconds(250) && pace < TimeSpan.FromSeconds(100.0 / Hz * 1.15),
            $"{transport}: replaced {room.Replaced}, stall {stall.TotalMilliseconds:F0} ms, 100 ticks in {pace.TotalMilliseconds:F0} ms"
        );
        Check(Rules.Digest(first.Session.Verified) == Rules.Digest(referee.Session.Verified));
        if (!silent) {
            Check(Rules.Digest(second.Session.Verified) == Rules.Digest(referee.Session.Verified));
        }
    }
}
