using System.Diagnostics;
using System.Numerics;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

// A crate yard: terrain, a convex ramp, stacked crates, a welded pair, a hinge and a sensor.
// A snapshot taken mid-match continues in a fresh session, and in another process, exactly as the original.
internal static class SnapshotChecks {
    private readonly record struct Shove(byte Lane) : IGameInput<Shove> {
        public static int Size => 1;
        public void Encode(Span<byte> destination) => destination[0] = Lane;
        public static Shove Decode(ReadOnlySpan<byte> source) => new(source[0]);
    }

    private readonly record struct Crate(BodyState Pose, int Touches);
    private readonly record struct Gate(Joint Hinge);

    private static readonly Protocol<Shove> Rules = new("Physics yard", "1", 60, 2, StateHash.Match);
    private const int Saved = 180;
    private const int Continued = 240;

    private static Session<Shove> Start() => new(
        2,
        frame => {
            var world = frame.EnablePhysics(new Vector3(0, -9.81f, 0));
            ReadOnlySpan<Vector3> ground = [new(-20, 0, -20), new(-20, 0, 20), new(20, 0, 20), new(20, 0, -20)];
            world.Add(frame.Create(), new Terrain(ground, [0, 1, 2, 0, 2, 3]));
            ReadOnlySpan<Vector3> ramp = [new(4, 0, -2), new(4, 0, 2), new(8, 0, -2), new(8, 0, 2), new(8, 1.5f, -2), new(8, 1.5f, 2)];
            world.Add(frame.Create(), Terrain.Convex(ramp));
            world.Add(frame.Create(), Body.Box(new Vector3(-6, 1, 0), new Vector3(1, 1, 3), Motion.Static) with { IsSensor = true });
            for (int i = 0; i < 6; i++) {
                var crate = frame.Create();
                world.Add(crate, Body.Box(new Vector3(i % 2, 0.5f + i, 0), new Vector3(0.45f)));
                frame.Add(crate, new Crate(world.Read(crate), 0));
            }
            var post = frame.Create();
            world.Add(post, Body.Box(new Vector3(0, 1, 5), new Vector3(0.2f, 1, 0.2f), Motion.Static));
            var door = frame.Create();
            world.Add(door, Body.Box(new Vector3(1, 1, 5), new Vector3(0.8f, 0.9f, 0.1f)));
            frame.Add(door, new Gate(world.Hinge(post, door, new Vector3(0.2f, 1, 5), Vector3.UnitY)));
            var left = frame.Create();
            var right = frame.Create();
            world.Add(left, Body.Sphere(new Vector3(-3, 3, 0), 0.4f));
            world.Add(right, Body.Sphere(new Vector3(-2.2f, 3, 0), 0.4f));
            world.Weld(left, right);
        },
        frame => {
            var world = frame.Physics();
            for (int slot = 0; slot < frame.SlotCount; slot++) {
                int lane = frame.Input(slot).Lane;
                foreach (var crate in frame.Query().With<Crate>()) {
                    if (lane != 0 && crate.Index % 4 == lane % 4) {
                        world.ApplyImpulse(crate, new Vector3(slot == 0 ? 0.6f : -0.6f, 0.4f, 0.2f * lane));
                    }
                }
            }
            world.Step(1f / Rules.TickRate);
            foreach (var crate in frame.Query().With<Crate>()) {
                ref var stored = ref frame.Edit<Crate>(crate);
                stored = stored with { Pose = world.Read(crate) };
            }
            foreach (var contact in world.Events) {
                if (contact.Phase == ContactPhase.Enter && frame.Has<Crate>(contact.A)) {
                    frame.Edit<Crate>(contact.A) = frame.Read<Crate>(contact.A) with { Touches = frame.Read<Crate>(contact.A).Touches + 1 };
                }
            }
            if (frame.Tick == 120) {
                // Remove a crate so the snapshot carries a free entity slot.
                foreach (var crate in frame.Query().With<Crate>()) {
                    frame.Destroy(crate);
                    break;
                }
            }
        },
        predict: static _ => default
    );

    private static Shove Input(int tick, int slot) => new((byte)((tick * 7 + slot * 3) % 11 < 3 ? (tick + slot) % 5 : 0));

    private static void Play(Session<Shove> session, int from, int to, List<ulong>? digests = null) {
        for (int tick = from; tick <= to; tick++) {
            session.Submit(tick, 0, Input(tick, 0));
            session.Submit(tick, 1, Input(tick, 1));
            Check(session.Advance());
            session.Reconcile();
            digests?.Add(StateHash.Match(session.Verified));
        }
    }

