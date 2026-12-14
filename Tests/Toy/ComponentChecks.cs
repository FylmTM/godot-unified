using System.Runtime.CompilerServices;
using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal record struct Position(int X);
internal record struct Score(int Points);

internal static class ComponentChecks {
    private readonly record struct Poison(int Damage);

    private record struct Health(int Points) {
        public Health() : this(100) { }
    }

    [InlineArray(64)]
    private struct Bag {
        private int _first;
    }

    public static void Run() {
        Components();
        ComponentInitialization();
        CorrectedInitialization();
        CorrectedReplacement();
        RestoreFreeSlots();
        InventoryCopies();
        Singletons();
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
        static Session<int> Start() => new(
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
        late.Events<int>().Retracted += notice => retracted.Add(notice.Value);
        late.Events<int>().Confirmed += notice => confirmed.Add(notice.Value);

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
        using var session = new Session<int>(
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
        session.Events<Poison>().Retracted += notice => retracted.Add(notice.Value);
        session.Events<Poison>().Confirmed += notice => confirmed.Add(notice.Value);

        session.Submit(1, 0, 3);
        Check(session.Advance() && session.Advance());
        Check(session.Predicted.Singleton<Poison>().Damage == 3);
        session.Submit(2, 0, 9);
        session.Reconcile();

        Check(session.ReplayedTicks == 1 && session.Verified.Singleton<Poison>().Damage == 9);
        Check(retracted is [{ Damage: 3 }] && confirmed is [{ Damage: 3 }, { Damage: 9 }]);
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
}
