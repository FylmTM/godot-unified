using Unified;
using static Unified.Tests.Assertions;

namespace Benchmarks;

internal static partial class Program {
    private struct Crowd {
        public Table<Walker> Walkers;
    }

    private struct Walker(Position position, Velocity velocity) {
        public Position Position = position;
        public readonly Velocity Velocity = velocity;
    }

    private static void StateTables() {
        const int count = 2048;
        const int depth = 8;
        var remote = new PlayerRef(2);
        foreach (int capacity in new[] { count, count * 8 }) {
            Console.WriteLine($"{count} walkers in a table with capacity {capacity}");
            using var match = new Match<Crowd, int>(
                2,
                frame => {
                    frame.State.Walkers = frame.CreateTable<Walker>(capacity);
                    var walkers = frame.Edit(frame.State.Walkers);
                    for (int i = 0; i < count; i++) {
                        walkers.Add(new Walker(new Position(i, 0), new Velocity(i % 5 + 1, 2)));
                    }
                },
                frame => {
                    int boost = frame.Input(remote);
                    var walkers = frame.Edit(frame.State.Walkers);
                    foreach (var id in walkers) {
                        // Same frozen slots and movement rule as Simulation.
                        if (id.Index % 64 == 0) {
                            continue;
                        }
                        ref var walker = ref walkers.Edit(id);
                        walker.Position.X += walker.Velocity.X + boost;
                        walker.Position.Y += walker.Velocity.Y;
                    }
                    frame.Emit(boost);
                },
                predictionWindow: depth
            );
            var session = match.Session;
            int confirmed = 0, retracted = 0;
            session.Events<int>().Confirmed += _ => confirmed++;
            session.Events<int>().Retracted += _ => retracted++;
            int forward = Measure("verified table tick", 131072 / count, () => {
                int tick = session.Predicted.Tick + 1;
                session.Submit(tick, 0, 0);
                session.Submit(tick, 1, 0);
                Check(session.Advance());
            });
            int direction = -1, net = 0;
            int corrections = Measure("table correct 8 incl. saves", 1, session.Reconcile, () => {
                int tick = session.Predicted.Tick;
                direction = -direction;
                for (int i = 1; i <= depth; i++) {
                    session.Submit(tick + i, 0, 0);
                    Check(session.Advance());
                }
                for (int i = 1; i <= depth; i++) {
                    session.Submit(tick + i, 1, direction);
                }
                net += direction * depth;
            });

            Check(confirmed == forward + corrections * depth && retracted == corrections * depth);
            Check(session.ReplayedTicks == retracted && session.Verified.Tick == confirmed);
            ulong expected = StateHash.Match(session.Verified);
            Measure("match digest", 16, () => Check(StateHash.Match(session.Verified) == expected));
            var result = session.Verified.Read(match.Verified.Walkers);
            Check(result.Count == count && result.Capacity == capacity);
            foreach (var id in result) {
                int x = id.Index;
                if (id.Index % 64 != 0) {
                    x += (id.Index % 5 + 1) * confirmed + net;
                }
                Check(result.Read(id).Position.X == x);
            }
        }
    }
}
