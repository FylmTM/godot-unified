using Godot;

namespace Survivor.View;

/// <summary>
/// F2 in a debug build, beside the library's F1 diagnostics. Each button sends a dev order with the local player's next input. The rules apply it only when
/// the host's Setup allows dev orders, which a debug host sets and a shipped one never does.
/// </summary>
internal partial class DevPanel : CanvasLayer {
    private const int XpGift = 50;
    private const int Crowd = 10;
    private const int Brutes = 4;

    private readonly PanelContainer _panel = new() { Position = new Vector2(1040, 16), Visible = false };
    private readonly Label _state = new();

    public event Action<Order>? Ordered;

    public bool Open => _panel.Visible;

    public override void _Ready() {
        Layer = 3;
        var column = new VBoxContainer();
        column.AddChild(new Label { Text = "Dev orders (F2)" });
        column.AddChild(_state);
        Add(column, $"+{XpGift} XP", Order.GiveXp(XpGift));
        Add(column, "Next wave", Order.SkipWave());
        Add(column, $"Spawn {Crowd} grunts", Order.Spawn(EnemyKind.Grunt, Crowd));
        Add(column, $"Spawn {Crowd} runners", Order.Spawn(EnemyKind.Runner, Crowd));
        Add(column, $"Spawn {Brutes} brutes", Order.Spawn(EnemyKind.Brute, Brutes));
        _panel.AddChild(column);
        AddChild(_panel);
    }

    private void Add(VBoxContainer column, string text, Order order) {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None };
        button.Pressed += () => Ordered?.Invoke(order);
        column.AddChild(button);
    }

    public void Toggle() => _panel.Visible = OS.IsDebugBuild() && !_panel.Visible;

    /// <summary>Say whether the room applies dev orders, read from the verified Setup every peer shares.</summary>
    public void Present(in ArenaState arena) {
        if (_panel.Visible) {
            _state.Text = arena.Setup.DevOrders ? "Applied in this room" : "Ignored: the host does not allow them";
        }
    }
}
