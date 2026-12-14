namespace Unified.Net;

/// <summary>Permanent handshake failure. Resuming the same request will fail until the room or game changes.</summary>
public sealed class RoomRejectedException(string reason) : IOException(reason) {
    public string Reason { get; } = reason;
}

public enum RoomTransport { Tcp, Datagram }

/// <summary>What the room does while a seated player's connection is gone.</summary>
public enum Disconnected {
    /// <summary>Pause until they return.</summary>
    Wait,
    /// <summary>Keep the member present with neutral controls.</summary>
    Continue,
    /// <summary>The member leaves the roster and rejoins as the same player when they return with their ticket.</summary>
    Leave,
}

/// <summary>Zero minimum waits for all players. A lower minimum runs unclaimed seats with neutral controls.</summary>
public sealed record RoomOptions {
    public RoomTransport Transport { get; init; }
    /// <summary>
    /// How long a tick waits for a connected player's input after it is due. The room then predicts
    /// that player's input from their last one, as their own client would, and moves on.
    /// A joining player is not waited for until their transfer completes. Use an infinite span to wait for everyone.
    /// </summary>
    public TimeSpan LateInput { get; init; } = TimeSpan.FromMilliseconds(100);
    public int MinimumPlayers { get; init; }
    public int SpectatorLimit { get; init; } = 8;
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public Disconnected OnDisconnect { get; init; }
    public int HistoryBytes { get; init; } = 64 * 1024 * 1024;

    internal void Validate(int slots) {
        if (!Enum.IsDefined(Transport) || !Enum.IsDefined(OnDisconnect) || MinimumPlayers < 0 || MinimumPlayers > slots || SpectatorLimit is < 0 or > 128 ||
            IdleTimeout < TimeSpan.Zero || HistoryBytes < 0 || (LateInput < TimeSpan.Zero && LateInput != Timeout.InfiniteTimeSpan)) {
            throw new ArgumentOutOfRangeException(nameof(RoomOptions));
        }
    }
}

// Final inputs from tick zero. They catch up a joiner after a long download, start a recording mid-match and replay a
// world too large to send. Grow in bounded pages. Running out of journal space limits joins, never live play.
internal sealed class InputJournal(int size, int limit) {
    private readonly List<byte[]> _pages = [];
    private readonly int _perPage = Math.Max(1, 65536 / size);
    internal int Count { get; private set; }

    internal void Append(ReadOnlySpan<byte> row) {
        if (Count >= limit / size) {
            return;
        }
        if (Count % _perPage == 0) {
            _pages.Add(new byte[Math.Min(_perPage, limit / size - Count) * size]);
        }
        row.CopyTo(_pages[^1].AsSpan(Count % _perPage * size));
        Count++;
    }

    internal ReadOnlySpan<byte> At(int tick) => Block(tick, 1);

    internal ReadOnlySpan<byte> Block(int tick, int rows) {
        int index = tick - 1;
        int offset = index % _perPage;
        return _pages[index / _perPage].AsSpan(offset * size, Math.Min(rows, _perPage - offset) * size);
    }
}
