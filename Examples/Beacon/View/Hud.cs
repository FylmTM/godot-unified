using Godot;
using Unified;
using Unified.Godot;

namespace Beacon.View;

internal partial class Hud : CanvasLayer {
    private readonly Label _title = Text(34, 24, 21, "A5FFE2");
    private readonly Label _beacon = Text(34, 56, 16, "E8F0FE");
    private readonly Label _time = Text(1030, 25, 21, "FFE2A3");
    private readonly Label _count = Text(1030, 57, 16, "E8F0FE");
    private readonly Label _action = Text(34, 650, 18, "FFFFFF");
    private readonly Label _help = Text(34, 680, 15, "AFC9DD");
    private readonly Label _notice = Text(34, 619, 17, "A5FFE2");
    private ulong _noticeUntil;
    private readonly Label _banner = Text(340, 302, 34, "FFF4CF");

    public override void _Ready() {
        AddChild(_title);
        AddChild(_beacon);
        AddChild(_time);
        AddChild(_count);
        AddChild(_action);
        AddChild(_help);
        AddChild(_banner);
        AddChild(_notice);
        _banner.CustomMinimumSize = new Vector2(600, 0);
        _banner.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private static Label Text(int x, int y, int size, string color) {
        var label = new Label { Position = new Vector2(x, y) };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new Color(color));
        label.AddThemeColorOverride("font_shadow_color", new Color("101420"));
        label.AddThemeConstantOverride("shadow_offset_y", 2);
        return label;
    }

    private (int Integrity, int Seconds, int Defeated, bool Finished, string? Status)? _last;
    private (PlayerRef Player, int Dash, int Pulse)? _cooldowns;

    public void Notify(string message) {
        _notice.Text = message;
        _noticeUntil = Time.GetTicksMsec() + 5000;
    }

    public void Reset() {
        _notice.Text = "";
        _last = null;
        _cooldowns = null;
        _action.Text = "";
    }

    public void Present(in ViewFrames views, PlayerRef local, Rules rules, PlayMode mode, string? status) {
        if (_noticeUntil != 0 && Time.GetTicksMsec() > _noticeUntil) {
            _notice.Text = "";
            _noticeUntil = 0;
        }
        bool online = mode is PlayMode.Listen or PlayMode.Online or PlayMode.Watch;
        bool replay = mode == PlayMode.Replay;
        ref readonly var state = ref views.Verified.State<BattleState>();
        var players = views.Predicted.Read(views.Predicted.State<BattleState>().Heroes);
        if (_last == null) {
            string title = mode switch {
                PlayMode.Listen => "HOST",
                PlayMode.Online => "CO-OP",
                PlayMode.Watch => "SPECTATING",
                PlayMode.Replay => "REPLAY",
                _ => "SOLO"
            };
            _title.Text = "B E A C O N     /     " + title;
            _help.Text = replay ? "P   Pause      Left   Back 1 s      ,   Back 1 tick      .   Step      R   Replay"
                : "WASD   Move      SPACE   Dash      E   Pulse      Auto-fire in range";
            if (!online && !replay) {
                _help.Text += "      R   Restart      P   Pause      .   Step";
            } else if (mode == PlayMode.Watch) {
                _help.Text = "Watching the verified game";
            }
#if DEBUG
            _help.Text += "      F1   Inspect";
            if (mode == PlayMode.Local) {
                _help.Text += "      F3   Save replay      F4   Review";
            }
#endif
        }
        int seconds = (rules.Duration - views.Verified.Tick + Battle.Hz - 1) / Battle.Hz;
        var score = (state.Integrity, seconds, state.Defeated, state.FinishedAt > 0, status);
        if (_last != score) {
            _last = score;
            _beacon.Text = $"Integrity    {state.Integrity} / {rules.Integrity}";
            _time.Text = $"Hold for   {seconds} s";
            _count.Text = $"Wisps shattered    {state.Defeated}";
            _banner.AddThemeFontSizeOverride("font_size", status == null ? 34 : 21);
            _banner.Text = status ?? (state.FinishedAt > 0 ? state.Integrity > 0 ? "Beacon defended" : "Beacon lost" : "");
        }
        foreach (var id in players) {
            ref readonly var hero = ref players.Read(id);
            var cooldowns = (hero.Player, Dash: Tenths(hero.Recovery), Pulse: Tenths(hero.Pulse));
            if (hero.Player == local && _cooldowns != cooldowns) {
                _cooldowns = cooldowns;
                string name = id.Index == 0 ? "MAGE" : "ROGUE";
                _action.Text = $"{name}       Dash  {ReadyIn(cooldowns.Dash)}       Pulse  {ReadyIn(cooldowns.Pulse)}";
            }
        }
    }

    private static int Tenths(int ticks) => (ticks * 10 + Battle.Hz - 1) / Battle.Hz;
    private static string ReadyIn(int tenths) => tenths == 0 ? "ready" : $"{tenths / 10.0:F1}s";
}
