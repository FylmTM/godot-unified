using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

[Flags]
internal enum Moves : byte {
    None = 0,
    Jump = 1,
    Wave = 2
}

[GameInput]
internal readonly partial record struct Card(byte Slot);

[GameInput]
internal readonly partial record struct Pad([InputRange(-1, 1)] sbyte Step, [OneShot] Moves Pressed, CommandBatch<Card> Plays, bool Held);

// Drop-in players, member data kept while away, typed events and timers, through rollback.
internal static class PresenceChecks {
    private struct Survivor {
        public int Score;
        public int Visits;
        public bool Present;
    }

    private struct Yard {
        public Members<Survivor> Survivors;
        public Clock Clock;
        public Countdown Rest;
        public int Rests;
    }

    private readonly record struct Arrived(PlayerRef Player, int Visits);
    private readonly record struct Departed(PlayerRef Player);
    private readonly record struct Scored(PlayerRef Player, int Total);

    private static readonly PlayerRef Ash = new(1);
    private static readonly PlayerRef Birch = new(2);
    private static readonly PlayerRef Cedar = new(3);
    private const int RestTicks = 3;

    internal static void Run() {
        StartingRosterJoins();
        DropInAndReturn();
        ForgetLongestAway();
        TypedEventsReplay();
        PausedTimers();
        GeneratedInputs();
    }

    private static Match<Yard, int> Start(ReadOnlySpan<PlayerRef> roster, int capacity = 4) => new(roster, frame => {
        frame.State.Survivors = frame.CreateMembers<Survivor>(capacity);
    }, Update) { Session = { VerifyRollback = true } };

    private static void Update(GameFrame<Yard, int> game) {
        ref var yard = ref game.State;
        var survivors = game.Edit(yard.Survivors);
        // Leavers first: a joiner may take the place of someone who left on this tick.
        foreach (var player in game.Left) {
            survivors.Edit(player).Present = false;
            game.Emit(new Departed(player));
        }
        foreach (var player in game.Joined) {
            ref var survivor = ref survivors.GetOrAdd(player);
            survivor.Visits++;
            survivor.Present = true;
            game.Emit(new Arrived(player, survivor.Visits));
        }
        foreach (var player in game.Players) {
            int points = game.Input(player);
            if (points != 0) {
                ref var survivor = ref survivors.Edit(player);
                survivor.Score += points;
                game.Emit(new Scored(player, survivor.Score));
            }
        }
    }

    private static void StartingRosterJoins() {
        var joined = new List<PlayerRef>();
        using var fixedRoster = new Match<int, int>(2, _ => { }, game => {
            foreach (var player in game.Joined) {
                joined.Add(player);
            }
        });
        for (int tick = 1; tick <= 3; tick++) {
            fixedRoster.Session.Submit(tick, 0, 0);
            fixedRoster.Session.Submit(tick, 1, 0);
            Check(fixedRoster.Session.Advance());
        }
        Check(joined.SequenceEqual([new PlayerRef(1), new PlayerRef(2)]));
    }

    private static void DropInAndReturn() {
        using var match = Start([Ash, default]);
        var session = match.Session;
        var arrivals = new List<Arrived>();
        var departures = new List<Departed>();
        session.Events<Arrived>().Confirmed += notice => arrivals.Add(notice.Value);
        session.Events<Departed>().Confirmed += notice => departures.Add(notice.Value);

        void Play(int tick, PlayerRef first, int a, PlayerRef second, int b) {
            session.Submit(tick, 0, first, first == default ? 0 : a);
            session.Submit(tick, 1, second, second == default ? 0 : b);
            Check(session.Advance());
        }

        Play(1, Ash, 1, default, 0);
        Play(2, Ash, 1, Birch, 5);
        Play(3, Ash, 0, default, 0);
        Play(4, Ash, 0, default, 0);
        // Birch returns in the other slot and keeps their score.
        Play(5, default, 0, Birch, 2);
        Check(arrivals.SequenceEqual([new Arrived(Ash, 1), new Arrived(Birch, 1), new Arrived(Birch, 2)]));
        Check(departures.SequenceEqual([new Departed(Birch), new Departed(Ash)]));
        var survivors = session.Verified.Read(match.Verified.Survivors);
        Check(survivors.Read(Birch).Score == 7 && survivors.Read(Birch).Visits == 2 && survivors.Read(Birch).Present);
        Check(survivors.Read(Ash).Score == 2 && !survivors.Read(Ash).Present && survivors.Count == 2);
    }

