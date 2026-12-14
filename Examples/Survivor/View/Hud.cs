using Godot;
using Unified;
using Unified.Godot;

namespace Survivor.View;

/// <summary>
/// Match status from the verified frame, so a wave or a death never flickers back. The local player's card and
/// level-up offers follow prediction. Banners play once, on confirmation.
/// </summary>
internal partial class Hud : CanvasLayer {
    private readonly Label _top = Text(24, 16, 22, "e8f0fe");
    private readonly Label _status = Text(24, 48, 15, "9df3d8");
    private readonly Label _roster = Text(24, 84, 15, "c9d6ea");
    private readonly Label _card = Text(24, 640, 20, "ffffff");
    private readonly Label _hint = Text(24, 676, 15, "afc9dd");
    private readonly Label _banner = Text(240, 150, 34, "fff4cf");
    private readonly VBoxContainer _levelUp = new() { Position = new Vector2(440, 430), Visible = false };
    private readonly Label _levelTitle = Text(0, 0, 20, "ffe066");
    private readonly Button[] _cards = [new(), new()];
    private readonly PanelContainer _over = new() { Position = new Vector2(390, 250), Visible = false };
    private readonly Label _overText = Text(0, 0, 24, "fff4cf");
    private double _bannerLeft;
    private MatchOver? _lastOver;
    private int _bestBefore;

    /// <summary>The card index pressed, 0 or 1.</summary>
    public event Action<int>? Picked;

    public readonly record struct Offered(Upgrade First, Upgrade Second, int Level);

