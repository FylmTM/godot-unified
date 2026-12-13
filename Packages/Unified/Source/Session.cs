namespace Unified;

/// <summary>Runs a fixed group of players. The host supplies authoritative input and drives time.</summary>
public sealed class Session<TInput, TEvent> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {

    private sealed class Slot(int players) {
        internal readonly OwnedFrame State = new();
        internal readonly TInput[] Inputs = new TInput[players];
        internal readonly bool[] Received = new bool[players];
        internal List<TEvent> Events = [];
        internal int Known;

        internal void Retire() {
            Known = 0;
            Array.Clear(Received);
            Events.Clear();
        }
    }

    private readonly Frame<TInput, TEvent> _live;
    private readonly Action<Frame<TInput, TEvent>> _update;
    private readonly Func<TInput, TInput>? _predict;
    private readonly Slot[] _history;
    private List<TEvent> _previous = [];
    private readonly List<(bool Retract, TickEvent<TEvent> Notice)> _changes = [];
    private int _verified;
    private int _dirty;
    private bool _executing;
    private bool _faulted;
    private bool _disposed;

    public Session(
        int playerCount,
        Action<Frame<TInput, TEvent>> initialize,
        Action<Frame<TInput, TEvent>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(playerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(predictionWindow);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(update);
        ValidateEquality<TInput>();
        ValidateEquality<TEvent>();
        _live = new Frame<TInput, TEvent>(playerCount);
        _update = update;
        _predict = predict;
        // The last verified state must survive even when the prediction window is full.
        _history = new Slot[checked(predictionWindow + 1)];
        for (int i = 0; i < _history.Length; i++) {
            _history[i] = new Slot(playerCount);
        }

        try {
            _live.Initialize(initialize);
            _live.CopyTo(_history[0].State);
        } catch {
            Dispose();
            throw;
        }
    }

    public int PlayerCount => _live.PlayerCount;
    public int PredictionWindow => _history.Length - 1;
    public int ReplayedTicks { get; private set; }
    public ReadOnlyFrame Predicted => View(_live);
    public ReadOnlyFrame Verified => View(At(_verified).State);

    private ReadOnlyFrame View(Frame frame) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new ReadOnlyFrame(frame);
    }

    public event Action<TickEvent<TEvent>>? Emitted;
    public event Action<TickEvent<TEvent>>? Retracted;
    public event Action<TickEvent<TEvent>>? Confirmed;

    // A fully local game can run without ever comparing two predictions.
    private static void ValidateEquality<T>() where T : unmanaged, IEquatable<T> {
        try {
            if (!default(T).Equals(default(T))) {
                throw new InvalidOperationException($"The default value of {typeof(T)} must compare equal to itself.");
            }
        } catch (NotSupportedException error) {
            throw new InvalidOperationException(
                $"Rollback requires value equality for {typeof(T)}. Use named fields or implement equality for inline arrays.",
                error
            );
        }
    }

    private Slot At(int tick) => _history[tick % _history.Length];

    /// <summary>Queue one final input. Returns false for a duplicate or an already verified tick.</summary>
    public bool Submit(int tick, int player, TInput input) {
        EnsureIdle();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tick);
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(player, PlayerCount);
        if (tick <= _verified) {
            return false;
        }
        if (tick - _verified > PredictionWindow) {
            throw new ArgumentOutOfRangeException(nameof(tick), "Input is beyond the current session window.");
        }

        var slot = At(tick);
        if (slot.Received[player]) {
            if (!slot.Inputs[player].Equals(input)) {
                throw new InvalidOperationException($"Conflicting input for player {player} on tick {tick}.");
            }
            return false;
        }

        if (tick <= _live.Tick && !slot.Inputs[player].Equals(input)) {
            _dirty = _dirty == 0 ? tick : Math.Min(tick, _dirty);
        }
        slot.Inputs[player] = input;
        slot.Received[player] = true;
        slot.Known++;
        return true;
    }

    /// <summary>Apply all submitted inputs without advancing time.</summary>
    public void Reconcile() => Run(false);

    /// <summary>Reconcile and step once. Returns false when waiting for input at the prediction limit.</summary>
    public bool Advance() => Run(true);

    private bool Run(bool advance) {
        EnsureIdle();
        _live.EnsureNoQueries();
        At(_verified).State.EnsureNoQueries();
        _executing = true;
        try {
            if (_dirty != 0) {
                int last = _live.Tick;
                _live.InvalidateBorrows();
                At(_dirty - 1).State.CopyTo(_live);
                _dirty = 0;
                while (_live.Tick < last) {
                    Step();
                    ReplayedTicks++;
                }
            }

            Publish();
            if (!advance || _live.Tick - _verified == PredictionWindow) {
                return false;
            }
            Step();
            Publish();
            return true;
        } catch {
            // Game or view callbacks can have partially completed. Never continue from a partial tick.
            _faulted = true;
            throw;
        } finally {
            _executing = false;
        }
    }

    private void Step() {
        var previous = At(_live.Tick);
        var next = At(checked(_live.Tick + 1));
        for (int player = 0; player < PlayerCount; player++) {
            if (!next.Received[player]) {
                var last = previous.Inputs[player];
                next.Inputs[player] = _predict == null ? last : _predict(last);
            }
        }

        (_previous, next.Events) = (next.Events, _previous);
        next.Events.Clear();
        _live.Step(_update, next.Inputs, next.Events);
        next.State.InvalidateBorrows();
        _live.CopyTo(next.State);

        // A replay can change the payload at a given ordinal, remove an event or add a new one.
        for (int i = 0; i < _previous.Count; i++) {
            if (i >= next.Events.Count || !_previous[i].Equals(next.Events[i])) {
                _changes.Add((true, new TickEvent<TEvent>(_live.Tick, i, _previous[i])));
            }
        }
        for (int i = 0; i < next.Events.Count; i++) {
            if (i >= _previous.Count || !next.Events[i].Equals(_previous[i])) {
                _changes.Add((false, new TickEvent<TEvent>(_live.Tick, i, next.Events[i])));
            }
        }
    }

    private void Publish() {
        foreach (var (retract, notice) in _changes) {
            if (retract) {
                Retracted?.Invoke(notice);
            } else {
                Emitted?.Invoke(notice);
            }
        }
        _changes.Clear();

        while (_verified < _live.Tick && At(_verified + 1).Known == PlayerCount) {
            At(_verified).Retire();
            var slot = At(++_verified);
            for (int i = 0; i < slot.Events.Count; i++) {
                Confirmed?.Invoke(new TickEvent<TEvent>(_verified, i, slot.Events[i]));
            }
        }
    }

    private void EnsureIdle() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_executing || _faulted) {
            throw new InvalidOperationException("Cannot drive a session during a callback or after a failed update.");
        }
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        if (_executing) {
            throw new InvalidOperationException("Cannot dispose a session during a callback.");
        }
        _live.EnsureNoQueries();
        foreach (var slot in _history) {
            slot.State.EnsureNoQueries();
        }
        _disposed = true;
        foreach (var slot in _history) {
            slot.State.Dispose();
        }
        _live.Release();
    }
}
