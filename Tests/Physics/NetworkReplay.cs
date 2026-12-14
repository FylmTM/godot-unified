using System.Diagnostics;
using System.Numerics;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

// Two players push the same ball through two sensors. Each push takes effect on the next step.
internal static class NetworkReplay {
    private readonly record struct Push(bool Pressed) : IGameInput<Push> {
        public static int Size => 1;
        public void Encode(Span<byte> destination) => destination[0] = Pressed ? (byte)1 : (byte)0;
        public static Push Decode(ReadOnlySpan<byte> source) => source[0] switch {
            0 => default,
            1 => new Push(true),
            _ => throw new InvalidDataException("Invalid push.")
        };
    }

    private readonly record struct Ball(BodyState Pose);
    private static readonly Protocol<Push> Rules = new(1, 60, 2, StateHash.Match);

    private static Session<Push> Start(int workers, float force = 12) => new(
        2,
        frame => {
            var world = frame.EnablePhysics(Vector3.Zero, workers);
            foreach (int x in new[] { 1, 16 }) {
                var sensor = Body.Box(new Vector3(x, 0, 0), new Vector3(0.1f, 1, 1), Motion.Static);
                world.Add(frame.Create(), sensor with { IsSensor = true });
            }
            var ball = frame.Create();
            world.Add(ball, Body.Sphere(Vector3.Zero, 0.25f));
            frame.Add(ball, new Ball(world.Read(ball)));
        },
        frame => {
            var world = frame.Physics();
            world.Step(1f / Rules.TickRate);
            foreach (var ball in frame.Query().With<Ball>()) {
                frame.Edit<Ball>(ball) = new Ball(world.Read(ball));
                for (int slot = 0; slot < frame.SlotCount; slot++) {
                    if (frame.Input(slot).Pressed) {
                        world.ApplyForce(ball, new Vector3(force, 0, 0));
                    }
                }
            }
            foreach (var contact in world.Events) {
                frame.Emit(contact);
            }
        },
        predict: static _ => default
    );

    public static void Run() {
        ulong digest = Play(RoomTransport.Tcp);
        Check(digest == Play(RoomTransport.Datagram));
        Console.WriteLine($"Physics rooms passed. TCP, datagrams, late spectators and replay agree, digest {digest:x16}.");
    }

    private static ulong Play(RoomTransport transport) {
        using var referee = Start(1);
        using var left = Start(2);
        using var right = Start(4);
        using var audience = Start(1);
        using var restarted = Start(2);
        using var server = new LocalServer<Push>(referee, Rules, options: new RoomOptions { Transport = transport });
        using var a = new LocalClient<Push>(left, Rules, transport: transport);
        using var b = new LocalClient<Push>(right, Rules, transport: transport);
        using var watcher = new LocalClient<Push>(audience, Rules, transport: transport);
        using var replacement = new LocalClient<Push>(restarted, Rules, a.Ticket, transport);
        using var stream = new MemoryStream();
        var expected = new List<TickEvent<PhysicsEvent>>();
        var confirmed = new List<TickEvent<PhysicsEvent>>();
        var watched = new List<TickEvent<PhysicsEvent>>();
        referee.Events<PhysicsEvent>().Confirmed += expected.Add;
        right.Events<PhysicsEvent>().Confirmed += confirmed.Add;
        audience.Events<PhysicsEvent>().Confirmed += watched.Add;
        const int join = 264;
        int restored = 0;
        var firstClient = a;
        var firstSession = left;
        watcher.Resynchronized += tick => restored = tick;

        void WaitFor(Func<bool> done) {
            long start = Stopwatch.GetTimestamp();
            while (!done()) {
                server.Pump();
                server.Step();
                firstClient.Pump();
                b.Pump();
                if (watcher.Spectating) {
                    watcher.Pump();
                }
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 5) {
                    throw new TimeoutException($"{transport} physics room stalled at tick {server.Tick}.");
                }
                Thread.Yield();
            }
        }

        a.Connect(server.Port);
        b.Connect(server.Port);
        WaitFor(() => a.Connected && b.Connected);
        using (var recording = new Recording<Push>(stream, Rules)) {
            referee.Finalized += recording.Append;
            const int ticks = 304;
            for (int tick = 1; tick <= ticks; tick++) {
                Check(firstClient.Advance(new Push(tick == 1)) && b.Advance(new Push(tick == join)));
                if (tick % left.PredictionWindow == 0) {
                    WaitFor(() => firstSession.Verified.Tick == tick && right.Verified.Tick == tick &&
                        (tick <= join || audience.Verified.Tick == tick));
                }
                if (tick == join) {
                    // Replay more than one network burst into a scratch solver. Install a pending force,
                    // suppress the first sensor's past effects, then watch the second crossing live.
                    watcher.Watch("127.0.0.1", server.Port);
                    // The previous process stopped without sending a goodbye. Its ticket reclaims the seat.
                    firstClient = replacement;
                    firstSession = restarted;
                    replacement.Connect(server.Port);
                    WaitFor(() => watcher.Connected && replacement.Connected);
                    Check(replacement.Player == a.Player && server.Connected == 2);
                    Check(restored == tick && watched.Count == 0);
                    Check(StateHash.Match(audience.Predicted) == StateHash.Match(referee.Verified));
                    Check(StateHash.Match(restarted.Predicted) == StateHash.Match(referee.Verified));
                }
            }
            referee.Finalized -= recording.Append;
        }
        Check(server.Drain(TimeSpan.FromSeconds(1)));
        Check(left.ReplayedTicks > 0 && right.ReplayedTicks > 0);
        Check(expected.Count > 1 && expected[0].Value.Phase == ContactPhase.Enter && expected[^1].Value.Phase == ContactPhase.Exit);
        Check(expected.SequenceEqual(confirmed));
        Check(watched.Count > 1 && watched.SequenceEqual(expected.Where(e => e.Tick > join)));

        stream.Position = 0;
        using var playback = Start(1);
        playback.VerifyRollback = true;
        var replay = new Playback<Push>(stream, Rules);
        var observed = new List<TickEvent<PhysicsEvent>>();
        playback.Events<PhysicsEvent>().Confirmed += observed.Add;
        while (replay.Step(playback)) { }
        Check(observed.SequenceEqual(expected));
        replay.Seek(playback, join);
        observed.Clear();
        while (replay.Step(playback)) { }
        Check(observed.SequenceEqual(watched));
        ulong digest = StateHash.Match(referee.Verified);
        foreach (var session in new[] { restarted, right, playback, audience }) {
            Check(digest == StateHash.Match(session.Verified) && digest == StateHash.Match(session.Predicted));
        }

        // Poses and velocities still agree on tick one. The pending force alone must reject that tick.
        stream.Position = 0;
        using var changed = Start(1, force: 13);
        var mismatch = new Playback<Push>(stream, Rules);
        Throws<InvalidDataException>(() => mismatch.Step(changed));
        Check(changed.Verified.Tick == 0);
        return digest;
    }
}