    private static void ForgetLongestAway() {
        using var match = Start([Ash, default], capacity: 2);
        var session = match.Session;
        session.Submit(1, 0, Ash, 4);
        session.Submit(1, 1, Birch, 0);
        Check(session.Advance());
        session.Submit(2, 0, default, 0);
        session.Submit(2, 1, Birch, 0);
        Check(session.Advance());
        // Ash is away when Cedar arrives, so Ash's data makes room.
        session.Submit(3, 0, Cedar, 0);
        session.Submit(3, 1, Birch, 0);
        Check(session.Advance());
        var survivors = session.Verified.Read(match.Verified.Survivors);
        Check(!survivors.Contains(Ash) && survivors.Contains(Birch) && survivors.Contains(Cedar));
        var known = new List<PlayerRef>();
        foreach (var player in survivors) {
            known.Add(player);
        }
        Check(known.Count == 2 && known.Contains(Cedar));

        // The member who left longest ago goes first, whoever joined first.
        using var order = Start([Ash, Birch, default], capacity: 2);
        void Seat(int tick, PlayerRef first, PlayerRef second, PlayerRef third) {
            order.Session.Submit(tick, 0, first, 0);
            order.Session.Submit(tick, 1, second, 0);
            order.Session.Submit(tick, 2, third, 0);
            Check(order.Session.Advance());
        }
        Seat(1, Ash, Birch, default);
        Seat(2, Ash, default, default);
        Seat(3, Ash, default, default);
        Seat(4, default, default, default);
        Seat(5, default, default, Cedar);
        var kept = order.Session.Verified.Read(order.Verified.Survivors);
        Check(kept.Contains(Ash) && !kept.Contains(Birch) && kept.Contains(Cedar));

        // A newcomer takes the seat of someone leaving on the same tick while the table is full.
        using var handover = Start([Ash, Birch], capacity: 2);
        handover.Session.Submit(1, 0, Ash, 0);
        handover.Session.Submit(1, 1, Birch, 0);
        Check(handover.Session.Advance());
        handover.Session.Submit(2, 0, Ash, 0);
        handover.Session.Submit(2, 1, Cedar, 0);
        Check(handover.Session.Advance());
        var seated = handover.Session.Verified.Read(handover.Verified.Survivors);
        Check(seated.Contains(Ash) && seated.Contains(Cedar) && !seated.Contains(Birch));

        // A game that only touches the table when someone joins still forgets the member who left longest ago.
        var dana = new PlayerRef(4);
        using var quiet = new Match<Yard, int>(
            [Ash, Birch, Cedar],
            frame => frame.State.Survivors = frame.CreateMembers<Survivor>(3),
            game => {
                if (game.Joined.Length == 0) {
                    return;
                }
                var survivors = game.Edit(game.State.Survivors);
                foreach (var player in game.Joined) {
                    survivors.GetOrAdd(player);
                }
            }
        );
        void Quiet(int tick, PlayerRef first, PlayerRef second, PlayerRef third) {
            quiet.Session.Submit(tick, 0, first, 0);
            quiet.Session.Submit(tick, 1, second, 0);
            quiet.Session.Submit(tick, 2, third, 0);
            Check(quiet.Session.Advance());
        }
        Quiet(1, Ash, Birch, Cedar);
        Quiet(2, default, Birch, Cedar);
        Quiet(3, default, Birch, default);
        Quiet(4, dana, Birch, default);
        var remembered = quiet.Session.Verified.Read(quiet.Verified.Survivors);
        Check(!remembered.Contains(Ash) && remembered.Contains(Cedar) && remembered.Contains(dana));

        // A full table of present members is a setup error the game should see.
        using var full = Start([Ash, Birch], capacity: 1);
        full.Session.Submit(1, 0, Ash, 0);
        full.Session.Submit(1, 1, Birch, 0);
        Throws<InvalidOperationException>(() => full.Session.Advance());
    }

