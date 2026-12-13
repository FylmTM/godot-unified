using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unified;

namespace Benchmarks;

internal static partial class Program {
    private record struct Position(int X, int Y);
    private readonly record struct Velocity(int X, int Y);
    private readonly struct Frozen;

    [InlineArray(64)]
    private struct Bag {
        private int _first;
    }

    [Filter]
    private ref partial struct Mover {
        public ref Position Position;
        public ref readonly Velocity Velocity;
    }

    private static void Main() {
        string runtime = $"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.RuntimeIdentifier}";
        Console.WriteLine($"{runtime}, batch median and p95 in us/op");
        foreach (int count in new[] { 2048, 16384 }) {
            Console.WriteLine($"{count} entities");
            Storage(count);
            Simulation(count);
        }
        Console.WriteLine("Growing history");
        Measure("4096 ticks, one spawn each", 1, Grow);
    }

    private static void Grow() {
        using var session = new Session<int, int>(1, _ => { }, f => f.Add(f.Create(), f.Tick));
        for (int tick = 1; tick <= 4096; tick++) {
            session.Submit(tick, 0, tick);
            Require(session.Advance());
        }
        Require(session.Verified.Count == 4096 && session.Verified.Read<int>(new Entity(4095, 1)) == 4096);
    }

    private static void Spawn(Frame frame, int count) {
        frame.Reserve(count);
        for (int i = 0; i < count; i++) {
            var entity = frame.Create();
            frame.Add(entity, new Position(i, 0));
            frame.Add(entity, new Velocity(i % 5 + 1, 2));
            if ((i & 63) == 0) {
                frame.Add<Frozen>(entity);
            }
        }
    }

    private static void Move(Frame frame, int boost) {
        foreach (var mover in frame.Query<Mover>().Without<Frozen>()) {
            mover.Position.X += mover.Velocity.X + boost;
            mover.Position.Y += mover.Velocity.Y;
        }
    }

    private static void Storage(int count) {
        using var frame = new OwnedFrame();
        using var copy = new OwnedFrame();
        Spawn(frame, count);
        int batch = 262144 / count;
        int named = Measure("named movement", batch, () => Move(frame, 0));
        int ids = Measure("entity movement", batch, () => {
            foreach (var e in frame.Query().With<Position, Velocity>().Without<Frozen>()) {
                ref var position = ref frame.Edit<Position>(e);
                ref readonly var velocity = ref frame.Read<Velocity>(e);
                position.X += velocity.X;
                position.Y += velocity.Y;
            }
        });
        int hits = 0;
        int rare = Measure("1 in 64 query", batch * 16, () => {
            foreach (var e in frame.Query().With<Frozen>()) {
                hits++;
            }
        });
        Require(hits == rare * (count / 64));
        Measure("remove + add 1 in 64", batch * 4, () => {
            foreach (var e in frame.Query().With<Frozen>()) {
                frame.Remove<Frozen>(e);
                frame.Add<Frozen>(e);
            }
        });
        Measure("save positions + velocity", batch, () => frame.CopyTo(copy));
        Verify(copy, count, named + ids);
        foreach (var e in frame.Query().With<Frozen>()) {
            frame.Add<Bag>(e)[63] = e.Index + 1;
        }
        Measure("save with sparse 256 B bags", batch, () => frame.CopyTo(copy));
        Verify(copy, count, named + ids);
        foreach (var e in frame.Query().With<Frozen>()) {
            Require(copy.Read<Bag>(e)[63] == e.Index + 1);
        }
    }

    private static void Verify(Frame frame, int count, int moves) {
        Require(frame.Count == count);
        foreach (var e in frame.Query()) {
            int steps = e.Index % 64 == 0 ? 0 : moves;
            Require(frame.Read<Position>(e) == new Position(e.Index + (e.Index % 5 + 1) * steps, steps * 2));
        }
    }

    private static void Simulation(int count) {
        const int depth = 8;
        using var game = new Session<int, int>(
            2,
            f => Spawn(f, count),
            f => {
                Move(f, f.Input(1));
                f.Emit(f.Input(1));
            },
            predictionWindow: depth
        );
        int confirmed = 0;
        int retracted = 0;
        game.Confirmed += _ => confirmed++;
        game.Retracted += _ => retracted++;
        int forward = Measure("verified tick", 131072 / count, () => {
            int tick = game.Predicted.Tick + 1;
            game.Submit(tick, 0, 0);
            game.Submit(tick, 1, 0);
            Require(game.Advance());
        });

        int boost = 0;
        int net = 0;
        int corrections = Measure("correct 8 incl. saves", 1, game.Reconcile, () => {
            int tick = game.Predicted.Tick;
            boost = boost == 1 ? -1 : 1;
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 0, 0);
                Require(game.Advance());
            }
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 1, boost);
            }
            net += boost * depth;
        });

        Require(confirmed == forward + corrections * depth && retracted == corrections * depth);
        Require(game.ReplayedTicks == retracted && game.Verified.Tick == confirmed);
        foreach (var e in game.Verified.Query()) {
            int x = e.Index;
            if (e.Index % 64 != 0) {
                x += (e.Index % 5 + 1) * confirmed + net;
            }
            Require(game.Verified.Read<Position>(e).X == x);
        }
    }

    private static int Measure(string label, int batch, Action run, Action? prepare = null) {
        const int warmup = 12;
        Span<double> elapsed = stackalloc double[41];
        long allocated = 0;
        for (int i = -warmup; i < elapsed.Length; i++) {
            prepare?.Invoke();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int n = 0; n < batch; n++) {
                run();
            }
            long end = Stopwatch.GetTimestamp();
            if (i >= 0) {
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                elapsed[i] = (end - start) * 1e6 / Stopwatch.Frequency / batch;
            }
        }
        elapsed.Sort();
        Console.WriteLine($"  {label,-30} {elapsed[20],9:F2} {elapsed[38],9:F2}    {allocated} B total");
        return (warmup + elapsed.Length) * batch;
    }

    private static void Require(bool condition) {
        if (!condition) {
            throw new InvalidOperationException("Benchmark produced an unexpected result.");
        }
    }
}
