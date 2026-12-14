using Godot;
using Unified;
using Unified.Godot;

namespace Drift;

public partial class Main {
    private static readonly Color[] Paint = [new("5AFFCE"), new("FF709A"), new("FFC753")];
    private static readonly string[] Names = ["TIDE", "BLOOM", "FLARE"];
    private static readonly Color Ice = new("F0F6FF");
    private static readonly Color Muted = new("A2B0D1");
    private const int TrailLength = 12;
    private static readonly Vector2[] Body = [
        new(-21, -10), new(14, -10), new(21, -6), new(21, 6), new(14, 10), new(-21, 10)
    ];
    private readonly Vector2[,] _trails = new Vector2[Race.Drivers, TrailLength];
    private int _trailTick;
    private int _trailCount;

    private void ClearTrails() => _trailTick = _trailCount = 0;

    private void RememberTrails() {
        if (_game.PredictedTick == _trailTick) {
            return;
        }
        _trailTick = _game.PredictedTick;
        _trailCount = Math.Min(TrailLength, _trailCount + 1);
        var cars = _game.Frames(0).Predicted.Read(_game.Predicted.Cars);
        foreach (var id in cars) {
            ref readonly var car = ref cars.Read(id);
            _trails[id.Index, _trailTick % TrailLength] = Track.Pose(car.Distance.ToSingle(), car.Lane.ToSingle()).Point;
        }
    }

    public override void _Draw() {
        if (_game == null) {
            return;
        }
        var frames = _game.Frames(0);
        var predicted = frames.Predicted.Read(_game.Predicted.Cars);
        var verified = frames.Verified.Read(_game.Verified.Cars);
        int leader = 0;
        Fix furthest = -1;
        foreach (var id in predicted) {
            ref readonly var car = ref predicted.Read(id);
            ref readonly var result = ref verified.Read(id);
            if (result.Distance > furthest) {
                furthest = result.Distance;
                leader = id.Index;
            }
            DrawCar(id.Index, car);
            Card(id.Index, car, result);
        }
        Header(leader);
    }

    private void Text(string value, float x, float y, int size, Color tint) =>
        DrawString(ThemeDB.FallbackFont, new(x, y), value, HorizontalAlignment.Left, -1, size, tint);

    private void Header(int leader) {
        int tick = _game.VerifiedTick;
        int ms = Math.Max(0, tick - Race.Countdown) * 1000 / Race.Hz;
        DrawRect(new(0, 0, 1280, 54), new("0C1224"));
        for (int i = 0; i < 3; i++) {
            Vector2 stripe = new(45 + i * 10, 36);
            DrawLine(stripe, stripe + new Vector2(9, -19), Paint[i], 6, true);
        }
        Text("D R I F T", 92, 35, 23, Ice);
        Text($"GLASS BAY     /     {Race.Laps:00} LAPS", 245, 33, 15, Muted);
        if (_pads.Length > 0) {
            Text("PAD    Stick + A       Start to race", 485, 33, 15, Ice);
        } else if (_game.Mode == PlayMode.Local && !_lobby) {
            Text("R    Restart        ESC    Menu", 485, 33, 15, Ice);
        }
        string room = _game.Mode switch {
            PlayMode.Listen => $"HOST   /   {_drivers} LOCAL   /   {_game.ListeningPort}",
            PlayMode.Online => $"JOINED   /   {_drivers} LOCAL",
            PlayMode.Watch => "SPECTATING",
            PlayMode.Replay => "REPLAY",
            _ => _drivers == 2 ? "COUCH DUEL" : "SOLO"
        };
        Text(room, 782, 33, 15, Paint[0]);
        Text($"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}", 1080, 36, 24, Ice);

        DrawLine(new(546, 276), new(546, 414), new("434364"), 2);
        if (_lobby) {
            Text("G L A S S    B A Y", 576, 311, 35, Ice);
            Text("ENTER   Solo race      TAB   Couch duel", 576, 350, 19, Paint[0]);
            Text("Auto throttle   ·   Steer right into bends", 576, 382, 16, Muted);
            Text("Hold drift in a bend. Release to boost.", 576, 407, 16, Muted);
        } else if (_game.Disconnected) {
            Text("DISCONNECTED", 576, 311, 30, Paint[1]);
            Text(_game.DisconnectReason ?? "", 576, 345, 14, Muted);
            Text("R   Retry connection", 576, 387, 19, Ice);
        } else if (_game.Mode is PlayMode.Listen or PlayMode.Online or PlayMode.Watch && (tick == 0 || _waiting > 1)) {
            Text("GRID OPEN", 576, 333, 35, Ice);
            Text("Waiting for all three drivers", 576, 373, 19, Muted);
        } else if (_game.Verified.Winner != default) {
            int winner = _game.Verified.Winner.Id - 1;
            Text("CHEQUERED FLAG", 576, 303, 16, Ice);
            Text($"{Names[winner]} WINS", 576, 352, 39, Paint[winner]);
            Text("R   Race again", 576, 392, 19, Muted);
        } else if (tick < Race.Countdown) {
            Text($"LIGHTS OUT IN   {3 - tick / Race.Hz}", 576, 324, 30, Ice);
            for (int i = 0; i < 3; i++) {
                DrawCircle(new(595 + 48 * i, 374), 15, tick >= i * Race.Hz ? Paint[1] : new("3E375A"));
            }
        } else {
            Text("P 1    /    R A C E   L E A D E R", 576, 300, 15, Muted);
            Text(Names[leader], 574, 350, 44, Paint[leader]);
            Text("Hold drift in turns. Release for a burst.", 576, 385, 16, Ice);
            Text("Aim for the aqua arrows on straights.", 576, 408, 16, Muted);
        }
    }

