using Godot;

namespace Deckbuilder;

internal partial class CardButton : Button {
    private readonly StyleBoxFlat _panel = new();
    public Card Card;
    public char ShortcutKey;
    public bool Chosen;

    public override void _Draw() {
        var stats = Encounter.Stats(Card);
        Color ink = new(stats.Guard == 0 ? "ffae72" : stats.Strike == 0 ? "60e3c4" : "c2aaff");
        _panel.BgColor = new Color("1c2136").Lerp(ink, Chosen ? 0.19f : 0.04f);
        _panel.BorderColor = Chosen || IsHovered() ? ink : new Color("454e70");
        _panel.SetCornerRadiusAll(14);
        _panel.SetBorderWidthAll(Chosen ? 3 : 1);
        DrawStyleBox(_panel, new Rect2(Vector2.Zero, Size));

        void Line(string text, int y, int size, Color tint) {
            DrawString(ThemeDB.FallbackFont, new Vector2(0, y), text, HorizontalAlignment.Center, Size.X, size, tint);
        }

        DrawString(ThemeDB.FallbackFont, new Vector2(16, 29), ShortcutKey.ToString(), fontSize: 16, modulate: Colors.White);
        Line($"{stats.Cost} focus", 30, 16, ink);
        DrawCircle(new Vector2(84, 84), 36, ink.Darkened(0.7f));
        if (Card == Card.Ward) {
            DrawColoredPolygon([new(62, 65), new(106, 65), new(102, 94), new(84, 110), new(66, 94)], ink);
        } else {
            DrawColoredPolygon([new(94, 55), new(61, 89), new(80, 89), new(73, 113), new(107, 76), new(88, 76)], ink);
        }
        Line(Card.ToString(), 153, 25, Colors.White);
        Line($"{stats.Strike} strike    {stats.Guard} guard", 186, 16, ink);
    }
}
