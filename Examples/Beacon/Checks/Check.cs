using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

public partial class Main {
    private const int CheckDelay = 6;
    private bool _drop;
    private int _resumeIn;

    private void SimulateDisconnect() {
        if (_game.PredictedTick < Battle.Hz * 2) {
            return;
        }
        if (_resumeIn == 0) {
            _game.Disconnect();
            _resumeIn = Battle.Hz / 4;
        } else if (--_resumeIn == 0) {
            _drop = false;
            _game.Reconnect();
        }
    }

    private void Check() {
        CheckRooms();
        CheckReplayControls();
        CheckViews();
        CheckEntityViews();
        CheckStalledInput();
        CheckListen(RoomTransport.Tcp);
        CheckListen(RoomTransport.Datagram);
        const int ticks = 256;
        var frozen = Encounter.Freeze();
        var copy = (Encounter)Encounter.Duplicate();
        using (copy) {
            copy.Integrity = frozen.Integrity == 1 ? 2 : 1;
            if (copy.Freeze() == frozen || Encounter.Freeze() != frozen) {
                throw new InvalidOperationException("Editing a duplicate changed the active rules.");
            }
        }

        int accepted = 0;
        int advanced = 0;
        _game.Accepted += () => accepted++;
        for (int tick = 0; tick < ticks && !_game.Finished; tick++) {
            if (_game.Tick()) {
                advanced++;
            }
            Present(1d / Battle.Hz);
        }
        int expected = _game.Finished ? _game.Verified.FinishedAt : advanced - CheckDelay;
        int predicted = _game.Finished ? expected : advanced;
        if (accepted != advanced || _game.VerifiedTick != expected || _game.PredictedTick != predicted) {
            throw new InvalidOperationException("A stalled tick consumed controls or verification missed a delayed input.");
        }
        if (_rules == Rules.Standard && (_game.ReplayedTicks == 0 || _effects == 0)) {
            throw new InvalidOperationException("Missing correction or event.");
        }
        _court.Reset(_game.VerifiedTick);
        Present(0);
        CheckSave();
        ProcessMode = ProcessModeEnum.Disabled;
        Report();
    }

    private void CheckViews() {
        CheckInspector();
        if (Encounter.Freeze() == _rules) {
            Encounter.CheckRules.Call();
        }
        var root = new Node3D();
        AddChild(root);
        try {
            int binds = 0;
            int releases = 0;
            var views = new TableViews<Wisp, MeshInstance3D>(
                root,
                () => Wisp.Instantiate<MeshInstance3D>(),
                (MeshInstance3D node, Handle<Wisp> id, in Wisp row, bool spawned) => {
                    if (spawned) {
                        binds++;
                    }
                }
            );
            views.Released += (_, _) => releases++;
            using var game = Battle.Start(Rules.Standard).Local(Battle.Hz, Controls.Companion, delayTicks: 1);
            game.Tick();
            var frames = game.Frames(0);
            var predicted = frames.Predicted.Read(game.Predicted.Wisps);
            views.Present(predicted);
            views.Present(predicted);
            var node = root.GetChild<MeshInstance3D>(0);
            views.Present(frames.Verified.Read(game.Verified.Wisps));
            if (node.Visible || node.ProcessMode != ProcessModeEnum.Disabled || views.Count != 0) {
                throw new InvalidOperationException("The view outlived the predicted wisp.");
            }
            views.Present(predicted);
            if (!node.Visible || root.GetChildCount() != 1 || binds != 2 || releases != 1) {
                throw new InvalidOperationException("Reappearing wisp should reuse one node with a fresh binding.");
            }
            var verified = frames.Verified.Read(game.Verified.Wisps);
            var cautious = new TableViews<Wisp, MeshInstance3D>(
                root,
                () => Wisp.Instantiate<MeshInstance3D>(),
                (MeshInstance3D node, Handle<Wisp> id, in Wisp row, bool spawned) => { }
            );
            cautious.Present(predicted, verified);
            if (cautious.Count != 0 || root.GetChildCount() != 1) {
                throw new InvalidOperationException("A predicted wisp should wait for confirmation.");
            }
            cautious.Present(predicted, predicted);
            cautious.Present(predicted, verified);
            if (cautious.Count != 1) {
                throw new InvalidOperationException("A confirmed wisp should stay while it is predicted.");
            }
            // Prediction removes a wisp the verified frame still holds: it stays until the removal is confirmed.
            cautious.Present(verified, predicted);
            if (cautious.Count != 1) {
                throw new InvalidOperationException("A confirmed wisp should stay until its removal is confirmed.");
            }
            cautious.Present(verified, verified);
            if (cautious.Count != 0) {
                throw new InvalidOperationException("A confirmed removal should release the wisp.");
            }
            CheckCrowdRows(predicted, verified);
        } finally {
            root.Free();
        }
    }

