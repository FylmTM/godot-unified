#if DEBUG
using Godot;
using Unified;
using Unified.Godot;

namespace Beacon.View;

public partial class Main {
    private void CheckReview() {
        var original = _rules;
        var local = new GameLaunch(PlayMode.Local, "127.0.0.1", Network.Port);
        _rules = Rules.Standard with { Duration = Battle.Hz * 4 };
        Activate(Create(local, check: true));

        void Press(Key key) {
            using var input = new InputEventKey { PhysicalKeycode = key, Pressed = true };
            _UnhandledKeyInput(input);
        }

        Press(Key.P);
        _PhysicsProcess(1d / Battle.Hz);
        Press(Key.Period);
        if (!_paused || _game.PredictedTick != 1 || _game.VerifiedTick != 0) {
            throw new InvalidOperationException("Expected a single predicted tick during solo pause.");
        }
        CheckFields();
        const int tick = 3 * Battle.Hz + 11;
        Press(Key.P);
        for (int i = _game.VerifiedTick; i < tick; i++) {
            _game.Tick();
        }
        ulong digest = StateHash.Match(_game.Frames(0).Verified);
        Press(Key.F3);
        if (_lastReport == null || _savedTick != tick || Rules.Load(Path.Combine(_lastReport, "rules.json")) != _rules) {
            throw new InvalidOperationException("The saved replay did not include this match's custom rules.");
        }
        try {
            _game.Tick();
            if (_game.VerifiedTick != tick + 1 || _history == null) {
                throw new InvalidOperationException("Saving a report interrupted local play.");
            }
            Press(Key.F4);
            if (_game.Mode != PlayMode.Replay || _game.VerifiedTick != tick - 3 * Battle.Hz || _history != null) {
                throw new InvalidOperationException("Review did not start three seconds before the saved tick.");
            }
            for (int i = 0; i <= 3 * Battle.Hz; i++) {
                _PhysicsProcess(1d / Battle.Hz);
            }
            if (!_paused || _game.VerifiedTick != tick || StateHash.Match(_game.Frames(0).Verified) != digest) {
                throw new InvalidOperationException("Review did not pause on the saved state.");
            }
            Press(Key.Comma);
            if (!_paused || _game.VerifiedTick != tick - 1) {
                throw new InvalidOperationException("Step back missed the previous verified tick.");
            }
            Press(Key.Period);
            if (StateHash.Match(_game.Frames(0).Verified) != digest) {
                throw new InvalidOperationException("Stepping back and forward changed verified state.");
            }
            var root = Inspect();
            var wisps = root.GetChildren().Single(item => item.GetText(0) == "Wisps");
            wisps.Collapsed = false;
            Inspect();
            if (wisps.GetChildCount() == 0) {
                throw new InvalidOperationException("No live wisps in the replay.");
            }
            Press(Key.R);
            Inspect();
            if (wisps.GetChildCount() != 0) {
                throw new InvalidOperationException("Inspector retained wisps after replay restart.");
            }
            _rules = original;
            Activate(Create(local, check: true));
            GD.Print("Beacon state inspector and replay capture passed.");
        } finally {
            File.Delete(Path.Combine(_lastReport, "match.uni"));
            File.Delete(Path.Combine(_lastReport, "rules.json"));
            Directory.Delete(_lastReport);
            _lastReport = null;
        }
    }

    private TreeItem Inspect() {
        using var toggle = new InputEventKey { Keycode = Key.F1, Pressed = true };
        if (_diagnostics.Visible) {
            GetWindow().EmitSignal(Window.SignalName.WindowInput, toggle);
        }
        GetWindow().EmitSignal(Window.SignalName.WindowInput, toggle);
        return _diagnostics.GetNode<Tree>("Panel/Rows/State").GetRoot();
    }

    private void CheckFields() {
        TreeItem Expand(TreeItem item) {
            item.Collapsed = false;
            Inspect();
            return item;
        }
        static TreeItem Field(TreeItem parent, string name) =>
            parent.GetChildren().Single(item => item.GetText(0) == name);

        var root = Inspect();
        var wisps = Expand(Field(root, "Wisps"));
        var first = Expand(wisps.GetFirstChild());
        var health = Field(first, "Health");
        if (health.GetText(1) != "3" || health.GetText(2) != "—") {
            throw new InvalidOperationException("Inspector did not distinguish an unverified spawn.");
        }
        for (int i = 0; i < CheckDelay; i++) {
            _game.Tick();
        }
        var inputs = Expand(Field(root, "Inputs"));
        var player = Expand(inputs.GetFirstChild());
        if (health.GetText(2) != "3" || first.Collapsed || Field(player, "Pressed").GetText(2) != "Dash") {
            throw new InvalidOperationException("Inspector lost the live row or the verified dash.");
        }
        _diagnostics.Visible = false;
    }
}
#endif
