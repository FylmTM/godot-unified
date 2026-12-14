using System.Net;
using Godot;
using Unified.Net;

namespace Unified.Godot;

public enum PlayMode { Local, Online, Watch, Replay, Listen }

/// <summary>One scene owns one match. Drive Tick from physics, Frames from rendering, and Dispose from _ExitTree.</summary>
public abstract class GameHost<TState, TInput, TEvent> : IDisposable
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private readonly Match<TState, TInput, TEvent> _match;
    private readonly int _tickRate;
    private bool _disposed;
    private int _observed;

    internal int LastCorrection { get; private set; }
    internal int PeakCorrection { get; private set; }
    internal event Action? Closed;

    private protected GameHost(Match<TState, TInput, TEvent> match, int tickRate, PlayMode mode) {
        _match = match;
        _tickRate = tickRate;
        Mode = mode;
        if (Engine.PhysicsTicksPerSecond != tickRate) {
            throw new InvalidOperationException($"Set Physics Ticks per Second to {tickRate} in Godot Project Settings.");
        }
        if (PredictedTick != VerifiedTick || mode != PlayMode.Local && PredictedTick != 0) {
            throw new ArgumentException("Start with a fresh match or a verified local save.", nameof(match));
        }
        _observed = ReplayedTicks;
    }

    internal Session<TInput, TEvent> Session => _match.Session;
    public ref readonly TState Predicted => ref _match.Predicted;
    public ref readonly TState Verified => ref _match.Verified;
    public int PredictedTick => Session.Predicted.Tick;
    public int VerifiedTick => Session.Verified.Tick;
    public int ReplayedTicks => Session.ReplayedTicks;
    public PlayMode Mode { get; }
    public virtual PlayerRef LocalPlayer => Session.Predicted.PlayerAt(0);
    /// <summary>Players sampled on this machine, including local bots. Network order is stable across reconnects.</summary>
    public virtual ReadOnlySpan<PlayerRef> LocalPlayers => Mode == PlayMode.Local ? Session.Predicted.Players : [];
    /// <summary>Capture the referee's complete input stream in a listening game. The caller owns the stream.</summary>
    public virtual IDisposable RecordRoom(Stream output) => throw new InvalidOperationException("Only a listening game owns a room.");
    public virtual int ListeningPort => 0;
    public virtual string? LastMismatch => null;
    public virtual Guid Ticket => default;
    public bool Disconnected => DisconnectReason != null;
    public string? DisconnectReason { get; private protected set; }
    public bool Finished { get; private protected set; }
    /// <summary>Local inputs accepted by the client but still waiting to enter prediction.</summary>
    public virtual int PendingInputs => 0;

    /// <summary>Clear one-shot buttons here. A buffered input can be accepted before its tick is predicted.</summary>
    public event Action? Accepted;
    public event Action<int>? Resynchronized;
    public event Action<TickEvent<TEvent>>? Emitted {
        add => Session.Emitted += value;
        remove => Session.Emitted -= value;
    }
    public event Action<TickEvent<TEvent>>? Retracted {
        add => Session.Retracted += value;
        remove => Session.Retracted -= value;
    }
    public event Action<TickEvent<TEvent>>? Confirmed {
        add => Session.Confirmed += value;
        remove => Session.Confirmed -= value;
    }

    public ViewFrames Frames(double delta) => new(Session.Predicted, Session.Verified, delta, _tickRate);

    /// <summary>Returns true if a new tick was predicted or played. A false result can still include corrections.</summary>
    public bool Tick() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool advanced = !Finished && !Disconnected && Advance();
        ObserveReplay();
        return advanced;
    }

    private protected void ObserveReplay() {
        if (Finished) {
            Session.DiscardPredictions();
        }
        int total = ReplayedTicks;
        if (total > _observed) {
            LastCorrection = total - _observed;
            PeakCorrection = Math.Max(PeakCorrection, LastCorrection);
            _observed = total;
        }
    }

    private protected abstract bool Advance();
    private protected void Accept() => Accepted?.Invoke();
    private protected void ResetViews(int tick) => Resynchronized?.Invoke(tick);

    /// <summary>Deliver one outstanding local input without advancing the simulation clock.</summary>
    public virtual bool Drain() => false;
    /// <summary>Deliver all pending local inputs in one correction.</summary>
    public virtual void Flush() { }
    /// <summary>Jump to a recorded tick without delivering the skipped events. Resets presentation via Resynchronized.</summary>
    public virtual void Seek(int tick) => throw new InvalidOperationException("Only a replay can seek.");
    public virtual void Disconnect() => throw new InvalidOperationException("Only a network game can disconnect.");
    public virtual void Reconnect() => throw new InvalidOperationException("Only a network game can reconnect.");
    private protected virtual void Close() { }

    public void Dispose() {
        if (!_disposed) {
            _match.Dispose();
            Close();
            _disposed = true;
            Closed?.Invoke();
        }
    }
}

