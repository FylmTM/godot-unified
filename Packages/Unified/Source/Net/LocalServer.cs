using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

/// <summary>A referee for a trusted group. The caller owns the session and tick clock.</summary>
public sealed class LocalServer<TInput> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private sealed class Peer(Channel channel, int sent) : IDisposable {
        internal readonly Channel Link = channel;
        internal int Sent = sent;
        internal byte[]? Image;
        internal int Offset;
        internal int Completed;
        internal int Total;
        internal int JournalTick;
        internal int JournalEnd;
        internal bool Transferring => Image != null || JournalTick < JournalEnd;
        public void Dispose() => Link.Dispose();
    }

    private sealed class Seat(int window, PlayerRef member) {
        internal readonly TInput[] Inputs = new TInput[window];
        internal PlayerRef Member = member;
        internal TInput Last;
        // Inputs that arrived after their tick was played, oldest first. Their presses and commands fold into the next
        // inputs the room plays, as many as fit each tick.
        internal readonly Queue<TInput> Late = new();
        internal TInput Entry;
        internal int EntryTick;
        internal Guid Ticket;
        internal long Attempt;
        internal Peer? Peer;
        internal int Received;
    }

    private const int PendingLimit = 32;
    private const int LateLimit = 4;
    private const int HandshakeTimeoutMs = 5000;
    private readonly List<(Channel Link, long Started)> _waiting = [];
    private readonly List<Peer> _spectators = [];
    private readonly List<(Channel Link, long Started)> _refusals = [];
    private readonly TcpListener? _listener;
    private readonly DatagramSocket? _datagrams;
    private readonly Seat[] _seats;
    private readonly Session<TInput> _session;
    private readonly Protocol<TInput> _protocol;
    private readonly RoomOptions _options;
    private readonly byte[][] _rows;
    private readonly ulong _initial;
    private readonly InputJournal _journal;
    private Recording<TInput>? _recording;
    private int _nextPlayer;
    private bool _disposed;
    // The room clock: when tick zero was due. Zero while the room waits for players or downstream peers.
    private long _anchor;

    public int Port { get; }
    public int Connected { get; private set; }
    public int Spectators => _spectators.Count;
    public int Rejected { get; private set; }
    /// <summary>Inputs finalized without the player's own value because it arrived later than RoomOptions.LateInput.</summary>
    public int Replaced { get; private set; }
    /// <summary>Late inputs whose presses and commands were folded into a later tick instead of being lost.</summary>
    public int Carried { get; private set; }
    public int Tick => _session.Verified.Tick;
    /// <summary>Close admission while allowing existing players to reconnect with their ticket.</summary>
    public bool Open { get; set; } = true;
    /// <summary>A new player can take a free seat. Existing players can always present their own ticket.</summary>
    public bool CanJoin => Open && CanRecover && Array.Exists(_seats, static seat => seat.Ticket == Guid.Empty);
    public bool CanWatch => Open && CanRecover && Spectators < _options.SpectatorLimit;
    public bool IsConnected(PlayerRef player) {
        foreach (var seat in _seats) {
            if (seat.Member == player && seat.Peer != null) {
                return true;
            }
        }
        return false;
    }
    private bool CanRecover => _session.Verified.CanSave || _journal.Count == Tick;

    public LocalServer(Session<TInput> session, Protocol<TInput> protocol, int port = 0, RoomOptions? options = null)
        : this(session, protocol, new IPEndPoint(IPAddress.Loopback, port), options) { }

    public LocalServer(Session<TInput> session, Protocol<TInput> protocol, IPEndPoint endpoint, RoomOptions? options = null) {
        protocol.ValidateRoom(session);
        _options = options ?? new RoomOptions();
        _options.Validate(protocol.Slots);
        if (_options.OnDisconnect == Disconnected.Leave && !session.TracksMembers) {
            throw new ArgumentException("Leaving on disconnect requires a match with a changing roster.", nameof(options));
        }
        _protocol = protocol;
        _session = session;
        _initial = protocol.Digest(session.Verified);
        _journal = new InputJournal(protocol.RowSize, _options.HistoryBytes);
        _seats = new Seat[protocol.Slots];
        for (int i = 0; i < _seats.Length; i++) {
            var member = session.Verified.PlayerAt(i);
            _seats[i] = new Seat(session.PredictionWindow + LocalClient<TInput>.BufferLimit, member);
            _nextPlayer = Math.Max(member.Id, _nextPlayer);
        }
        _nextPlayer = Math.Max(_nextPlayer, session.HighestPlayer);
        _rows = new byte[Math.Max(_seats[0].Inputs.Length + 1, protocol.TickRate + 1)][];
        for (int i = 0; i < _rows.Length; i++) {
            _rows[i] = new byte[protocol.RowSize];
        }
        if (_options.Transport == RoomTransport.Datagram) {
            _datagrams = new DatagramSocket(endpoint);
            Port = _datagrams.Port;
        } else {
            _listener = new TcpListener(endpoint);
            _listener.Start(PendingLimit);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }
        session.Finalized += Remember;
    }

    /// <summary>Stream the same verified rows sent to clients. Dispose the recording to finish. Leaves the stream open.</summary>
    public IDisposable Record(Stream output) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recording != null || _journal.Count != Tick) {
            throw new InvalidOperationException("Recording requires a complete history and no other active recording.");
        }
        var record = new Recording<TInput>(output, _protocol);
        for (int tick = 1; tick <= Tick; tick++) {
            record.WriteRow(_journal.At(tick));
        }
        record.Detach = () => _recording = null;
        _recording = record;
        return record;
    }

    private void Remember(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) {
        var row = _rows[frame.Tick % _rows.Length];
        _protocol.EncodeRow(row, frame, inputs);
        _journal.Append(row);
        _recording?.WriteRow(row);
    }

    /// <summary>Retire a member permanently. The next occupant receives a fresh identity on the next step.</summary>
    public bool Release(PlayerRef member) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_session.TracksMembers || member == default) {
            throw new InvalidOperationException("Releasing a member requires a changing roster and a valid player.");
        }
        foreach (var seat in _seats) {
            if (seat.Member == member) {
                Drop(seat);
                seat.Member = default;
                seat.Ticket = default;
                seat.Last = default;
                seat.Late.Clear();
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Finalize the next tick. Call when it is due by the room's tick rate. False means waiting for
    /// players, a slow connection or a late input that is still within RoomOptions.LateInput.
    /// </summary>
    public bool Step() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int tick = checked(Tick + 1);
        if (!Ready(tick)) {
            _anchor = 0;
            return false;
        }
        bool late = false;
        for (int slot = 0; slot < _seats.Length; slot++) {
            var seat = _seats[slot];
            // A joining player's first tick plays their entry, so it never waits for their input.
            // A joiner still downloading the world cannot send yet. A room that tolerates late input plays their
            // predicted input without waiting.
            bool downloading = seat.Peer is { Transferring: true } && _options.LateInput != Timeout.InfiniteTimeSpan;
            late |= seat.Peer != null && !downloading && seat.Received < tick && !Joining(slot, tick);
        }
        if (!late) {
            // Start the clock afresh at the next late tick, so a hitch after smooth play waits in full.
            _anchor = 0;
        } else if (!Overdue(tick)) {
            return false;
        }
        for (int slot = 0; slot < _seats.Length; slot++) {
            var seat = _seats[slot];
            var input = default(TInput);
            var member = Away(seat) ? default : seat.Member;
            if (Joining(slot, tick)) {
                // A player's first tick carries what they chose before joining.
                input = seat.Entry;
                seat.EntryTick = tick;
            } else if (seat.Peer != null && seat.Received >= tick) {
                input = seat.Inputs[tick % seat.Inputs.Length];
            } else if (seat.Peer != null) {
                input = _session.Repeat(seat.Last);
                Replaced++;
            }
            if (!Joining(slot, tick)) {
                while (seat.Late.TryPeek(out var arrived) && TInput.TryCarry(arrived, ref input)) {
                    seat.Late.Dequeue();
                    Carried++;
                }
            }
            seat.Last = input;
            Authority<TInput>.Submit(_session, tick, slot, member, input);
        }
        if (!_session.Advance() || Tick != tick) {
            throw new InvalidOperationException("The server must be the only driver of its session.");
        }
        return true;
    }

    private bool Away(Seat seat) => seat.Peer == null && seat.Ticket != default && _options.OnDisconnect == Disconnected.Leave;

    // A member's first tick in their seat carries what they chose before joining.
    private bool Joining(int slot, int tick) {
        var seat = _seats[slot];
        // A joiner who drops before their first tick still keeps the role they chose.
        return _session.TracksMembers && seat.Member != default && !Away(seat) &&
            (tick == 1 || _session.Verified.PlayerAt(slot) != seat.Member);
    }

    private bool Ready(int tick) {
        int minimum = _options.MinimumPlayers == 0 ? _seats.Length : _options.MinimumPlayers;
        if (Connected < minimum) {
            return false;
        }
        foreach (var seat in _seats) {
            if (seat.Peer == null) {
                if (seat.Ticket != default && _options.OnDisconnect == Disconnected.Wait) {
                    return false;
                }
            } else if (!seat.Peer.Transferring && tick - seat.Peer.Sent >= _rows.Length && _journal.Count != Tick) {
                // A connection that cannot take more rows catches up from the journal later. Only when the journal
                // is exhausted does it hold the room, because its next row would be lost.
                return false;
            }
        }
        return true;
    }

    // A late tick waits until the room clock passes it by the tolerance. The clock keeps the tick rate,
    // so a player who stays late costs the room one wait, not one per tick.
    private bool Overdue(int tick) {
        if (_options.LateInput == Timeout.InfiniteTimeSpan) {
            return false;
        }
        double period = (double)Stopwatch.Frequency / _protocol.TickRate;
        double tolerance = Math.Max(1, Math.Ceiling(_options.LateInput.TotalSeconds * _protocol.TickRate));
        long now = Stopwatch.GetTimestamp();
        if (_anchor == 0) {
            _anchor = now - (long)(tick * period);
        }
        double clock = (now - _anchor) / period;
        // Keep one tick of slack so a host stepping on its own schedule keeps the tick rate, but never let a pause in
        // calls to Step build a backlog of replaced inputs.
        double limit = tick + tolerance + 1;
        if (clock > limit) {
            _anchor = now - (long)(limit * period);
            clock = limit;
        }
        return clock >= tick + tolerance;
    }

    /// <summary>All pending writes have reached the local TCP socket or have been acknowledged by UDP peers.</summary>
    public bool Drained {
        get {
            foreach (var seat in _seats) {
                if (seat.Peer is { } peer && !Finished(peer)) {
                    return false;
                }
            }
            foreach (var peer in _spectators) {
                if (!Finished(peer)) {
                    return false;
                }
            }
            return true;
        }
    }

    private bool Finished(Peer peer) => !peer.Transferring && peer.Sent == Tick && peer.Link.Drained;

    /// <summary>After the last step, flush pending rows to the remaining peers. UDP also waits for acknowledgements.</summary>
    public bool Drain(TimeSpan timeout) {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        long start = Environment.TickCount64;
        while (true) {
            Pump();
            if (Drained) {
                return true;
            }
            if (Environment.TickCount64 - start >= timeout.TotalMilliseconds) {
                return false;
            }
            Thread.Sleep(1);
        }
    }

    public void Pump() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _datagrams?.Receive();
        long now = Environment.TickCount64;
        foreach (var seat in _seats) {
            if (seat.Peer is not { } peer) {
                continue;
            }
            try {
                // The entry tick never waited for an input, so it does not make the player look late.
                SendFrames(peer, Math.Max(seat.Received, seat.EntryTick) - Tick);
                ReceiveInputs(seat, peer);
                peer.Link.Acknowledge();
                if (_options.IdleTimeout > TimeSpan.Zero && seat.Received <= Tick &&
                    now - peer.Link.LastReceive > _options.IdleTimeout.TotalMilliseconds) {
                    Drop(seat);
                }
            } catch (Exception ex) when (IsPeerFailure(ex)) {
                if (ex is InvalidDataException) {
                    Rejected++;
                }
                Drop(seat);
            }
        }
        for (int i = _spectators.Count - 1; i >= 0; i--) {
            var peer = _spectators[i];
            try {
                SendFrames(peer);
                peer.Link.Acknowledge();
            } catch (Exception ex) when (IsPeerFailure(ex)) {
                peer.Dispose();
                _spectators.RemoveAt(i);
            }
        }
        FlushRefusals(now);
        AcceptPlayers(now);
    }

    private static bool IsPeerFailure(Exception error) => error is SocketException or EndOfStreamException or InvalidDataException;

    private void Drop(Seat seat) {
        if (seat.Peer != null) {
            seat.Peer.Dispose();
            seat.Peer = null;
            Connected--;
        }
    }

    private void SendFrames(Peer peer, int? ahead = null) {
        var link = peer.Link;
        link.Poll();
        if (!link.Flush()) {
            return;
        }
        if (peer.Image != null) {
            peer.Offset += link.Transfer(peer.Image.AsSpan(peer.Offset));
            if (peer.Offset < peer.Image.Length) {
                return;
            }
            peer.Image = null;
        }
        const int burst = 256;
        int rows = Math.Min(burst, peer.JournalEnd - peer.JournalTick);
        while (rows > 0) {
            var bytes = _journal.Block(peer.JournalTick + 1, rows);
            int sent = link.Transfer(bytes[peer.Offset..]);
            int total = peer.Offset + sent;
            peer.JournalTick += total / _protocol.RowSize;
            peer.Offset = total % _protocol.RowSize;
            if (total < bytes.Length) {
                return;
            }
            rows -= total / _protocol.RowSize;
        }
        if (peer.Transferring) {
            return;
        }
        for (int i = 0; i < burst && peer.Sent < Tick; i++) {
            int next = peer.Sent + 1;
            bool expired = Tick - next >= _rows.Length;
            if (expired && next > _journal.Count) {
                throw new InvalidDataException("Spectator fell behind the available history.");
            }
            if (!link.Send(expired ? _journal.At(next) : _rows[next % _rows.Length], ahead)) {
                return;
            }
            peer.Sent++;
        }
    }

    private void ReceiveInputs(Seat seat, Peer peer) {
        int length = sizeof(int) + TInput.Size;
        while (peer.Link.Receive(length)) {
            var packet = peer.Link.Message(length);
            int tick = BinaryPrimitives.ReadInt32LittleEndian(packet);
            if (tick < 0 && tick > int.MinValue && -tick > peer.Completed && -tick < peer.Total) {
                peer.Completed = -tick;
                continue;
            }
            if (tick != seat.Received + 1 || tick - Tick > seat.Inputs.Length || peer.Transferring) {
                throw new InvalidDataException("Input outside the negotiated window.");
            }
            var input = Protocol<TInput>.Decode(packet[4..]);
            peer.Total = 0;
            seat.Received = tick;
            if (tick > Tick) {
                seat.Inputs[tick % seat.Inputs.Length] = input;
            } else if (tick != seat.EntryTick) {
                // The tick was played without it. Its presses and commands go with the player's next played inputs.
                // A join tick plays the entry instead, by design, so its input is not owed.
                // A replaced tick takes a full batch, so the queue drains while the player keeps up.
                if (seat.Late.Count >= LateLimit * seat.Inputs.Length) {
                    throw new InvalidDataException("Too many late inputs waiting to be played.");
                }
                seat.Late.Enqueue(input);
            }
        }
    }

    private void AcceptPlayers(long now) {
        while (_waiting.Count < PendingLimit && _datagrams != null && _datagrams.TryAccept(out var datagram)) {
            _waiting.Add((new Channel(datagram!, _protocol.MessageSize), now));
        }
        for (int i = 0; i < PendingLimit && _waiting.Count < PendingLimit && _listener != null && _listener.Pending(); i++) {
            var socket = _listener.AcceptSocket();
            _waiting.Add((new Channel(socket, _protocol.MessageSize), now));
        }
        for (int i = 0; i < _waiting.Count;) {
            var (link, started) = _waiting[i];
            try {
                if (now - started > HandshakeTimeoutMs) {
                    throw new InvalidDataException("Expired handshake.");
                }
                if (!link.Receive(Channel.HelloSize + TInput.Size)) {
                    i++;
                    continue;
                }
                Join(link);
            } catch (InvalidDataException error) {
                Rejected++;
                Refuse(link, error.Message, now);
            } catch (Exception ex) when (IsPeerFailure(ex)) {
                Rejected++;
                link.Dispose();
            }
            _waiting.RemoveAt(i);
        }
    }

    private void Refuse(Channel link, string reason, long now) {
        Span<byte> response = stackalloc byte[Channel.WelcomeSize];
        response.Clear();
        "DENY"u8.CopyTo(response);
        var text = System.Text.Encoding.UTF8;
        if (text.GetByteCount(reason) > response.Length - 4) {
            reason = "Incompatible game, rules or input format.";
        }
        text.GetBytes(reason, response[4..]);
        try {
            link.Send(response);
            if (!link.Drained && _refusals.Count < PendingLimit) {
                _refusals.Add((link, now));
                return;
            }
        } catch (Exception ex) when (IsPeerFailure(ex)) { }
        link.Dispose();
    }

    private void FlushRefusals(long now) {
        for (int i = _refusals.Count - 1; i >= 0; i--) {
            var (link, start) = _refusals[i];
            try {
                link.Poll();
                link.Flush();
                if (now - start < 1000 && !link.Drained) {
                    continue;
                }
            } catch (Exception ex) when (IsPeerFailure(ex)) { }
            link.Dispose();
            _refusals.RemoveAt(i);
        }
    }

    private void Join(Channel link) {
        var hello = link.Message(Channel.HelloSize + TInput.Size);
        var entry = Protocol<TInput>.Decode(hello[Channel.HelloSize..]);
        _protocol.ValidateHeader(hello[..24], live: true);
        var ticket = new Guid(hello[24..40]);
        int tick = BinaryPrimitives.ReadInt32LittleEndian(hello[40..]);
        int window = BinaryPrimitives.ReadInt32LittleEndian(hello[44..]);
        ulong digest = BinaryPrimitives.ReadUInt64LittleEndian(hello[48..]);
        int predicted = BinaryPrimitives.ReadInt32LittleEndian(hello[56..]);
        int mode = BinaryPrimitives.ReadInt32LittleEndian(hello[60..]);
        long attempt = BinaryPrimitives.ReadInt64LittleEndian(hello[64..]);
        bool watch = mode == 1;
        if (ticket == Guid.Empty || window != _session.PredictionWindow || tick < 0 || tick > Tick ||
            predicted < tick || predicted - tick > _seats[0].Inputs.Length || mode is < 0 or > 3) {
            throw new InvalidDataException("Incompatible prediction history.");
        }
        // A joiner who started from different setup, such as the host's difficulty, takes the room's state from a
        // snapshot. Without one, their history cannot be replayed onto the room's.
        bool foreign = tick == 0 && digest != _initial;
        if (foreign && !_session.Verified.CanSave) {
            throw new InvalidDataException("Different initial state.");
        }
        int slot = -1;
        var player = default(PlayerRef);
        if (watch && Spectators >= _options.SpectatorLimit) {
            throw new InvalidDataException("Spectator limit reached.");
        }
        if (watch && !Open) {
            throw new InvalidDataException("Room closed.");
        }
        if (!watch) {
            slot = Array.FindIndex(_seats, seat => seat.Ticket == ticket);
            if (slot < 0 && mode is 2 or 3) {
                throw new InvalidDataException("Expired player ticket.");
            }
            if (slot < 0 && !Open) {
                throw new InvalidDataException("Room closed.");
            }
            if (slot < 0 && tick == 0) {
                slot = Array.FindIndex(_seats, static seat => seat.Ticket == Guid.Empty);
            }
            if (slot < 0) {
                throw new InvalidDataException("No seat available.");
            }
            if (_seats[slot].Peer != null && _seats[slot].Attempt >= attempt) {
                throw new InvalidDataException("A newer connection holds this seat.");
            }
            player = _seats[slot].Member;
            if (player == default) {
                player = new PlayerRef(checked(_nextPlayer + 1));
            }
        }

        bool restore = foreign || mode == 2 || Tick > predicted || (watch || _options.OnDisconnect != Disconnected.Wait) && Tick != tick || (tick > 0 &&
            (Tick - tick >= _rows.Length || BinaryPrimitives.ReadUInt64LittleEndian(_rows[tick % _rows.Length].AsSpan(^8)) != digest));
        var peer = new Peer(link, restore ? Tick : tick);
        if (restore) {
            byte[]? image = null;
            if (_session.Verified.CanSave) {
                using var buffer = new MemoryStream();
                Snapshot.Save(buffer, _session, _protocol);
                // A world too large to send is replayed from the journal, which needs the same starting state.
                image = buffer.Length <= Channel.MaxImage ? buffer.ToArray() : null;
                if (image == null && (foreign || _journal.Count != Tick)) {
                    throw new InvalidDataException("Snapshot exceeds transfer limit.");
                }
            }
            if (image != null) {
                peer.Image = image;
            } else if (_journal.Count == Tick) {
                peer.JournalEnd = Tick;
            } else {
                throw new InvalidDataException("Recovery history exhausted.");
            }
        }
        peer.Total = peer.Image?.Length ?? peer.JournalEnd;
        Span<byte> welcome = stackalloc byte[Channel.WelcomeSize];
        _protocol.Header(welcome, live: true);
        BinaryPrimitives.WriteInt32LittleEndian(welcome[24..], slot);
        BinaryPrimitives.WriteInt32LittleEndian(welcome[28..], Tick);
        BinaryPrimitives.WriteInt32LittleEndian(welcome[32..], peer.Image?.Length ?? (peer.Transferring ? Channel.History : 0));
        BinaryPrimitives.WriteInt32LittleEndian(welcome[36..], player.Id);
        BinaryPrimitives.WriteUInt64LittleEndian(welcome[40..], _protocol.Digest(_session.Verified));
        link.Send(welcome);

        if (watch) {
            _spectators.Add(peer);
            return;
        }
        var assigned = _seats[slot];
        // A bearer ticket also resumes a process killed without a final disconnect packet.
        Drop(assigned);
        if (assigned.Member != player) {
            assigned.Last = default;
        }
        assigned.Member = player;
        assigned.Entry = entry;
        assigned.EntryTick = 0;
        _nextPlayer = Math.Max(_nextPlayer, player.Id);
        assigned.Peer = peer;
        assigned.Ticket = ticket;
        assigned.Attempt = attempt;
        assigned.Received = Tick;
        // A new connection starts clean: presses carried from before a drop would land long after they were made.
        assigned.Late.Clear();
        Connected++;
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        _session.Finalized -= Remember;
        _listener?.Stop();
        foreach (var seat in _seats) {
            seat.Peer?.Dispose();
        }
        foreach (var (link, _) in _refusals) {
            link.Dispose();
        }
        foreach (var (link, _) in _waiting) {
            link.Dispose();
        }
        foreach (var peer in _spectators) {
            peer.Dispose();
        }
        _datagrams?.Dispose();
        _recording?.Dispose();
    }
}