    private void Card(int slot, in Car car, in Car result) {
        int x = 33 + 410 * slot;
        Color paint = Paint[slot];
        DrawRect(new(x, 642, 394, 65), new("171E35"));
        DrawRect(new(x, 642, 4, 65), paint);
        Text($"0{slot + 1}   {Names[slot]}", x + 17, 667, 18, paint);
        int seat = _game.LocalPlayers.IndexOf(car.Driver);
        string device = seat < 0 ? "REMOTE" : seat >= _drivers ? "CPU" : seat == 0 ? "A D    SPACE" : "← →    SHIFT";
        if (seat >= 0 && seat < _drivers && (uint)PadIndex(seat) < _pads.Length) {
            device = $"PAD {PadIndex(seat) + 1}    Stick + A";
        }
        if (_game.Mode is PlayMode.Replay or PlayMode.Watch) {
            device = "";
        }
        Text(device, x + 142, 666, 15, Ice);
        Text($"LAP   {Math.Min(result.Lap + 1, Race.Laps)} / {Race.Laps}", x + 289, 666, 15, Muted);
        float progress = Math.Min(1, result.Distance.ToSingle() / (Race.Length * Race.Laps));
        DrawRect(new(x, 637, 394, 3), new("263750"));
        DrawRect(new(x, 637, 394 * progress, 3), paint);
        bool ready = car.Charge >= Race.Ready;
        string action = car.Bump > 0 ? "RAIL" : car.Boost > 0 ? "BOOST" : ready ? "RELEASE" : "DRIFT";
        Text(action, x + 17, 693, 13, ready || car.Boost > 0 ? Ice : Muted);
        float fill = (car.Boost > 0 ? car.Boost : car.Charge) / (float)Race.FullCharge;
        DrawRect(new(x + 99, 684, 271, 7), new("2D3854"));
        DrawRect(new(x + 99, 684, 271 * fill, 7), paint);
    }

    private void DrawCar(int slot, in Car car) {
        var (point, angle) = Track.Pose(car.Distance.ToSingle(), car.Lane.ToSingle());
        Color paint = car.Bump > 0 && car.Bump % 6 < 3 ? Ice : Paint[slot];
        bool drifting = car.Charge > 0;
        if (drifting || car.Boost > 0) {
            for (int i = 1; i < _trailCount; i++) {
                Vector2 a = _trails[slot, (_trailTick - i) % TrailLength];
                Vector2 b = _trails[slot, (_trailTick - i + 1) % TrailLength];
                float fade = 1 - i / (float)TrailLength;
                DrawLine(a, b, new Color(paint, 0.46f * fade), 15 * fade, true);
            }
        }
        float yaw = car.Slide.ToSingle() * 0.14f + (drifting ? 0.27f : 0);
        DrawSetTransform(point, angle + yaw, Vector2.One);
        if (car.Boost > 0) {
            Vector2[] flame = [new(-17, -8), new(-38 - _trailTick % 9, 0), new(-17, 8)];
            DrawColoredPolygon(flame, paint);
            DrawLine(new(-19, 0), new(-31, 0), Ice, 4, true);
        }
        DrawRect(new(-22, -9, 44, 23), new("090C1A"));
        for (int sign = -1; sign <= 1; sign += 2) {
            DrawRect(new(-15, 10 * sign - 3, 10, 6), Colors.Black);
            DrawRect(new(7, 10 * sign - 3, 10, 6), Colors.Black);
        }
        DrawColoredPolygon(Body, paint);
        DrawRect(new(-19, -2, 39, 4), paint.Darkened(0.35f));
        DrawRect(new(-13, -8, 21, 16), new("192640"));
        DrawRect(new(-11, -6, 8, 12), paint);
        DrawLine(new(0, -6), new(6, -2), new("62759A"), 2);
        DrawRect(new(-21, -11, 3, 22), new("0F172A"));
        for (int side = -1; side <= 1; side += 2) {
            DrawRect(new(16, 5 * side - 2, 4, 4), Ice);
            DrawRect(new(-20, 6 * side - 2, 4, 4), new("FF3759"));
        }
        DrawSetTransform(Vector2.Zero);
    }
}
