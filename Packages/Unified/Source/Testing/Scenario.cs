using System.Diagnostics;
using Unified.Net;

namespace Unified.Testing;

/// <summary>One direction of a simulated connection. Each packet is delayed, jittered or lost independently.</summary>
public sealed record NetworkConditions(int DelayMs = 0, int JitterMs = 0, double Loss = 0) {
    public static NetworkConditions Perfect { get; } = new();
    /// <summary>50 ms each way, 10 ms of jitter and 5% loss.</summary>
    public static NetworkConditions Poor { get; } = new(50, 10, 0.05);
}

/// <summary>A scenario found peers that disagree, a stalled room or a replay that no longer reproduces.</summary>
public sealed class ScenarioException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What one scenario observed. Stall is the longest gap between finalized ticks once play started.</summary>
public sealed record ScenarioReport(
    string Name,
    int Ticks,
    ulong Digest,
    int Replayed,
    int Replaced,
    int Joins,
    int Leaves,
    TimeSpan Join,
    TimeSpan Stall,
    TimeSpan Elapsed
) {
    public override string ToString() =>
        $"{Name}: {Ticks} ticks, digest {Digest:x16}, {Replayed} replayed, {Replaced} replaced, {Joins} joins, {Leaves} leaves, " +
        $"join {Join.TotalMilliseconds:0} ms, longest stall {Stall.TotalMilliseconds:0} ms, {Elapsed.TotalSeconds:0.0} s";
}