    public static void Run() {
        Warps();
        DisabledVelocity();
        using var original = Start();
        Play(original, 1, Saved);
        using var saved = new MemoryStream();
        Snapshot.Save(saved, original, Rules);
        var expected = new List<ulong>();
        Play(original, Saved + 1, Continued, expected);

        using var loaded = Start();
        saved.Position = 0;
        Snapshot.Load(saved, loaded, Rules);
        Check(loaded.Verified.Tick == Saved);
        var actual = new List<ulong>();
        Play(loaded, Saved + 1, Continued, actual);
        Check(actual.SequenceEqual(expected));

        // Damaged bytes are refused before they reach the solver, and the joiner's process survives.
        var bytes = saved.ToArray();
        var random = new Random(7);
        for (int trial = 0; trial < 40; trial++) {
            var damaged = (byte[])bytes.Clone();
            for (int flips = 1 + trial % 3; flips > 0; flips--) {
                int bit = random.Next(16 * 8, damaged.Length * 8);
                damaged[bit / 8] ^= (byte)(1 << (bit % 8));
            }
            using var target = Start();
            Throws<InvalidDataException>(() => Snapshot.Load(new MemoryStream(damaged), target, Rules));
        }

        // A fresh process has its own solver allocations.
        string file = Path.Combine(Path.GetTempPath(), $"unified-yard-{Environment.ProcessId}.snapshot");
        try {
            File.WriteAllBytes(file, saved.ToArray());
            var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") {
                // Started as `dotnet Physics.dll` rather than through the app host.
                start.ArgumentList.Add(typeof(SnapshotChecks).Assembly.Location);
            }
            start.ArgumentList.Add("--continue-snapshot");
            start.ArgumentList.Add(file);
            using var child = Process.Start(start)!;
            string output = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            Check(child.ExitCode == 0 && output.Trim() == $"{expected[^1]:x16}", output);
        } finally {
            File.Delete(file);
        }
        Console.WriteLine($"Physics snapshot passed. {saved.Length} bytes continue in a fresh session and process, digest {expected[^1]:x16}.");
    }

    // A respawn that sets velocity before enabling its body learns why it failed.
    private static void DisabledVelocity() {
        string? message = null;
        using var session = new Session<int>(1, frame => {
            var world = frame.EnablePhysics(Vector3.Zero);
            var ball = frame.Create();
            world.Add(ball, Body.Sphere(Vector3.Zero, 0.5f));
            world.SetEnabled(ball, false);
            try {
                world.SetVelocity(ball, Vector3.UnitX);
            } catch (InvalidOperationException error) {
                message = error.Message;
            }
        }, _ => { });
        Check(message?.Contains("SetEnabled(entity, true)") == true, message ?? "SetVelocity on a disabled body succeeded");
    }

    // A respawn teleports. The view snaps when the placement tick changes, including when a correction undoes it.
    private static void Warps() {
        Entity ball = default;
        using var session = new Session<int>(
            1,
            frame => {
                var world = frame.EnablePhysics(Vector3.Zero);
                ball = frame.Create();
                world.Add(ball, Body.Sphere(Vector3.Zero, 0.5f));
                frame.Add(ball, world.Read(ball));
            },
            frame => {
                var world = frame.Physics();
                if (frame.Input(0) == 1) {
                    world.SetPose(ball, new Vector3(0, 10, 0), Quaternion.Identity);
                }
                world.Step();
                frame.Edit<BodyState>(ball) = world.Read(ball);
            }
        );
        session.Submit(1, 0, 0);
        Check(session.Advance());
        session.Reconcile();
        Check(session.Advance());
        Check(session.Advance());
        Check(session.Predicted.Read<BodyState>(ball).Warp == 0);
        session.Submit(2, 0, 1);
        session.Reconcile();
        var pose = session.Verified.Read<BodyState>(ball);
        Check(pose.Warp == 2 && pose.Position.Y > 9);
        // Tick 3 predicts another press, so another teleport. The final input undoes it.
        Check(session.Predicted.Read<BodyState>(ball).Warp == 3);
        session.Submit(3, 0, 0);
        session.Reconcile();
        Check(session.Verified.Read<BodyState>(ball).Warp == 2);
    }

    // Run by the check above in a second process.
    public static int Continue(string file) {
        using var session = Start();
        using (var stream = File.OpenRead(file)) {
            Snapshot.Load(stream, session, Rules);
        }
        Play(session, Saved + 1, Continued);
        Console.WriteLine($"{StateHash.Match(session.Verified):x16}");
        return 0;
    }
}
