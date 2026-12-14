namespace Unified;

/// <summary>Read the final input batch before this tick's rewards are delivered. The span is valid only during the call.</summary>
public delegate void VerifiedTick<TInput>(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) where TInput : unmanaged;

/// <summary>The host supplies authoritative inputs and drives a fixed number of input slots.</summary>
public sealed partial class Session<TInput> : IDisposable
    where TInput : unmanaged, IEquatable<TInput> {

    private sealed class Checkpoint(PlayerRef[] roster, bool fixedPlayers) {
        internal readonly OwnedFrame State = new() { Roster = fixedPlayers ? roster : new PlayerRef[roster.Length] };
        internal readonly TInput[] Inputs = new TInput[roster.Length];
        internal readonly bool[] Received = new bool[roster.Length];
        // A local player's own input before the referee confirms it. The referee can replace a late one.
        internal readonly bool[] Guessed = new bool[roster.Length];
        internal readonly TInput[] Guesses = new TInput[roster.Length];
        // A late submission must not change a published frame until replay.
        internal readonly PlayerRef[]? Owners = fixedPlayers ? null : new PlayerRef[roster.Length];
        internal EventLog Events = new();
        internal int Known;

        internal void Retire() {
            // A saved view must not start a query while this checkpoint waits for reuse.
            State.InvalidateBorrows();
            Known = 0;
            Array.Clear(Received);
            Array.Clear(Guessed);
            if (Owners != null) {
                Array.Clear(Owners);
            }
            Events.Clear();
        }
    }

    private readonly Frame<TInput> _live;
    private readonly Action<Frame<TInput>> _initialize;
    private readonly PlayerRef[] _initial;
    private readonly Action<Frame<TInput>> _update;
    private readonly Func<TInput, TInput>? _predict;
    private readonly Checkpoint[] _history;
    private EventLog _previous = new();
    // Pending presentation changes. Values live in _changed, in the same order.
    private readonly List<(bool Retract, int Tick, int Index)> _changes = [];
    private readonly EventLog _changed = new();
    private readonly EventListeners _listeners = new();
    private int _verified;
    private int _dirty;
    private bool _executing;
    private bool _faulted;
    private bool _disposed;

    public Session(
        int playerCount,
        Action<Frame<TInput>> initialize,
        Action<Frame<TInput>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) : this(PlayerRef.FixedRoster(playerCount), true, initialize, update, predictionWindow, predict) { }

    /// <summary>Use host-assigned members for a changing roster. Each entry represents one input slot.</summary>
    public Session(
        ReadOnlySpan<PlayerRef> initialPlayers,
        Action<Frame<TInput>> initialize,
        Action<Frame<TInput>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) : this(PlayerRef.CopyRoster(initialPlayers), false, initialize, update, predictionWindow, predict) { }

    private Session(
        PlayerRef[] players,
        bool fixedPlayers,
        Action<Frame<TInput>> initialize,
        Action<Frame<TInput>> update,
        int predictionWindow,
        Func<TInput, TInput>? predict
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(predictionWindow);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(update);
        ValidateEquality<TInput>();
        _initial = fixedPlayers ? players : (PlayerRef[])players.Clone();
        _initialize = initialize;
        _live = new Frame<TInput>(players);
        _update = update;
        _predict = predict ?? InputPrediction<TInput>.Default;
        // The last verified state must survive even when the prediction window is full.
        _history = new Checkpoint[checked(predictionWindow + 1)];
        for (int i = 0; i < _history.Length; i++) {
            _history[i] = new Checkpoint(players, fixedPlayers);
        }

        try {
            _live.Initialize(initialize);
            _live.CopyTo(_history[0].State);
        } catch {
            Dispose();
            throw;
        }
    }

    public int SlotCount => _live.SlotCount;
    public int PredictionWindow => _history.Length - 1;
    public int ReplayedTicks { get; private set; }
    private EventLog? _verification;

    /// <summary>Test mode. Restore and repeat every update, comparing stored state and events before publishing.</summary>
    public bool VerifyRollback {
        get => _verification != null;
        set {
            EnsureIdle();
            _verification = value ? _verification ?? new() : null;
        }
    }
    public ReadOnlyFrame Predicted => View(_live);
    public ReadOnlyFrame Verified => View(At(_verified).State);

    private ReadOnlyFrame View(Frame frame) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new ReadOnlyFrame(frame);
    }

    /// <summary>Subscribe presentation to one event type.</summary>
    public EventChannel<T> Events<T>() where T : unmanaged, IEquatable<T> => _listeners.Channel<T>();

    /// <summary>Every event of every type, boxed. Use for diagnostics, not gameplay presentation.</summary>
    public event Action<EventNotice>? Observed {
        add => _listeners.Observer += value;
        remove => _listeners.Observer -= value;
    }

    public event VerifiedTick<TInput>? Finalized;

    public bool TracksMembers => _history[0].Owners != null;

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

    private Checkpoint At(int tick) => _history[tick % _history.Length];

    /// <summary>Queue one final input. Returns false for a duplicate or an already verified tick.</summary>
    public bool Submit(int tick, int slot, TInput input) => SubmitCore(tick, slot, null, input);

    /// <summary>Supply the authoritative member and controls together. Use default for both when a slot is empty.</summary>
    public bool Submit(int tick, int slot, PlayerRef player, TInput input) => SubmitCore(tick, slot, player, input);

    private bool SubmitCore(int tick, int slot, PlayerRef? player, TInput input) {
        EnsureIdle();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tick);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, SlotCount);
        if (tick <= _verified) {
            return false;
        }
        if (tick - _verified > PredictionWindow) {
            throw new ArgumentOutOfRangeException(nameof(tick), "Input is beyond the current session window.");
        }

        var checkpoint = At(tick);
        var owners = checkpoint.Owners;
        if (owners == null && player.HasValue) {
            throw new InvalidOperationException("Submit only controls for a fixed roster.");
        }
        if (owners != null && !player.HasValue) {
            throw new InvalidOperationException("Submit a PlayerRef with each input for a changing roster.");
        }
        if (checkpoint.Received[slot]) {
            if (!checkpoint.Inputs[slot].Equals(input) || (owners != null && owners[slot] != player)) {
                throw new InvalidOperationException($"Conflicting input for slot {slot} on tick {tick}.");
            }
            return false;
        }

        bool changedOwner = false;
        if (owners != null) {
            var member = player.GetValueOrDefault();
            if (member == default && !input.Equals(default)) {
                throw new ArgumentException("An empty slot requires default input.", nameof(input));
            }
            if (member != default && owners.AsSpan().Contains(member)) {
                throw new InvalidOperationException($"Player {member.Id} already occupies a slot on tick {tick}.");
            }
            changedOwner = checkpoint.State.PlayerAt(slot) != member;
            owners[slot] = member;
        }
        if (tick <= _live.Tick && (changedOwner || !checkpoint.Inputs[slot].Equals(input))) {
            _dirty = _dirty == 0 ? tick : Math.Min(tick, _dirty);
        }
        checkpoint.Inputs[slot] = input;
        checkpoint.Received[slot] = true;
        checkpoint.Known++;
        return true;
    }

    /// <summary>Apply all submitted inputs without advancing time.</summary>
    public void Reconcile() => Run(false);

    /// <summary>Reconcile and step once. Returns false when waiting for input at the prediction limit.</summary>
    public bool Advance() => Run(true);

    internal bool Run(bool advance, VerifiedTick<TInput>? validate = null) {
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

            Publish(validate);
            if (!advance || _live.Tick - _verified == PredictionWindow) {
                return false;
            }
            Step();
            Publish(validate);
            return true;
        } catch {
            // Game or view callbacks can have partially completed. Never continue from a partial tick.
            _faulted = true;
            throw;
        } finally {
            _executing = false;
        }
    }

    private void ResolveInputs(Checkpoint previous, Checkpoint next) {
        // Stage changes in the unpublished checkpoint. A predictor can fail or inspect
        // the previous tick, which must keep its original occupants until this step starts.
        var roster = next.State.Roster;
        for (int slot = 0; slot < SlotCount; slot++) {
            if (next.Received[slot]) {
                if (next.Owners != null) {
                    roster[slot] = next.Owners[slot];
                }
                continue;
            }
            if (next.Owners != null) {
                var member = previous.State.Roster[slot];
                // A confirmed move to another slot overrides a prediction in this one.
                if (member == default || (next.Known > 0 && next.Owners.AsSpan().Contains(member))) {
                    roster[slot] = default;
                    next.Inputs[slot] = default;
                    continue;
                }
                roster[slot] = member;
            }
            if (next.Guessed[slot]) {
                next.Inputs[slot] = next.Guesses[slot];
                continue;
            }
            var last = previous.Inputs[slot];
            next.Inputs[slot] = _predict == null ? last : _predict(last);
        }
        if (next.Owners != null) {
            roster.AsSpan().CopyTo(_live.Roster);
        }
    }

    private ReadOnlySpan<PlayerRef> RosterAt(int tick) => tick == 0 ? [] : At(tick).State.Roster;

    private void Step() {
        var next = At(checked(_live.Tick + 1));
        next.State.InvalidateBorrows();
        ResolveInputs(At(_live.Tick), next);

        (_previous, next.Events) = (next.Events, _previous);
        next.Events.Clear();
        _live.Step(_update, next.Inputs, next.Events, RosterAt(_live.Tick));
        _live.CopyTo(next.State);
        if (_verification != null) {
            VerifyStep(next, _verification);
        }

        // Confirmations read the checkpoint directly. Only speculative listeners need a diff.
        if (!_listeners.Speculative) {
            return;
        }

        // A replay can change the payload at a given ordinal, remove an event or add a new one.
        for (int i = 0; i < _previous.Count; i++) {
            if (i >= next.Events.Count || !_previous.Same(i, next.Events, i)) {
                _changes.Add((true, _live.Tick, i));
                _previous.CopyTo(i, _changed);
            }
        }
        for (int i = 0; i < next.Events.Count; i++) {
            if (i >= _previous.Count || !next.Events.Same(i, _previous, i)) {
                _changes.Add((false, _live.Tick, i));
                next.Events.CopyTo(i, _changed);
            }
        }
    }

    private void VerifyStep(Checkpoint next, EventLog events) {
        At(_live.Tick - 1).State.CopyTo(_live);
        next.State.Roster.AsSpan().CopyTo(_live.Roster);
        events.Clear();
        _live.Step(_update, next.Inputs, events, RosterAt(_live.Tick));
        if (next.State.Compare(_live) is { } difference) {
            throw new InvalidDataException($"Rollback changed tick {_live.Tick}. {difference}");
        }
        if (!events.SequenceEqual(next.Events)) {
            throw new InvalidDataException($"Rollback changed events on tick {_live.Tick}. {DescribeEvents(next.Events, events)}");
        }
    }

    private static string DescribeEvents(EventLog first, EventLog second) {
        for (int i = 0; i < Math.Max(first.Count, second.Count); i++) {
            if (i >= first.Count || i >= second.Count || !first.Same(i, second, i)) {
                string a = i < first.Count ? first.Describe(i) : "nothing";
                string b = i < second.Count ? second.Describe(i) : "nothing";
                return $"Event {i}: {a} vs {b}.";
            }
        }
        return "";
    }

    private void Publish(VerifiedTick<TInput>? validate) {
        // Check the final rows before any presentation callback.
        if (validate != null) {
            for (int tick = _verified; tick < _live.Tick;) {
                var next = At(++tick);
                if (next.Known != SlotCount) {
                    break;
                }
                validate(new ReadOnlyFrame(next.State), next.Inputs);
            }
        }
        for (int i = 0; i < _changes.Count; i++) {
            var (retract, tick, index) = _changes[i];
            _changed.Dispatch(i, retract ? EventPhase.Retracted : EventPhase.Emitted, tick, index, _listeners);
        }
        _changes.Clear();
        _changed.Clear();

        while (_verified < _live.Tick && At(_verified + 1).Known == SlotCount) {
            var slot = At(_verified + 1);
            At(_verified).Retire();
            _verified++;
            Finalized?.Invoke(new ReadOnlyFrame(slot.State), slot.Inputs);
            for (int i = 0; i < slot.Events.Count; i++) {
                slot.Events.Dispatch(i, EventPhase.Confirmed, _verified, i, _listeners);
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
