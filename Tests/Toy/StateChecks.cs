using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class StateChecks {
    private record struct Unit(int Health);
    private readonly record struct Spawned(PlayerRef Owner, Handle<Unit> Unit);
    private struct Arena {
        public Table<Unit> Units;
        public Table<Unit> Reserves;
        public Handle<Unit> Target;
        public int Score;
    }

    public static void Run() {
        MutationDuringIteration();
        CorrectionAndReuse();
        WrongTimelineTail();
        AllocationOrder();
        Digests();
        Lifetime();
        InvalidData();
    }

    [InlineArray(4)]
    private struct Cards {
        private int _element;
    }

    private struct Hand {
        public bool Ready;
        public Cards Cards;
        public DayOfWeek Day { get; set; }
    }

    private static void Digests() {
        static ulong Hash(in Hand hand) {
            StateHash hash = default;
            hash.AddValue(in hand);
            return hash.Value;
        }

        Hand hand = default;
        ulong empty = Hash(hand);
        // Change padding between the bool and the first integer.
        MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref hand, 1))[1] = 123;
        Check(Hash(hand) == empty);
        hand.Ready = true;
        Check(Hash(hand) != empty);
        hand.Day = DayOfWeek.Friday;
        hand.Cards[3] = -1;
        StateHash expected = default;
        foreach (int value in new[] { 1, 0, 0, 0, -1, 5 }) {
            expected.Add(value);
        }
        Check(Hash(hand) == expected.Value);

        static ulong Initial(int owner, int health, int score) {
            using var match = new Match<int, int, int>(
                [new PlayerRef(owner)],
                frame => {
                    frame.State = score;
                    var units = frame.Edit(frame.CreateTable<Unit>(4));
                    units.Add(new Unit(health));
                },
                _ => { }
            );
            Check(StateHash.Match(match.Session.Verified) == StateHash.Match(match.Session.Predicted));
            return StateHash.Match(match.Session.Verified);
        }

        ulong original = Initial(7, 10, 0);
        Check(original != Initial(8, 10, 0));
        Check(original != Initial(7, 11, 0));
        Check(original != Initial(7, 10, 1));
        Check(EcsDigest(2, false) == EcsDigest(2, true));
        Check(EcsDigest(2, false) != EcsDigest(3, false));
        using var unsupported = new Session<int, int>(1, frame => frame.Add<float>(frame.Create()), _ => { });
        Throws<InvalidOperationException>(() => StateHash.Match(unsupported.Verified));
    }

    private static ulong EcsDigest(int health, bool corrected) {
        using var match = new Match<int, int, int>(1, _ => { }, frame => {
            var entity = frame.Frame.Create();
            if (frame.Input(frame.PlayerAt(0)) == 0) {
                frame.Frame.Add(entity, new Hand());
            }
            frame.Frame.Add(entity, new Unit(health));
        });
        var session = match.Session;
        if (corrected) {
            Check(session.Advance());
            _ = StateHash.Match(session.Predicted);
        }
        session.Submit(1, 0, 1);
        if (corrected) {
            session.Reconcile();
        } else {
            Check(session.Advance());
        }
        Check(StateHash.Match(session.Predicted) == StateHash.Match(session.Verified));
        return StateHash.Match(session.Verified);
    }

    private static void AllocationOrder() {
        static ulong EmptyLayout(bool reverse, bool extraSpawn) {
            using var match = new Match<Table<Unit>, int, int>(
                1,
                frame => {
                    frame.State = frame.CreateTable<Unit>(2);
                    var rows = frame.Edit(frame.State);
                    var first = rows.Add(default);
                    var second = rows.Add(default);
                    rows.Remove(reverse ? second : first);
                    rows.Remove(reverse ? first : second);
                    if (extraSpawn) {
                        rows.Remove(rows.Add(default));
                    }
                },
                _ => { }
            );
            var saved = match.Session.Verified.Read(match.Verified);
            Check(saved.Count == 0);
            return StateHash.Match(match.Session.Verified);
        }

        // Identical visible state, different next handle.
        ulong layout = EmptyLayout(false, false);
        Check(layout != EmptyLayout(true, false));
        Check(layout != EmptyLayout(false, true));
    }

    private static void MutationDuringIteration() {
        using var match = new Match<Arena, int, int>(
            1,
            frame => {
                ref var state = ref frame.State;
                state.Units = frame.CreateTable<Unit>(4);
                state.Reserves = frame.CreateTable<Unit>(1);
                var units = frame.Edit(state.Units);
                var reserves = frame.Edit(state.Reserves);
                var first = units.Add(new Unit(10));
                var second = units.Add(new Unit(11));
                var third = units.Add(new Unit(12));
                var other = reserves.Add(new Unit(13));
                Check(first.Index == other.Index && first.Generation == other.Generation && first != other);
                Check(!units.Contains(other) && !units.Remove(other) && !units.Contains(default));
                Check(!reserves.TryAdd(default, out var missing) && missing == default);

                var outer = new List<Handle<Unit>>();
                var inner = new List<Handle<Unit>>();
                foreach (var id in units) {
                    outer.Add(id);
                    if (id == first) {
                        ref var survivor = ref units.Edit(third);
                        Check(units.Remove(first) && units.Remove(second) && !units.Remove(second));
                        var replacement = units.Add(new Unit(40));
                        Check(replacement.Index == second.Index && replacement != second);
                        state.Target = replacement;
                        var oldestSlot = units.Add(new Unit(50));
                        var extra = units.Add(new Unit(60));
                        survivor.Health++;
                        foreach (var active in units) {
                            inner.Add(active);
                        }
                        Check(inner.SequenceEqual([oldestSlot, replacement, third, extra]));
                    } else {
                        Check(units.Read(id).Health == 13);
                    }
                }
                Check(outer.SequenceEqual([first, third]));
            },
            _ => { }
        );
        var saved = match.Session.Verified;
        ref readonly var state = ref saved.State<Arena>();
        var rows = saved.Read(state.Units);
        Check(rows.Count == 4 && rows.Capacity == 4 && rows.Read(state.Target).Health == 40);
        Throws<InvalidOperationException>(() => saved.Read(match.Verified.Reserves).Read(match.Verified.Target));
        Throws<InvalidOperationException>(() => saved.Read(default(Table<Unit>)));
    }

    private static void CorrectionAndReuse() {
        var first = new PlayerRef(101);
        var replacement = new PlayerRef(202);
        Match<Arena, int, Spawned> Start() => new(
            [first],
            frame => {
                ref var state = ref frame.State;
                state.Units = frame.CreateTable<Unit>(5);
                var units = frame.Edit(state.Units);
                var a = units.Add(default);
                units.Add(default);
                var b = units.Add(default);
                units.Add(default);
                Check(units.Remove(a) && units.Remove(b));
                frame.Frame.Add(frame.Frame.Create(), a);
            },
            frame => {
                ref var state = ref frame.State;
                var units = frame.Edit(state.Units);
                var owner = frame.PlayerAt(0);
                Check(frame.SlotCount == 1 && frame.SlotOf(owner) == 0);
                int damage = frame.Input(owner);
                if (frame.Tick > 1) {
                    Check(units.Remove(state.Target));
                }
                state.Target = units.Add(new Unit(damage));
                state.Score += damage;
                frame.Emit(new Spawned(owner, state.Target));
                ref var previous = ref frame.Frame.Singleton<Handle<Unit>>();
                Check(!units.Contains(previous));
                previous = state.Target;
            },
            predictionWindow: 3
        );

        using var clean = Start();
        using var delayed = Start();
        var expected = new List<TickEvent<Spawned>>();
        var confirmed = new List<TickEvent<Spawned>>();
        var retracted = new List<TickEvent<Spawned>>();
        clean.Session.Confirmed += expected.Add;
        delayed.Session.Confirmed += confirmed.Add;
        delayed.Session.Retracted += retracted.Add;
        for (int tick = 1; tick <= 15; tick++) {
            var owner = tick % 2 == 1 ? replacement : first;
            clean.Session.Submit(tick, 0, owner, tick);
            Check(clean.Session.Advance() && delayed.Session.Advance());
            Check(delayed.Session.Verified.Tick == tick - 1);
            Check(delayed.Verified.Score == clean.Verified.Score - tick);
            delayed.Session.Submit(tick, 0, owner, tick);
            delayed.Session.Reconcile();
            var saved = delayed.Session.Verified;
            var units = saved.Read(delayed.Verified.Units);
            var target = delayed.Verified.Target;
            Check(units.Count == 3 && units.Read(target).Health == tick);
            Check(target.Index == 2 && target.Generation == (ulong)tick + 4);
            Check(target == clean.Verified.Target && target == saved.Singleton<Handle<Unit>>());
            Check(delayed.Verified.Score == clean.Verified.Score && confirmed.SequenceEqual(expected));
            Check(retracted.Count == tick && retracted[^1].Value.Owner != owner);
        }
    }

    private static void WrongTimelineTail() {
        using var match = new Match<Arena, int, int>(
            1,
            frame => frame.State.Units = frame.CreateTable<Unit>(64),
            frame => {
                var rows = frame.Edit(frame.State.Units);
                int count = frame.Input(frame.PlayerAt(0));
                if (count == 0) {
                    count = rows.Capacity;
                }
                for (int i = 0; i < count; i++) {
                    frame.State.Target = rows.Add(new Unit(frame.Tick));
                }
            },
            predictionWindow: 1
        );
        var session = match.Session;
        Check(session.Advance());
        var discarded = match.Predicted.Target;
        Check(discarded.Index == 63);
        session.Submit(1, 0, 1);
        session.Reconcile();
        Check(!session.Predicted.Read(match.Predicted.Units).Contains(discarded));
        for (int tick = 2; tick <= 64; tick++) {
            session.Submit(tick, 0, 1);
            Check(session.Advance());
            var saved = session.Verified.Read(match.Verified.Units);
            int seen = 0;
            foreach (var id in saved) {
                seen++;
                Check(saved.Read(id).Health == seen && id.Generation == (ulong)seen);
            }
            Check(seen == tick);
        }
        // A replay can assign the very same handle to a different action.
        Check(discarded == match.Verified.Target && session.Verified.Read(match.Verified.Units).Read(discarded).Health == 64);
    }

    private static void Lifetime() {
        var match = new Match<Arena, int, int>(1, frame => frame.State.Units = frame.CreateTable<Unit>(1), _ => { });
        var frame = match.Session.Predicted;
        var rows = frame.Read(match.Predicted.Units);
        var iterator = rows.GetEnumerator();
        Check(match.Session.Advance());
        Throws<InvalidOperationException>(() => frame.State<Arena>());
        bool invalidated = false;
        try {
            iterator.MoveNext();
        } catch (InvalidOperationException) {
            invalidated = true;
        }
        Check(invalidated);
        match.Dispose();
        Throws<ObjectDisposedException>(() => _ = match.Verified);
    }

    private readonly record struct UnsafeData(float Duration);

    private static void InvalidData() {
        Throws<InvalidOperationException>(() => new Match<UnsafeData, int, int>(1, _ => { }, _ => { }));
        Throws<InvalidOperationException>(() => new Match<int, int, int>(1, frame => {
            var entity = frame.Frame.Create();
            frame.Frame.Add(entity, new UnsafeData());
        }, _ => { }));
        Throws<InvalidOperationException>(() => new Match<int, double, int>(1, _ => { }, _ => { }));
        Throws<InvalidOperationException>(() => new Match<int, int, nint>(1, _ => { }, _ => { }));
        Throws<InvalidOperationException>(() => new Match<int, int, int>(1, frame => frame.CreateTable<UnsafeData>(1), _ => { }));
        Throws<ArgumentOutOfRangeException>(() => new Match<int, int, int>(1, frame => frame.CreateTable<Unit>(0), _ => { }));
        Throws<InvalidOperationException>(() => new Match<int, int, int>(1, frame => {
            var units = frame.Edit(frame.CreateTable<Unit>(1));
            units.Add(default);
            units.Add(default);
        }, _ => { }));
        using var match = new Match<int, int, int>(1, _ => { }, frame => frame.CreateTable<Unit>(1));
        Throws<InvalidOperationException>(() => match.Session.Advance());
    }
}
