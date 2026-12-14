namespace Unified;

/// <summary>One game-owned state and its tables, driven by the ordinary prediction session.</summary>
public sealed class Match<TState, TInput> : IDisposable
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput> {

    public Session<TInput> Session { get; }
    public ref readonly TState Predicted => ref Session.Predicted.State<TState>();
    public ref readonly TState Verified => ref Session.Verified.State<TState>();

    /// <summary>Fixed players. Submit controls by input slot.</summary>
    public Match(
        int playerCount,
        Action<GameFrame<TState, TInput>> initialize,
        Action<GameFrame<TState, TInput>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) {
        Session = new(playerCount, Initialize(initialize), Update(update), predictionWindow, predict);
    }

    /// <summary>Changing roster. Submit a member and controls for each slot.</summary>
    public Match(
        ReadOnlySpan<PlayerRef> initialPlayers,
        Action<GameFrame<TState, TInput>> initialize,
        Action<GameFrame<TState, TInput>> update,
        int predictionWindow = 8,
        Func<TInput, TInput>? predict = null
    ) {
        Session = new(initialPlayers, Initialize(initialize), Update(update), predictionWindow, predict);
    }

    private static Action<Frame<TInput>> Initialize(Action<GameFrame<TState, TInput>> initialize) {
        ArgumentNullException.ThrowIfNull(initialize);
        StateLayout<TState>.Validate();
        StateLayout<TInput>.Validate();
        return frame => {
            var storage = new GameStorage<TState>();
            frame.Attach<IGameStorage>(storage);
            initialize(new(frame, storage));
        };
    }

    private static Action<Frame<TInput>> Update(Action<GameFrame<TState, TInput>> update) {
        ArgumentNullException.ThrowIfNull(update);
        return frame => update(new(frame, GameStorage<TState>.From(frame)));
    }

    public void Dispose() => Session.Dispose();
}

/// <summary>Borrowed for one callback. Keep handles in state and resolve them again next tick.</summary>
public readonly ref struct GameFrame<TState, TInput>
    where TState : unmanaged where TInput : unmanaged {
    private readonly GameStorage<TState> _storage;
    public Frame<TInput> Frame { get; }

    internal GameFrame(Frame<TInput> frame, GameStorage<TState> storage) {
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
    /// <summary>The members present on this tick, in slot order.</summary>
    public PresentPlayers Players => Frame.Players;
    /// <summary>Members who took a slot on this tick. On tick 1 this is everyone in the starting roster.</summary>
    public ReadOnlySpan<PlayerRef> Joined => Frame.Joined;
    /// <summary>Members who left their slot on this tick.</summary>
    public ReadOnlySpan<PlayerRef> Left => Frame.Left;
    public void Emit<T>(T value) where T : unmanaged, IEquatable<T> => Frame.Emit(value);

    /// <summary>Reserve a table during initialization. Its ID is determined by creation order.</summary>
    public Table<T> CreateTable<T>(int capacity) where T : unmanaged {
        if (Tick != 0) {
            throw new InvalidOperationException("Create tables in the match initializer.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        StateLayout<T>.Validate();
        return _storage.Add<T>(capacity);
    }

    /// <summary>Reserve per-member data that survives leaving and rejoining. Create it during initialization.</summary>
    public Members<T> CreateMembers<T>(int capacity) where T : unmanaged {
        if (Tick != 0) {
            throw new InvalidOperationException("Create members in the match initializer.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        StateLayout<MemberRow<T>>.Validate();
        return _storage.AddMembers<T>(capacity);
    }

    public TableEditor<T> Edit<T>(Table<T> table) where T : unmanaged => new(Frame, _storage.Resolve(table));
    public MembersEditor<T> Edit<T>(Members<T> members) where T : unmanaged => new(Frame, _storage.Resolve(members.Rows));
}

public readonly partial struct ReadOnlyFrame {
    public ref readonly TState State<TState>() where TState : unmanaged => ref GameStorage<TState>.From(Source).Value;

    public TableReader<T> Read<T>(Table<T> table) where T : unmanaged {
        var source = Source;
        return new TableReader<T>(source, source.Extension<IGameStorage>().Resolve(table));
    }

    public MembersReader<T> Read<T>(Members<T> members) where T : unmanaged {
        var source = Source;
        return new MembersReader<T>(source, source.Extension<IGameStorage>().Resolve(members.Rows));
    }
}
