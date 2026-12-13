using System.Runtime.CompilerServices;
using Unified;
using static Unified.Tests.Assertions;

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
        Check(hits == rare * (count / 64));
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
            Check(copy.Read<Bag>(e)[63] == e.Index + 1);
        }
    }

    private static void Verify(Frame frame, int count, int moves) {
        Check(frame.Count == count);
        foreach (var e in frame.Query()) {
            int steps = e.Index % 64 == 0 ? 0 : moves;
            Check(frame.Read<Position>(e) == new Position(e.Index + (e.Index % 5 + 1) * steps, steps * 2));
        }
    }
}