    // The same policy for a crowd without nodes, with spawns and removals chosen separately.
    private static void CheckCrowdRows(TableReader<Wisp> predicted, TableReader<Wisp> verified) {
        int unconfirmed = 0;
        foreach (var id in predicted) {
            unconfirmed += verified.Contains(id) ? 0 : 1;
        }
        static (int Shown, int Held) Count(CrowdRows<Wisp> rows) {
            int shown = 0, held = 0;
            foreach (var id in rows) {
                shown++;
                held += rows.Held(id) ? 1 : 0;
                _ = rows.Read(id);
            }
            return (shown, held);
        }
        var never = CrowdRows<Wisp>.Never;
        CrowdRows<Wisp>.Rule always = static (in Wisp _) => true;
        if (unconfirmed == 0 ||
            Count(new(predicted, predicted)) != (predicted.Count, 0) ||
            Count(new(predicted, verified)) != (predicted.Count - unconfirmed, 0) ||
            Count(new(predicted, verified, confirmSpawn: never)) != (predicted.Count, 0) ||
            Count(new(verified, predicted)) != (verified.Count + unconfirmed, unconfirmed) ||
            Count(new(verified, predicted, confirmRemoval: never)) != (verified.Count, 0) ||
            Count(new(predicted, verified, confirmSpawn: always)) != (predicted.Count - unconfirmed, 0) ||
            Count(new(verified, predicted, confirmRemoval: always)) != (verified.Count + unconfirmed, unconfirmed)) {
            throw new InvalidOperationException("A crowd should wait for confirmed spawns and hold confirmed rows that prediction removed.");
        }
    }

    private readonly record struct Foe(int Health);

    // A predictor that spawns and then destroys foes the verified frames do not have yet.
    private void CheckEntityViews() {
        const int Hold = 0;
        const int Spawn = 1;
        const int Clear = 2;
        int guess = Hold;
        using var session = new Session<int>(
            1,
            frame => frame.Add(frame.Create(), new Foe(3)),
            frame => {
                if (frame.Input(new PlayerRef(1)) == Spawn) {
                    frame.Add(frame.Create(), new Foe(1));
                } else if (frame.Input(new PlayerRef(1)) == Clear) {
                    foreach (var foe in frame.Query().With<Foe>()) {
                        frame.Destroy(foe);
                    }
                }
            },
            predict: _ => guess
        );
        var root = new Node3D();
        AddChild(root);
        try {
            var plain = new EntityViews<Foe, MeshInstance3D>(root, () => new MeshInstance3D(), Ignore);
            var cautious = new EntityViews<Foe, MeshInstance3D>(root, () => new MeshInstance3D(), Ignore);
            void Present() {
                plain.Present(session.Predicted);
                cautious.Present(session.Predicted, session.Verified);
            }
            guess = Spawn;
            session.Advance();
            Present();
            Expect(plain.Count == 2 && cautious.Count == 1, "A predicted foe should wait for confirmation.");
            guess = Clear;
            session.Submit(1, 0, Hold);
            session.Reconcile();
            session.Advance();
            Present();
            Expect(plain.Count == 0 && cautious.Count == 1, "A confirmed foe should stay until its removal is confirmed.");
            session.Submit(2, 0, Clear);
            session.Reconcile();
            Present();
            Expect(cautious.Count == 0, "A confirmed removal should release the foe.");
        } finally {
            root.Free();
        }
        static void Ignore(MeshInstance3D node, Entity entity, in Foe foe, bool spawned) { }
        static void Expect(bool condition, string failure) {
            if (!condition) {
                throw new InvalidOperationException(failure);
            }
        }
    }

