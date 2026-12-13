namespace Unified;

/// <summary>A tick's gameplay context. Persistent state belongs in components or frame extensions.</summary>
public sealed class Frame<TInput, TEvent> : Frame where TInput : unmanaged where TEvent : unmanaged {
    private TInput[]? _inputs;
    private List<TEvent>? _events;

    internal Frame(int playerCount) {
        PlayerCount = playerCount;
    }

    public int PlayerCount { get; }

    public ref readonly TInput Input(int player) {
        if (_inputs == null) {
            throw new InvalidOperationException("Inputs are available only during an update.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(player, PlayerCount);
        return ref _inputs[player];
    }

    public void Emit(TEvent value) {
        if (_events == null) {
            throw new InvalidOperationException("Emit events only during an update.");
        }
        _events.Add(value);
    }

    internal void Run(Action<Frame<TInput, TEvent>> update, TInput[] inputs, List<TEvent> events) {
        Tick = checked(Tick + 1);
        _inputs = inputs;
        _events = events;
        try {
            update(this);
        } finally {
            _inputs = null;
            _events = null;
        }
    }
}

/// <summary>A borrowed view. Reacquire after advancing or reconciling the session.</summary>
public readonly struct ReadOnlyFrame {
    private readonly Frame _frame;

    internal ReadOnlyFrame(Frame frame) {
        _frame = frame;
    }

    public int Tick => _frame.Tick;
    public int Count => _frame.Count;
    public bool Exists(Entity entity) => _frame.Exists(entity);
    public bool Has<T>(Entity entity) where T : unmanaged => _frame.Has<T>(entity);
    public ref readonly T Read<T>(Entity entity) where T : unmanaged => ref _frame.Read<T>(entity);
    public ref readonly T Singleton<T>() where T : unmanaged => ref _frame.Singleton<T>();
    public bool TryRead<T>(Entity entity, out T value) where T : unmanaged => _frame.TryRead(entity, out value);
    public Query<Entity> Query() => _frame.Query();
}

public readonly record struct TickEvent<T>(int Tick, int Index, T Value) where T : unmanaged;