    public override void _Ready() {
        Layer = 2;
        foreach (var label in new[] { _top, _status, _roster, _card, _hint }) {
            AddChild(label);
        }
        _banner.CustomMinimumSize = new Vector2(800, 0);
        _banner.HorizontalAlignment = HorizontalAlignment.Center;
        AddChild(_banner);
        _levelUp.AddChild(_levelTitle);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 16);
        for (int i = 0; i < _cards.Length; i++) {
            int card = i;
            _cards[i].CustomMinimumSize = new Vector2(190, 84);
            _cards[i].FocusMode = Control.FocusModeEnum.None;
            _cards[i].AddThemeFontSizeOverride("font_size", 18);
            _cards[i].Pressed += () => Picked?.Invoke(card);
            row.AddChild(_cards[i]);
        }
        _levelUp.AddChild(row);
        AddChild(_levelUp);
        _over.CustomMinimumSize = new Vector2(500, 170);
        _over.AddChild(_overText);
        _overText.HorizontalAlignment = HorizontalAlignment.Center;
        _overText.VerticalAlignment = VerticalAlignment.Center;
        AddChild(_over);
    }

    private static Label Text(int x, int y, int size, string color) {
        var label = new Label { Position = new Vector2(x, y) };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new Color(color));
        label.AddThemeColorOverride("font_shadow_color", new Color("101420"));
        label.AddThemeConstantOverride("shadow_offset_y", 2);
        return label;
    }

    public void Bind(GameHost<ArenaState, Controls> game) {
        _lastOver = null;
        _bannerLeft = 0;
        _banner.Text = "";
        _bestBefore = game.Verified.BestWave;
        game.Events<MatchStarted>().Confirmed += _ => Banner("Hold out!");
        game.Events<MatchOver>().Confirmed += over => _lastOver = over.Value;
        game.Events<PlayerJoined>().Confirmed += joined => Banner(joined.Value.Returning ? $"P{joined.Value.Player.Id} is back" : $"P{joined.Value.Player.Id} joined");
        game.Events<PlayerLeft>().Confirmed += left => Banner($"P{left.Value.Player.Id} left");
        game.Events<LeveledUp>().Confirmed += up => Banner($"P{up.Value.Player.Id} reached level {up.Value.Level}");
    }

    private void Banner(string text) {
        _banner.Text = text;
        _bannerLeft = 2;
    }

    /// <summary>The cards offered for the player's oldest pending level-up, as the predicted frame has them.</summary>
    public Offered? Offer(GameHost<ArenaState, Controls> game, PlayerRef player) {
        var frame = game.Frames(0).Predicted;
        ref readonly var arena = ref frame.State<ArenaState>();
        var characters = frame.Read(arena.Characters);
        if (player == default || !characters.Contains(player) || characters.Read(player).Pending <= 0) {
            return null;
        }
        int level = characters.Read(player).OldestPending;
        var (first, second) = Players.Offers(arena.Seed, player, level);
        return new Offered(first, second, level);
    }

    public static string Title(Upgrade upgrade) => upgrade switch {
        Upgrade.FireRate => "Fire rate",
        Upgrade.Damage => "Damage",
        _ => "Move speed"
    };

    public void Present(in ViewFrames frames, PlayerRef local, string status, bool seatless, double delta) {
        var verified = frames.Verified;
        ref readonly var arena = ref verified.State<ArenaState>();
        int tick = verified.Tick;
        int enemies = verified.Read(arena.Enemies).Count;
        _top.Text = arena.Phase switch {
            Phase.Lobby => $"LOBBY  ·  Leave the circle to start  ·  Record {arena.BestWave} waves",
            Phase.Match => $"WAVE {arena.Wave + 1}  ·  {Clock(tick - arena.MatchStart)}  ·  {enemies} enemies  ·  Record {arena.BestWave}",
            _ => $"MATCH OVER  ·  New match in {Clock(arena.OverHold.Remaining(tick))}"
        };
        _status.Text = status;
        var characters = verified.Read(arena.Characters);
        var roster = new System.Text.StringBuilder();
        for (int slot = 0; slot < verified.SlotCount; slot++) {
            var player = verified.PlayerAt(slot);
            if (player != default && characters.Contains(player)) {
                ref readonly var c = ref characters.Read(player);
                string state = c.Alive ? $"{c.Health} HP" : $"down {Clock(c.Respawn.Remaining(tick))}";
                roster.AppendLine($"P{player.Id}  {c.Role}  L{c.Level}  {state}");
            }
        }
        _roster.Text = roster.ToString();
        PresentLocal(frames, local, seatless);
        if (arena.Phase == Phase.Over && _lastOver is { } over) {
            _over.Visible = true;
            string record = over.BestWave > _bestBefore ? "New best!" : $"Record {over.BestWave} waves";
            _overText.Text = $"Survived {Clock(over.Ticks)}\nReached wave {over.Waves}\n{record}";
        } else if (_over.Visible) {
            _over.Visible = false;
            _bestBefore = arena.BestWave;
        }
        if (_bannerLeft > 0) {
            _bannerLeft -= delta;
            if (_bannerLeft <= 0) {
                _banner.Text = "";
            }
        }
    }

    private void PresentLocal(in ViewFrames frames, PlayerRef local, bool seatless) {
        var frame = frames.Predicted;
        ref readonly var arena = ref frame.State<ArenaState>();
        var characters = frame.Read(arena.Characters);
        _levelUp.Visible = false;
        if (local == default || !characters.Contains(local)) {
            _card.Text = "";
            _hint.Text = seatless ? "Esc  Menu  ·  choose a role and play" : "Watching";
            return;
        }
        ref readonly var me = ref characters.Read(local);
        _card.Text = $"P{local.Id}  {me.Role}  ·  Level {me.Level}  ·  {me.Health} HP  ·  XP {me.Xp}/{arena.Tuning.XpNext(me.Level)}";
        _hint.Text = "WASD  Move  ·  Space  Dash  ·  1 2  Level-up  ·  F3/F4  Couch player  ·  Esc  Menu";
        if (me.Pending > 0) {
            int level = me.OldestPending;
            var (first, second) = Players.Offers(arena.Seed, local, level);
            _levelTitle.Text = $"Level {level}  ·  {me.Pending} to pick";
            _cards[0].Text = $"1\n{Title(first)}";
            _cards[1].Text = $"2\n{Title(second)}";
            _levelUp.Visible = true;
        }
    }

    private static string Clock(int ticks) {
        int seconds = Math.Max(0, ticks) / Game.Hz;
        return $"{seconds / 60}:{seconds % 60:00}";
    }
}