    private void CheckInspector() {
        using var packed = new PackedScene();
        var saved = (Mode, Transport, Port);
        Mode = PlayMode.Watch;
        Transport = RoomTransport.Datagram;
        Port = 34345;
        if (packed.Pack(this) != Error.Ok) {
            throw new InvalidOperationException("Failed to pack Beacon's scene.");
        }
        var copy = packed.Instantiate<Main>();
        try {
            if (copy.Mode != Mode || copy.Transport != Transport || copy.Port != Port ||
                copy.Encounter.Freeze() != Encounter.Freeze() || copy.Wisp == null) {
                throw new InvalidOperationException("The saved scene lost play settings or references.");
            }
        } finally {
            copy.Free();
            (Mode, Transport, Port) = saved;
        }
    }

    private void CheckReplayControls() {
        string path = Path.Combine(Path.GetTempPath(), $"beacon-{Guid.NewGuid():N}.uni");
        var original = _game;
        var rules = Rules.Standard with { Duration = Battle.Hz * 2 };
        var protocol = Network.Protocol(rules);
        using var source = Battle.Start(rules);
        try {
            using (var stream = File.Open(path, FileMode.CreateNew, System.IO.FileAccess.Write))
            using (var recording = new Recording<Controls>(stream, protocol)) {
                source.Session.Finalized += recording.Append;
                for (int tick = 1; tick <= rules.Duration; tick++) {
                    for (int slot = 0; slot < source.Session.SlotCount; slot++) {
                        var player = source.Session.Verified.PlayerAt(slot);
                        source.Session.Submit(tick, slot, Controls.Companion(tick, player));
                    }
                    source.Session.Advance();
                }
                source.Session.Finalized -= recording.Append;
            }
            using var playback = Battle.Start(rules).Replay(protocol, path);
            _game = playback;
            int reset = -1;
            playback.Resynchronized += tick => reset = tick;
            void Press(Key key) {
                using var input = new InputEventKey { PhysicalKeycode = key, Pressed = true };
                _UnhandledKeyInput(input);
            }
            while (playback.Tick()) { }
            Press(Key.Left);
            _PhysicsProcess(1d / Battle.Hz);
            if (!_paused || reset != Battle.Hz || playback.VerifiedTick != Battle.Hz || playback.Finished) {
                throw new InvalidOperationException("Rewind did not pause at the previous second.");
            }
            Press(Key.Period);
            if (playback.VerifiedTick != Battle.Hz + 1) {
                throw new InvalidOperationException("Replay did not advance one tick.");
            }
            Press(Key.P);
            while (playback.VerifiedTick < rules.Duration) {
                playback.Tick();
            }
            Press(Key.P);
            bool bot = _bot;
            _bot = false;
            Press(Key.Period);
            _bot = bot;
            if (!playback.Finished || _paused || source.Session.Verified.Difference(playback.Frames(0).Verified) != null) {
                throw new InvalidOperationException("Rewound replay diverged.");
            }
            Press(Key.R);
            if (reset != 0 || !playback.Tick() || playback.VerifiedTick != 1) {
                throw new InvalidOperationException("Replay did not restart.");
            }
        } finally {
            _game = original;
            File.Delete(path);
        }
    }

    private void CheckSave() {
        using var buffer = new MemoryStream();
        var protocol = Network.Protocol(_rules);
        _game.Save(buffer, protocol);
        buffer.Position = 0;
        using var loaded = Battle.Start(_rules);
        Snapshot.Load(buffer, loaded.Session, protocol);
        using var resumed = loaded.Local(Battle.Hz, Controls.Companion, finished: state => state.FinishedAt > 0);
        if (StateHash.Match(resumed.Frames(0).Verified) != StateHash.Match(_game.Frames(0).Verified) ||
            resumed.VerifiedTick != _game.VerifiedTick || resumed.Tick() == _game.Finished) {
            throw new InvalidOperationException("The saved game did not resume at the last verified tick.");
        }
    }

