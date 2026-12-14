using System.Net;
using System.Net.Sockets;
using Godot;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

internal partial class RoomPanel : CanvasLayer {
    private readonly ColorRect _veil = new() { Color = new Color("030B17BB"), Size = new(1280, 720), Visible = false };
    private readonly Label _status = Text("", "9DF3D8", 17);
    private readonly Label _notice = Text("", "FBC977", 15);
    private readonly LineEdit _address = new() { Name = "Address", MaxLength = 15, CustomMinimumSize = new(224, 44) };
    private readonly LineEdit _port = new() { Name = "Port", MaxLength = 5, CustomMinimumSize = new(94, 44) };
    private readonly CheckButton _udp = new() { Name = "Udp", Text = "UDP" };
    private readonly Button _retry = ActionButton("Reconnect");
    private readonly Button _host = ActionButton("Host", true);
    public bool Open => _veil.Visible;
    public event Action<PlayMode>? Requested;
    public event Action? Retry;
    public event Action? Toggled;

    public override void _Ready() {
        Layer = 110;
        var rooms = ActionButton("Rooms");
        rooms.Text = "F2    Room";
        rooms.Position = new(1096, 647);
        rooms.Size = new(150, 42);
        rooms.FocusMode = Control.FocusModeEnum.None;
        rooms.Pressed += Toggle;
        AddChild(rooms);
        AddChild(_veil);

        var center = new CenterContainer { Size = _veil.Size };
        _veil.AddChild(center);
        var card = new PanelContainer { CustomMinimumSize = new(566, 418) };
        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat {
            BgColor = new("101F33"),
            BorderColor = new("6DF5CE"),
            BorderWidthTop = 3,
            CornerRadiusBottomLeft = 14,
            CornerRadiusBottomRight = 14,
            ContentMarginLeft = 30,
            ContentMarginRight = 30,
            ContentMarginTop = 24,
            ContentMarginBottom = 24
        });
        center.AddChild(card);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 13);
        card.AddChild(body);
        var close = ActionButton("Close");
        close.Text = "Esc   Close";
        close.Pressed += Toggle;
        body.AddChild(Row(Text("B E A C O N     /     ROOM", "EFF7FF", 21), close));
        body.AddChild(_status);
        body.AddChild(new HSeparator());
        var fields = new GridContainer { Columns = 3 };
        fields.AddThemeConstantOverride("h_separation", 12);
        fields.AddChild(Text("Host IPv4 address", "A6BAD6"));
        fields.AddChild(Text("Port", "A6BAD6"));
        fields.AddChild(Text("Transport", "A6BAD6"));
        _address.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        fields.AddChild(_address);
        fields.AddChild(_port);
        fields.AddChild(_udp);
        body.AddChild(fields);
        var join = ActionButton("Join", true);
        var watch = ActionButton("Watch");
        _host.Pressed += () => Requested?.Invoke(PlayMode.Listen);
        join.Pressed += () => Requested?.Invoke(PlayMode.Online);
        watch.Pressed += () => Requested?.Invoke(PlayMode.Watch);
        body.AddChild(Row(_host, join, watch));
        const string help = "Use 127.0.0.1 on this PC or the host’s private LAN address.\n" +
            "Match the UDP setting. Only play on a trusted network.";
        body.AddChild(Text(help, "ADBDD6"));
        body.AddChild(_notice);
        var solo = ActionButton("Solo");
        solo.Text = "Start solo";
        solo.Pressed += () => Requested?.Invoke(PlayMode.Local);
        _retry.Pressed += () => Retry?.Invoke();
        body.AddChild(Row(solo, _retry));
    }

    private static HBoxContainer Row(params Control[] items) {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        foreach (var item in items) {
            item.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            row.AddChild(item);
        }
        return row;
    }

    private static Label Text(string text, string tint, int size = 15) {
        var label = new Label { Text = text, Modulate = new Color(tint) };
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    private static Button ActionButton(string name, bool primary = false) {
        var button = new Button { Name = name, Text = name, CustomMinimumSize = new(0, 39) };
        button.AddThemeFontSizeOverride("font_size", 16);
        foreach (string state in new[] { "normal", "hover", "pressed" }) {
            string color = primary ? state == "normal" ? "68E4BF" : "9FF8DA" : state == "normal" ? "2B435F" : "416184";
            var style = new StyleBoxFlat { BgColor = new Color(color) };
            style.SetCornerRadiusAll(7);
            button.AddThemeStyleboxOverride(state, style);
        }
        if (primary) {
            foreach (string key in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color" }) {
                button.AddThemeColorOverride(key, new Color("0A2532"));
            }
        }
        return button;
    }

    public void SetEndpoint(GameLaunch play) {
        _address.Text = IPAddress.TryParse(play.Host, out var address) && address.AddressFamily == AddressFamily.InterNetwork
            ? address.ToString() : "127.0.0.1";
        _port.Text = play.Port.ToString();
        _udp.ButtonPressed = play.Transport == RoomTransport.Datagram;
    }

    public GameLaunch Read(PlayMode mode) {
        if (mode == PlayMode.Local) {
            return new(mode, "127.0.0.1", Network.Port);
        }
        if (!int.TryParse(_port.Text, out int port) || port is < 1 or > 65535) {
            throw new ArgumentException("Enter a port between 1 and 65535.");
        }
        if (!IPAddress.TryParse(_address.Text, out var ip) || ip.ToString() != _address.Text ||
            ip.GetAddressBytes() is not ([127, _, _, _] or [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _])) {
            throw new ArgumentException("Enter 127.0.0.1 or a private LAN IPv4 address.");
        }
        return new(mode, ip.ToString(), port, _udp.ButtonPressed ? RoomTransport.Datagram : RoomTransport.Tcp);
    }

    public void Toggle() {
        _veil.Visible = !Open;
        _notice.Text = "Starting a new match leaves the current one.";
        Toggled?.Invoke();
        if (Open) {
            _address.GrabFocus();
        } else {
            GetViewport().GuiReleaseFocus();
        }
    }

    public void Error(string message) => _notice.Text = message;

    public void Status(string text, bool disconnected, bool rematch) {
        _status.Text = text;
        _retry.Disabled = !disconnected;
        _host.Text = rematch ? "Host again" : "Host";
    }
}
