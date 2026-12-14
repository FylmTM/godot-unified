namespace Unified;

/// <summary>Borrowed for initialization or one update. Keep persistent gameplay state in components.</summary>
public sealed class Frame<TInput, TEvent> : Frame where TInput : unmanaged where TEvent : unmanaged {
    private TInput[]? _inputs;
    private List<TEvent>? _events;

    internal Frame(PlayerRef[] players) => Roster = players;

    public ref readonly TInput Input(PlayerRef player) {
        int slot = SlotOf(player);
        if (slot < 0) {
            throw new InvalidOperationException($"Player {player.Id} is absent at tick {Tick}.");
        }
        return ref Input(slot);
    }

    public ref readonly TInput Input(int slot) {
        if (_inputs == null) {
            throw new InvalidOperationException("Inputs are available only during an update.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, SlotCount);
        return ref _inputs[slot];
    }

    public void Emit(TEvent value) {
        if (_events == null) {
            throw new InvalidOperationException("Emit events only during an update.");
        }
        _events.Add(value);
    }

    internal void Initialize(Action<Frame<TInput, TEvent>> initialize) => Run(initialize, null, null);

    internal void Step(Action<Frame<TInput, TEvent>> update, TInput[] inputs, List<TEvent> events) {
        InvalidateBorrows();
        Tick = checked(Tick + 1);
        Run(update, inputs, events);
    }

    private void Run(Action<Frame<TInput, TEvent>> callback, TInput[]? inputs, List<TEvent>? events) {
        Writable = true;
        _inputs = inputs;
        _events = events;
        try {
            callback(this);
        } finally {
            Writable = false;
            InvalidateBorrows();
            _inputs = null;
            _events = null;
        }
    }
}

/// <summary>A borrowed view. Reacquire after advancing or reconciling the session.</summary>
public readonly partial struct ReadOnlyFrame {
    private readonly Frame _frame;
    private readonly long _revision;

    internal ReadOnlyFrame(Frame frame) {
        _frame = frame;
        _revision = frame.Revision;
    }

    private Frame Source {
        get {
            if (_frame == null) {
                throw new InvalidOperationException("Acquire a predicted or verified frame from a session before reading it.");
            }
            _frame.ValidateRevision(_revision);
            return _frame;
        }
    }

    public int Tick => Source.Tick;
    public int Count => Source.Count;
    public int SlotCount => Source.SlotCount;
    public PlayerRef PlayerAt(int slot) => Source.PlayerAt(slot);
    /// <summary>Current roster in input order. Empty slots contain default. Use within this frame only.</summary>
    public ReadOnlySpan<PlayerRef> Players => Source.Roster;
    public int SlotOf(PlayerRef player) => Source.SlotOf(player);
    public bool Exists(Entity entity) => Source.Exists(entity);
    public bool Has<T>(Entity entity) where T : unmanaged => Source.Has<T>(entity);
    public ref readonly T Read<T>(Entity entity) where T : unmanaged => ref Source.Read<T>(entity);
    public ref readonly T Singleton<T>() where T : unmanaged => ref Source.ResolveSingleton<T>();
    public bool TryRead<T>(Entity entity, out T value) where T : unmanaged => Source.TryRead(entity, out value);
    public Query Query() => Source.Query();
}

public readonly record struct TickEvent<T>(int Tick, int Index, T Value) where T : unmanaged;
