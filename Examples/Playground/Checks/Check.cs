using Godot;
using Unified;
using Unified.Godot;

namespace Playground;

public partial class Main {
    private void Check() {
        try {
            CheckBumpers();
            CheckSurfaces();
            CheckMarkers();
            CheckCourse();
            foreach (var scene in new[] { Scene.Stack, Scene.Gates }) {
                CheckReplay(scene);
            }
            CheckControls();
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckCourse() {
        Start(Scene.Course);
        _bot = true;
        using var clean = Simulation.Create(Scene.Course, level: _level);
        bool riding = false;
        int jumps = 0;
        bool parked = false;
        bool returned = false;
        for (int tick = 1; tick <= 250; tick++) {
            clean.Session.Submit(tick, 0, Course.Bot(tick));
            clean.Session.Advance();
            Step();
            Present();
            var frame = clean.Session.Verified;
            foreach (var entity in frame.Query().With<Runner>()) {
                var motion = frame.Read<Runner>(entity).Motion;
                parked |= motion.Mode == CharacterMode.Dormant;
                returned |= motion.Mode == CharacterMode.Active && motion.Teleports == 1;
                if (motion.Jumped) {
                    jumps++;
                }
                if (motion.Grounded && frame.TryRead<Piece>(motion.Ground, out var piece) && piece.Shape == Shape.Shuttle) {
                    riding = true;
                }
            }
            if (_game.VerifiedTick == tick) {
                CheckPoses(frame);
            }
        }
        if (!riding || !parked || !returned || jumps != 2 || _game.Verified.Hits != 1 || _game.ReplayedTicks != 3 * Delay) {
            throw new InvalidOperationException($"Course failed. Shuttle {riding}, jumps {jumps}, {_stats.Text}.");
        }
        GD.Print($"Course passed. {_stats.Text}");
    }

    private static void CheckMarkers() {
        var root = new Node3D();
        try {
            var trigger = new Marker3D { Name = "Trigger" };
            trigger.SetMeta("unified_door", new NodePath("../Door"));
            root.AddChild(trigger);
            var door = new Marker3D { Name = "Door" };
            door.SetMeta("unified_kind", "door");
            door.SetMeta("unified_half_extents", new Vector3(1, 2, 1));
            door.SetMeta("unified_open_offset", new Vector3(0, 4, 0));
            root.AddChild(door);
            var level = StaticLevel.Decode(LevelBaker.Bake(root).Encode());
            var link = level.Marker("Trigger").Get<MarkerLink>("door");
            var slab = level.Marker(link.Path);
            if (slab.Kind != "door" || slab.Get<System.Numerics.Vector3>("half_extents").Y != 2 ||
                slab.Get<System.Numerics.Vector3>("open_offset").Y != 4) {
                throw new InvalidOperationException("The level failed to preserve the trigger's sliding door.");
            }
            trigger.SetMeta("unified_door", new NodePath("../Missing"));
            try {
                LevelBaker.Bake(root);
                throw new InvalidOperationException("An unresolved marker link passed validation.");
            } catch (InvalidDataException error) when (error.Message.Contains("Trigger/door")) { }
        } finally {
            root.Free();
        }
    }

    private static void CheckSurfaces() {
        var root = new StaticBody3D { CollisionLayer = 2, CollisionMask = 7 };
        try {
            var ramp = new ConcavePolygonShape3D {
                Data = [Vector3.Zero, Vector3.Right, Vector3.Back, Vector3.Right, Vector3.Right + Vector3.Back, Vector3.Back]
            };
            root.AddChild(new CollisionShape3D { Name = "Ramp", Shape = ramp });
            var grid = new HeightMapShape3D { MapWidth = 2, MapDepth = 2, MapData = [0, 0, 0, 1] };
            root.AddChild(new CollisionShape3D { Name = "Grid", Position = new Vector3(3, 0, 0), Shape = grid });
            var corner = new ConvexPolygonShape3D { Points = [Vector3.Zero, Vector3.Up, Vector3.Right, Vector3.Back] };
            root.AddChild(new CollisionShape3D { Name = "Corner", Position = new Vector3(5, 0, 0), Shape = corner });
            var level = LevelBaker.Bake(root);
            if (level.Colliders[0] is not { Vertices.Length: 4, Indices.Length: 6, Category: 2, Mask: 7 }) {
                throw new InvalidOperationException("The level failed to weld the triangle surface or preserve filters.");
            }
            using var match = new Match<int, int, int>(
                1,
                game => {
                    var physics = game.Frame.EnablePhysics(System.Numerics.Vector3.Zero);
                    var entities = level.AddTo(game.Frame);
                    void CheckPoint(float x, float y, int index) {
                        if (!physics.Raycast(new(x, 2, 0.25f), new(0, -4, 0), out var hit, mask: 2) ||
                            hit.Entity != entities[index] || !Mathf.IsEqualApprox(hit.Point.Y, y)) {
                            throw new InvalidOperationException($"Unexpected surface on {level.Colliders[index].Path}.");
                        }
                    }
                    CheckPoint(0.25f, 0, 0);
                    CheckPoint(3.25f, 0.5f, 1);
                    CheckPoint(5.25f, 0.5f, 2);
                },
                _ => { }
            );
        } finally {
            root.Free();
        }
    }

    private void CheckBumpers() {
        var source = Bake();
        var baked = StaticLevel.Decode(source.Encode());
        var track = baked.Marker("Shuttle").Get<System.Collections.Immutable.ImmutableArray<System.Numerics.Vector3>>("Track");
        if (track.Length != 2 || track[0] != new System.Numerics.Vector3(-2, 0.4f, -0.65f) || track[1].Z != 0.65f) {
            throw new InvalidOperationException("The level failed to preserve the shuttle waypoints in level coordinates.");
        }
        var post = baked.Colliders[0];
        var rail = baked.Colliders[1];
        if (baked.ContentHash != source.ContentHash || post.Path != "Bank/Post" || post.Vertices.Length != 32 ||
            post.Position.Y != 0.8f || post.Restitution != 0.9f || post.Friction != 0.25f ||
            !Mathf.IsEqualApprox(rail.Size.X, 1) || rail.Rotation.Y >= 0 ||
            Simulation.Protocol(Scene.Stack, level: baked).Rules == Simulation.Protocol(Scene.Stack).Rules) {
            throw new InvalidOperationException("The level failed to preserve authored geometry, material or protocol identity.");
        }
        var mesh = baked.Navigation;
        if (mesh is not { TriangleCount: 4 } || mesh.Vertices.Length != 6 ||
            !mesh.TryLocate(new Fix3(-5, 0, 0), 0, out var from) || !mesh.TryLocate(new Fix3(5, 0, 0), 0, out var target)) {
            throw new InvalidOperationException("Missing navigation polygons.");
        }
        var route = new MeshRoutes(mesh);
        route.SetGoal(target);
        if (!route.Reachable(from.Triangle) || route.Advance(from, 20) != target) {
            throw new InvalidOperationException("Walkers could not cross the welded edge.");
        }
        var scene = GD.Load<PackedScene>("res://View/Bumpers.tscn").Instantiate<Node3D>();
        try {
            var orb = scene.GetNode<CollisionShape3D>("Bank/Orb");
            orb.Scale = new Vector3(1, 2, 1);
            try {
                LevelBaker.Bake(scene);
                throw new InvalidOperationException("An ellipsoid was silently baked as a sphere.");
            } catch (InvalidDataException error) when (error.Message.Contains("Bank/Orb")) { }
            orb.Disabled = true;
            if (LevelBaker.Bake(scene).Colliders.Length != 3) {
                throw new InvalidOperationException("Disabled geometry was baked.");
            }
        } finally {
            scene.Free();
        }
        var previous = _level;
        _level = baked;
        CheckReplay(Scene.Stack);
        _level = previous;
        GD.Print($"Playground level {baked.ContentHash:x16} passed.");
    }

    private void Press(Key key) {
        using var input = new InputEventKey { Keycode = key, Pressed = true };
        _UnhandledKeyInput(input);
    }

    private void CheckControls() {
        Press(Key.Key2);
        Press(Key.P);
        Press(Key.Space);
        _PhysicsProcess(0);
        if (_game.PredictedTick != 0) {
            throw new InvalidOperationException("The paused session advanced.");
        }

        Press(Key.Period);
        Press(Key.Space);
        Press(Key.Period);
        if (_game.PredictedTick != 2 || _game.VerifiedTick != 0 || _launch) {
            throw new InvalidOperationException("Single stepping should queue one shot per tick.");
        }
        Press(Key.L);
        Press(Key.Period);
        using var clean = Simulation.Create(Scene.Gates, level: _level);
        for (int tick = 1; tick <= 3; tick++) {
            clean.Session.Submit(tick, 0, new Shot(tick <= 2));
            clean.Session.Advance();
        }
        if (_game.ReplayedTicks != 2 || _game.VerifiedTick != 3 || _launch) {
            throw new InvalidOperationException("Disabling delay should deliver both shots in one correction.");
        }
        CheckPoses(clean.Session.Verified);

        Press(Key.L);
        Press(Key.Space);
        Press(Key.Period);
        Press(Key.R);
        _PhysicsProcess(0);
        if (_game.VerifiedTick != 1 || _game.Verified.Hits != 0 || _launch || !_delay) {
            throw new InvalidOperationException("Restart must clear pending shots and resume with the chosen delay.");
        }
        GD.Print("Playground controls passed. Pause, step, delay and restart agree.");
    }

    private void CheckPoses(ReadOnlyFrame expected) {
        var verified = _game.Frames(0).Verified;
        if (_views.Count + (_level?.Colliders.Length ?? 0) != expected.Count || verified.Count != expected.Count) {
            throw new InvalidOperationException($"Missing pieces in {_scene}.");
        }
        if (StateHash.Match(verified) != StateHash.Match(expected)) {
            throw new InvalidOperationException($"{_scene} diverged at tick {expected.Tick}.");
        }
        foreach (var entity in _views.Keys) {
            if (verified.Read<BodyState>(entity) != expected.Read<BodyState>(entity) ||
                verified.Read<Piece>(entity) != expected.Read<Piece>(entity)) {
                throw new InvalidOperationException($"{_scene} diverged at tick {expected.Tick} on {entity}.");
            }
        }
    }

    private void CheckReplay(Scene scene) {
        Start(scene);
        using var clean = Simulation.Create(scene, level: _level);
        var expected = new List<TickEvent<Hit>>();
        var confirmed = new List<TickEvent<Hit>>();
        clean.Session.Confirmed += expected.Add;
        _game.Confirmed += confirmed.Add;

        for (int tick = 1; tick <= 140; tick++) {
            _launch = tick is 15 or 80;
            clean.Session.Submit(tick, 0, new Shot(_launch));
            clean.Session.Advance();
            Step();
            Present();

            if (_game.VerifiedTick < tick) {
                int checkpoint = tick < 80 ? 14 : 79;
                if (_game.VerifiedTick != checkpoint || tick > checkpoint + Delay) {
                    throw new InvalidOperationException($"Unexpected checkpoint at tick {tick}.");
                }
                continue;
            }
            CheckPoses(clean.Session.Verified);
        }
        if (_game.ReplayedTicks != 2 * Delay || _game.Verified.Hits == 0 || !confirmed.SequenceEqual(expected)) {
            throw new InvalidOperationException($"{scene} failed to reconcile hits.");
        }
        GD.Print($"{scene} passed. {_stats.Text}");
    }
}
