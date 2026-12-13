using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class QueryChecks {
    private readonly struct Blocked;
    private readonly record struct Poison(int Damage);
    private enum Status : byte { Healthy, Poisoned }

    [Filter]
    private ref partial struct Target {
        public readonly Entity Entity;
        public ref readonly Poison Effect;
        public ref Score Health;
    }

    [Filter]
    private ref partial struct CureTarget {
        public ref Status Status;
    }

    public static void Run() {
        Membership();
        SparseMembership();
        EnumBinding();
        Lifetimes();
        GrowthAndRestore(0);
        GrowthAndRestore(256);
        ReferenceComparison();
    }

    private static void EnumBinding() {
        using var frame = new OwnedFrame();
        var target = frame.Create();
        frame.Add(target, Status.Poisoned);
        frame.Create();
        foreach (var match in frame.Query<CureTarget>()) {
            Check(match.Status == Status.Poisoned);
            match.Status = Status.Healthy;
        }
        Check(frame.Read<Status>(target) == Status.Healthy);
    }

    private static Entity Spawn(Frame frame) {
        var e = frame.Create();
        frame.Add(e, new Poison(1));
        frame.Add(e, new Score(10));
        return e;
    }

    private static void Membership() {
        using var f = new OwnedFrame();
        var a = Spawn(f);
        var b = Spawn(f);
        var c = Spawn(f);
        var d = Spawn(f);
        var revived = Spawn(f);
        var blocked = Spawn(f);
        var added = Spawn(f);
        f.Remove<Poison>(added);
        f.Add<Blocked>(revived);
        var query = f.Query<Target>().With<Score>().Without<Blocked>();
        var seen = new List<Entity>();
        foreach (var target in query) {
            var e = target.Entity;
            seen.Add(e);
            if (e == a) {
                f.Remove<Poison>(c);
                f.Remove<Blocked>(revived);
                f.Add<Blocked>(blocked);
                f.Set(added, new Poison(2));
                f.Set(a, new Poison(4));
                Check(target.Effect.Damage == 4);
                foreach (var nested in f.Query().With<Score, Poison>()) {
                    if (nested == a) {
                        f.Destroy(d);
                        Check(Spawn(f).Index == d.Index);
                    }
                    Check(nested.Index != d.Index);
                }
            }
            if (e == b) {
                f.Add(c, new Poison(3));
                f.Remove<Poison>(c);
                f.Add(c, new Poison(6));
            }
            target.Health.Points -= target.Effect.Damage;
            f.Remove<Poison>(e);
        }
        Check(seen.SequenceEqual([a, b, c]));
        Check(f.Read<Score>(a).Points == 6);
        Check(f.Read<Score>(c).Points == 4);
        seen.Clear();
        foreach (var target in query) {
            seen.Add(target.Entity);
        }
        Check(seen.Count == 3 && seen[0].Index == d.Index && seen[1] == revived && seen[2] == added);
        Throws<ArgumentException>(() => f.Query<Target>().Without<Score>());
        Throws<ArgumentException>(() => f.Query().Without<Score>().With<Score>());
        foreach (bool reverse in new[] { false, true }) {
            var plan = reverse ? f.Query().With<Poison, Score>() : f.Query().With<Score, Poison>();
            f.Remove<Poison>(added);
            foreach (var e in plan) {
                Check(e != added);
                f.GetOrAdd<Poison>(added);
                int hits = 0;
                foreach (var current in plan) {
                    if (current == added) {
                        hits++;
                    }
                }
                Check(hits == 1);
            }
        }
    }

    private static void SparseMembership() {
        using var frame = new OwnedFrame();
        using var small = new OwnedFrame();
        small.Reserve<Score>(4096);
        var first = small.Create();
        small.Add(first, new Score(10));
        small.CopyTo(frame);

        var scores = frame.Query().With<Score>();
        var rare = frame.Query().With<Poison>();
        for (int pass = 0; pass < 3; pass++) {
            for (int i = 1; i < 260; i++) {
                var entity = frame.Create();
                Check(!frame.Has<Score>(entity) && !frame.Has<Poison>(entity));
                if (i == 129) {
                    frame.Add(entity, new Score(20));
                    frame.Add(entity, new Poison(1));
                }
            }

            int visits = 0;
            foreach (var runner in scores) {
                Check(runner == first);
                visits++;
                foreach (var target in rare) {
                    // The initial membership snapshot still contains the target. Recheck it before yielding.
                    Check(frame.Remove<Score>(target));
                }
            }
            Check(visits == 1);
            frame.Add(frame.Create(), new Score(30));
            small.CopyTo(frame);
            Check(frame.Singleton<Score>().Points == 10);
            foreach (var _ in rare) {
                throw new InvalidOperationException("A component survived restoring a smaller checkpoint.");
            }
        }
    }

    private static void Lifetimes() {
        using var frame = new OwnedFrame();
        using var destination = new OwnedFrame();
        Spawn(frame);
        foreach (var _ in frame.Query()) {
            Throws<InvalidOperationException>(() => frame.CopyTo(destination));
            Throws<InvalidOperationException>(() => destination.CopyTo(frame));
            break;
        }
        Throws<OperationCanceledException>(() => {
            foreach (var _ in frame.Query<Target>()) {
                throw new OperationCanceledException();
            }
        });
        var outer = frame.Query().GetEnumerator();
        var copy = outer;
        var inner = frame.Query().GetEnumerator();
        try {
            outer.Dispose();
            throw new Exception("Out-of-order disposal succeeded.");
        } catch (InvalidOperationException) {
        }
        inner.Dispose();
        outer.Dispose();
        var next = frame.Query().GetEnumerator();
        copy.Dispose();
        try {
            copy.MoveNext();
            throw new Exception("Closed iterator resumed.");
        } catch (ObjectDisposedException) {
        }
        Check(next.MoveNext());
        next.Dispose();
        frame.CopyTo(destination);
        Check(destination.Count == 1);
    }

    private static void GrowthAndRestore(int capacity) {
        using var f = new OwnedFrame();
        f.Reserve<Score>(capacity);
        var a = Spawn(f);
        var b = Spawn(f);
        var c = Spawn(f);
        f.Destroy(b);
        f.Destroy(c);
        using var saved = new OwnedFrame();
        f.CopyTo(saved);
        var plan = f.Query<Target>();
        int visits = 0;
        foreach (var target in plan) {
            visits++;
            for (int i = 0; i < 160; i++) {
                Spawn(f);
            }
            f.Add<Blocked>(a);
            target.Health.Points++;
            int count = 0;
            foreach (var _ in plan) {
                count++;
            }
            Check(count == 161);
        }
        Check(visits == 1 && f.Read<Score>(a).Points == 11);
        saved.CopyTo(f);
        Check(f.Count == 1 && !f.Has<Blocked>(a) && f.Read<Score>(a).Points == 10);
        Check(f.Create() == saved.Create());
        Check(f.Create() == saved.Create());
        Check(f.Create() == saved.Create());
        visits = 0;
        foreach (var e in plan) {
            Check(e.Entity == a);
            visits++;
        }
        Check(visits == 1);
    }

    private static void ReferenceComparison() {
        var random = new Random(23);
        using var frame = new OwnedFrame();
        using var checkpoint = new OwnedFrame();
        var entities = Enumerable.Range(0, 130).Select(_ => Spawn(frame)).ToArray();
        bool Matches(Entity e) => frame.Has<Score>(e) && frame.Has<Poison>(e) && !frame.Has<Blocked>(e);

        for (int pass = 0; pass < 100; pass++) {
            var expected = entities.Where(Matches).ToArray();
            int next = 0;
            foreach (var target in frame.Query<Target>().Without<Blocked>()) {
                while (next < expected.Length && !Matches(expected[next])) {
                    next++;
                }
                Check(next < expected.Length && target.Entity == expected[next++]);
                int i = random.Next(entities.Length);
                var e = entities[i];
                switch (random.Next(5)) {
                    case 0:
                        frame.Destroy(e);
                        entities[i] = Spawn(frame);
                        break;
                    case 1:
                        frame.Remove<Poison>(e);
                        break;
                    case 2:
                        frame.GetOrAdd<Poison>(e);
                        break;
                    case 3:
                        frame.GetOrAdd<Blocked>(e);
                        break;
                    case 4:
                        frame.Remove<Blocked>(e);
                        break;
                }
            }
            Check(!expected.Skip(next).Any(Matches));
            frame.CopyTo(checkpoint);
            checkpoint.CopyTo(frame);
        }
    }
}
