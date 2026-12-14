namespace Unified.Net;

/// <summary>Permanent handshake failure. Resuming the same request will fail until the room or game changes.</summary>
public sealed class RoomRejectedException(string reason) : IOException(reason) {
    public string Reason { get; } = reason;
}

public enum RoomTransport { Tcp, Datagram }

/// <summary>Zero minimum waits for all players. A lower minimum runs unclaimed seats with neutral controls.</summary>
public sealed record RoomOptions {
    public RoomTransport Transport { get; init; }
    public int MinimumPlayers { get; init; }
    public int SpectatorLimit { get; init; } = 8;
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public bool ContinueOnDisconnect { get; init; }
    /// <summary>Maximum verified image to send. Fall back to final inputs on overflow, or always at zero.</summary>
    public int SnapshotBytes { get; init; } = Channel.MaxImage;
    public int HistoryBytes { get; init; } = 64 * 1024 * 1024;

    internal void Validate(int slots) {
        if (!Enum.IsDefined(Transport) || MinimumPlayers < 0 || MinimumPlayers > slots || SpectatorLimit is < 0 or > 128 ||
            IdleTimeout < TimeSpan.Zero || HistoryBytes < 0 || SnapshotBytes is < 0 or > Channel.MaxImage) {
            throw new ArgumentOutOfRangeException(nameof(RoomOptions));
        }
    }
}

// Physics has process-local solver state. Send final inputs from tick zero instead of native memory.
// Grow in bounded pages. Running out of journal space disables cold recovery, never live play.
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