    private static void TypedEventsReplay() {
        using var match = Start([Ash, Birch]);
        var session = match.Session;
        var shown = new SortedDictionary<(int Tick, string Kind, int Index), string>();
        int arrivalsRetracted = 0;
        session.Events<Scored>().Emitted += notice => shown.Add((notice.Tick, "scored", notice.Index), $"scored {notice.Value.Total}");
        session.Events<Scored>().Retracted += notice => Check(shown.Remove((notice.Tick, "scored", notice.Index)));
        session.Events<Arrived>().Emitted += notice => shown.Add((notice.Tick, "arrived", notice.Index), $"arrived {notice.Value.Player.Id}");
        session.Events<Arrived>().Retracted += notice => {
            arrivalsRetracted++;
            Check(shown.Remove((notice.Tick, "arrived", notice.Index)));
        };
        var observed = new List<EventNotice>();
        session.Observed += observed.Add;

        // Birch's input for tick 1 arrives late and changes what happened. Each type counts its own events,
        // so the arrivals shown on that tick stay put while the scores change.
        session.Submit(1, 0, Ash, 1);
        Check(session.Advance());
        Check(shown.Values.SequenceEqual(["arrived 1", "arrived 2", "scored 1"]));
        session.Submit(1, 1, Birch, 3);
        session.Reconcile();
        Check(shown.Values.SequenceEqual(["arrived 1", "arrived 2", "scored 1", "scored 3"]));
        Check(shown.Keys.Select(key => key.Index).SequenceEqual([0, 1, 0, 1]) && arrivalsRetracted == 0);
        Check(observed.Any(notice => notice.Phase == EventPhase.Confirmed && notice.Value is Scored { Total: 3 }));
    }

    private static void PausedTimers() {
        int resting = 0;
        using var match = new Match<Yard, int>(1, _ => { }, game => {
            ref var yard = ref game.State;
            yard.Clock.Paused = game.Input(0) == 1;
            yard.Clock.Advance();
            int now = yard.Clock.Now;
            if (!yard.Rest.Started) {
                yard.Rest.Start(now, RestTicks);
            }
            if (yard.Rest.Expired(now)) {
                yard.Rests++;
                yard.Rest.Start(now, RestTicks);
            }
            resting = yard.Rest.Remaining(now);
        }) { Session = { VerifyRollback = true } };
        int[] pauses = [0, 1, 1, 1, 0, 0, 0, 0, 0];
        for (int tick = 1; tick <= pauses.Length; tick++) {
            match.Session.Submit(tick, 0, pauses[tick - 1]);
            Check(match.Session.Advance());
        }
        // Nine ticks with three paused: the clock reads six, so the three-tick rest ran once and restarted.
        Check(match.Verified.Clock.Now == 6 && match.Verified.Rests == 1 && resting == 1);
        Check(match.Verified.Clock.Every(3) && !match.Verified.Clock.Every(4));
        Countdown idle = default;
        Check(!idle.Started && !idle.Running(10) && !idle.Expired(10) && idle.Remaining(10) == 0);
    }

    private static void GeneratedInputs() {
        var plays = new CommandBatch<Card>();
        plays.Add(new Card(3));
        var input = new Pad(-1, Moves.Jump | Moves.Wave, plays, true);
        Span<byte> wire = stackalloc byte[Pad.Size];
        input.Encode(wire);
        Check(Pad.Size == 3 + CommandBatch<Card>.Size && Pad.Decode(wire) == input);

        // Untrusted bytes: a step outside its range, an undeclared flag and a bool that is not 0 or 1.
        Span<byte> bad = stackalloc byte[Pad.Size];
        foreach (var (at, value) in new[] { (0, (byte)2), (1, (byte)4), (Pad.Size - 1, (byte)7) }) {
            wire.CopyTo(bad);
            bad[at] = value;
            byte[] copy = bad.ToArray();
            Throws<InvalidDataException>(() => Pad.Decode(copy));
        }

        // A late input is predicted without its one-shot press or its commands; held state carries over.
        var predicted = InputCodec.Predict(input);
        Check(predicted == new Pad(-1, Moves.None, default, true));
        Check(Pad.Layout.Contains("Step:sbyte[-1..1]") && Pad.Layout.Contains("Card(Slot:byte)"));

        using var match = new Match<int, Pad>(2, _ => { }, game => game.State += game.Input(1).Plays.Count);
        match.Session.Submit(1, 0, default);
        match.Session.Submit(1, 1, input);
        Check(match.Session.Advance());
        match.Session.Submit(2, 0, default);
        Check(match.Session.Advance() && match.Predicted == 1);

        // The protocol fingerprint follows the game, its version and the input format.
        var first = new Protocol<Pad>("Toy", "1", 64, 2);
        Check(first.Rules != new Protocol<Pad>("Toy", "2", 64, 2).Rules);
        Check(first.Rules != new Protocol<Card>("Toy", "1", 64, 2).Rules);
        Check(first.Rules == new Protocol<Pad>("Toy", "1", 64, 2).Rules);
    }
}