/// <summary>Each method takes ownership of the supplied match, including on startup failure.</summary>
public static class Hosting {
    /// <summary>Record local play from tick one. Dispose the recording to finish. The caller owns the stream.</summary>
    public static Recording<TInput> RecordLocal<TState, TInput, TEvent>(
        this GameHost<TState, TInput, TEvent> game,
        Stream output,
        Protocol<TInput> protocol
    ) where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
        where TEvent : unmanaged, IEquatable<TEvent> {
        if (game.Mode != PlayMode.Local) {
            throw new InvalidOperationException("For a listening game, use RecordRoom. Only a local game can make a local recording.");
        }
        return Recording<TInput>.Start(game.Session, output, protocol);
    }

    /// <summary>Save the last verified tick of a table game. The caller owns the stream.</summary>
    public static void Save<TState, TInput, TEvent>(
        this GameHost<TState, TInput, TEvent> game,
        Stream stream,
        Protocol<TInput> protocol
    ) where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
        where TEvent : unmanaged, IEquatable<TEvent> =>
        Snapshot.Save(stream, game.Session, protocol);

    extension<TState, TInput, TEvent>(Match<TState, TInput, TEvent> match)
        where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput>
        where TEvent : unmanaged, IEquatable<TEvent> {
        /// <summary>Keep the current roster. Optionally delay one slot to exercise corrections without a server.</summary>
        public GameHost<TState, TInput, TEvent> Local(
            int tickRate,
            Func<int, PlayerRef, TInput> sample,
            int delayTicks = 0,
            int delayedSlot = 0,
            Predicate<TState>? finished = null,
            Predicate<TInput>? delayWhen = null
        ) {
            try {
                return new LocalHost<TState, TInput, TEvent>(match, tickRate, sample, delayTicks, delayedSlot, finished, delayWhen);
            } catch {
                match.Dispose();
                throw;
            }
        }
    }

    extension<TState, TInput, TEvent>(Match<TState, TInput, TEvent> match)
        where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
        where TEvent : unmanaged, IEquatable<TEvent> {
        /// <summary>Run the referee in the same process, with this player connected through the ordinary room protocol.</summary>
        public GameHost<TState, TInput, TEvent> Listen(
            Protocol<TInput> protocol,
            Func<int, PlayerRef, TInput> sample,
            IPEndPoint endpoint,
            Predicate<TState>? finished = null,
            RoomOptions? options = null,
            int localPlayers = 1
        ) {
            try {
                ArgumentNullException.ThrowIfNull(sample);
                options ??= new RoomOptions();
                var address = endpoint.Address;
                if (address.Equals(IPAddress.Any)) {
                    address = IPAddress.Loopback;
                } else if (address.Equals(IPAddress.IPv6Any)) {
                    address = IPAddress.IPv6Loopback;
                }
                return new OnlineHost<TState, TInput, TEvent>(
                    match,
                    protocol,
                    sample,
                    address.ToString(),
                    endpoint.Port,
                    default,
                    finished,
                    options.Transport,
                    endpoint,
                    options,
                    localPlayers
                );
            } catch {
                match.Dispose();
                throw;
            }
        }

        public GameHost<TState, TInput, TEvent> Join(
            Protocol<TInput> protocol,
            Func<int, PlayerRef, TInput> sample,
            string host,
            int port,
            Guid ticket = default,
            Predicate<TState>? finished = null,
            RoomTransport transport = RoomTransport.Tcp,
            int localPlayers = 1
        ) {
            try {
                ArgumentNullException.ThrowIfNull(sample);
                return new OnlineHost<TState, TInput, TEvent>(
                    match,
                    protocol,
                    sample,
                    host,
                    port,
                    ticket,
                    finished,
                    transport,
                    localPlayers: localPlayers
                );
            } catch {
                match.Dispose();
                throw;
            }
        }

        /// <summary>Follow the verified game without occupying a player slot or sending controls.</summary>
        public GameHost<TState, TInput, TEvent> Watch(
            Protocol<TInput> protocol,
            string host,
            int port,
            Predicate<TState>? finished = null,
            RoomTransport transport = RoomTransport.Tcp
        ) {
            try {
                return new OnlineHost<TState, TInput, TEvent>(match, protocol, null, host, port, default, finished, transport);
            } catch {
                match.Dispose();
                throw;
            }
        }

        /// <summary>Read through the recording's end marker, even when a game rule declares a winner sooner.</summary>
        public GameHost<TState, TInput, TEvent> Replay(Protocol<TInput> protocol, string path) {
            try {
                return new ReplayHost<TState, TInput, TEvent>(match, protocol, path);
            } catch {
                match.Dispose();
                throw;
            }
        }
    }
}
