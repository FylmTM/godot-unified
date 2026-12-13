using System.Runtime.CompilerServices;
using Unified;
using static Toy.Program;

namespace Toy;

internal static partial class QueryChecks {
    private readonly struct Blocked;
    private readonly record struct Poison(int Damage);
    private enum Status : byte { Healthy, Poisoned }

    private record struct Health(int Points) {
        public Health() : this(100) { }
    }

    [InlineArray(64)]
    private struct Bag {
        private int _first;
    }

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
        Components();
        ComponentInitialization();
        CorrectedInitialization();
        CorrectedReplacement();
        Membership();
        SparseMembership();
        EnumBinding();
        Lifetimes();
        GrowthAndRestore(0);
        GrowthAndRestore(256);
        RestoreFreeSlots();
        InventoryCopies();
        Singletons();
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

    private static void Components() {
        using var frame = new OwnedFrame();
        Check(frame.Count == 0 && !frame.Exists(default));
        foreach (var _ in frame.Query()) {
            throw new InvalidOperationException("Empty frame returned an entity.");
        }

        var e = frame.Create();
        Check(!frame.Has<Score>(e) && !frame.TryRead<Score>(e, out _));
        Throws<InvalidOperationException>(() => frame.Read<Score>(e));
        ref var score = ref frame.GetOrAdd<Score>(e);
        score.Points = 7;
        Check(frame.GetOrAdd<Score>(e).Points == 7);
        Check(frame.TryRead<Score>(e, out var copy) && copy.Points == 7);
        copy.Points++;
        Check(frame.Read<Score>(e).Points == 7);
        Throws<InvalidOperationException>(() => frame.Add<Score>(e));
        Check(frame.Remove<Score>(e) && !frame.Remove<Score>(e));
        Check(frame.GetOrAdd<Score>(e).Points == 0);
        frame.Destroy(e);
        Check(!frame.Exists(e) && !frame.TryRead<Score>(e, out _));
        var replacement = frame.Create();
        Check(replacement.Index == e.Index && replacement != e);
        Check(!frame.Has<Score>(replacement));
        Throws<InvalidOperationException>(() => frame.Add<Score>(e));
        Throws<InvalidOperationException>(() => frame.GetOrAdd(e, new Score(3)));
        Throws<InvalidOperationException>(() => frame.Set(e, new Score(3)));
        Check(!frame.Has<Score>(replacement));
        Throws<InvalidOperationException>(() => frame.Destroy(e));
        Throws<InvalidOperationException>(() => frame.Edit<Score>(e));
        Throws<ArgumentOutOfRangeException>(() => frame.Reserve(-1));
    }

    private static void ComponentInitialization() {
        using var frame = new OwnedFrame();
        var entity = frame.Create();
        Check(frame.Add<Health>(entity).Points == 0);
        Check(frame.Remove<Health>(entity));
        Check(frame.Add(entity, new Health()).Points == 100);
        Check(frame.Remove<Health>(entity));
        Check(frame.GetOrAdd<Health>(entity).Points == 0);
        Check(frame.Remove<Health>(entity));

        ref var health = ref frame.GetOrAdd(entity, new Health(7));
        health.Points++;
        Check(frame.GetOrAdd(entity, new Health()).Points == 8);
        Check(frame.Read<Health>(entity).Points == 8);
    }

    private static void CorrectedInitialization() {
        // A late input restores saved health before the first healing tick.
        static Session<int, int> Start() => new(
            1,
            _ => { },
            frame => {
                var entity = frame.Create();
                int savedHealth = frame.Input(0);
                if (savedHealth > 0) {
                    frame.Add(entity, new Health(savedHealth));
                }

                ref var health = ref frame.GetOrAdd(entity, new Health());
                health.Points++;
                frame.Emit(health.Points);
            }
        );

        using var clean = Start();
        using var late = Start();
        var retracted = new List<int>();
        var confirmed = new List<int>();
        late.Retracted += notice => retracted.Add(notice.Value);
        late.Confirmed += notice => confirmed.Add(notice.Value);

        clean.Submit(1, 0, 7);
        Check(clean.Advance() && late.Advance());
        Check(late.Predicted.Singleton<Health>().Points == 101);
        late.Submit(1, 0, 7);
        late.Reconcile();

        Check(late.ReplayedTicks == 1 && late.Verified.Singleton<Health>().Points == 8);
        Check(late.Verified.Singleton<Health>() == clean.Verified.Singleton<Health>());
        Check(retracted is [101] && confirmed is [8]);
    }

