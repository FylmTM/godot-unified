namespace Unified;

/// <summary>One game-owned state and its tables, driven by the ordinary prediction session.</summary>
public sealed class Match<TState, TInput, TEvent> : IDisposable
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {

    public Session<TInput, TEvent> Session { get; }
    public ref readonly TState Predicted => ref Session.Predicted.State<TState>();
    public ref readonly TState Verified => ref Session.Verified.State<TState>();

    /// <summary>Fixed players. Submit controls by input slot.</summary>
    public Match(
        int playerCount,
        Action<GameFrame<TState, TInput, TEvent>> initialize,
        Action<GameFrame<TState, TInput, TEvent>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) {
        Session = new(playerCount, Initialize(initialize), Update(update), predictionWindow, predict);
    }

    /// <summary>Changing roster. Submit a member and controls for each slot.</summary>
    public Match(
        ReadOnlySpan<PlayerRef> initialPlayers,
        Action<GameFrame<TState, TInput, TEvent>> initialize,
        Action<GameFrame<TState, TInput, TEvent>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) {
        Session = new(initialPlayers, Initialize(initialize), Update(update), predictionWindow, predict);
    }

    private static Action<Frame<TInput, TEvent>> Initialize(Action<GameFrame<TState, TInput, TEvent>> initialize) {
        ArgumentNullException.ThrowIfNull(initialize);
        StateLayout<TState>.Validate();
        StateLayout<TInput>.Validate();
        StateLayout<TEvent>.Validate();
        return frame => {
            var storage = new GameStorage<TState>();
            frame.Attach<IGameStorage>(storage);
            initialize(new(frame, storage));
        };
    }

    private static Action<Frame<TInput, TEvent>> Update(Action<GameFrame<TState, TInput, TEvent>> update) {
        ArgumentNullException.ThrowIfNull(update);
        return frame => update(new(frame, GameStorage<TState>.From(frame)));
    }

    public void Dispose() => Session.Dispose();
}

/// <summary>Borrowed for one callback. Keep handles in state and resolve them again next tick.</summary>
public readonly ref struct GameFrame<TState, TInput, TEvent>
    where TState : unmanaged where TInput : unmanaged where TEvent : unmanaged {
    private readonly GameStorage<TState> _storage;
    public Frame<TInput, TEvent> Frame { get; }

    internal GameFrame(Frame<TInput, TEvent> frame, GameStorage<TState> storage) {
        Frame = frame;
        _storage = storage;
    }

    public ref TState State => ref _storage.Value;
    public int Tick => Frame.Tick;
    public int SlotCount => Frame.SlotCount;
    public PlayerRef PlayerAt(int slot) => Frame.PlayerAt(slot);
    public int SlotOf(PlayerRef player) => Frame.SlotOf(player);
    public ref readonly TInput Input(PlayerRef player) => ref Frame.Input(player);
    public ref readonly TInput Input(int slot) => ref Frame.Input(slot);
    public void Emit(TEvent value) => Frame.Emit(value);

    /// <summary>Reserve a table during initialization. Its ID is determined by creation order.</summary>
    public Table<T> CreateTable<T>(int capacity) where T : unmanaged {
        if (Tick != 0) {
            throw new InvalidOperationException("Create tables in the match initializer.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        StateLayout<T>.Validate();
        return _storage.Add<T>(capacity);
    }

    public TableEditor<T> Edit<T>(Table<T> table) where T : unmanaged => new(Frame, _storage.Resolve(table));
}

public readonly partial struct ReadOnlyFrame {
    public ref readonly TState State<TState>() where TState : unmanaged => ref GameStorage<TState>.From(Source).Value;

    public TableReader<T> Read<T>(Table<T> table) where T : unmanaged {
        var source = Source;
        return new TableReader<T>(source, source.Extension<IGameStorage>().Resolve(table));
    }
}
