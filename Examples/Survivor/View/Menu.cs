using System.Net;
using Godot;
using Unified.Godot;
using Unified.Net;

namespace Survivor.View;

/// <summary>
/// The lobby menu: a role and a difficulty chosen before joining, then solo, host, join or watch. Joining a room
/// needs the host's difficulty and record, which the host's status line shows.
/// </summary>
internal partial class Menu : CanvasLayer {
    private readonly ColorRect _veil = new() { Color = new Color("030b17cc"), Size = new Vector2(1280, 720), Visible = false };
    private readonly OptionButton _role = new();
    private readonly OptionButton _difficulty = new();
    private readonly SpinBox _record = new() { MinValue = 0, MaxValue = 9999 };
    private readonly LineEdit _address = new() { Text = "127.0.0.1", CustomMinimumSize = new Vector2(200, 0) };
    private readonly LineEdit _port = new() { Text = Main.Port.ToString() };
    private readonly CheckButton _udp = new() { Text = "UDP" };
    private readonly Label _status = new();
    private readonly Label _notice = new() { Modulate = new Color("fbc977") };
    private Record? _saves;

    public readonly record struct Choice(
        PlayMode Mode,
        Role Role,
        Difficulty Difficulty,
        int Record,
        string Host,
        int Port,
        RoomTransport Transport
    );

    public bool Open => _veil.Visible;
    public event Action<Choice>? Requested;

    public override void _Ready() {
        Layer = 5;
        AddChild(_veil);
        var center = new CenterContainer { Size = _veil.Size };
        _veil.AddChild(center);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(560, 0) };
        center.AddChild(card);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 10);
        card.AddChild(body);
        var title = new Label { Text = "S U R V I V O R" };
        title.AddThemeFontSizeOverride("font_size", 28);
        body.AddChild(title);
        body.AddChild(_status);
        foreach (var role in Enum.GetNames<Role>()) {
            _role.AddItem(role);
        }
        _difficulty.AddItem("Normal");
        _difficulty.AddItem("Hard");
        _difficulty.ItemSelected += _ => ShowRecord();
        body.AddChild(Row(Caption("Role"), _role, Caption("Difficulty"), _difficulty));
        body.AddChild(Row(Caption("Room record (joining)"), _record));
        body.AddChild(Row(Caption("Host"), _address, Caption("Port"), _port, _udp));
        body.AddChild(Row(Action("Play solo", PlayMode.Local), Action("Host", PlayMode.Listen)));
        body.AddChild(Row(Action("Join", PlayMode.Online), Action("Watch", PlayMode.Watch)));
        body.AddChild(_notice);
        var close = new Button { Text = "Esc  Close" };
        close.Pressed += Toggle;
        body.AddChild(close);
    }

    private static Label Caption(string text) => new() { Text = text, Modulate = new Color("a6bad6") };

    private static HBoxContainer Row(params Control[] items) {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        foreach (var item in items) {
            row.AddChild(item);
        }
        return row;
    }

    private Button Action(string text, PlayMode mode) {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(250, 40) };
        button.Pressed += () => {
            try {
                var choice = Read(mode);
                Toggle();
                Requested?.Invoke(choice);
            } catch (ArgumentException error) {
                _notice.Text = error.Message;
            }
        };
        return button;
    }

    public void Show(Record saves, Role role, Difficulty difficulty, GameLaunch play) {
        _saves = saves;
        _role.Selected = (int)role;
        _difficulty.Selected = (int)difficulty;
        _address.Text = play.Host;
        _port.Text = play.Port.ToString();
        _udp.ButtonPressed = play.Transport == RoomTransport.Datagram;
        ShowRecord();
    }

    private void ShowRecord() {
        if (_saves != null) {
            _record.Value = _saves.Best((Difficulty)_difficulty.Selected);
        }
    }

    public Choice Read(PlayMode mode) {
        if (!int.TryParse(_port.Text, out int port) || port is < 1 or > 65535) {
            throw new ArgumentException("Enter a port between 1 and 65535.");
        }
        if (mode != PlayMode.Local && !IPAddress.TryParse(_address.Text, out _)) {
            throw new ArgumentException("Enter an IPv4 address such as 127.0.0.1.");
        }
        return new Choice(
            mode,
            (Role)_role.Selected,
            (Difficulty)_difficulty.Selected,
            (int)_record.Value,
            _address.Text,
            port,
            _udp.ButtonPressed ? RoomTransport.Datagram : RoomTransport.Tcp
        );
    }

    public void Toggle() {
        _veil.Visible = !Open;
        if (!Open) {
            GetViewport()?.GuiReleaseFocus();
        }
    }

    public void Error(string message) => _notice.Text = message;

    public void Status(string text) {
        if (Open) {
            _status.Text = text;
        }
    }
}
