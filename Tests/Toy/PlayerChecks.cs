using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class PlayerChecks {
    private static readonly PlayerRef Alice = new(17);
    private static readonly PlayerRef Bob = new(42);

    public static void Run() {
        FixedRoster();
        ValidateAssignments();
        CorrectOwner();
        MoveBeforeVacancy();
        InterruptedPrediction();
        foreach (int window in new[] { 1, 2, 8 }) {
            ShuffledInputs(window);
        }
    }

    private static void FixedRoster() {
        using var session = new Session<int>(2, _ => { }, frame => {
            var player = frame.PlayerAt(1);
            Check(frame.SlotOf(player) == 1 && frame.Input(player) == 7);
        });
        var initial = session.Verified;
        Check(initial.SlotCount == 2 && initial.PlayerAt(0) != initial.PlayerAt(1));
        Check(initial.PlayerAt(0) != default && initial.SlotOf(default) == -1);
        Throws<ArgumentOutOfRangeException>(() => initial.PlayerAt(-1));
        Throws<ArgumentOutOfRangeException>(() => initial.PlayerAt(2));
        Throws<InvalidOperationException>(() => session.Submit(1, 0, Alice, 1));
        session.Submit(1, 1, 7);
        Check(session.Advance());
    }

    private static void ValidateAssignments() {
        Throws<ArgumentOutOfRangeException>(() => new PlayerRef(0));
        Throws<ArgumentOutOfRangeException>(() => new PlayerRef(-1));
        Throws<ArgumentException>(() => new Session<int>([], _ => { }, _ => { }));
        Throws<ArgumentException>(() => new Session<int>([Alice, Alice], _ => { }, _ => { }));

        PlayerRef[] initial = [Alice, default];
        using var session = new Session<int>(
            initial,
            frame => Check(frame.PlayerAt(0) == Alice),
            frame => {
                Check(frame.PlayerAt(1) == default && frame.Input(1) == 0);
                Throws<InvalidOperationException>(() => frame.Input(Alice));
                Throws<InvalidOperationException>(() => frame.Input(default(PlayerRef)));
            }
        );
        initial[0] = Bob;
        Check(session.Verified.PlayerAt(0) == Alice);
        Throws<InvalidOperationException>(() => session.Submit(1, 0, 0));
        Throws<ArgumentException>(() => session.Submit(1, 1, default, 9));
        Check(session.Submit(1, 0, Bob, 1));
        Check(!session.Submit(1, 0, Bob, 1));
        Throws<InvalidOperationException>(() => session.Submit(1, 0, Alice, 1));
        Throws<InvalidOperationException>(() => session.Submit(1, 1, Bob, 1));
        Check(session.Submit(1, 1, default, 0) && session.Advance());
        Check(session.Verified.Tick == 1 && session.Verified.PlayerAt(0) == Bob);
    }

    // The same control arrives from a different person. The old owner reconnects in the second slot.
    private static void CorrectOwner() {
        using var session = new Session<int>(
            [Alice, default],
            frame => {
                foreach (var member in new[] { Alice, Bob }) {
                    var entity = frame.Create();
                    frame.Add(entity, member);
                    frame.Add<Score>(entity);
                }
            },
            frame => {
                foreach (var entity in frame.Query().With<PlayerRef, Score>()) {
                    var member = frame.Read<PlayerRef>(entity);
                    if (frame.SlotOf(member) < 0 || frame.Input(member) == 0) {
                        continue;
                    }
                    ref var score = ref frame.Edit<Score>(entity);
                    score.Points++;
                    frame.Emit(member);
                }
            }
        );
        var confirmed = new List<PlayerRef>();
        var retracted = new List<PlayerRef>();
        session.Events<PlayerRef>().Confirmed += notice => {
            Check(session.Verified.PlayerAt(0) == notice.Value);
            confirmed.Add(notice.Value);
        };
        session.Events<PlayerRef>().Retracted += notice => retracted.Add(notice.Value);
        session.Submit(1, 0, Alice, 1);
        session.Submit(1, 1, default, 0);
        Check(session.Advance());
        session.Submit(2, 1, default, 0);
        Check(session.Advance());
        var prediction = session.Predicted;
        session.Submit(2, 0, Bob, 1);
        Check(prediction.PlayerAt(0) == Alice && session.Verified.SlotOf(Bob) == -1);
        session.Reconcile();
        Throws<InvalidOperationException>(() => prediction.SlotOf(Alice));
        Check(session.ReplayedTicks == 1 && session.Verified.SlotOf(Alice) == -1);
        Check(retracted.SequenceEqual([Alice]) && confirmed.SequenceEqual([Alice, Bob]));

        session.Submit(3, 0, Bob, 0);
        session.Submit(3, 1, Alice, 0);
        Check(session.Advance());
        var verified = session.Verified;
        Check(verified.SlotOf(Alice) == 1 && verified.SlotOf(Bob) == 0);
        foreach (var entity in verified.Query().With<PlayerRef>()) {
            Check(verified.Read<Score>(entity).Points == 1);
        }
    }

    private static void MoveBeforeVacancy() {
        using var session = new Session<int>(
            [Alice, default],
            _ => { },
            frame => {
                if (frame.Tick >= 2) {
                    Check(frame.PlayerAt(0) == default && frame.Input(0) == 0);
                    Check(frame.SlotOf(Alice) == 1 && frame.Input(Alice) == 3);
                }
            },
            predict: last => last + 1
        );
        session.Submit(1, 0, Alice, 8);
        session.Submit(1, 1, default, 0);
        Check(session.Advance());
        session.Submit(2, 1, Alice, 3);
        Check(session.Advance() && session.Verified.Tick == 1);
        session.Submit(2, 0, default, 0);
        session.Reconcile();
        Check(session.Verified.Tick == 2 && session.ReplayedTicks == 0);
    }

    private static void InterruptedPrediction() {
        // Predicting slot 1 fails after a replacement was submitted for slot 0.
        // No update ran, so the session must not expose the new owner at tick zero.
        using var session = new Session<int>(
            [Alice, Bob],
            _ => { },
            _ => throw new InvalidOperationException("The update should not have started."),
            predict: _ => throw new OperationCanceledException()
        );
        session.Submit(1, 0, new PlayerRef(99), 4);
        Throws<OperationCanceledException>(() => session.Advance());
        var predicted = session.Predicted;
        Check(predicted.Tick == 0 && predicted.PlayerAt(0) == Alice && predicted.PlayerAt(1) == Bob);
        Check(session.Verified.Tick == 0 && session.Verified.PlayerAt(0) == Alice);
        Throws<InvalidOperationException>(session.Reconcile);
    }

    private readonly record struct Assignment(int Tick, int Slot, PlayerRef Member, int Input);

    private static void ShuffledInputs(int window) {
        static Session<int> Start(int depth) => new(
            [default, default, default],
            frame => frame.Add<Score>(frame.Create()),
            frame => {
                ref var score = ref frame.Singleton<Score>();
                for (int slot = 0; slot < frame.SlotCount; slot++) {
                    var player = frame.PlayerAt(slot);
                    if (player == default) {
                        Check(frame.Input(slot) == 0);
                        continue;
                    }
                    Check(frame.SlotOf(player) == slot);
                    score.Points = unchecked(score.Points * 31 + player.Id + frame.Input(player));
                    frame.Emit(player);
                }
            },
            predictionWindow: depth
        );

        using var clean = Start(window);
        using var late = Start(window);
        var expected = new List<TickEvent<PlayerRef>>();
        var confirmed = new List<TickEvent<PlayerRef>>();
        clean.Events<PlayerRef>().Confirmed += expected.Add;
        late.Events<PlayerRef>().Confirmed += confirmed.Add;
        var random = new Random(807 + window);
        PlayerRef[] pool = [Alice, Bob, new(3), new(1), default, default];
        var pending = new Assignment[window * clean.SlotCount];
        for (int batch = 0; batch < 32; batch++) {
            int count = 0;
            for (int i = 0; i < window; i++) {
                int tick = clean.Verified.Tick + 1;
                random.Shuffle(pool);
                for (int slot = 0; slot < clean.SlotCount; slot++) {
                    var owner = pool[slot];
                    int input = owner == default ? 0 : random.Next(3);
                    clean.Submit(tick, slot, owner, input);
                    pending[count++] = new Assignment(tick, slot, owner, input);
                }
                Check(clean.Advance() && late.Advance());
            }
            random.Shuffle(pending);
            foreach (var item in pending) {
                late.Submit(item.Tick, item.Slot, item.Member, item.Input);
                late.Reconcile();
            }
            Check(late.Verified.Tick == clean.Verified.Tick);
            Check(late.Verified.Singleton<Score>() == clean.Verified.Singleton<Score>());
            for (int slot = 0; slot < clean.SlotCount; slot++) {
                Check(late.Verified.PlayerAt(slot) == clean.Verified.PlayerAt(slot));
            }
        }
        Check(confirmed.SequenceEqual(expected));
    }
}
