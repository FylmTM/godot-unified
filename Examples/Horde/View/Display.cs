using Godot;

namespace Horde;

public partial class Main {
    private static readonly Vector2 Origin = new(40, 110);
    private readonly MultiMesh _crowd = new();
    private readonly GradientTexture1D _spark = new() {
        Gradient = new Gradient { Colors = [new Color("ffae78"), new Color("ec485b")] }
    };
    private float[] _transforms = [];

    private void CreateCrowd() {
        _crowd.TransformFormat = MultiMesh.TransformFormatEnum.Transform2D;
        _crowd.Mesh = new QuadMesh { Size = new Vector2(4, 4) };
        _crowd.InstanceCount = _rules.Count;
        // Two padded rows per 2D transform. Set a fixed diamond rotation once.
        _transforms = new float[_rules.Count * 8];
        for (int i = 0; i < _transforms.Length; i += 8) {
            _transforms[i] = _transforms[i + 4] = _transforms[i + 5] = 0.707f;
            _transforms[i + 1] = -0.707f;
        }
    }

    private void Present() {
        var drones = _game.Frames(0).Predicted.Read(_game.Predicted.Drones);
        int offset = 0;
        foreach (var drone in drones) {
            var point = drones.Read(drone).Position;
            _transforms[offset + 3] = Origin.X + point.X;
            _transforms[offset + 7] = Origin.Y + point.Y;
            offset += 8;
        }
        _crowd.Buffer = _transforms;
        QueueRedraw();
    }

    public override void _Draw() {
        var team = _game.Predicted;
        int score = _game.Verified.Total;
        int remaining = Math.Max(0, _rules.Ticks - _game.VerifiedTick);
        var mint = new Color("57f4ce");
        var blue = new Color("a6a0ff");
        var quiet = new Color("adbadb");
        var field = new Rect2(Origin, new Vector2(Swarm.Width, Swarm.Height));
        DrawRect(field, new Color("121c35"));
        DrawRect(field, new Color("324663"), false, 2);
        if (_rules.Maze is { } maze) {
            for (int y = 0; y < maze.Grid.Height; y++) {
                for (int x = 0; x < maze.Grid.Width; x++) {
                    if (!maze.Grid.IsOpen(new(x, y))) {
                        var tile = new Rect2(Origin + new Vector2(x, y) * Maze.Tile, Vector2.One * Maze.Tile);
                        DrawRect(tile.Grow(-1), new Color("304468"));
                    }
                }
            }
        }
        DrawMultimesh(_crowd, _spark);

        var pulse = Origin + new Vector2(team.Pulse.X, team.Pulse.Y);
        var cross = Origin + new Vector2(team.Cross.X, team.Cross.Y);
        float charge = _game.PredictedTick % Swarm.Interval / (float)Swarm.Interval;
        float flash = Math.Max(0, 1 - _game.VerifiedTick % Swarm.Interval / 10f);
        float power = _last.PulseHits > 0 ? flash : 0;
        DrawCircle(pulse, Swarm.Radius, new Color(mint, 0.06f + power * 0.4f));
        DrawCircle(pulse, Swarm.Radius, new Color(mint, 0.6f), false, 2, true);
        var beam = new Color(blue, 0.16f + (_last.CrossHits > 0 ? flash * 0.7f : 0));
        DrawLine(new(cross.X, field.Position.Y), new(cross.X, field.End.Y), beam, Swarm.Beam * 2);
        DrawLine(new(field.Position.X, cross.Y), new(field.End.X, cross.Y), beam, Swarm.Beam * 2);
        Pilot(pulse, mint, charge);
        Pilot(cross, blue, charge);

        Text(_rules.Maze == null ? "NEON SWARM" : "NEON CHASE", 175, 54, 25, Colors.White);
        Text($"Cleared   {score} / {_rules.Goal}", 640, 54, 27, Colors.White);
        Text($"{(float)remaining / Swarm.TicksPerSecond:0.0} s", 1110, 54, 26, quiet);
        DrawRect(new Rect2(40, 80, 1200, 6), new Color("23304d"));
        DrawRect(new Rect2(40, 80, 1200 * Math.Min(1, (float)score / _rules.Goal), 6), mint);
        Text($"WASD    Pulse    +{_last.PulseHits}", 202, 665, 22, mint);
        Text($"Arrows    Cross    +{_last.CrossHits}", 1078, 665, 22, blue);
        Text($"{_rules.Count} drones    /    P2 delay {Delay} ticks    /    Replayed {_game.ReplayedTicks}", 640, 651, 16, quiet);
        Text(_rules.Maze == null ? "R    Restart        Tab    Chase" : "R    Restart        Tab    Swarm", 640, 687, 16, Colors.White);
        if (!_started || remaining == 0) {
            DrawRect(new Rect2(342, 310, 596, 100), new Color("090e22f5"));
            string message = !_started ? "Move to begin" : score >= _rules.Goal ? "Swarm defeated" : "Time up";
            Text(message, 640, 354, 28, Colors.White);
            string tip = _rules.Maze == null ? "Both abilities fire while moving. Clear the target together."
                : "Drones chase Cross. Keep moving to fire through walls.";
            Text(tip, 640, 387, 17, quiet);
        }
    }

    private void Pilot(Vector2 at, Color color, float charge) {
        DrawCircle(at, 15, new Color("101425"));
        DrawCircle(at, 10, color);
        DrawArc(at, 16, -Mathf.Pi / 2, Mathf.Tau * charge - Mathf.Pi / 2, 32, color, 3, true);
    }

    private void Text(string text, int x, int y, int size, Color color) {
        DrawString(ThemeDB.FallbackFont, new Vector2(x - 300, y), text, HorizontalAlignment.Center, 600, size, color);
    }
}
