using System.Text;
using Godot;

namespace Unified.Godot;

/// <summary>Optional local diagnostics. Retains the last inputs and six events. Hashes and inspects only while visible.</summary>
public static class Diagnostics {
    private const int History = 6;
    private const ulong RefreshMs = 125;

    /// <summary>Attach once per host after the parent enters the tree. F1 toggles the panel. Disposing the host removes it.</summary>
    public static CanvasLayer AttachDiagnostics<TState, TInput, TEvent>(
        this GameHost<TState, TInput, TEvent> game,
        Node parent,
        Func<TState, string> summary
    ) where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput>
        where TEvent : unmanaged, IEquatable<TEvent> {
        ArgumentNullException.ThrowIfNull(summary);
        if (!parent.IsInsideTree()) {
            throw new InvalidOperationException("Attach diagnostics in _Ready or later.");
        }
        var window = parent.GetWindow();
        var tree = parent.GetTree();
        var layer = new CanvasLayer { Name = "Diagnostics", Layer = 100, Visible = false };
        var body = BuildPanel(layer);
        var inspector = new StateInspector(body.GetParent<Control>());
        var inputs = new TInput[game.Session.SlotCount];
        int inputTick = -1;
        var events = new Queue<(string Phase, TickEvent<TEvent> Notice)>(History);
        var lines = new StringBuilder();
        ulong nextRefresh = 0;
        parent.AddChild(layer);
        window.WindowInput += Toggle;
        layer.VisibilityChanged += VisibilityChanged;
        layer.TreeExiting += Detach;
        game.Closed += Close;
        game.Resynchronized += Reset;
        game.Emitted += Emit;
        game.Retracted += Retract;
        game.Confirmed += Confirm;
        game.Session.Finalized += Capture;
        return layer;

        void Capture(ReadOnlyFrame frame, ReadOnlySpan<TInput> values) {
            values.CopyTo(inputs);
            inputTick = frame.Tick;
        }

        void Reset(int tick) {
            inputTick = -1;
            events.Clear();
            nextRefresh = 0;
        }

        void Toggle(InputEvent input) {
            if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F1 }) {
                layer.Visible = !layer.Visible;
                window.SetInputAsHandled();
            }
        }

        void VisibilityChanged() {
            if (layer.Visible) {
                tree.ProcessFrame += Refresh;
                nextRefresh = 0;
                Refresh();
            } else {
                tree.ProcessFrame -= Refresh;
            }
        }

        void Emit(TickEvent<TEvent> value) => Record("Emitted", value);
        void Retract(TickEvent<TEvent> value) => Record("Retracted", value);
        void Confirm(TickEvent<TEvent> value) => Record("Confirmed", value);

        void Record(string phase, TickEvent<TEvent> value) {
            if (events.Count == History) {
                events.Dequeue();
            }
            events.Enqueue((phase, value));
        }

        void Refresh() {
            ulong now = Time.GetTicksMsec();
            if (now < nextRefresh) {
                return;
            }
            nextRefresh = now + RefreshMs;
            var views = game.Frames(0);
            var frame = views.Verified;
            inspector.Show<TState, TInput>(views, inputTick == frame.Tick ? inputs : null);
            string status = game.Disconnected ? "Disconnected" : game.Finished ? "Finished" : game.Mode.ToString();
            lines.Clear();
            int lead = game.PredictedTick - frame.Tick;
            lines.Append($"{status}    Predicted {game.PredictedTick}    Verified {frame.Tick}    Lead {lead}");
            if (game.Mode is PlayMode.Online or PlayMode.Listen) {
                lines.Append($"    Pending {game.PendingInputs}");
            }
            lines.Append('\n');
            lines.Append($"Replayed {game.ReplayedTicks} ticks    Last {game.LastCorrection}    Peak {game.PeakCorrection}").Append('\n');
            lines.Append($"Verified digest    {StateHash.Match(frame):x16}").Append('\n');
            if (game.LastMismatch is { } mismatch) {
                lines.Append(SingleLine(mismatch)).Append('\n');
            }
            lines.Append("Predicted    ").Append(SingleLine(summary(game.Predicted))).Append('\n');
            lines.Append(events.Count == 0 ? "Waiting for events" : "Recent events");
            foreach (var (phase, notice) in events) {
                lines.Append('\n');
                lines.Append($"{notice.Tick}.{notice.Index}   {phase}   {SingleLine(notice.Value.ToString())}");
            }
            body.Text = lines.ToString();
            body.TooltipText = body.Text;
        }

        void Detach() {
            game.Emitted -= Emit;
            game.Retracted -= Retract;
            game.Confirmed -= Confirm;
            game.Session.Finalized -= Capture;
            if (layer.Visible) {
                tree.ProcessFrame -= Refresh;
            }
            game.Closed -= Close;
            game.Resynchronized -= Reset;
            window.WindowInput -= Toggle;
            layer.VisibilityChanged -= VisibilityChanged;
            layer.TreeExiting -= Detach;
        }

        void Close() {
            layer.Visible = false;
            Detach();
            layer.QueueFree();
        }
    }

    private static string SingleLine(string? value) => value?.Replace('\r', ' ').Replace('\n', ' ') ?? "";

    private static Label BuildPanel(CanvasLayer layer) {
        const Control.MouseFilterEnum ignore = Control.MouseFilterEnum.Ignore;
        var panel = new PanelContainer { Name = "Panel", Position = new(16, 16), MouseFilter = ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat {
            BgColor = new("091326f5"),
            BorderColor = new("65efd1"),
            BorderWidthLeft = 3,
            ContentMarginLeft = 18,
            ContentMarginRight = 18,
            ContentMarginTop = 14,
            ContentMarginBottom = 14
        });
        var rows = new VBoxContainer { Name = "Rows", MouseFilter = ignore, CustomMinimumSize = new(488, 0) };
        var title = new Label { Text = "UNIFIED   /   Simulation   ·   F1 to close", Modulate = new("65efd1"), MouseFilter = ignore };
        var body = new Label { Name = "Stats", ClipText = true, MouseFilter = Control.MouseFilterEnum.Pass };
        body.AddThemeFontSizeOverride("font_size", 15);
        rows.AddChild(title);
        rows.AddChild(body);
        panel.AddChild(rows);
        layer.AddChild(panel);
        return body;
    }
}
