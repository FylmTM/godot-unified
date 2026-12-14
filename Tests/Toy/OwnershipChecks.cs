using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class OwnershipChecks {
    public static void Run() {
        CallbackLifetime();
        BorrowedViews();
        ExtensionOrder();
    }

    private static void CallbackLifetime() {
        Frame saved = null!;
        Entity player = default;
        Query savedQuery = default;
        using var session = new Session<int>(
            1,
            frame => {
                player = frame.Create();
                frame.Add<Score>(player);
                saved = frame;
                savedQuery = frame.Query().With<Score>();
            },
            frame => {
                ref var score = ref frame.Edit<Score>(player);
                score.Points++;
                frame.Emit(score.Points);
                if (frame.Tick == 2) {
                    throw new OperationCanceledException();
                }
            }
        );

        Check(saved is not IDisposable);
        Throws<InvalidOperationException>(() => saved.Reserve<Score>(10));
        Throws<InvalidOperationException>(() => saved.Create());
        Throws<InvalidOperationException>(() => saved.Add<Position>(player));
        Throws<InvalidOperationException>(() => saved.Edit<Score>(player));
        Throws<InvalidOperationException>(() => saved.GetOrAdd<Score>(player));
        Throws<InvalidOperationException>(() => saved.Set(player, new Score(3)));
        Throws<InvalidOperationException>(() => saved.Singleton<Score>());
        Throws<InvalidOperationException>(() => saved.Remove<Score>(player));
        Throws<InvalidOperationException>(() => saved.Destroy(player));
        Throws<InvalidOperationException>(() => savedQuery.GetEnumerator());

        session.Events<int>().Confirmed += _ => Throws<InvalidOperationException>(() => saved.Edit<Score>(player));
        session.Submit(1, 0, 0);
        Check(session.Advance());
        Check(session.Verified.Singleton<Score>().Points == 1);
        Throws<OperationCanceledException>(() => session.Advance());
        Throws<InvalidOperationException>(() => saved.Edit<Score>(player));
    }

    private static void BorrowedViews() {
        Throws<InvalidOperationException>(() => _ = default(ReadOnlyFrame).Tick);
        using var game = new Session<int>(
            1,
            frame => frame.Add<Score>(frame.Create()),
            frame => {
                ref var score = ref frame.Singleton<Score>();
                score.Points += frame.Input(0);
            },
            predictionWindow: 1
        );
        var initial = game.Verified;
        var query = initial.Query().With<Score>();
        game.Submit(1, 0, 5);
        Check(game.Advance());

        // A retired checkpoint cannot lend a new iterator, even before its next write.
        Throws<InvalidOperationException>(() => initial.Query().GetEnumerator());
        Throws<InvalidOperationException>(() => query.GetEnumerator());
        Check(game.Advance());

        // Tick two's prediction reused the checkpoint for verified tick zero.
        Check(game.Verified.Tick == 1 && game.Predicted.Tick == 2);
        Throws<InvalidOperationException>(() => _ = initial.Tick);
        Throws<InvalidOperationException>(() => initial.Singleton<Score>());
        Throws<InvalidOperationException>(() => query.GetEnumerator());
        Throws<InvalidOperationException>(() => query.With<PlayerRef>());
        Throws<InvalidOperationException>(() => query.Without<PlayerRef>());

        var prediction = game.Predicted;
        Check(prediction.Singleton<Score>().Points == 10);
        game.Submit(2, 0, 3);
        game.Reconcile();
        Throws<InvalidOperationException>(() => prediction.Singleton<Score>());
        var corrected = game.Verified;
        Check(corrected.Tick == 2 && corrected.Singleton<Score>().Points == 8);
        game.Dispose();
        Throws<InvalidOperationException>(() => _ = corrected.Count);
        Throws<ObjectDisposedException>(() => _ = game.Predicted);
        Throws<ObjectDisposedException>(() => _ = game.Verified);
    }

    // Applying a bonus before doubling the score makes callback order observable.
    private sealed class Bonus : IFrameExtension {
        public IFrameExtension CreateCopy() => new Bonus();
        public void CopyTo(IFrameExtension destination) { }
        public void Dispose() { }
        public void OnDestroy(Frame frame, Entity entity) {
            ref var score = ref frame.Singleton<Score>();
            score.Points++;
        }
    }

    private sealed class DoubleScore : IFrameExtension {
        public IFrameExtension CreateCopy() => new DoubleScore();
        public void CopyTo(IFrameExtension destination) { }
        public void Dispose() { }
        public void OnDestroy(Frame frame, Entity entity) {
            ref var score = ref frame.Singleton<Score>();
            score.Points *= 2;
        }
    }

    private static void ExtensionOrder() {
        using var source = new OwnedFrame();
        using var target = new OwnedFrame();
        source.Add<Score>(source.Create());
        source.Attach(new Bonus());
        source.Attach(new DoubleScore());
        Throws<InvalidOperationException>(() => StateHash.Match(new ReadOnlyFrame(source)));
        var multiplier = target.Attach(new DoubleScore());
        var bonus = target.Attach(new Bonus());
        source.CopyTo(target);
        Check(target.Extension<Bonus>() == bonus && target.Extension<DoubleScore>() == multiplier);
        target.Destroy(target.Create());
        Check(target.Singleton<Score>().Points == 2);

        foreach (bool late in new[] { false, true }) {
            using var game = new Session<int>(
                1,
                frame => frame.Add<Score>(frame.Create()),
                frame => {
                    frame.Attach(new Bonus());
                    frame.Attach(new DoubleScore());
                    ref var score = ref frame.Singleton<Score>();
                    score.Points = frame.Input(0);
                    frame.Destroy(frame.Create());
                    frame.Emit(score.Points);
                }
            );
            var confirmed = new List<int>();
            game.Events<int>().Confirmed += notice => confirmed.Add(notice.Value);
            if (late) {
                Check(game.Advance());
            }
            game.Submit(1, 0, 3);
            if (late) {
                game.Reconcile();
            } else {
                Check(game.Advance());
            }
            Check(game.ReplayedTicks == (late ? 1 : 0));
            Check(game.Verified.Singleton<Score>().Points == 8 && confirmed is [8]);
        }
    }
}
