using Godot;

namespace Drift;

// Only the view needs trigonometry. Gameplay has a distance down the road and a signed lane offset.
public partial class Track : Node2D {
    private const float Radius = 186;
    private static readonly Vector2 West = new(340, 344);
    private static readonly Vector2 East = new(940, 344);

    internal static (Vector2 Point, float Angle) Pose(float distance, float lane) {
        float along = Mathf.PosMod(distance + Race.Straight / 2, Race.Length);
        float radius = Radius - lane;
        float offset = along % Race.Straight;
        float arc = offset * Mathf.Pi / Race.Straight;
        return (int)(along / Race.Straight) switch {
            0 => (West + new Vector2(offset, -radius), 0),
            1 => (East + Vector2.Up.Rotated(arc) * radius, arc),
            2 => (East + new Vector2(-offset, radius), Mathf.Pi),
            _ => (West + Vector2.Down.Rotated(arc) * radius, Mathf.Pi + arc)
        };
    }

    private void Oval(float width, string color) {
        var ink = new Color(color);
        float radius = Radius + width;
        DrawRect(new Rect2(West.X, West.Y - radius, Race.Straight, 2 * radius), ink);
        DrawCircle(West, radius, ink);
        DrawCircle(East, radius, ink);
    }

    public override void _Draw() {
        DrawRect(new(0, 0, 1280, 720), new("0B1020"));
        for (int x = -720; x < 1280; x += 32) {
            DrawLine(new(x, 0), new(x + 720, 720), new("121831"));
        }
        Oval(101, "080B19");
        Oval(96, "183747");
        Oval(93, "39758A");
        Oval(91, "8BF6ED");
        Oval(89, "101829");
        Oval(85, "FE576B");
        Oval(79, "FFFFFF");
        Oval(77, "252A40");
        Oval(53, "2A3049");
        Oval(23, "2D344F");
        Oval(-23, "2A3049");
        Oval(-53, "252A40");
        Oval(-77, "FFFFFF");
        Oval(-79, "FE576B");
        Oval(-85, "101829");
        Oval(-89, "FFAB72");
        Oval(-91, "622D4D");
        Oval(-94, "151435");

        for (int distance = 0; distance < Race.Length; distance += 30) {
            for (int side = -1; side <= 1; side += 2) {
                Stroke(distance, 15, side * 82, "FFE5CF", 6);
                Stroke(distance, 12, side * 25, "52617F", 2);
            }
            if (Race.InBend(distance) && distance % 90 == 0) {
                var (point, angle) = Pose(distance, 93);
                DrawSetTransform(point, angle, Vector2.One);
                Arrow(0, "FFBD86");
                DrawSetTransform(Vector2.Zero);
            }
        }
        DrawSetTransform(Vector2.Zero);
        for (int row = 0; row < 20; row++) {
            for (int col = 0; col < 3; col++) {
                DrawRect(new(630 + col * 8, 78 + row * 8, 8, 8), new((row + col) % 2 == 0 ? "ECF5FB" : "13182C"));
            }
        }
        Ramp(Race.Pad, Race.PadLane);
        Ramp(Race.Pad + Race.Half, -Race.PadLane);
        Sunset();
    }

    private void Stroke(int at, int length, int lane, string color, float width) =>
        DrawLine(Pose(at, lane).Point, Pose(at + length, lane).Point, new Color(color), width, true);

    private void Arrow(float x, string color) {
        Vector2[] chevron = [new(x - 5, -9), new(x + 3, 0), new(x - 5, 9)];
        DrawPolyline(chevron, new(color), 4, true);
    }

    private void Ramp(int at, int lane) {
        var (point, angle) = Pose(at, lane);
        DrawSetTransform(point, angle, Vector2.One);
        DrawRect(new(-34, -Race.PadWidth / 2, 68, Race.PadWidth), new("125566"));
        for (int i = -2; i <= 2; i++) {
            Arrow(i * 12, i < 0 ? "40BDCD" : "A4FFE7");
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void Sunset() {
        // The entire infield is retained on this canvas, independent of the cars' redraws.
        for (int i = 1; i < 56; i++) {
            DrawCircle(new(315 + i * 31 % 596, 260 + i * 73 % 160), i % 4 == 0 ? 1.5f : 0.7f, new("9493C6"));
        }
        var sun = new Vector2(414, 340);
        for (int y = -71; y <= 71; y++) {
            if (y > 8 && y % 9 < 3) {
                continue;
            }
            float half = Mathf.Sqrt(71 * 71 - y * y);
            var tint = new Color("FFE290").Lerp(new Color("FC356D"), (y + 71) / 142f);
            DrawLine(sun + new Vector2(-half, y), sun + new Vector2(half, y), tint, 1.2f);
        }
        Vector2[] ridge = [
            new(278, 389), new(331, 337), new(380, 382), new(408, 361), new(441, 383), new(489, 340),
            new(536, 397), new(536, 420), new(319, 420)
        ];
        DrawColoredPolygon(ridge, new("382450"));
        Vector2[] near = [
            new(296, 399), new(338, 377), new(362, 394), new(395, 376), new(433, 410),
            new(468, 389), new(487, 400), new(511, 377), new(546, 415), new(546, 429), new(336, 429)
        ];
        DrawColoredPolygon(near, new("151435"));
        for (int y = 400; y < 426; y += 6) {
            DrawLine(new(359 + (y % 7) * 5, y), new(466 - y % 11 * 3, y), new("F46683"), 2);
        }
    }
}
