namespace Unified;

/// <summary>Borrowed for initialization or one update. Keep persistent gameplay state in components.</summary>
public sealed class Frame<TInput> : Frame where TInput : unmanaged {
    private TInput[]? _inputs;
    private EventLog? _events;
    private PlayerRef[] _joined = [];
    private PlayerRef[] _left = [];
    private int _joinedCount;
    private int _leftCount;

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

    /// <summary>Members who took a slot on this tick, in slot order. On tick 1 this is everyone in the starting roster.</summary>
    public ReadOnlySpan<PlayerRef> Joined => _joined.AsSpan(0, _joinedCount);

    /// <summary>Members who left their slot on this tick, in their previous slot order.</summary>
    public ReadOnlySpan<PlayerRef> Left => _left.AsSpan(0, _leftCount);

    /// <summary>Report something presentation should react to. Any unmanaged value type with value equality is an event.</summary>
    public void Emit<T>(T value) where T : unmanaged, IEquatable<T> {
        if (_events == null) {
            throw new InvalidOperationException("Emit events only during an update.");
        }
        _events.Add(value);
    }

    internal void Initialize(Action<Frame<TInput>> initialize) => Run(initialize, null, null);

    internal void Step(Action<Frame<TInput>> update, TInput[] inputs, EventLog events, ReadOnlySpan<PlayerRef> previous) {
        InvalidateBorrows();
        Tick = checked(Tick + 1);
        TrackPresence(previous);
        if ((_joinedCount != 0 || _leftCount != 0) && TryGetExtension<IGameStorage>(out var storage)) {
            storage.StampMembers(Joined, Left, Tick);
        }
        try {
            Run(update, inputs, events);
        } finally {
            _joinedCount = _leftCount = 0;
        }
    }

    // A member who moves to another slot neither joins nor leaves.
    private void TrackPresence(ReadOnlySpan<PlayerRef> previous) {
        if (_joined.Length < Roster.Length) {
            _joined = new PlayerRef[Roster.Length];
            _left = new PlayerRef[Roster.Length];
        }
        foreach (var player in Roster) {
            if (player != default && !previous.Contains(player)) {
                _joined[_joinedCount++] = player;
                HighestPlayer = Math.Max(HighestPlayer, player.Id);
            }
        }
        foreach (var player in previous) {
            if (player != default && !Roster.AsSpan().Contains(player)) {
                _left[_leftCount++] = player;
            }
        }
    }

    private void Run(Action<Frame<TInput>> callback, TInput[]? inputs, EventLog? events) {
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
    public PresentPlayers Players => Source.Players;
    public PlayerRef PlayerAt(int slot) => Source.PlayerAt(slot);
    public int SlotOf(PlayerRef player) => Source.SlotOf(player);
    public bool Exists(Entity entity) => Source.Exists(entity);
    public bool Has<T>(Entity entity) where T : unmanaged => Source.Has<T>(entity);
    public ref readonly T Read<T>(Entity entity) where T : unmanaged => ref Source.Read<T>(entity);
    public ref readonly T Singleton<T>() where T : unmanaged => ref Source.ResolveSingleton<T>();
    public bool TryRead<T>(Entity entity, out T value) where T : unmanaged => Source.TryRead(entity, out value);
    public Query Query() => Source.Query();
}

