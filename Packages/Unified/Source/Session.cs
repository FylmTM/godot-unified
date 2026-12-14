namespace Unified;

/// <summary>Read the final input batch before this tick's rewards are delivered. The span is valid only during the call.</summary>
public delegate void VerifiedTick<TInput>(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) where TInput : unmanaged;

/// <summary>The host supplies authoritative inputs and drives a fixed number of input slots.</summary>
public sealed partial class Session<TInput, TEvent> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {

    private sealed class Checkpoint(PlayerRef[] roster, bool fixedPlayers) {
        internal readonly OwnedFrame State = new() { Roster = fixedPlayers ? roster : new PlayerRef[roster.Length] };
        internal readonly TInput[] Inputs = new TInput[roster.Length];
        internal readonly bool[] Received = new bool[roster.Length];
        // A late submission must not change a published frame until replay.
        internal readonly PlayerRef[]? Owners = fixedPlayers ? null : new PlayerRef[roster.Length];
        internal List<TEvent> Events = [];
        internal int Known;

        internal void Retire() {
            // A saved view must not start a query while this checkpoint waits for reuse.
            State.InvalidateBorrows();
            Known = 0;
            Array.Clear(Received);
            if (Owners != null) {
                Array.Clear(Owners);
            }
            Events.Clear();
        }
    }

    private readonly Frame<TInput, TEvent> _live;
    private readonly Action<Frame<TInput, TEvent>> _initialize;
    private readonly PlayerRef[] _initial;
    private readonly Action<Frame<TInput, TEvent>> _update;
    private readonly Func<TInput, TInput>? _predict;
    private readonly Checkpoint[] _history;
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
    ) : this(PlayerRef.FixedRoster(playerCount), true, initialize, update, predictionWindow, predict) { }

    /// <summary>Use host-assigned members for a changing roster. Each entry represents one input slot.</summary>
    public Session(
        ReadOnlySpan<PlayerRef> initialPlayers,
        Action<Frame<TInput, TEvent>> initialize,
        Action<Frame<TInput, TEvent>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) : this(PlayerRef.CopyRoster(initialPlayers), false, initialize, update, predictionWindow, predict) { }

    private Session(
        PlayerRef[] players,
        bool fixedPlayers,
        Action<Frame<TInput, TEvent>> initialize,
        Action<Frame<TInput, TEvent>> update,
        int predictionWindow,
        Func<TInput, TInput>? predict
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(predictionWindow);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(update);
        ValidateEquality<TInput>();
        ValidateEquality<TEvent>();
        _initial = fixedPlayers ? players : (PlayerRef[])players.Clone();
        _initialize = initialize;
        _live = new Frame<TInput, TEvent>(players);
        _update = update;
        _predict = predict;
        // The last verified state must survive even when the prediction window is full.
        _history = new Checkpoint[checked(predictionWindow + 1)];
        for (int i = 0; i < _history.Length; i++) {
            _history[i] = new Checkpoint(players, fixedPlayers);
        }

        try {
            _live.Initialize(initialize);
            _entities = _live.CaptureLayout();
            _live.CopyTo(_history[0].State);
        } catch {
            Dispose();
            throw;
        }
    }

    public int SlotCount => _live.SlotCount;
    public int PredictionWindow => _history.Length - 1;
    public int ReplayedTicks { get; private set; }
    private List<TEvent>? _verification;

    /// <summary>Test mode. Restore and repeat every update, comparing stored state and events before publishing.</summary>
    public bool VerifyRollback {
        get => _verification != null;
        set {
            EnsureIdle();
            _verification = value ? _verification ?? [] : null;
        }
    }
    public ReadOnlyFrame Predicted => View(_live);
    public ReadOnlyFrame Verified => View(At(_verified).State);

    private ReadOnlyFrame View(Frame frame) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new ReadOnlyFrame(frame);
    }

    public event Action<TickEvent<TEvent>>? Emitted;
    public event Action<TickEvent<TEvent>>? Retracted;
    public event Action<TickEvent<TEvent>>? Confirmed;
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

    internal bool Run(bool advance, VerifiedTick<TInput>? validate = null, int confirmedThrough = int.MaxValue) {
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

            Publish(validate, confirmedThrough);
            if (!advance || _live.Tick - _verified == PredictionWindow) {
                return false;
            }
            Step();
            Publish(validate, confirmedThrough);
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
            var last = previous.Inputs[slot];
            next.Inputs[slot] = _predict == null ? last : _predict(last);
        }
        if (next.Owners != null) {
            roster.AsSpan().CopyTo(_live.Roster);
        }
    }

    private void Step() {
        var next = At(checked(_live.Tick + 1));
        next.State.InvalidateBorrows();
        ResolveInputs(At(_live.Tick), next);

        (_previous, next.Events) = (next.Events, _previous);
        next.Events.Clear();
        _live.Step(_update, next.Inputs, next.Events);
        _live.CopyTo(next.State);
        if (_verification != null) {
            VerifyStep(next, _verification);
        }

        // Confirmations read the checkpoint directly. Only speculative listeners need a diff.
        if (Emitted == null && Retracted == null) {
            return;
        }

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

    private void VerifyStep(Checkpoint next, List<TEvent> events) {
        At(_live.Tick - 1).State.CopyTo(_live);
        next.State.Roster.AsSpan().CopyTo(_live.Roster);
        events.Clear();
        _live.Step(_update, next.Inputs, events);
        if (next.State.Compare(_live) is { } difference) {
            throw new InvalidDataException($"Rollback changed tick {_live.Tick}. {difference}");
        }
        if (!events.SequenceEqual(next.Events)) {
            throw new InvalidDataException($"Rollback changed events on tick {_live.Tick}.");
        }
    }

    private void Publish(VerifiedTick<TInput>? validate, int confirmedThrough) {
        // Even when every player is local, a network tick needs the referee's matching digest.
        int limit = Math.Min(confirmedThrough, _live.Tick);
        // Check the final rows before any presentation callback.
        if (validate != null) {
            for (int tick = _verified; tick < limit;) {
                var next = At(++tick);
                if (next.Known != SlotCount) {
                    break;
                }
                validate(new ReadOnlyFrame(next.State), next.Inputs);
            }
        }
        foreach (var (retract, notice) in _changes) {
            if (retract) {
                Retracted?.Invoke(notice);
            } else {
                Emitted?.Invoke(notice);
            }
        }
        _changes.Clear();

        while (_verified < limit && At(_verified + 1).Known == SlotCount) {
            var slot = At(_verified + 1);
            At(_verified).Retire();
            _verified++;
            Finalized?.Invoke(new ReadOnlyFrame(slot.State), slot.Inputs);
            if (Confirmed == null) {
                continue;
            }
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
