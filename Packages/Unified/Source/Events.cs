namespace Unified;

/// <summary>One event as presentation sees it. Index counts events of this type emitted on the tick, from zero.</summary>
public readonly record struct TickEvent<T>(int Tick, int Index, T Value) where T : unmanaged;

public enum EventPhase { Emitted, Retracted, Confirmed }

/// <summary>
/// Presentation callbacks for one event type. Emitted runs for predictions, Retracted when a replay removes or
/// changes one, and Confirmed once the tick is verified.
/// </summary>
public sealed class EventChannel<T> : ISpeculative where T : unmanaged, IEquatable<T> {
    internal EventChannel() { }

    public event Action<TickEvent<T>>? Emitted;
    public event Action<TickEvent<T>>? Retracted;
    public event Action<TickEvent<T>>? Confirmed;

    bool ISpeculative.Speculative => Emitted != null || Retracted != null;

    internal void Raise(EventPhase phase, TickEvent<T> notice) {
        var handler = phase switch {
            EventPhase.Emitted => Emitted,
            EventPhase.Retracted => Retracted,
            _ => Confirmed
        };
        handler?.Invoke(notice);
    }
}

/// <summary>Any event, boxed, for diagnostics. Gameplay presentation subscribes by type.</summary>
public readonly record struct EventNotice(EventPhase Phase, int Tick, int Index, object Value);

internal static class EventKinds {
    private static int _count;
    internal static int Next() => Interlocked.Increment(ref _count) - 1;
}

// Process-local identity. Events never cross the network: every peer simulates its own.
internal static class EventKind<T> where T : unmanaged, IEquatable<T> {
    internal static readonly int Id = EventKinds.Next();
    private static readonly string? Problem = Inspect();

    internal static void Validate() {
        if (Problem != null) {
            throw new InvalidOperationException(Problem);
        }
    }

    // Replays compare events by value to decide what to retract. Events are never stored in state,
    // so presentation data such as a float contact point is allowed.
    private static string? Inspect() {
        try {
            return default(T).Equals(default(T)) ? null : $"The default value of {typeof(T).Name} must compare equal to itself.";
        } catch (NotSupportedException) {
            return $"Events require value equality. Use named fields in {typeof(T).Name} or implement equality for inline arrays.";
        }
    }
}

internal sealed class EventListeners {
    private object?[] _channels = [];
    internal Action<EventNotice>? Observer;

    internal EventChannel<T> Channel<T>() where T : unmanaged, IEquatable<T> {
        int kind = EventKind<T>.Id;
        if (kind >= _channels.Length) {
            Array.Resize(ref _channels, Math.Max(kind + 1, _channels.Length * 2));
        }
        return (EventChannel<T>)(_channels[kind] ??= new EventChannel<T>());
    }

    internal EventChannel<T>? Find<T>(int kind) where T : unmanaged, IEquatable<T> =>
        kind < _channels.Length ? (EventChannel<T>?)_channels[kind] : null;

    // Only speculative listeners need the per-tick difference between a prediction and its replay.
    internal bool Speculative {
        get {
            if (Observer != null) {
                return true;
            }
            foreach (var channel in _channels) {
                if (channel is ISpeculative { Speculative: true }) {
                    return true;
                }
            }
            return false;
        }
    }
}

internal interface ISpeculative {
    bool Speculative { get; }
}

internal interface IEventBuffer {
    int Count { get; }
    void Clear();
    bool Same(int index, IEventBuffer other, int otherIndex);
    void CopyTo(int index, EventLog destination);
    void Dispatch(int index, EventPhase phase, int tick, int ordinal, EventListeners listeners);
    void Diff(IEventBuffer? other, bool retract, int tick, List<(bool Retract, int Tick, int Index)> changes, EventLog changed);
    string Describe(int index);
}

