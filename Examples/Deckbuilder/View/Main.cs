using Godot;
using Unified;

namespace Deckbuilder;

public partial class Main : Control {
    private static readonly Key[] Keys = [Key.A, Key.S, Key.D, Key.J, Key.K, Key.L];
    private const double DelaySeconds = 0.65;
    private readonly CardButton[] _cards = new CardButton[2 * Deck.HandSize];
    private readonly Play[] _plays = new Play[2];
    private Session<Play, Outcome> _session = null!;
    private readonly Button _resolve = new() { Position = new(485, 602), Size = new(310, 54) };
    private readonly CheckButton _delay = new() { Position = new(65, 607), Text = "Delay P2", ButtonPressed = true };
    private double _waiting;

    public override void _Ready() {
        for (int i = 0; i < _cards.Length; i++) {
            int index = i;
            var button = new CardButton {
                Position = new Vector2(60 + 608 * (i / Deck.HandSize) + 188 * (i % Deck.HandSize), 280),
                Size = new Vector2(168, 210),
                Flat = true,
                ShortcutKey = (char)Keys[i]
            };
            button.Pressed += () => Select(index);
            AddChild(button);
            _cards[i] = button;
        }
        AddChild(_delay);
        AddChild(_resolve);
        _resolve.AddThemeFontSizeOverride("font_size", 19);
        _resolve.Pressed += Resolve;
        var reset = new Button { Position = new(1070, 610), Size = new(145, 42), Text = "Restart   R" };
        reset.Pressed += Restart;
        AddChild(reset);
        Restart();
        if (OS.GetCmdlineUserArgs().Contains("--check")) {
            Check();
        }
    }

    public override void _ExitTree() => _session.Dispose();

    private void Restart() {
        _session?.Dispose();
        _session = Encounter.Start();
        _waiting = 0;
        Array.Clear(_plays);
        ShowTurn();
    }

    public override void _Input(InputEvent input) {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) {
            return;
        }
        if (key.Keycode == Key.R) {
            Restart();
        } else if (key.Keycode == Key.Enter) {
            Resolve();
        } else {
            int index = Array.IndexOf(Keys, key.Keycode);
            if (index < 0) {
                return;
            }
            Select(index);
        }
        GetViewport().SetInputAsHandled();
    }

    private void Select(int index) {
        if (_cards[index].Disabled) {
            return;
        }
        ref var choice = ref _plays[index / Deck.HandSize];
        int slot = index % Deck.HandSize + 1;
        var state = _session.Verified.Singleton<Encounter>();
        choice = choice.Slot == slot ? default : new Play(state.Round, slot);
        ShowTurn();
    }

    private void Resolve() {
        if (_resolve.Disabled) {
            return;
        }
        int tick = _session.Verified.Tick + 1;
        _session.Submit(tick, 0, _plays[0]);
        if (_delay.ButtonPressed) {
            _waiting = DelaySeconds;
        } else {
            _session.Submit(tick, 1, _plays[1]);
        }
        _session.Advance();
        if (_waiting == 0) {
            Array.Clear(_plays);
        }
        ShowTurn();
    }

    public override void _Process(double delta) {
        if (_waiting <= 0) {
            return;
        }
        _waiting = Math.Max(0, _waiting - delta);
        if (_waiting == 0) {
            _session.Submit(_session.Predicted.Tick, 1, _plays[1]);
            _session.Reconcile();
            Array.Clear(_plays);
            ShowTurn();
        }
    }

    private void ShowTurn() {
        var state = _session.Verified.Singleton<Encounter>();
        bool pending = _waiting > 0;
        _resolve.Disabled = pending || state.Finished;
        _delay.Disabled = pending;
        _resolve.Text = pending ? "Waiting for P2" : state.Finished ? "Encounter over" : "Resolve round    Enter";
        for (int i = 0; i < _cards.Length; i++) {
            var button = _cards[i];
            int slot = i % Deck.HandSize;
            button.Card = (i < Deck.HandSize ? state.Left : state.Right)[slot];
            button.Chosen = _plays[i / Deck.HandSize].Slot == slot + 1;
            button.Disabled = _resolve.Disabled;
            button.QueueRedraw();
        }
        QueueRedraw();
    }
}
