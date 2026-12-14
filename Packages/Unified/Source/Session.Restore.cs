namespace Unified;

public partial class Frame {
    internal IGameStorage? ImageStorage => _extensions?.Count == 1 && TryGetExtension<IGameStorage>(out var game)
        ? game
        : null;
}

public sealed partial class Session<TInput, TEvent> {
    internal ReadOnlySpan<TInput> LastInputs => At(_verified).Inputs;
    private readonly Frame.EntityImage? _entities;
    internal bool HasEntitySlots => At(_verified).State.HasEntitySlots;
    internal bool CanSnapshot => At(_verified).State.ImageStorage != null && (!HasEntitySlots || _entities?.Fits(At(_verified).State) == true);

    internal void SaveState(BinaryWriter writer) {
        var state = At(_verified).State;
        state.ImageStorage!.Save(writer);
        if (state.HasEntitySlots) {
            _entities!.Save(writer, state);
        }
    }

    internal void LoadState(BinaryReader reader, bool hasEntities) {
        var storage = _live.ImageStorage ?? throw new InvalidOperationException("This world requires an input recording.");
        storage.Load(reader);
        if (hasEntities) {
            var layout = _entities ?? throw new InvalidDataException("This match has no reserved entity storage.");
            layout.Load(reader, _live);
        } else if (_live.HasEntitySlots) {
            throw new InvalidDataException("Missing entities.");
        }
    }

    internal bool IsFresh => Predicted.Tick == 0 && !_history.Any(slot => slot.Known != 0);

    internal Session<TInput, TEvent> Replica() =>
        new((PlayerRef[])_initial.Clone(), !TracksMembers, _initialize, _update, PredictionWindow, _predict);

    internal void CopyCheckpoint(int tick, OwnedFrame destination) => At(tick).State.CopyTo(destination);
    internal ReadOnlyFrame CheckpointView(int tick) => new(At(tick).State);

    // Called only for a failed digest, before Publish has dispatched any changes.
    // Reconstruct the previously displayed event lists, then regenerate the whole prediction once.
    internal void RepairPrediction(VerifiedTick<TInput> validate, int confirmedThrough) {
        if (!_faulted || _executing || _verified == _live.Tick) {
            throw new InvalidOperationException("No failed prediction to repair.");
        }
        for (int tick = _verified + 1; tick <= _live.Tick && _changes.Count != 0; tick++) {
            var events = At(tick).Events;
            var previous = new SortedDictionary<int, TEvent>();
            for (int i = 0; i < events.Count; i++) {
                previous.Add(i, events[i]);
            }
            for (int i = _changes.Count - 1; i >= 0; i--) {
                var (retract, notice) = _changes[i];
                if (notice.Tick != tick) {
                    continue;
                }
                if (retract) {
                    previous[notice.Index] = notice.Value;
                } else {
                    previous.Remove(notice.Index);
                }
            }
            events.Clear();
            events.AddRange(previous.Values);
        }
        _changes.Clear();
        _dirty = _verified + 1;
        _faulted = false;
        Run(false, validate, confirmedThrough);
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
                if (Retracted != null) {
                    for (int i = 0; i < slot.Events.Count; i++) {
                        Retracted(new TickEvent<TEvent>(tick, i, slot.Events[i]));
                    }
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

    internal void Seed(int tick, ReadOnlySpan<PlayerRef> roster, ReadOnlySpan<TInput> inputs) {
        _verified = _live.Tick = tick;
        roster.CopyTo(_live.Roster);
        _live.CopyTo(At(tick).State);
        inputs.CopyTo(At(tick).Inputs);
    }

    internal void Restore(Session<TInput, TEvent> other, bool recoverMismatch = false) {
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
        _previous.Clear();
        _dirty = 0;
        _live.InvalidateBorrows();
        other.At(other._verified).State.CopyTo(_live);
        Seed(other._verified, other._live.Roster, other.LastInputs);
        _faulted = false;
    }
}
