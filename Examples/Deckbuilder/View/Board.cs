using Godot;

namespace Deckbuilder;

public partial class Main {
    public override void _Draw() {
        var state = _match.Verified;
        var gold = new Color("ffd889");
        var quiet = new Color("acb8d5");
        var mint = new Color("60e3c4");
        var coral = new Color("ff917c");

        void Line(string text, int x, int y, int width, int size, Color color) {
            DrawString(ThemeDB.FallbackFont, new Vector2(x, y), text, HorizontalAlignment.Center, width, size, color);
        }

        void Life(string name, int x, int value, int maximum, Color color) {
            Line($"{name}     {value} / {maximum}", x, 111, 360, 24, color);
            DrawRect(new Rect2(x, 132, 360, 8), new Color("313952"));
            DrawRect(new Rect2(x, 132, 360f * value / maximum, 8), color);
        }

        Line("EMBERWATCH", 0, 52, 1280, 30, gold);
        bool pending = _waiting > 0;
        var live = pending ? _match.Predicted : state;
        Life("KEEP", 60, live.Keep, Encounter.MaxKeep, mint);
        Life("FROST", 852, live.Frost, Encounter.MaxFrost, coral);
        Line($"ROUND   {state.Round - (state.Finished ? 1 : 0):00}", 440, 104, 400, 21, Colors.White);
        string progress = $"Verified rounds   {_match.Session.Verified.Tick}      /      Replayed   {_match.Session.ReplayedTicks}";
        Line($"{progress}      /      F5 Save      F9 Load      {_saveStatus}", 0, 697, 1280, 16, quiet);
        if (state.Finished) {
            Line(state.Frost == 0 ? "Victory! The keep stands." : "The frost took the keep.", 0, 204, 1280, 26, gold);
            return;
        }

        Line($"Incoming damage   {state.Incoming}", 440, 140, 400, 18, coral);
        // Resolve a value copy for the preview. Neither player's actual hand changes here.
        var copy = state;
        var preview = copy.Resolve(_plays[0], _plays[1]);
        int first = state.LeftFirst ? 1 : 2;
        Line($"Shared focus left   {preview.Focus} / {Encounter.Focus}    ·    P{first} spends first", 0, 196, 1280, 19, quiet);

        void Hand(int x, int player, ActionResult result, Card next) {
            var message = result switch {
                ActionResult.Played => "Ready",
                ActionResult.OutOfFocus => "Low focus · pass",
                _ => "Pass"
            };
            var color = result == ActionResult.OutOfFocus ? coral : quiet;
            Line($"PLAYER {player}     /     {message}     /     Next draw   {next}", x, 251, 544, 18, color);
        }
        Hand(60, 1, preview.Left, state.Left.Next);
        Hand(668, 2, preview.Right, state.Right.Next);
        string summary = pending ? "Predicted health above while P2's card is in transit" :
            $"Preview      {preview.Strike} strike      {preview.Guard} guard      {preview.Lost} damage taken";
        Line(summary, 0, 546, 1280, 22, gold);
        Line("Select one card per player. Select again to pass. Defeat the frost before it strikes back.", 0, 580, 1280, 17, quiet);
    }
}
