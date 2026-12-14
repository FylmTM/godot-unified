using System.Diagnostics;
using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class StackReplay {
    private const int Ticks = 8;

    public static void Run(bool benchmark, int divisions = 0) {
        using var clean = new OwnedFrame();
        var world = clean.EnablePhysics(new Vector3(0, -9.81f, 0));
        if (divisions == 0) {
            world.Add(clean.Create(), Body.Box(new Vector3(0, -0.5f, 0), new Vector3(16, 0.5f, 16), Motion.Static));
        } else {
            AddTerrain(world, clean.Create(), divisions);
        }
        var bodies = new Entity[64];
        for (int i = 0; i < bodies.Length; i++) {
            bodies[i] = clean.Create();
            var center = new Vector3(i % 8 * 2 - 7, i / 8 + 0.5f, 0);
            world.Add(bodies[i], Body.Box(center, new Vector3(0.5f)));
        }
        for (int i = 0; i < 12; i++) {
            world.Step();
        }
        Check(world.Events.Length > 0);

        using var saved = new OwnedFrame();
        using var live = new OwnedFrame();
        clean.CopyTo(saved);
        saved.CopyTo(live);
        var prediction = live.Physics();
        prediction.ApplyImpulse(bodies[0], new Vector3(2, 1, 0));
        prediction.Step();
        live.Destroy(bodies[1]);
        prediction.Step();

        saved.CopyTo(live);
        Check(prediction.Events.IsEmpty);
        Check(saved.MatchDigest() == live.MatchDigest());
        for (int tick = 0; tick < Ticks; tick++) {
            Advance(clean, bodies[0], tick);
            Advance(live, bodies[0], tick);
            Check(clean.MatchDigest() == live.MatchDigest());
            Check(world.Events.SequenceEqual(prediction.Events));
            foreach (var e in bodies) {
                Check(world.Read(e) == prediction.Read(e));
            }
        }

        if (benchmark) {
            string floor = divisions == 0 ? "box" : $"{2 * divisions * divisions} triangles";
            Measure(saved, live, (f, tick) => Advance(f, bodies[0], tick), $"64 boxes on {floor}", 5);
            foreach (var e in bodies) {
                Check(world.Read(e) == prediction.Read(e));
            }
        }
    }

    private readonly record struct Pose(Vector3 Position, Quaternion Rotation);

    public static void Workers(bool benchmark, bool planar = false) {
        using var single = new OwnedFrame();
        using var parallel = new OwnedFrame();
        using var fresh = new OwnedFrame();
        using var saved = new OwnedFrame();
        var world = single.EnablePhysics(new Vector3(0, -9.81f, 0));
        parallel.EnablePhysics(Vector3.Zero, workerCount: 4);
        if (planar) {
            for (int column = 6; column < 64; column += 8) {
                var wall = new Vector3(1.2f * (column - 32) + 0.6f, 0.5f, 0);
                world.Add(single.Create(), Body.Box(wall, new Vector3(0.1f, 1, 50), Motion.Static));
            }
        } else {
            world.Add(single.Create(), Body.Box(new Vector3(0, -0.5f, 0), new Vector3(50, 0.5f, 50), Motion.Static));
        }
        var locks = planar ? MotionLocks.LinearY : MotionLocks.None;
        int count = benchmark ? 2048 : 512;
        for (int i = 0; i < count; i++) {
            var e = single.Create();
            var center = new Vector3(1.2f * (i % 64 - 32), 0.499f, 1.2f * (i / 64 - 16));
            single.Add<Pose>(e);
            world.Add(e, Body.Sphere(center, 0.5f) with { Friction = 0, Locks = locks });
            world.SetVelocity(e, new Vector3(0.5f, 0, 0.2f));
        }

        static void Move(Frame frame, int tick) {
            var physics = frame.Physics();
            physics.Step();
            foreach (var e in frame.Query().With<Pose>()) {
                var state = physics.Read(e);
                frame.Edit<Pose>(e) = new Pose(state.Position, state.Rotation);
            }
        }

        for (int tick = 0; tick < 5; tick++) {
            Move(single, tick);
        }
        single.CopyTo(saved);
        saved.CopyTo(parallel);
        parallel.CopyTo(fresh);

        void Compare() {
            Check(planar ? world.Events.Length > 0 : world.Events.Length == count);
            Check(world.Events.SequenceEqual(parallel.Physics().Events) && world.Events.SequenceEqual(fresh.Physics().Events));
            foreach (var e in single.Query().With<Pose>()) {
                var state = world.Read(e);
                Check(!planar || state.Position.Y == 0.499f);
                Check(state.Awake && state == parallel.Physics().Read(e) && state == fresh.Physics().Read(e));
                Check(single.Read<Pose>(e) == parallel.Read<Pose>(e) && single.Read<Pose>(e) == fresh.Read<Pose>(e));
            }
        }

        for (int tick = 0; tick < Ticks; tick++) {
            Move(single, tick);
            Move(parallel, tick);
            Move(fresh, tick);
            Compare();
        }
        if (benchmark) {
            string layout = planar ? "locked with walls" : "on floor";
            string name = $"{count} spheres {layout}, {world.Events.Length} contacts + poses";
            Measure(saved, single, Move, $"{name}, 1 worker", 1);
            Measure(saved, parallel, Move, $"{name}, 4 workers", 1);
            Compare();
        }
    }

    private static void AddTerrain(PhysicsWorld physics, Entity floor, int divisions) {
        int stride = divisions + 1;
        var points = new Vector3[stride * stride];
        var indices = new int[6 * divisions * divisions];
        int cursor = 0;
        for (int z = 0; z < stride; z++) {
            for (int x = 0; x < stride; x++) {
                int i = z * stride + x;
                points[i] = new Vector3(32f * x / divisions - 16, 0, 32f * z / divisions - 16);
                if (x != divisions && z != divisions) {
                    indices[cursor++] = i;
                    indices[cursor++] = i + stride;
                    indices[cursor++] = i + 1;
                    indices[cursor++] = i + 1;
                    indices[cursor++] = i + stride;
                    indices[cursor++] = i + stride + 1;
                }
            }
        }
        physics.Add(floor, new Terrain(points, indices));
    }

    private static void Advance(Frame frame, Entity target, int tick) {
        var world = frame.Physics();
        if (tick == 1) {
            world.ApplyImpulse(target, Vector3.UnitZ);
        }
        world.Step();
    }

    private static void Measure(Frame saved, Frame live, Action<Frame, int> step, string scene, int passes) {
        var history = new OwnedFrame[Ticks];
        for (int i = 0; i < history.Length; i++) {
            history[i] = new OwnedFrame();
        }

        long Correct() {
            long start = Stopwatch.GetTimestamp();
            saved.CopyTo(live);
            long restore = Stopwatch.GetTimestamp() - start;
            for (int tick = 0; tick < Ticks; tick++) {
                step(live, tick);
                live.CopyTo(history[tick]);
            }
            return restore;
        }

        try {
            for (int i = 0; i < 12; i++) {
                Correct();
            }

            const int sampleCount = 15;
            var totals = new double[sampleCount];
            var restores = new double[sampleCount];
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < sampleCount; i++) {
                long restoreTicks = 0;
                long timer = Stopwatch.GetTimestamp();
                for (int j = 0; j < passes; j++) {
                    restoreTicks += Correct();
                }
                totals[i] = Stopwatch.GetElapsedTime(timer).TotalMicroseconds / passes;
                restores[i] = restoreTicks * 1e6 / Stopwatch.Frequency / passes;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Array.Sort(totals);
            Array.Sort(restores);
            int middle = sampleCount / 2;
            string allocations = $"{bytes} managed B/{passes * sampleCount} runs";
            Console.WriteLine($"{scene}, restore + {Ticks} steps + {Ticks} saves, {totals[middle]:F1} us median, " +
                $"restore alone {restores[middle]:F1} us median, {allocations}.");
        } finally {
            foreach (var frame in history) {
                frame.Dispose();
            }
        }
    }
}
