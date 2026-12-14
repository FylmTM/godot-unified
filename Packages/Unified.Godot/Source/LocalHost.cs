namespace Unified.Godot;

internal sealed class LocalHost<TState, TInput> : GameHost<TState, TInput>
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput> {
    private readonly Func<int, PlayerRef, TInput> _sample;
    private readonly Predicate<TState>? _finished;
    private readonly int _slot;
    private readonly int _delay;
    private readonly Predicate<TInput>? _delayWhen;
    private readonly Queue<(int Tick, PlayerRef Player, TInput Input)> _pending;
    // The roster this host submits from the next tick on. Changes only through AddPlayer and RemovePlayer.
    private readonly PlayerRef[] _seats;
    private int _lastId;
    // What a newly seated player chose before joining. Their first tick plays it instead of a sample.
    private readonly TInput?[] _entries;

    internal LocalHost(
        Match<TState, TInput> match,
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
        _seats = new PlayerRef[Session.SlotCount];
        _entries = new TInput?[Session.SlotCount];
        for (int slot = 0; slot < _seats.Length; slot++) {
            _seats[slot] = Session.Predicted.PlayerAt(slot);
            _lastId = Math.Max(_lastId, _seats[slot].Id);
        }
        _lastId = Math.Max(_lastId, Session.HighestPlayer);
        Finished = _finished?.Invoke(Verified) == true;
    }

    public override PlayerRef AddPlayer(TInput entry = default) {
        RequireMembers();
        int slot = Array.IndexOf(_seats, default(PlayerRef));
        if (slot < 0) {
            throw new InvalidOperationException($"All {_seats.Length} slots are taken.");
        }
        // A new member never reuses an earlier member's identity, so their kept data stays theirs.
        var player = new PlayerRef(++_lastId);
        _seats[slot] = player;
        _entries[slot] = entry;
        return player;
    }

    public override PlayerRef ReturnPlayer(PlayerRef player, TInput entry = default) {
        RequireMembers();
        if (player == default || player.Id > _lastId || Array.IndexOf(_seats, player) >= 0) {
            throw new ArgumentException($"Player {player.Id} has not played here or is present.", nameof(player));
        }
        int slot = Array.IndexOf(_seats, default(PlayerRef));
        if (slot < 0) {
            throw new InvalidOperationException($"All {_seats.Length} slots are taken.");
        }
        _seats[slot] = player;
        _entries[slot] = entry;
        return player;
    }

    public override void RemovePlayer(PlayerRef player) {
        RequireMembers();
        int slot = Array.IndexOf(_seats, player);
        if (player == default || slot < 0) {
            throw new ArgumentException($"Player {player.Id} is not present.", nameof(player));
        }
        _seats[slot] = default;
    }

    private void RequireMembers() {
        if (!Session.TracksMembers) {
            throw new InvalidOperationException("Start the match with a roster, such as new Match(players, ...), to add and remove players.");
        }
    }

    public override bool Drain() {
        if (Finished || !_pending.TryDequeue(out var input)) {
            return false;
        }
        Submit(input.Tick, _slot, input.Player, input.Input);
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
            Submit(input.Tick, _slot, input.Player, input.Input);
        }
        Drain();
    }

    private void Submit(int tick, int slot, PlayerRef player, TInput input) {
        if (Session.TracksMembers) {
            Session.Submit(tick, slot, player, input);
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
            var player = _seats[slot];
            var input = player == default ? default : _entries[slot] ?? _sample(tick, player);
            _entries[slot] = null;
            if (_delay > 0 && slot == _slot && (_delayWhen?.Invoke(input) ?? true)) {
                _pending.Enqueue((tick, player, input));
            } else {
                Submit(tick, slot, player, input);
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
