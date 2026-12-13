using Godot;

namespace Minimal;

internal sealed class Hud {
    private readonly Label[] _scores;
    private readonly Label _objective;
    private readonly Label _replays;
    private readonly int[] _points = [-1, -1];
    private int _replayed = -1;

    public Hud(Node parent, int delay) {
        var layer = new CanvasLayer();
        parent.AddChild(layer);

        Label Text(int x, int y, int size, Color tint, string text = "") {
            var label = new Label {
                Position = new Vector2(x - 180, y),
                Size = new Vector2(360, 48),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                LabelSettings = new LabelSettings { FontColor = tint, FontSize = size },
                Text = text
            };
            layer.AddChild(label);
            return label;
        }

        var quiet = new Color("acb9e2");
        Text(640, 20, 32, Colors.White, "SHARD RACE");
        _objective = Text(640, 55, 19, Arena.Gold);
        _scores = [Text(260, 20, 32, Arena.Mint), Text(1020, 20, 32, Arena.Coral)];
        Text(260, 55, 18, quiet, "W   A   S   D");
        Text(1020, 55, 18, quiet, "ARROW KEYS");
        Text(260, 646, 18, quiet, $"P2 input delay    {delay} ticks");
        Text(640, 646, 18, Colors.White, "R    Restart");
        _replays = Text(1020, 646, 18, quiet);
    }

    public void Score(Player player) {
        int slot = player.Slot;
        if (_points[slot] == player.Score) {
            return;
        }
        _points[slot] = player.Score;
        _scores[slot].Text = $"P{slot + 1}     {player.Score:00}";
        _objective.Text = player.Score == Game.Target ? $"P{slot + 1} wins!" : $"First to {Game.Target} shards";
    }

    public void ReplayCount(int ticks) {
        if (_replayed != ticks) {
            _replayed = ticks;
            _replays.Text = $"Replayed ticks    {ticks}";
        }
    }
}