internal sealed class EventBuffer<T> : IEventBuffer where T : unmanaged, IEquatable<T> {
    internal readonly List<T> Items = [];
    public int Count => Items.Count;
    public void Clear() => Items.Clear();
    public bool Same(int index, IEventBuffer other, int otherIndex) => Items[index].Equals(((EventBuffer<T>)other).Items[otherIndex]);
    public void CopyTo(int index, EventLog destination) => destination.Add(Items[index]);
    public string Describe(int index) => $"{typeof(T).Name} {Items[index]}";

    // Changes of one type only: an inserted event of another type never restarts these.
    public void Diff(IEventBuffer? other, bool retract, int tick, List<(bool Retract, int Tick, int Index)> changes, EventLog changed) {
        var others = (other as EventBuffer<T>)?.Items;
        for (int i = 0; i < Items.Count; i++) {
            if (others == null || i >= others.Count || !Items[i].Equals(others[i])) {
                changes.Add((retract, tick, i));
                changed.Add(Items[i]);
            }
        }
    }

    public void Dispatch(int index, EventPhase phase, int tick, int ordinal, EventListeners listeners) {
        var value = Items[index];
        listeners.Find<T>(EventKind<T>.Id)?.Raise(phase, new TickEvent<T>(tick, ordinal, value));
        listeners.Observer?.Invoke(new EventNotice(phase, tick, ordinal, value));
    }
}

/// <summary>The events of one tick in emission order, stored by type without boxing.</summary>
internal sealed class EventLog {
    private readonly List<(int Kind, int Index)> _order = [];
    private IEventBuffer?[] _buffers = [];

    internal int Count => _order.Count;
    internal int KindAt(int index) => _order[index].Kind;
    internal int OrdinalAt(int index) => _order[index].Index;

    /// Record what replay changed in this tick, per event type. Retractions of every type come before emissions.
    internal static void Diff(EventLog before, EventLog after, int tick, List<(bool Retract, int Tick, int Index)> changes, EventLog changed) {
        for (int kind = 0; kind < before._buffers.Length; kind++) {
            before._buffers[kind]?.Diff(kind < after._buffers.Length ? after._buffers[kind] : null, true, tick, changes, changed);
        }
        for (int kind = 0; kind < after._buffers.Length; kind++) {
            after._buffers[kind]?.Diff(kind < before._buffers.Length ? before._buffers[kind] : null, false, tick, changes, changed);
        }
    }

    internal void Add<T>(T value) where T : unmanaged, IEquatable<T> {
        EventKind<T>.Validate();
        int kind = EventKind<T>.Id;
        if (kind >= _buffers.Length) {
            Array.Resize(ref _buffers, Math.Max(kind + 1, _buffers.Length * 2));
        }
        var buffer = (EventBuffer<T>)(_buffers[kind] ??= new EventBuffer<T>());
        _order.Add((kind, buffer.Items.Count));
        buffer.Items.Add(value);
    }

    internal void Clear() {
        if (_order.Count == 0) {
            return;
        }
        _order.Clear();
        foreach (var buffer in _buffers) {
            buffer?.Clear();
        }
    }

    internal bool Same(int index, EventLog other, int otherIndex) {
        var (kind, at) = _order[index];
        var (otherKind, otherAt) = other._order[otherIndex];
        return kind == otherKind && _buffers[kind]!.Same(at, other._buffers[kind]!, otherAt);
    }

    internal bool SequenceEqual(EventLog other) {
        if (Count != other.Count) {
            return false;
        }
        for (int i = 0; i < Count; i++) {
            if (!Same(i, other, i)) {
                return false;
            }
        }
        return true;
    }

    internal void CopyTo(int index, EventLog destination) {
        var (kind, at) = _order[index];
        _buffers[kind]!.CopyTo(at, destination);
    }

    /// Deliver one stored event. The ordinal is its index among events of its type on the tick.
    internal void Dispatch(int index, EventPhase phase, int tick, EventListeners listeners, int? ordinal = null) {
        var (kind, at) = _order[index];
        _buffers[kind]!.Dispatch(at, phase, tick, ordinal ?? at, listeners);
    }

    internal string Describe(int index) {
        var (kind, at) = _order[index];
        return _buffers[kind]!.Describe(at);
    }
}
