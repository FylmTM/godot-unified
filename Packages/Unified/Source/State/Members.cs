namespace Unified;

/// <summary>
/// Data for each member who has played, kept while they are away so a returning player picks up where they left.
/// Keep this value in state and resolve it against the current frame.
/// </summary>
public readonly record struct Members<T> where T : unmanaged {
    internal Table<MemberRow<T>> Rows { get; }
    internal Members(Table<MemberRow<T>> rows) => Rows = rows;
}

internal struct MemberRow<T> where T : unmanaged {
    public PlayerRef Player;
    // The tick this member last left, or zero while present. Decides who is forgotten first.
    public int LeftAt;
    public T Value;
}

internal sealed class MemberStamp<T> : IMemberStamp where T : unmanaged {
    internal static readonly MemberStamp<T> Instance = new();

    public void Stamp(ITableRows table, ReadOnlySpan<PlayerRef> joined, ReadOnlySpan<PlayerRef> left, int tick) {
        var rows = (TableRows<MemberRow<T>>)table;
        foreach (var player in left) {
            int index = MembersReader<T>.Find(rows, player);
            if (index >= 0) {
                rows.At(index).LeftAt = tick;
            }
        }
        foreach (var player in joined) {
            int index = MembersReader<T>.Find(rows, player);
            if (index >= 0) {
                rows.At(index).LeftAt = 0;
            }
        }
    }
}

/// <summary>Short-lived access to member data during an update.</summary>
public readonly ref struct MembersEditor<T> where T : unmanaged {
    private readonly Frame _frame;
    private readonly MembersReader<T> _reader;

    internal MembersEditor(Frame frame, TableRows<MemberRow<T>> rows) {
        _frame = frame;
        _reader = new MembersReader<T>(frame, rows);
    }

    /// <summary>Members known to this table, present or away.</summary>
    public int Count => _reader.Count;
    public int Capacity => _reader.Capacity;
    public bool Contains(PlayerRef player) => _reader.Contains(player);
    public ref readonly T Read(PlayerRef player) => ref _reader.Read(player);

    public ref T Edit(PlayerRef player) {
        _frame.RequireWrite();
        var rows = _reader.Rows;
        int index = MembersReader<T>.Find(rows, player);
        if (index < 0) {
            throw MembersReader<T>.Unknown(player);
        }
        return ref rows.At(index).Value;
    }

    /// <summary>
    /// Returns the member's data, adding <paramref name="initialValue"/> for someone new. When the table is full, the
    /// member who left longest ago is forgotten to make room. Handle <c>Left</c> before <c>Joined</c>, because a
    /// player who leaves on this tick is forgotten when nobody else is away.
    /// </summary>
    public ref T GetOrAdd(PlayerRef player, T initialValue = default) => ref GetOrAdd(player, initialValue, out _);

    /// <inheritdoc cref="GetOrAdd(PlayerRef, T)"/>
    /// <param name="added">True for someone new, false for a returning member whose data was kept.</param>
    public ref T GetOrAdd(PlayerRef player, T initialValue, out bool added) {
        _frame.RequireWrite();
        added = false;
        if (player == default) {
            throw new ArgumentException("Nobody has no member data.", nameof(player));
        }
        var rows = _reader.Rows;
        int index = MembersReader<T>.Find(rows, player);
        if (index >= 0) {
            return ref rows.At(index).Value;
        }
        if (rows.Count == rows.Capacity && !ForgetAbsent(rows)) {
            throw new InvalidOperationException(
                $"{typeof(T).Name} members are full ({rows.Capacity}) and everyone is present. Raise the capacity."
            );
        }
        rows.TryAdd(new MemberRow<T> { Player = player, Value = initialValue }, out var handle);
        added = true;
        return ref rows.At(handle.Index).Value;
    }

    /// <summary>Forget a member. Returns false when the member was unknown.</summary>
    public bool Remove(PlayerRef player) {
        _frame.RequireWrite();
        var rows = _reader.Rows;
        int index = MembersReader<T>.Find(rows, player);
        return index >= 0 && rows.Remove(new Handle<MemberRow<T>>(index, rows.Id, rows.Births[index]));
    }

    private bool ForgetAbsent(TableRows<MemberRow<T>> rows) {
        int oldest = -1;
        for (int i = 0; i < rows.Length; i++) {
            if (rows.Births[i] == 0 || _frame.SlotOf(rows.At(i).Player) >= 0) {
                continue;
            }
            int left = rows.At(i).LeftAt;
            if (oldest < 0 || left < rows.At(oldest).LeftAt || (left == rows.At(oldest).LeftAt && rows.Births[i] < rows.Births[oldest])) {
                oldest = i;
            }
        }
        return oldest >= 0 && rows.Remove(new Handle<MemberRow<T>>(oldest, rows.Id, rows.Births[oldest]));
    }

    public MembersReader<T>.Enumerator GetEnumerator() => _reader.GetEnumerator();
}

/// <summary>Read member data from a predicted or verified frame. Acquire again after driving the session.</summary>
public readonly ref struct MembersReader<T> where T : unmanaged {
    private readonly Frame _frame;
    private readonly long _revision;
    private readonly TableRows<MemberRow<T>> _rows;

    internal MembersReader(Frame frame, TableRows<MemberRow<T>> rows) {
        _frame = frame;
        _revision = frame.Revision;
        _rows = rows;
    }

    internal TableRows<MemberRow<T>> Rows {
        get {
            _frame.ValidateRevision(_revision);
            return _rows;
        }
    }

    public int Count => Rows.Count;
    public int Capacity => Rows.Capacity;
    public bool Contains(PlayerRef player) => player != default && Find(Rows, player) >= 0;

    public ref readonly T Read(PlayerRef player) {
        var rows = Rows;
        int index = Find(rows, player);
        if (index < 0) {
            throw Unknown(player);
        }
        return ref rows.At(index).Value;
    }

    internal static int Find(TableRows<MemberRow<T>> rows, PlayerRef player) {
        for (int i = 0; i < rows.Length; i++) {
            if (rows.Births[i] != 0 && rows.At(i).Player == player) {
                return i;
            }
        }
        return -1;
    }

    internal static InvalidOperationException Unknown(PlayerRef player) =>
        new($"Player {player.Id} has no {typeof(T).Name}. Add it with GetOrAdd when they join.");

    /// <summary>Visit known members, present or away, in storage order. Check presence with SlotOf.</summary>
    public Enumerator GetEnumerator() => new(Rows);

    public ref struct Enumerator {
        private readonly TableRows<MemberRow<T>> _rows;
        private readonly ulong _last;
        private int _index;

        internal Enumerator(TableRows<MemberRow<T>> rows) {
            _rows = rows;
            _last = rows.Generation;
            _index = -1;
        }

        public readonly PlayerRef Current => _rows.At(_index).Player;

        public bool MoveNext() {
            while (++_index < _rows.Length) {
                ulong birth = _rows.Births[_index];
                if (birth != 0 && birth <= _last) {
                    return true;
                }
            }
            return false;
        }
    }
}
