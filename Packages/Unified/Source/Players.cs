namespace Unified;

/// <summary>A session member. The host keeps this ID across reconnects and never reassigns it. Default means nobody.</summary>
public readonly record struct PlayerRef {
    public int Id { get; }

    public PlayerRef(int id) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        Id = id;
    }

    internal static PlayerRef[] FixedRoster(int count) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var players = new PlayerRef[count];
        for (int i = 0; i < count; i++) {
            players[i] = new PlayerRef(i + 1);
        }
        return players;
    }

    internal static PlayerRef[] CopyRoster(ReadOnlySpan<PlayerRef> players) {
        if (players.IsEmpty) {
            throw new ArgumentException("Provide at least one input slot.", nameof(players));
        }
        for (int i = 0; i < players.Length; i++) {
            if (players[i] != default && players[..i].Contains(players[i])) {
                throw new ArgumentException($"Player {players[i].Id} occupies more than one slot.", nameof(players));
            }
        }
        return players.ToArray();
    }
}

public partial class Frame {
    internal PlayerRef[] Roster = [];
    // The highest member ID that ever held a slot. Hosts never give a new player an ID at or below it,
    // so a member who is away when the game is saved keeps their kept data after loading.
    internal int HighestPlayer;

    public int SlotCount => Roster.Length;

    /// <summary>The members present on this tick, in slot order.</summary>
    public PresentPlayers Players => new(Roster);

    /// <summary>Returns the member in this input slot at this tick, or default for an empty slot.</summary>
    public PlayerRef PlayerAt(int slot) {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, SlotCount);
        return Roster[slot];
    }

    /// <summary>Returns the member's current input slot, or -1 when absent.</summary>
    public int SlotOf(PlayerRef player) {
        if (player == default) {
            return -1;
        }
        int index = player.Id - 1;
        if ((uint)index < (uint)Roster.Length && Roster[index] == player) {
            return index;
        }
        return Roster.AsSpan().IndexOf(player);
    }
}

/// <summary>Members present on one tick, in slot order. Empty slots are skipped.</summary>
public readonly ref struct PresentPlayers {
    private readonly ReadOnlySpan<PlayerRef> _roster;
    internal PresentPlayers(ReadOnlySpan<PlayerRef> roster) => _roster = roster;

    public int Count {
        get {
            int count = 0;
            foreach (var player in _roster) {
                count += player == default ? 0 : 1;
            }
            return count;
        }
    }

    public Enumerator GetEnumerator() => new(_roster);

    public ref struct Enumerator {
        private readonly ReadOnlySpan<PlayerRef> _roster;
        private int _index;

        internal Enumerator(ReadOnlySpan<PlayerRef> roster) {
            _roster = roster;
            _index = -1;
        }

        public readonly PlayerRef Current => _roster[_index];

        public bool MoveNext() {
            while (++_index < _roster.Length) {
                if (_roster[_index] != default) {
                    return true;
                }
            }
            return false;
        }
    }
}
