using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

// Compare gameplay-visible state every tick. Print a stable digest for comparisons across builds.
internal static class MixedReplay {
    private const int Count = 32;
    private readonly record struct Piece(int Number);

    public static void Run() {
        const int ticks = 240;
        const int delay = 5;
        using var clean = new Session<int>(2, f => Initialize(f, 1), Update);
        using var late = new Session<int>(2, f => Initialize(f, 4), Update);
        var expected = new ulong[ticks + 1];
        var matches = new ulong[ticks + 1];
        clean.Finalized += (frame, _) => matches[frame.Tick] = StateHash.Match(frame);
        var inputs = new int[ticks + 1];
        clean.Events<ulong>().Confirmed += notice => expected[notice.Tick] = notice.Value;
        int verified = 0;
        var trace = new Digest();
        StateHash solverTrace = default;
        late.Finalized += (frame, _) => {
            ulong actual = StateHash.Match(frame);
            if (actual != matches[frame.Tick]) {
                throw new InvalidOperationException($"Solver diverged on tick {frame.Tick} after correction.");
            }
            solverTrace.Add(actual);
        };
        late.Events<ulong>().Confirmed += notice => {
            Check(notice.Tick == ++verified && notice.Index == 0);
            if (notice.Value != expected[notice.Tick]) {
                throw new InvalidOperationException($"Physics diverged on tick {notice.Tick} after correction.");
            }
            trace.Add((uint)notice.Value);
            trace.Add((uint)(notice.Value >> 32));
        };

        // One deterministic input stream, independent of the runtime's random number generator.
        uint seed = 7;
        for (int tick = 1; tick <= ticks + delay; tick++) {
            if (tick > delay) {
                late.Submit(tick - delay, 1, inputs[tick - delay]);
            }
            if (tick <= ticks) {
                seed = unchecked(seed * 1664525 + 1013904223);
                inputs[tick] = (int)(seed >> 8);
                clean.Submit(tick, 0, tick % Count);
                clean.Submit(tick, 1, inputs[tick]);
                late.Submit(tick, 0, tick % Count);
                Check(clean.Advance() && late.Advance());
            } else {
                late.Reconcile();
            }
        }
        Check(verified == ticks && late.ReplayedTicks > ticks);
        Console.WriteLine($"Mixed physics replay passed. {verified} ticks, {late.ReplayedTicks} replayed, " +
            $"events {trace.Hash:x16}, match {solverTrace.Value:x16}.");
    }

    private static Vector3 Position(int i) => new(i % 8 - 3.5f, 0.45f + i % 2, i / 8 - 1.5f);

    private static void Spawn(Frame frame, int number) {
        var entity = frame.Create();
        frame.Add(entity, new Piece(number));
        var center = Position(number);
        var body = number % 2 == 0 ? Body.Sphere(center, 0.42f) : Body.Box(center, new Vector3(0.4f));
        frame.Physics().Add(entity, body);
    }

    private static void Initialize(Frame frame, int workers) {
        var world = frame.EnablePhysics(new Vector3(0, -10, 0), workers);
        world.Add(frame.Create(), Body.Box(new Vector3(0, -0.5f, 0), new Vector3(16, 0.5f, 16), Motion.Static));
        world.Add(frame.Create(), Body.Box(Vector3.UnitY, new Vector3(2, 1, 2), Motion.Static) with { IsSensor = true });
        frame.Add<Joint>(frame.Create());
        for (int i = 0; i < Count; i++) {
            Spawn(frame, i);
        }
    }

    private static void Update(Frame<int> frame) {
        var world = frame.Physics();
        int slot = frame.Input(0);
        int input = frame.Input(1);
        Span<Entity> pieces = stackalloc Entity[Count];
        foreach (var e in frame.Query().With<Piece>()) {
            pieces[frame.Read<Piece>(e).Number] = e;
        }
        var target = pieces[slot];
        var other = pieces[(slot + 1 + input % (Count - 1)) % Count];
        ref var grip = ref frame.Singleton<Joint>();
        switch (input % 6) {
            case 0:
                frame.Destroy(target);
                Spawn(frame, slot);
                break;
            case 1:
                world.Release(grip);
                grip = world.Weld(target, other);
                break;
            case 2:
                world.SetPose(target, Position(slot), Quaternion.Identity);
                break;
            case 3:
                world.SetEnabled(target, false);
                world.SetEnabled(target, true);
                break;
            case 4:
                world.SetAwake(target, false);
                break;
            case 5:
                world.Release(grip);
                break;
        }
        world.ApplyImpulse(other, new Vector3(0.1f, 0.05f, -0.04f));
        world.Step();

        var digest = new Digest();
        digest.Add(world.IsValid(grip) ? 1u : 0u);
        foreach (var e in frame.Query().With<Piece>()) {
            var body = world.Read(e);
            Check(float.IsFinite(body.Position.LengthSquared()));
            digest.Add(e);
            digest.Add(body.Position);
            digest.Add(new Vector3(body.Rotation.X, body.Rotation.Y, body.Rotation.Z));
            digest.Add(BitConverter.SingleToUInt32Bits(body.Rotation.W));
            digest.Add(body.LinearVelocity);
            digest.Add(body.AngularVelocity);
            digest.Add(body.Awake ? 1u : 0u);
        }
        foreach (var contact in world.Events) {
            digest.Add(contact.A);
            digest.Add(contact.B);
            digest.Add((uint)contact.Phase);
            digest.Add(contact.IsSensor ? 1u : 0u);
        }
        frame.Emit(digest.Hash);
    }

    private struct Digest() {
        public ulong Hash = 14695981039346656037;

        public void Add(uint word) => Hash = unchecked((Hash ^ word) * 1099511628211);

        public void Add(Entity e) {
            Add((uint)e.Index);
            Add(e.Generation);
        }

        public void Add(Vector3 v) {
            Add(BitConverter.SingleToUInt32Bits(v.X));
            Add(BitConverter.SingleToUInt32Bits(v.Y));
            Add(BitConverter.SingleToUInt32Bits(v.Z));
        }
    }
}
