namespace Unified;

public partial class Frame {
    internal IGameStorage? ImageStorage => _next == 0 && _extensions?.Count == 1 && TryGetExtension<IGameStorage>(out var game)
        ? game
        : null;
}

public readonly partial struct ReadOnlyFrame {
    internal IGameStorage? ImageStorage => Source.ImageStorage;
}

public sealed partial class Session<TInput> {
    internal ReadOnlySpan<TInput> LastInputs => At(_verified).Inputs;
    internal IGameStorage? ImageStorage => _live.ImageStorage;
    internal int HighestPlayer => Math.Max(_live.HighestPlayer, VerifiedHighestPlayer);
    internal int VerifiedHighestPlayer => At(_verified).State.HighestPlayer;
    internal bool IsFresh => Predicted.Tick == 0 && !_history.Any(slot => slot.Known != 0);

    // The predictor applied to a late player's last final input. A referee finalizes this in their place.
    internal TInput Repeat(TInput last) => _predict == null ? last : _predict(last);

    /// Predict a local player's input without finalizing it. The final row may replace it.
    internal void Guess(int tick, int slot, TInput input) {
        EnsureIdle();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tick);
        if (tick <= _verified) {
            return;
        }
        if (tick - _verified > PredictionWindow) {
            throw new ArgumentOutOfRangeException(nameof(tick), "Input is beyond the current session window.");
        }
        var checkpoint = At(tick);
        if (checkpoint.Received[slot] || (checkpoint.Guessed[slot] && checkpoint.Guesses[slot].Equals(input))) {
            return;
        }
        checkpoint.Guesses[slot] = input;
        checkpoint.Guessed[slot] = true;
        if (tick <= _live.Tick && !checkpoint.Inputs[slot].Equals(input)) {
            _dirty = _dirty == 0 ? tick : Math.Min(tick, _dirty);
        }
    }

    internal Session<TInput> Replica() =>
        new((PlayerRef[])_initial.Clone(), !TracksMembers, _initialize, _update, PredictionWindow, _predict);

    internal void CopyCheckpoint(int tick, OwnedFrame destination) => At(tick).State.CopyTo(destination);
    internal ReadOnlyFrame CheckpointView(int tick) => new(At(tick).State);

    // Called only for a failed digest, before Publish has dispatched any changes.
    // Reconstruct the previously displayed event lists, then regenerate the whole prediction once.
    internal void RepairPrediction(VerifiedTick<TInput> validate) {
        if (!_faulted || _executing || _verified == _live.Tick) {
            throw new InvalidOperationException("No failed prediction to repair.");
        }
        for (int tick = _verified + 1; tick <= _live.Tick && _changes.Count != 0; tick++) {
            var events = At(tick).Events;
            var previous = new SortedDictionary<(int Kind, int Ordinal), (EventLog Source, int Index)>();
            for (int i = 0; i < events.Count; i++) {
                previous.Add((events.KindAt(i), events.OrdinalAt(i)), (events, i));
            }
            // Emissions follow retractions for the same tick, so undo them first.
            for (int i = _changes.Count - 1; i >= 0; i--) {
                var (retract, changed, ordinal) = _changes[i];
                if (changed != tick) {
                    continue;
                }
                var key = (_changed.KindAt(i), ordinal);
                if (retract) {
                    previous[key] = (_changed, i);
                } else {
                    previous.Remove(key);
                }
            }
            var rebuilt = new EventLog();
            foreach (var (source, index) in previous.Values) {
                source.CopyTo(index, rebuilt);
            }
            At(tick).Events = rebuilt;
        }
        _changes.Clear();
        _changed.Clear();
        _dirty = _verified + 1;
        _faulted = false;
        Run(false, validate);
    }

    // The referee ended the game. A fast client may already have shown later actions.
    internal void DiscardPredictions() {
        EnsureIdle();
        int last = _live.Tick;
        if (last == _verified) {
            return;
        }
        _executing = true;
        try {
            _live.InvalidateBorrows();
            At(_verified).State.CopyTo(_live);
            _dirty = 0;
            for (int tick = _verified; tick < last;) {
                var slot = At(++tick);
                for (int i = 0; i < slot.Events.Count; i++) {
                    slot.Events.Dispatch(i, EventPhase.Retracted, tick, _listeners);
                }
                slot.Retire();
            }
        } catch {
            _faulted = true;
            throw;
        } finally {
            _executing = false;
        }
    }

    internal void Seed(int tick, ReadOnlySpan<PlayerRef> roster, ReadOnlySpan<TInput> inputs, int? highestPlayer = null) {
        _verified = _live.Tick = tick;
        roster.CopyTo(_live.Roster);
        if (highestPlayer is { } highest) {
            _live.HighestPlayer = highest;
        }
        _live.CopyTo(At(tick).State);
        inputs.CopyTo(At(tick).Inputs);
    }

    internal void Restore(Session<TInput> other, bool recoverMismatch = false) {
        if (recoverMismatch && _faulted && !_executing) {
            ObjectDisposedException.ThrowIf(_disposed, this);
        } else {
            EnsureIdle();
        }
        _live.EnsureNoQueries();
        foreach (var slot in _history) {
            slot.State.EnsureNoQueries();
        }
        foreach (var slot in _history) {
            slot.Retire();
        }
        _changes.Clear();
        _changed.Clear();
        _previous.Clear();
        _dirty = 0;
        _live.InvalidateBorrows();
        other.At(other._verified).State.CopyTo(_live);
        Seed(other._verified, other._live.Roster, other.LastInputs);
        _faulted = false;
    }
}
