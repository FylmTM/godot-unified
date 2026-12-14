using System.Runtime.CompilerServices;
using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class SessionChecks {
    public static void Run() {
        CompoundInput();
        VerifyRollback();
        WindowAndDuplicates();
        EventChanges();
        LateEventSubscriptions();
        Extensions();
        Failures();
        foreach (int window in new[] { 1, 2, 8, 24 }) {
            DelayedInputs(window);
        }
    }

    private static void VerifyRollback() {
        int outside = 0;
        int published = 0;
        using var effects = new Session<int>(1, _ => { }, frame => frame.Emit(++outside)) { VerifyRollback = true };
        effects.Events<int>().Emitted += _ => published++;
        Throws<InvalidDataException>(() => effects.Advance());
        Check(published == 0);
        using var state = new Session<int>(1, frame => frame.Add<int>(frame.Create()), frame => {
            ref var counter = ref frame.Singleton<int>();
            counter = ++outside;
        }) { VerifyRollback = true };
        state.Submit(1, 0, 0);
        Throws<InvalidDataException>(() => state.Advance());
        Check(state.Verified.Tick == 0);
    }

    [InlineArray(2)]
    private struct Slots {
        private int _first;
    }

    private readonly record struct ArrayCommand(Slots Cards);
    private readonly record struct Play(int First, int Second);

    private static void CompoundInput() {
        bool initialized = false;
        Throws<InvalidOperationException>(() => new Session<ArrayCommand>(1, _ => initialized = true, _ => { }));
        Check(!initialized);
        using (var events = new Session<int>(1, _ => { }, f => f.Emit(new ArrayCommand()))) {
            events.Submit(1, 0, 0);
            Throws<InvalidOperationException>(() => events.Advance());
        }

        using var session = new Session<Play>(
            1,
            _ => { },
            f => {
                f.Emit(f.Input(0).First);
                f.Emit(f.Input(0).Second);
            }
        );
        var confirmed = new List<int>();
        session.Events<int>().Confirmed += notice => confirmed.Add(notice.Value);
        session.Submit(1, 0, new Play(2, 3));
        Check(session.Advance() && session.Advance());
        session.Submit(2, 0, new Play(2, 4));
        session.Reconcile();
        Check(session.ReplayedTicks == 1 && confirmed.SequenceEqual([2, 3, 2, 4]));
    }

    private static void WindowAndDuplicates() {
        int initializations = 0;
        int updates = 0;
        using var session = new Session<int>(
            2,
            f => {
                initializations++;
                Check(f.Tick == 0 && f.SlotCount == 2);
            },
            f => {
                updates++;
                f.Emit(f.Input(0) + f.Input(1));
            },
            predictionWindow: 2
        );
        var confirmed = new List<int>();
        session.Events<int>().Confirmed += notice => {
            Check(notice.Tick == session.Verified.Tick && notice.Index == 0);
            confirmed.Add(notice.Value);
        };

        Throws<ArgumentOutOfRangeException>(() => session.Submit(0, 0, 1));
        Throws<ArgumentOutOfRangeException>(() => session.Submit(1, 2, 1));
        Throws<ArgumentOutOfRangeException>(() => session.Submit(3, 0, 1));
        Check(session.Submit(2, 0, 4));
        Check(!session.Submit(2, 0, 4));
        Throws<InvalidOperationException>(() => session.Submit(2, 0, 5));
        Check(session.Advance() && session.Advance() && !session.Advance());
        Check(session.Predicted.Tick == 2 && session.Verified.Tick == 0);
        session.Submit(1, 1, 0);
        session.Submit(2, 1, 0);
        session.Reconcile();
        Check(updates == 2 && confirmed.Count == 0);
        session.Submit(1, 0, 0);
        Check(session.Advance());
        Check(confirmed.SequenceEqual([0, 4]));
        Check(session.Verified.Tick == 2 && session.ReplayedTicks == 0);
        Check(!session.Submit(1, 0, 99));
        session.Submit(3, 0, 4);
        session.Submit(3, 1, 0);
        session.Reconcile();
        Check(confirmed.SequenceEqual([0, 4, 4]) && updates == 3 && initializations == 1);
    }

    private static void EventChanges() {
        using var session = new Session<int>(
            1,
            _ => { },
            f => {
                f.Emit(10);
                if (f.Input(0) >= 0) {
                    f.Emit(20 + f.Input(0));
                }
            }
        );
        var notices = new List<(char Kind, int Tick, int Index, int Value)>();
        session.Events<int>().Emitted += e => notices.Add(('+', e.Tick, e.Index, e.Value));
        session.Events<int>().Retracted += e => notices.Add(('-', e.Tick, e.Index, e.Value));
        session.Events<int>().Confirmed += e => notices.Add(('!', e.Tick, e.Index, e.Value));
        Check(session.Advance() && session.Advance());
        Check(notices.Count == 4);
        notices.Clear();
        session.Submit(2, 0, 5);
        session.Submit(1, 0, -1);
        session.Reconcile();
        Check(session.ReplayedTicks == 2);
        Check(notices.SequenceEqual([
            ('-', 1, 1, 20), ('-', 2, 1, 20), ('+', 2, 1, 25),
            ('!', 1, 0, 10), ('!', 2, 0, 10), ('!', 2, 1, 25)
        ]));
        notices.Clear();
        session.Reconcile();
        Check(notices.Count == 0);
    }

    private static void LateEventSubscriptions() {
        using var session = new Session<int>(1, _ => { }, frame => frame.Emit(frame.Input(0)));
        Check(session.Advance());
        var confirmed = new List<int>();
        session.Events<int>().Confirmed += notice => confirmed.Add(notice.Value);
        session.Submit(1, 0, 0);
        session.Reconcile();
        Check(confirmed is [0]);

        Check(session.Advance());
        session.Submit(2, 0, 3);
        session.Reconcile();
        Check(confirmed is [0, 3]);

        Check(session.Advance());
        var retracted = new List<int>();
        session.Events<int>().Retracted += notice => retracted.Add(notice.Value);
        session.Submit(3, 0, 5);
        session.Reconcile();
        Check(retracted is [3] && confirmed is [0, 3, 5]);
    }

    // Independently compute each verified tick. Each batch fills the ring, arrives out of order and
    // contains duplicates. Intermediate predictions must reflect the latest known input for each player.
    private static void DelayedInputs(int window) {
        const int players = 3;
        const int batches = 64;
        var random = new Random(774 + window);
        Entity counter = default;
        using var session = new Session<Input>(
            players,
            f => {
                counter = f.Create();
                f.Add<Score>(counter);
            },
            f => {
                ref var score = ref f.Edit<Score>(counter);
                for (int p = 0; p < f.SlotCount; p++) {
                    var input = f.Input(p);
                    score.Points = unchecked(31 * score.Points + input.Move);
                    if (input.Dash) {
                        f.Emit(p);
                    }
                }
            },
            predictionWindow: window,
            predict: last => new Input(last.Move)
        );

        int ticks = window * batches;
        var inputs = new Input[ticks + 1, players];
        var received = new bool[ticks + 1, players];
        var scores = new int[ticks + 1];
        var expected = new List<TickEvent<int>>();
        var confirmed = new List<TickEvent<int>>();
        var visible = new Dictionary<(int Tick, int Index), int>();
        for (int tick = 1; tick <= ticks; tick++) {
            int value = scores[tick - 1];
            int ordinal = 0;
            for (int p = 0; p < players; p++) {
                var input = new Input(random.Next(-1, 2), random.Next(4) == 0);
                inputs[tick, p] = input;
                value = unchecked(31 * value + input.Move);
                if (input.Dash) {
                    expected.Add(new TickEvent<int>(tick, ordinal++, p));
                }
            }
            scores[tick] = value;
        }

        session.Events<int>().Emitted += notice => visible.Add((notice.Tick, notice.Index), notice.Value);
        session.Events<int>().Retracted += notice => Check(visible.Remove((notice.Tick, notice.Index), out int value) && value == notice.Value);
        session.Events<int>().Confirmed += notice => {
            Check(visible.Remove((notice.Tick, notice.Index), out int value) && value == notice.Value);
            Check(session.Verified.Read<Score>(counter).Points == scores[notice.Tick]);
            confirmed.Add(notice);
        };
        var deliveries = new (int Tick, int Player)[window * players];
        for (int start = 0; start < ticks; start += window) {
            for (int i = 0; i < window; i++) {
                for (int p = 0; p < players; p++) {
                    deliveries[i * players + p] = (start + i + 1, p);
                }
                Check(session.Advance());
            }

            random.Shuffle(deliveries);
            foreach (var (tick, player) in deliveries) {
                received[tick, player] = true;
                Check(session.Submit(tick, player, inputs[tick, player]));
                Check(!session.Submit(tick, player, inputs[tick, player]));
                session.Reconcile();

                int prediction = scores[start];
                var held = new int[players];
                for (int p = 0; p < players; p++) {
                    held[p] = inputs[start, p].Move;
                }
                for (int t = start + 1; t <= start + window; t++) {
                    for (int p = 0; p < players; p++) {
                        if (received[t, p]) {
                            held[p] = inputs[t, p].Move;
                        }
                        prediction = unchecked(31 * prediction + held[p]);
                    }
                }
                Check(session.Predicted.Read<Score>(counter).Points == prediction);
                Check(session.Verified.Read<Score>(counter).Points == scores[session.Verified.Tick]);
            }
            Check(session.Verified.Tick == start + window && visible.Count == 0);
        }
        Check(confirmed.SequenceEqual(expected));
    }

    private sealed class Counter : IFrameExtension {
        public int Value;
        public bool Disposed;
        public IFrameExtension CreateCopy() => new Counter { Value = Value };
        public void CopyTo(IFrameExtension destination) => ((Counter)destination).Value = Value;
        public void OnDestroy(Frame frame, Entity entity) => Value += frame.Read<Score>(entity).Points;
        public void Dispose() => Disposed = true;
    }

    private static void Extensions() {
        using var blank = new OwnedFrame();
        using var checkpoint = new OwnedFrame();
        using var live = new OwnedFrame();
        var counter = live.Attach(new Counter());
        Throws<InvalidOperationException>(() => live.Attach(new Counter()));
        var e = live.Create();
        live.Add(e, new Score(12));
        live.CopyTo(checkpoint);
        live.Destroy(e);
        Check(counter.Value == 12 && checkpoint.Extension<Counter>().Value == 0);
        checkpoint.CopyTo(live);
        Check(live.Extension<Counter>() == counter && counter.Value == 0);
        blank.CopyTo(live);
        Check(counter.Disposed && !live.TryGetExtension<Counter>(out _));
        Throws<InvalidOperationException>(() => live.Extension<Counter>());
    }

    private static void Failures() {
        using var busy = new Session<int>(1, frame => frame.Create(), _ => { });
        foreach (var _ in busy.Verified.Query()) {
            Throws<InvalidOperationException>(() => busy.Advance());
            Throws<InvalidOperationException>(busy.Dispose);
            break;
        }
        Check(busy.Advance());
        foreach (var _ in busy.Predicted.Query()) {
            Throws<InvalidOperationException>(busy.Reconcile);
            break;
        }
        Check(busy.Advance());

        Throws<ArgumentOutOfRangeException>(() => new Session<int>(0, _ => { }, _ => { }));
        Throws<ArgumentOutOfRangeException>(() => new Session<int>(1, _ => { }, _ => { }, 0));
        using var session = new Session<int>(1, _ => { }, f => f.Emit(f.Input(1)));
        Throws<ArgumentOutOfRangeException>(() => session.Advance());
        Throws<InvalidOperationException>(() => session.Reconcile());
        session.Dispose();
        Throws<ObjectDisposedException>(() => session.Advance());

        var extension = new Counter();
        Throws<InvalidOperationException>(() => new Session<int>(
            1,
            f => {
                f.Attach(extension);
                f.Emit(1);
            },
            _ => { }
        ));
        Check(extension.Disposed);
        using var nested = new Session<int>(1, _ => { }, f => f.Emit(1));
        nested.Events<int>().Emitted += _ => Throws<InvalidOperationException>(() => nested.Advance());
        Check(nested.Advance());
    }
}