    private static void CorrectedReplacement() {
        // Each application replaces the previous poison, including a corrected prediction.
        using var session = new Session<int, Poison>(
            1,
            frame => frame.Add<Score>(frame.Create()),
            frame => {
                foreach (var target in frame.Query().With<Score>()) {
                    frame.Set(target, new Poison(frame.Input(0)));
                    frame.Emit(frame.Read<Poison>(target));
                }
            }
        );
        var retracted = new List<Poison>();
        var confirmed = new List<Poison>();
        session.Retracted += notice => retracted.Add(notice.Value);
        session.Confirmed += notice => confirmed.Add(notice.Value);

        session.Submit(1, 0, 3);
        Check(session.Advance() && session.Advance());
        Check(session.Predicted.Singleton<Poison>().Damage == 3);
        session.Submit(2, 0, 9);
        session.Reconcile();

        Check(session.ReplayedTicks == 1 && session.Verified.Singleton<Poison>().Damage == 9);
        Check(retracted is [{ Damage: 3 }] && confirmed is [{ Damage: 3 }, { Damage: 9 }]);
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

    private static void RestoreFreeSlots() {
        using var live = new OwnedFrame();
        using var checkpoint = new OwnedFrame();
        var entities = Enumerable.Range(0, 257).Select(_ => live.Create()).ToArray();
        // Reuse a checkpoint with an empty, growing, shrinking and empty free list.
        foreach (int count in new[] { 0, 1, 17, 200, 257, 3, 0 }) {
            for (int i = 0; i < count; i++) {
                live.Destroy(entities[i]);
            }
            live.CopyTo(checkpoint);
            for (int i = count - 1; i >= 0; i--) {
                live.Create();
            }
            checkpoint.CopyTo(live);
            Check(live.Count == entities.Length - count);
            for (int i = count - 1; i >= 0; i--) {
                var previous = entities[i];
                var replacement = live.Create();
                Check(replacement.Index == previous.Index && replacement.Generation == previous.Generation + 1);
                entities[i] = replacement;
            }
            Check(live.Count == entities.Length);
        }
    }

    private static void Singletons() {
        using var frame = new OwnedFrame();
        using var copy = new OwnedFrame();
        Throws<InvalidOperationException>(() => frame.Singleton<Score>());
        var entities = Enumerable.Range(0, 130).Select(_ => frame.Create()).ToArray();
        var last = entities[^1];
        frame.Add(last, new Score(41));
        frame.Singleton<Score>().Points++;
        frame.CopyTo(copy);
        foreach (var other in new[] { entities[0], entities[^2] }) {
            frame.Add<Score>(other);
            Throws<InvalidOperationException>(() => frame.Singleton<Score>());
            frame.Remove<Score>(other);
        }
        frame.Destroy(last);
        Throws<InvalidOperationException>(() => frame.Singleton<Score>());
        copy.CopyTo(frame);
        Check(frame.Singleton<Score>().Points == 42);
        frame.Dispose();
        Throws<ObjectDisposedException>(() => frame.Singleton<Score>());
    }

    private static void InventoryCopies() {
        using var frame = new OwnedFrame();
        using var copy = new OwnedFrame();
        var players = Enumerable.Range(0, 130).Select(_ => frame.Create()).ToArray();
        foreach (int count in new[] { 1, 8, 9, 64, 0, 4 }) {
            foreach (var e in players) {
                if ((e.Index & 63) >= 64 - count) {
                    ref var bag = ref frame.GetOrAdd<Bag>(e);
                    bag[0] = count;
                    bag[63] = e.Index;
                } else {
                    frame.Remove<Bag>(e);
                }
            }
            frame.CopyTo(copy);
            foreach (var e in players) {
                Check(copy.Has<Bag>(e) == frame.Has<Bag>(e));
                if (frame.Has<Bag>(e)) {
                    frame.Edit<Bag>(e)[63] = -1;
                    Check(copy.Read<Bag>(e)[0] == count && copy.Read<Bag>(e)[63] == e.Index);
                }
            }
            copy.CopyTo(frame);
        }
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
