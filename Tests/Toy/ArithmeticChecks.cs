using System.Runtime.CompilerServices;
using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class ArithmeticChecks {
    public static void Run() {
        Scalars();
        RandomSequences();
        Directions();
        PickupCorrection();
        Trace();
    }

    private static void RandomSequences() {
        var stream = new RandomStream(0);
        Check(stream.NextUInt64() == 0xE220A8397B1DCDAFUL);
        stream = default;
        Span<int> deck = [1, 2, 3, 4, 5, 6];
        stream.Shuffle(deck);
        Check(deck.SequenceEqual([2, 4, 5, 1, 3, 6]));
        stream = default;
        // This range rejects the first three samples. Its width exceeds int.MaxValue.
        Check(stream.Next(-2, int.MaxValue) == 2084953170);
        Check(stream.Next(-1, 0) == -1);
        Throws<ArgumentOutOfRangeException>(() => stream.Next(0));
        Throws<ArgumentOutOfRangeException>(() => stream.Next(2, 1));

        var loot = RandomStream.For(42, 1);
        var spawns = RandomStream.For(42, 2);
        Check(loot.NextUInt64() != spawns.NextUInt64());
        var original = spawns;
        for (int i = 0; i < 32; i++) {
            loot.NextUInt64();
            Check(original.Next(6) == spawns.Next(6));
        }

        using var game = new Match<RandomStream, int>(1, frame => frame.State = new RandomStream(0), frame => {
            if (frame.Input(frame.PlayerAt(0)) == 1) {
                frame.State.NextUInt64();
            }
            frame.Emit(frame.State.NextUInt64());
        });
        var session = game.Session;
        ulong award = 0;
        session.Events<ulong>().Confirmed += notice => award = notice.Value;
        Check(session.Advance());
        session.Submit(1, 0, 1);
        session.Reconcile();
        Check(award == 0x6E789E6AA1B965F4UL);
    }

    private static void Scalars() {
        Check(Unsafe.SizeOf<Fix>() == 8 && Unsafe.SizeOf<Fix2>() == 16 && Unsafe.SizeOf<Fix3>() == 24);
        Check(Fix.One.Raw == 65_536 && Fix.FromRatio(1, 64).Raw == 1024);
        Check(Fix.FromRatio(3, -2).ToInt32() == -1 && Fix.FromRatio(-3, -2).ToSingle() == 1.5f);
        Check(Fix.FromRatio(1, 3).Raw == 21_845 && Fix.FromRatio(2, 3).Raw == 43_691);
        // Solver floats round to the nearest raw step, ties away from zero like arithmetic, and refuse what does not fit.
        Check(Fix.FromSingle(1.5f) == Fix.FromRatio(3, 2) && Fix.FromSingle(-0.25f).Raw == -16_384);
        Check(Fix.FromSingle(2.5f / 65_536).Raw == 3 && Fix.FromSingle(-0.5f / 65_536).Raw == -1);
        Check(Fix3.FromVector3(new System.Numerics.Vector3(1, -2, 0.5f)) == new Fix3(1, -2, Fix.FromRatio(1, 2)));
        Throws<ArgumentOutOfRangeException>(() => Fix.FromSingle(float.NaN));
        Throws<ArgumentOutOfRangeException>(() => Fix.FromSingle(1e30f));
        Check(Fix.Min(2, -3) == -3 && Fix.Max(2, -3) == 2);
        Check(Fix.FromRatio(long.MinValue, long.MinValue) == 1);
        Fix unit = Fix.FromRaw(1);
        Fix half = Fix.FromRatio(1, 2);
        Check(unit * half == unit && -unit * half == -unit && unit / -2 == -unit && -unit / 2 == -unit);
        Check(Fix.Sqrt(2).Raw == 92_682 && Fix.Sqrt(0) == 0 && Fix.Sqrt(unit).Raw == 256);
        Check(Fix.Abs(-half) == half && Fix.Clamp(1, -half, half) == half);
        Fix high = Fix.FromRaw(long.MaxValue);
        Fix low = Fix.FromRaw(long.MinValue);
        Check(high * 1 == high && low / 1 == low);
        foreach (long raw in new long[] { int.MinValue - 1L, int.MinValue, int.MaxValue, int.MaxValue + 1L }) {
            Check(Fix.FromRaw(raw) * half == Fix.FromRatio(raw, 2 * Fix.Scale));
        }
        Check(Fix.Lerp(low, high, half) == -unit && Fix.Lerp(high, low, half) == -unit);
        Check(Fix.Lerp(low, high, -1) == low && Fix.Lerp(low, high, 2) == high);
        // A 64 cm path crosses 57 cm on tick 57. Quantizing the endpoint first changes the result.
        Fix point = Fix.Lerp(0, Fix.FromRatio(64, 100), Fix.FromRatio(57, 64));
        Check(point.Raw == 37_355 && Fix.FromRatio(57, 100).Raw == 37_356);
        Throws<DivideByZeroException>(() => _ = half / 0);
        Throws<ArgumentOutOfRangeException>(() => Fix.Sqrt(-unit));
        Throws<OverflowException>(() => _ = high + unit);
        Throws<OverflowException>(() => _ = low - unit);
        Throws<OverflowException>(() => _ = -low);
        Throws<OverflowException>(() => _ = high * 2);
        Throws<OverflowException>(() => _ = low / -1);
        Throws<OverflowException>(() => high.ToInt32());
    }

    private static void Directions() {
        var direction = new Fix2(3, 4);
        Check(direction.Length() == 5 && direction.LengthSquared() == 25);
        Check(direction.Normalized() == new Fix2(Fix.FromRatio(3, 5), Fix.FromRatio(4, 5)));
        Check(Fix2.Dot(direction, new Fix2(-4, 3)) == 0);
        Check(Fix2.Zero.Normalized() == Fix2.Zero && Fix3.Zero.Normalized() == Fix3.Zero);
        Check(direction.IsWithin(Fix2.Zero, 5) && !direction.IsWithin(Fix2.Zero, 4));
        Check(new Fix3(2, 3, 6).Length() == 7);
        Check(new Fix3(1, -1, 0).Normalized() == -new Fix3(-1, 1, 0).Normalized());

        // A squared distance can round to zero even when the target is outside a tiny circle.
        Fix unit = Fix.FromRaw(1);
        var diagonal = new Fix2(unit, unit);
        Check(diagonal.LengthSquared() == 0 && !diagonal.IsWithin(Fix2.Zero, unit));
        Check(diagonal.Normalized() == new Fix2(Fix.FromRaw(46_341), Fix.FromRaw(46_341)));
        var tiny = new Fix3(Fix.FromRaw(-16), Fix.FromRaw(-26), Fix.FromRaw(-92));
        Check(tiny.Normalized().Y.Raw == -17_578);
        Check(Fix2.Dot(diagonal, new Fix2(Fix.FromRatio(1, 2), Fix.FromRatio(1, 2))) == unit);
        Fix high = Fix.FromRaw(long.MaxValue);
        Fix low = Fix.FromRaw(long.MinValue);
        var far = new Fix3(high, high, high);
        Check(!far.IsWithin(new Fix3(low, low, low), high) && !far.IsWithin(Fix3.Zero, high));
        Check(far.IsWithin(far, 0) && far.Normalized() == new Fix3(1, 1, 1).Normalized());
        Check(new Fix2(high, 0).Length() == high);
        Throws<ArgumentOutOfRangeException>(() => far.IsWithin(far, -1));
        Throws<OverflowException>(() => far.Length());
        Throws<OverflowException>(() => far.LengthSquared());
    }

    private static void PickupCorrection() {
        const int duration = 64;
        const int collectTick = duration / 4;
        var start = new Fix3(Fix.FromRatio(90, 100), 0, 0);
        var end = new Fix3(Fix.FromRatio(130, 100), 0, 0);
        Fix line = 1;
        var collector = new PlayerRef(1);
        using var match = new Match<Fix3, bool>(
            1,
            frame => frame.State = start,
            frame => {
                ref var position = ref frame.State;
                position = Fix3.Lerp(start, end, Fix.FromRatio(frame.Tick, duration));
                if (position.X >= line && frame.Input(collector)) {
                    frame.Emit(position);
                }
            }
        );
        var session = match.Session;
        var awards = new List<TickEvent<Fix3>>();
        session.Events<Fix3>().Confirmed += awards.Add;
        for (int tick = 1; tick < collectTick; tick++) {
            session.Submit(tick, 0, false);
            Check(session.Advance());
        }
        Check(match.Verified.X < line && session.Advance());
        Check(match.Predicted.X == line && awards.Count == 0);
        session.Submit(collectTick, 0, true);
        session.Reconcile();
        Check(session.ReplayedTicks == 1 && awards is [{ Tick: collectTick }]);
        Check(awards[0].Value == new Fix3(line, 0, 0) && awards[0].Value == match.Verified);
    }

    private static void Trace() {
        const int ticks = 1024;
        Fix step = Fix.FromRatio(1, 64);
        Fix reach = Fix.FromRatio(3, 2);
        var position = Fix3.Zero;
        ulong hash = 14695981039346656037;
        void Mix(long value) => hash = unchecked((hash ^ (ulong)value) * 1099511628211);
        for (int tick = 1; tick <= ticks; tick++) {
            var target = new Fix3(tick % 9 - 4, tick % 5 - 2, tick % 7 - 3);
            var direction = (target - position).Normalized();
            position += direction * step;
            Mix(position.X.Raw);
            Mix(position.Y.Raw);
            Mix(position.Z.Raw);
            Mix(position.IsWithin(target, reach) ? 1 : 0);
        }
        Check(hash == 0xb356a6d11fd5b465);
        Console.WriteLine($"Fixed movement passed. {ticks} ticks, digest {hash:x16}.");
    }
}
