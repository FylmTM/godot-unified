using Godot;

namespace Minimal;

// Visuals use Godot primitives so the game can start without an asset import.
internal static class Arena {
    public static readonly Color Mint = new("53f3db");
    public static readonly Color Coral = new("ff806b");
    public static readonly Color Gold = new("ffd25e");

    public static void Build(Node3D world) {
        Box(world, new(16.2f, 0.6f, 8.8f), new(0, -0.46f, 0), new("162143"));
        Box(world, new(16.1f, 0.12f, 8.7f), new(0, -0.17f, 0), new("6679c5"));
        Box(world, new(16, 0.2f, 8.6f), new(0, -0.1f, 0), new("34446a"));
        for (int i = -4; i <= 4; i++) {
            Box(world, new(0.04f, 0.01f, 0.45f), new(0, 0, i * 0.95f), new("7183af"));
        }

        foreach (int side in new[] { -1, 1 }) {
            var color = side < 0 ? Mint : Coral;
            Box(world, new(0.1f, 0.1f, 8.6f), new(side * 7.95f, 0, 0), color);
            Box(world, new(7.9f, 0.1f, 0.1f), new(3.95f, 0, side * 4.25f), Coral);
            Box(world, new(7.9f, 0.1f, 0.1f), new(-3.95f, 0, side * 4.25f), Mint);
        }
    }

    public static Vector3 World(Position position) => new(position.X / 100f, 0, position.Z / 100f);

    public static void BuildPilot(Node3D pilot, Color color) {
        Part(pilot, new SphereMesh(), new(0, 0.56f, 0), color);
        Part(pilot, new SphereMesh(), new(0, 0.73f, 0.27f), new("121831")).Scale = new(0.84f, 0.62f, 0.61f);
        foreach (int side in new[] { -1, 1 }) {
            Part(pilot, new SphereMesh(), new(side * 0.14f, 0.86f, 0.49f), Colors.White).Scale = new(0.16f, 0.23f, 0.16f);
        }
        Ring(pilot, color);
    }

    public static Node3D Crystal(Node3D world) {
        var crystal = new Node3D();
        world.AddChild(crystal);
        var top = new CylinderMesh { TopRadius = 0, BottomRadius = 0.38f, Height = 0.55f, RadialSegments = 5 };
        var bottom = new CylinderMesh { BottomRadius = 0, TopRadius = 0.38f, Height = 0.55f, RadialSegments = 5 };
        Part(crystal, top, new(0, 0.275f, 0), Gold);
        Part(crystal, bottom, new(0, -0.275f, 0), new("ffa236"));
        return crystal;
    }

    public static MeshInstance3D Ring(Node3D parent, Color color) {
        var mesh = new TorusMesh { OuterRadius = 0.61f, InnerRadius = 0.55f, Rings = 32, RingSegments = 6 };
        return Part(parent, mesh, new(0, 0.05f, 0), color);
    }

    private static void Box(Node3D parent, Vector3 size, Vector3 center, Color color) {
        Part(parent, new BoxMesh { Size = size }, center, color);
    }

    private static MeshInstance3D Part(Node3D parent, Mesh mesh, Vector3 center, Color color) {
        var part = new MeshInstance3D {
            Mesh = mesh,
            Position = center,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = color }
        };
        parent.AddChild(part);
        return part;
    }
}