    private static void CheckListen(RoomTransport transport) {
        var rules = Rules.Standard with { Duration = Battle.Hz };
        var protocol = Network.Protocol(rules);
        static bool Finished(BattleState state) => state.FinishedAt > 0;
        using var host = Battle.Start(rules).Listen(
            protocol,
            Controls.Companion,
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0),
            Finished,
            new RoomOptions { Transport = transport }
        );
        using var guest = Battle.Start(rules).Join(
            protocol,
            Controls.Companion,
            "127.0.0.1",
            host.ListeningPort,
            finished: Finished,
            transport: transport
        );
        long deadline = System.Environment.TickCount64 + 5000;
        while ((!host.Finished || !guest.Finished) && System.Environment.TickCount64 < deadline) {
            host.Tick();
            guest.Tick();
            guest.Tick();
        }
        if (!host.Finished || !guest.Finished || host.VerifiedTick != rules.Duration || host.LocalPlayer == guest.LocalPlayer ||
            guest.PredictedTick != guest.VerifiedTick || guest.PendingInputs != 0 ||
            host.Frames(0).Verified.Difference(guest.Frames(0).Verified) != null) {
            throw new InvalidOperationException($"In-game hosting failed with {transport}.");
        }
        // Keep the result screen alive. The same port must already be available for the next game.
        using var rematch = Battle.Start(rules).Listen(
            protocol,
            Controls.Companion,
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, host.ListeningPort),
            Finished,
            new RoomOptions { Transport = transport }
        );
    }

    private static void CheckStalledInput() {
        var protocol = Network.Protocol(Rules.Standard);
        using var server = Battle.Start(Rules.Standard);
        using var room = new LocalServer<Controls>(server.Session, protocol);
        var pending = Buttons.None;
        using var first = Battle.Start(Rules.Standard).Join(protocol, (_, _) => new Controls(0, 0, pending), "127.0.0.1", room.Port);
        first.Accepted += () => pending = Buttons.None;
        long deadline = System.Environment.TickCount64 + 5000;
        int window = server.Session.PredictionWindow;
        int accepted = 0;
        first.Accepted += () => accepted++;
        while (System.Environment.TickCount64 < deadline) {
            room.Pump();
            int before = accepted;
            first.Tick();
            if (first.PredictedTick == window && accepted == before) {
                break;
            }
        }
        pending = Buttons.Pulse;
        if (first.PredictedTick != window || first.PendingInputs != 0 || accepted != window || first.Tick() || pending != Buttons.Pulse) {
            throw new InvalidOperationException("A stalled tick consumed a button press.");
        }
        int target = accepted + 2;
        using var second = Battle.Start(Rules.Standard).Join(protocol, (_, _) => default, "127.0.0.1", room.Port);
        int pulses = 0;
        first.Events<Effect>().Confirmed += notice => pulses += notice.Value.Kind == EffectKind.Pulse ? 1 : 0;
        while (first.VerifiedTick < target && System.Environment.TickCount64 < deadline) {
            room.Pump();
            room.Step();
            first.Tick();
            second.Tick();
        }
        if (first.VerifiedTick < target || pending != Buttons.None || pulses != 1) {
            throw new InvalidOperationException("Resuming should consume the held pulse once.");
        }
        using var third = Battle.Start(Rules.Standard).Join(protocol, Controls.Companion, "127.0.0.1", room.Port);
        while (!third.Disconnected && System.Environment.TickCount64 < deadline) {
            room.Pump();
            third.Tick();
        }
        if (third.DisconnectReason != "No seat available." || third.PredictedTick != 0) {
            throw new InvalidOperationException($"Expected a full room refusal, got '{third.DisconnectReason}'.");
        }
    }
}
