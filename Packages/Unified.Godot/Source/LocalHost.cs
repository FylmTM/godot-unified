namespace Unified.Godot;

internal sealed class LocalHost<TState, TInput, TEvent> : GameHost<TState, TInput, TEvent>
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private readonly Func<int, PlayerRef, TInput> _sample;
    private readonly Predicate<TState>? _finished;
    private readonly int _slot;
    private readonly int _delay;
    private readonly Predicate<TInput>? _delayWhen;
    private readonly Queue<(int Tick, TInput Input)> _pending;

    internal LocalHost(
        Match<TState, TInput, TEvent> match,
        int tickRate,
        Func<int, PlayerRef, TInput> sample,
        int delayTicks,
        int delayedSlot,
        Predicate<TState>? finished,
        Predicate<TInput>? delayWhen
    ) : base(match, tickRate, PlayMode.Local) {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentOutOfRangeException.ThrowIfNegative(delayTicks);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delayTicks, Session.PredictionWindow);
        ArgumentOutOfRangeException.ThrowIfNegative(delayedSlot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(delayedSlot, Session.SlotCount);
        _sample = sample;
        _finished = finished;
        _slot = delayedSlot;
        _delay = delayTicks;
        _delayWhen = delayWhen;
        _pending = new(delayTicks);
        Finished = _finished?.Invoke(Verified) == true;
    }

    public override bool Drain() {
        if (Finished || !_pending.TryDequeue(out var input)) {
            return false;
        }
        Submit(input.Tick, _slot, input.Input);
        Session.Reconcile();
        Finished = _finished?.Invoke(Verified) == true;
        ObserveReplay();
        return true;
    }

    public override void Flush() {
        if (Finished) {
            return;
        }
        while (_pending.Count > 1) {
            var input = _pending.Dequeue();
            Submit(input.Tick, _slot, input.Input);
        }
        Drain();
    }

    private void Submit(int tick, int slot, TInput input) {
        if (Session.TracksMembers) {
            Session.Submit(tick, slot, Session.Predicted.PlayerAt(slot), input);
        } else {
            Session.Submit(tick, slot, input);
        }
    }

    private protected override bool Advance() {
        if (_pending.TryPeek(out var next) && PredictedTick + 1 - next.Tick >= _delay) {
            Drain();
            if (Finished) {
                return false;
            }
        }
        int tick = checked(PredictedTick + 1);
        for (int slot = 0; slot < Session.SlotCount; slot++) {
            var player = Session.Predicted.PlayerAt(slot);
            var input = player == default ? default : _sample(tick, player);
            if (_delay > 0 && slot == _slot && (_delayWhen?.Invoke(input) ?? true)) {
                _pending.Enqueue((tick, input));
            } else {
                Submit(tick, slot, input);
            }
        }
        if (!Session.Advance()) {
            throw new InvalidOperationException("The host must be the only driver of its session.");
        }
        Accept();
        Finished = _finished?.Invoke(Verified) == true;
        return true;
    }
}