/// <summary>
/// Checks a game's rules against rollback and the network. Each run starts fresh matches from
/// <c>start</c> and asks <c>play</c> for every player's input on every tick, so a scripted bot
/// drives the same game in each run. Online runs use loopback UDP in real time at the game's tick rate.
/// </summary>
public sealed class Scenario<TState, TInput>
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Func<Match<TState, TInput>> _start;
    private readonly Protocol<TInput> _protocol;
    private readonly Func<int, PlayerRef, TInput> _play;

    public Scenario(Func<Match<TState, TInput>> start, Protocol<TInput> protocol, Func<int, PlayerRef, TInput> play) {
        _start = start;
        _protocol = protocol;
        _play = play;
    }

    public int Ticks { get; init; } = 240;
    public int Seed { get; init; } = 1;
    public NetworkConditions Network { get; init; } = NetworkConditions.Poor;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Players seated in local runs when the match starts with an empty roster.</summary>
    public int Players { get; init; } = 2;

    /// <summary>
    /// What each player chooses before joining, by the order they join, such as a role. It is their input on the
    /// tick they join. Without it they join with the default input.
    /// </summary>
    public Func<int, TInput>? Entry { get; init; }

    /// <summary>Each player's connection by the order they join. Without it every player uses Network.</summary>
    public Func<int, NetworkConditions>? NetworkFor { get; init; }

    /// <summary>
    /// Called with the referee's match after each run, before it is disposed, to check what the game is about:
    /// that a returning player kept their level, or that a wave started.
    /// </summary>
    public Action<string, Match<TState, TInput>>? Finally { get; init; }

    /// <summary>
    /// Deliver every input up to a prediction window late with VerifyRollback on. Every verified tick
    /// must match a run with all inputs on time. A difference names the first field that changed.
    /// </summary>
    public ScenarioReport Rollback() {
        var clock = Stopwatch.StartNew();
        var expected = Straight();
        using var match = _start();
        var session = match.Session;
        session.VerifyRollback = true;
        var digests = Track(session);
        var roster = Roster(session);
        int window = session.PredictionWindow;
        var random = new Random(Seed);
        var pending = new List<(int Due, int Tick, int Slot)>();
        for (int tick = 1; tick <= Ticks; tick++) {
            for (int slot = 0; slot < roster.Length; slot++) {
                pending.Add((tick + random.Next(window), tick, slot));
            }
        }
        try {
            Deliver(session, roster, pending, window);
        } catch (InvalidDataException error) {
            throw new ScenarioException($"Rollback changed the outcome. {error.Message}", error);
        }
        Compare("Rollback", expected, digests, "on-time delivery");
        Finally?.Invoke("Rollback", match);
        return new("Rollback", Ticks, expected[Ticks], session.ReplayedTicks, 0, 0, 0, default, default, clock.Elapsed);
    }

    private void Deliver(Session<TInput> session, PlayerRef[] roster, List<(int Due, int Tick, int Slot)> pending, int window) {
        for (int step = 1; session.Verified.Tick < Ticks; step++) {
            if (step > Ticks + 4 * window) {
                throw new ScenarioException($"Rollback stalled at verified tick {session.Verified.Tick}.");
            }
            for (int i = 0; i < pending.Count;) {
                var (due, tick, slot) = pending[i];
                if (due <= step && tick - session.Verified.Tick <= window) {
                    Authority<TInput>.Submit(session, tick, slot, roster[slot], Sample(session, tick, slot, roster[slot]));
                    pending.RemoveAt(i);
                } else {
                    i++;
                }
            }
            if (session.Predicted.Tick < Ticks) {
                session.Advance();
            } else {
                session.Reconcile();
            }
        }
    }

    /// <summary>A referee and players over a simulated network. Every player's verified ticks must match the referee's.</summary>
    public ScenarioReport Online(int players) {
        using var room = new Room(this, new RoomOptions { MinimumPlayers = players });
        for (int i = 0; i < players; i++) {
            room.Add();
        }
        room.Run(_ => { });
        return room.Report("Online");
    }

    /// <summary>
    /// Players drop out and come back. One leaves a quarter of the way in and returns as a fresh process
    /// with its ticket halfway through. A new player takes a free seat at three quarters when one exists.
    /// Requires a match with a changing roster.
    /// </summary>
    public ScenarioReport Churn(int players) {
        using (var probe = _start()) {
            if (!probe.Session.TracksMembers) {
                throw new NotSupportedException("Churn requires a match created with a changing roster.");
            }
        }
        var options = new RoomOptions {
            MinimumPlayers = 1,
            OnDisconnect = Disconnected.Leave,
            IdleTimeout = TimeSpan.FromSeconds(2),
        };
        using var room = new Room(this, options);
        for (int i = 0; i < players; i++) {
            room.Add();
        }
        Guid ticket = default;
        bool fresh = players < _protocol.Slots;
        int returned = 0;
        room.Run(tick => {
            if (tick == Ticks / 4 && ticket == default) {
                ticket = room.Drop(players - 1);
            } else if (tick >= Ticks / 2 && ticket != default && returned == 0 && room.Leaves >= 1) {
                // Return only once the room has seen the player go, so the leave is part of the verified match.
                room.Add(ticket);
                returned = tick;
            } else if (fresh && returned != 0 && tick >= Math.Max(3 * Ticks / 4, returned + 1) && room.Count == players + 1) {
                room.Add();
            }
        });
        var report = room.Report("Churn");
        if (report.Leaves < 1 || report.Joins < players + 1 + (fresh ? 1 : 0)) {
            throw new ScenarioException($"Churn expected a leave and returns, saw {report.Joins} joins and {report.Leaves} leaves.");
        }
        return report;
    }

    /// <summary>
    /// One more player joins a running match at the given tick. Their verified ticks must match the
    /// referee's from the join on, and the room must keep playing while they load.
    /// </summary>
    public ScenarioReport LateJoin(int players, int at) {
        if (players >= _protocol.Slots) {
            throw new ArgumentOutOfRangeException(nameof(players), "Leave a seat free for the late player.");
        }
        using var room = new Room(this, new RoomOptions { MinimumPlayers = players });
        for (int i = 0; i < players; i++) {
            room.Add();
        }
        room.Run(tick => {
            if (tick == at && room.Count == players) {
                room.Add();
            }
        });
        return room.Report("Late join");
    }

    /// <summary>
    /// Replay the recording at <paramref name="path"/> and require every tick to reproduce. A rules change that alters
    /// outcomes fails here until the recording is blessed again. Record it with <paramref name="bless"/> or
    /// UNIFIED_BLESS=1, and commit the file: a missing recording fails rather than passing silently.
    /// </summary>
    public ScenarioReport Replay(string path, bool bless = false) {
        var clock = Stopwatch.StartNew();
        bless |= Environment.GetEnvironmentVariable("UNIFIED_BLESS") == "1";
        if (!bless && !File.Exists(path)) {
            throw new ScenarioException($"{path} is missing. Record it with UNIFIED_BLESS=1 and commit it.");
        }
        if (bless) {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var stream = File.Create(path);
            var expected = Straight(stream);
            return new("Replay recorded", Ticks, expected[Ticks], 0, 0, 0, 0, default, default, clock.Elapsed);
        }
        using var input = File.OpenRead(path);
        using var match = _start();
        try {
            // A changed protocol, such as a new state layout or level, refuses the header.
            var playback = new Playback<TInput>(input, _protocol);
            while (playback.Step(match.Session)) { }
        } catch (InvalidDataException error) {
            throw new ScenarioException(
                $"{path} no longer reproduces. {error.Message} Bless it with UNIFIED_BLESS=1 if the change is intended.",
                error
            );
        }
        int ticks = match.Session.Verified.Tick;
        Finally?.Invoke("Replay", match);
        return new("Replay", ticks, _protocol.Digest(match.Session.Verified), 0, 0, 0, 0, default, default, clock.Elapsed);
    }

    private Dictionary<int, ulong> Straight(Stream? record = null) {
        using var match = _start();
        var session = match.Session;
        var digests = Track(session);
        using var recording = record == null ? null : new Recording<TInput>(record, _protocol);
        if (recording != null) {
            session.Finalized += recording.Append;
        }
        var roster = Roster(session);
        for (int tick = 1; tick <= Ticks; tick++) {
            for (int slot = 0; slot < roster.Length; slot++) {
                Authority<TInput>.Submit(session, tick, slot, roster[slot], Sample(session, tick, slot, roster[slot]));
            }
            session.Advance();
        }
        return digests;
    }

    private Dictionary<int, ulong> Track(Session<TInput> session) {
        var digests = new Dictionary<int, ulong>();
        session.Finalized += (frame, _) => digests[frame.Tick] = _protocol.Digest(frame);
        return digests;
    }

    // Local runs keep the starting roster, or seat Players bots when it is empty.
    private PlayerRef[] Roster(Session<TInput> session) {
        var roster = new PlayerRef[session.SlotCount];
        bool empty = true;
        for (int slot = 0; slot < roster.Length; slot++) {
            roster[slot] = session.Verified.PlayerAt(slot);
            empty &= roster[slot] == default;
        }
        if (empty) {
            if (Players < 1 || Players > roster.Length) {
                throw new ArgumentOutOfRangeException(nameof(Players), $"Seat 1 to {roster.Length} players.");
            }
            for (int slot = 0; slot < Players; slot++) {
                roster[slot] = new PlayerRef(slot + 1);
            }
        }
        return roster;
    }

    // In a changing roster, everyone seated in a local run joins on tick 1 and plays their entry there, as online.
    private TInput Sample(Session<TInput> session, int tick, int slot, PlayerRef player) => player == default
        ? default
        : tick == 1 && session.TracksMembers ? Entry?.Invoke(slot) ?? default : _play(tick, player);

    private void Compare(string name, Dictionary<int, ulong> expected, Dictionary<int, ulong> actual, string against) {
        foreach (var tick in actual.Keys.Order()) {
            if (!expected.TryGetValue(tick, out ulong digest) || digest != actual[tick]) {
                throw new ScenarioException(
                    $"{name} disagrees with {against} at tick {tick}: {actual[tick]:x16} vs {digest:x16}. " +
                    "Run Rollback() to find state kept outside the frame."
                );
            }
        }
    }

    private sealed class Player(string name, Match<TState, TInput> match, LossyLink link, LocalClient<TInput> client) : IDisposable {
        internal readonly string Name = name;
        internal readonly Match<TState, TInput> Match = match;
        internal readonly LossyLink Link = link;
        internal readonly LocalClient<TInput> Client = client;
        internal Dictionary<int, ulong> Digests = [];
        internal long Started = Stopwatch.GetTimestamp();
        internal long Next;
        internal bool Active = true;
        internal TimeSpan Join;

        public void Dispose() {
            Client.Dispose();
            Link.Dispose();
            Match.Dispose();
        }
    }

    private sealed class Room : IDisposable {
        private readonly Scenario<TState, TInput> _scenario;
        private readonly Match<TState, TInput> _referee;
        private readonly LocalServer<TInput> _server;
        private readonly Dictionary<int, ulong> _digests;
        private readonly List<Player> _players = [];
        private readonly PlayerRef[] _roster;
        private readonly long _period;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _next;
        private long _last;
        private long _stall;
        private int _joins;
        private int _leaves;
        private int _seed;

        internal int Count => _players.Count;
        internal int Leaves => _leaves;

        internal Room(Scenario<TState, TInput> scenario, RoomOptions options) {
            _scenario = scenario;
            _referee = scenario._start();
            _digests = scenario.Track(_referee.Session);
            _roster = new PlayerRef[_referee.Session.SlotCount];
            _referee.Session.Finalized += (frame, _) => {
                for (int slot = 0; slot < _roster.Length; slot++) {
                    var player = frame.PlayerAt(slot);
                    if (player != _roster[slot]) {
                        _leaves += _roster[slot] == default ? 0 : 1;
                        _joins += player == default ? 0 : 1;
                        _roster[slot] = player;
                    }
                }
            };
            _server = new LocalServer<TInput>(_referee.Session, scenario._protocol, options: options with { Transport = RoomTransport.Datagram });
            _period = Stopwatch.Frequency / scenario._protocol.TickRate;
            _seed = scenario.Seed;
        }

        internal void Add(Guid ticket = default) {
            var match = _scenario._start();
            int index = _players.Count;
            var link = new LossyLink(_server.Port, _scenario.NetworkFor?.Invoke(index) ?? _scenario.Network, _seed++);
            var client = new LocalClient<TInput>(match.Session, _scenario._protocol, ticket, RoomTransport.Datagram);
            if (match.Session.TracksMembers) {
                client.Entry = _scenario.Entry?.Invoke(index) ?? default;
            }
            var player = new Player($"player {_players.Count + 1}", match, link, client);
            player.Digests = _scenario.Track(match.Session);
            _players.Add(player);
            client.Connect(link.Port);
        }

        internal Guid Drop(int index) {
            var player = _players[index];
            player.Active = false;
            player.Client.Disconnect();
            return player.Client.Ticket;
        }

        internal void Run(Action<int> script) {
            long deadline = Stopwatch.GetTimestamp() + (long)(_scenario.Timeout.TotalSeconds * Stopwatch.Frequency);
            int ticks = _scenario.Ticks;
            while (_server.Tick < ticks || _players.Exists(p => p.Active && p.Match.Session.Verified.Tick < ticks)) {
                if (Stopwatch.GetTimestamp() > deadline) {
                    throw new ScenarioException($"Timed out. {Status()}");
                }
                int before = _server.Tick;
                Pump();
                if (_server.Tick != before) {
                    script(_server.Tick);
                }
                Thread.Sleep(1);
            }
        }

        private void Pump() {
            long now = Stopwatch.GetTimestamp();
            foreach (var player in _players) {
                player.Link.Pump();
            }
            _server.Pump();
            if (_server.Tick < _scenario.Ticks && now >= _next && _server.Step()) {
                _server.Pump();
                if (_last != 0) {
                    _stall = Math.Max(_stall, now - _last);
                }
                _last = now;
                _next = Math.Max(_next + _period, now);
            }
            foreach (var player in _players) {
                if (!player.Active) {
                    continue;
                }
                var client = player.Client;
                try {
                    client.Pump();
                } catch (InvalidDataException error) when (client.LastMismatch is { Length: > 0 } mismatch) {
                    // State the referee never sees, such as a cache filled on first use, diverges only on peers.
                    throw new ScenarioException(
                        $"{player.Name} disagreed with the referee. {error.Message} {mismatch}. Run Rollback() and look for state " +
                        $"kept outside the frame. {Status()}",
                        error
                    );
                } catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or InvalidDataException) {
                    // Other invalid data, such as an input that does not round-trip, is a broken message, not a divergence.
                    throw new ScenarioException($"{player.Name} lost the room. {error.Message} {Status()}", error);
                }
                if (client.Connected && player.Join == default) {
                    player.Join = Stopwatch.GetElapsedTime(player.Started);
                }
                if (client.Connected && now >= player.Next && client.InputTick < _scenario.Ticks && client.CanAdvance) {
                    client.Advance(_scenario._play(client.InputTick + 1, client.Player));
                    player.Next = Math.Max(player.Next + _period, now);
                }
            }
        }

        private string Status() {
            var text = new System.Text.StringBuilder($"Room at tick {_server.Tick}, {_server.Connected} connected.");
            foreach (var player in _players) {
                var session = player.Match.Session;
                text.Append($" {player.Name}: verified {session.Verified.Tick}, predicted {session.Predicted.Tick}, ");
                text.Append($"input {player.Client.InputTick}, {(player.Client.Connected ? "connected" : "connecting")}.");
            }
            return text.ToString();
        }

        internal ScenarioReport Report(string name) {
            _scenario.Finally?.Invoke(name, _referee);
            int replayed = 0;
            var join = TimeSpan.Zero;
            foreach (var player in _players) {
                _scenario.Compare(name, _digests, player.Digests, $"the referee for {player.Name}");
                replayed += player.Match.Session.ReplayedTicks;
                join = player.Join > join ? player.Join : join;
            }
            var stall = TimeSpan.FromSeconds((double)_stall / Stopwatch.Frequency);
            ulong digest = _digests[_scenario.Ticks];
            return new(name, _scenario.Ticks, digest, replayed, _server.Replaced, _joins, _leaves, join, stall, _clock.Elapsed);
        }

        public void Dispose() {
            foreach (var player in _players) {
                player.Dispose();
            }
            _server.Dispose();
            _referee.Dispose();
        }
    }
}
