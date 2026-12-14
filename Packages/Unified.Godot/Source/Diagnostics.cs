using System.Text;
using Godot;

namespace Unified.Godot;

/// <summary>Optional local diagnostics. No state hashing, event capture or rendering while the panel is hidden.</summary>
public static class Diagnostics {
    private const int History = 6;
    private const ulong RefreshMs = 125;

    /// <summary>Attach once per host after the parent enters the tree. F1 toggles the panel. Disposing the host removes it.</summary>
    public static CanvasLayer AttachDiagnostics<TState, TInput>(
        this GameHost<TState, TInput> game,
        Node parent,
        Func<TState, string> summary
    ) where TState : unmanaged
        where TInput : unmanaged, IEquatable<TInput> {
        ArgumentNullException.ThrowIfNull(summary);
        if (!parent.IsInsideTree()) {
            throw new InvalidOperationException("Attach diagnostics in _Ready or later.");
        }
        var window = parent.GetWindow();
        var tree = parent.GetTree();
        var layer = new CanvasLayer { Name = "Diagnostics", Layer = 100, Visible = false };
        var body = BuildPanel(layer);
        var events = new Queue<EventNotice>(History);
        var lines = new StringBuilder();
        ulong nextRefresh = 0;
        parent.AddChild(layer);
        window.WindowInput += Toggle;
        layer.VisibilityChanged += VisibilityChanged;
        layer.TreeExiting += Detach;
        game.Closed += Close;
        game.Resynchronized += Reset;
        return layer;

        void Reset(int tick) {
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
                game.Observed += Record;
                tree.ProcessFrame += Refresh;
                nextRefresh = 0;
                Refresh();
            } else {
                Unsubscribe();
            }
        }

        void Record(EventNotice notice) {
            if (events.Count == History) {
                events.Dequeue();
            }
            events.Enqueue(notice);
        }

        void Refresh() {
            ulong now = Time.GetTicksMsec();
            if (now < nextRefresh) {
                return;
            }
            nextRefresh = now + RefreshMs;
            var frame = game.Frames(0).Verified;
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
            lines.Append('\n');
            if (game.LastMismatch is { } mismatch) {
                lines.Append(SingleLine(mismatch)).Append('\n');
            }
            lines.Append(SingleLine(summary(game.Predicted))).Append('\n');
            lines.Append('\n');
            lines.Append(events.Count == 0 ? "Waiting for events" : "Recent events");
            foreach (var notice in events) {
                lines.Append('\n');
                lines.Append($"{notice.Tick}.{notice.Index}   {notice.Phase}   {SingleLine(notice.Value.ToString() ?? "")}");
            }
            body.Text = lines.ToString();
        }

        void Unsubscribe() {
            game.Observed -= Record;
            tree.ProcessFrame -= Refresh;
        }

        void Detach() {
            game.Closed -= Close;
            game.Resynchronized -= Reset;
            window.WindowInput -= Toggle;
            layer.VisibilityChanged -= VisibilityChanged;
            layer.TreeExiting -= Detach;
            if (layer.Visible) {
                Unsubscribe();
            }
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
        var body = new Label { Name = "Stats", ClipText = true, MouseFilter = ignore };
        body.AddThemeFontSizeOverride("font_size", 15);
        rows.AddChild(title);
        rows.AddChild(body);
        panel.AddChild(rows);
        layer.AddChild(panel);
        return body;
    }
}
