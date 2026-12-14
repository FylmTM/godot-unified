using Godot;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

public partial class Main {
    private void CheckRooms() {
        void Press(string name) {
            var button = (Button)_room.FindChild(name, owned: false);
            if (button.Disabled || !button.IsVisibleInTree()) {
                throw new InvalidOperationException($"Room action {name} is unavailable.");
            }
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }

        var rules = _rules;
        _rules = Rules.Standard with { Duration = Battle.Hz };
        var protocol = Network.Protocol(_rules);
        using var server = Battle.Start(_rules);
        using var room = new LocalServer<Controls, Effect>(server.Session, protocol);
        long deadline = System.Environment.TickCount64 + 5000;
        using var open = new InputEventKey { Keycode = Key.F2, Pressed = true };
        _Input(open);
        using var pulse = new InputEventKey { PhysicalKeycode = Key.E, Pressed = true };
        _UnhandledKeyInput(pulse);
        if (!_room.Open || _pressed != Buttons.None || Sample(1, _game.LocalPlayer) != default) {
            throw new InvalidOperationException("The room panel let controls through.");
        }
        var address = (LineEdit)_room.FindChild("Address", owned: false);
        var port = (LineEdit)_room.FindChild("Port", owned: false);
        address.Text = "0.0.0.0";
        Press("Host");
        if (!_room.Open || _game.Mode != PlayMode.Local) {
            throw new InvalidOperationException("An invalid host address replaced the active game.");
        }
        address.Text = "127.0.0.1";
        port.Text = room.Port.ToString();
        Press("Join");
        using var partner = Battle.Start(_rules).Join(protocol, Controls.Companion, address.Text, room.Port);
        void Advance(PlayMode mode, Action? step = null) {
            int before = room.Tick;
            while (_game.VerifiedTick <= before && System.Environment.TickCount64 < deadline) {
                room.Pump();
                room.Step();
                _game.Tick();
                partner.Tick();
                step?.Invoke();
            }
            if (_room.Open || _game.Mode != mode || _game.VerifiedTick <= before || _game.Disconnected) {
                throw new InvalidOperationException($"Menu could not enter {mode}.");
            }
        }
        while (_game.PredictedTick == 0 && System.Environment.TickCount64 < deadline) {
            room.Pump();
            _game.Tick();
            partner.Tick();
        }
        _game.Disconnect();
        var ticket = _game.Ticket;
        Press("Rooms");
        Present(0);
        Press("Reconnect");
        if (_game.Ticket != ticket || _game.Disconnected || _room.Open) {
            throw new InvalidOperationException("Reconnect failed to retain the seat.");
        }
        Advance(PlayMode.Online);
        Press("Rooms");
        Press("Join");
        Press("Watch");
        if (!_room.Open || _game.Ticket != ticket) {
            throw new InvalidOperationException("Switching roles abandoned an active player.");
        }
        Press("Close");
        Advance(PlayMode.Online);
        _waiting = 2;
        if (ConnectionStatus() == null) {
            throw new InvalidOperationException("The view did not report a stalled room.");
        }
        Press("Rooms");
        Press("Solo");
        if (_game.Mode != PlayMode.Local || _game.PredictedTick != 0) {
            throw new InvalidOperationException("Solo retained state from the network.");
        }

        using var resumed = Battle.Start(_rules).Join(protocol, Controls.Companion, address.Text, room.Port, ticket);
        Press("Rooms");
        Press("Watch");
        Advance(PlayMode.Watch, () => resumed.Tick());
        Press("Rooms");
        Press("Solo");
        room.Dispose();
        Press("Rooms");
        Press("Host");
        if (_game.Mode != PlayMode.Listen || _game.ListeningPort != int.Parse(port.Text)) {
            throw new InvalidOperationException("Host did not bind the selected port.");
        }
        using var guest = Battle.Start(_rules).Join(protocol, Controls.Companion, address.Text, _game.ListeningPort);
        while (!_game.Finished && System.Environment.TickCount64 < deadline) {
            _game.Tick();
            guest.Tick();
        }
        if (!_game.Finished) {
            throw new InvalidOperationException("The hosted match did not finish.");
        }
        SetPhysicsProcess(false);
        Press("Rooms");
        Present(0);
        Press("Host");
        if (!IsPhysicsProcessing() || _game.Finished || _game.VerifiedTick != 0 || _game.ListeningPort != int.Parse(port.Text)) {
            throw new InvalidOperationException("Host again did not restart on the same port.");
        }
        _rules = rules;
        _game.Dispose();
        _game = Create(new GameLaunch(PlayMode.Local, address.Text, Network.Port), check: true);
        Bind();
        GD.Print("Beacon room controls passed.");
    }
}
