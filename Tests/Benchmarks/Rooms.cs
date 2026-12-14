using System.Diagnostics;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Benchmarks;

internal static partial class Program {
    private readonly record struct Button(byte Value) : IGameInput<Button> {
        public static int Size => 1;
        public void Encode(Span<byte> destination) => destination[0] = Value;
        public static Button Decode(ReadOnlySpan<byte> source) => new(source[0]);
    }

    private static void Rooms() {
        Console.WriteLine("Two loopback players and one referee, alternating input, including both corrections and state checks");
        foreach (var transport in new[] { RoomTransport.Tcp, RoomTransport.Datagram }) {
            using var referee = Game();
            using var left = Game();
            using var right = Game();
            var rules = new Protocol<Button>(1, 64, 2, StateHash.Match);
            using var room = new LocalServer<Button, int>(referee.Session, rules, options: new() { Transport = transport, HistoryBytes = 0 });
            using var a = new LocalClient<Button, int>(left.Session, rules, transport: transport);
            using var b = new LocalClient<Button, int>(right.Session, rules, transport: transport);
            long start = Stopwatch.GetTimestamp();
            a.Connect(room.Port);
            b.Connect(room.Port);
            while (!a.Connected || !b.Connected) {
                Pump();
            }
            int ticks = Measure($"{transport} tick", 16, Step);
            Check(room.Tick == ticks && left.Verified == 3 * ticks && right.Verified == left.Verified);
            Check(left.Session.ReplayedTicks == ticks && right.Session.ReplayedTicks == ticks);
            Check(StateHash.Match(left.Session.Verified) == StateHash.Match(referee.Session.Verified));

            void Step() {
                int next = room.Tick + 1;
                byte value = (byte)(1 + (next & 1));
                Check(a.Advance(new Button(value)) && b.Advance(new Button((byte)(3 - value))));
                while (left.Session.Verified.Tick < next || right.Session.Verified.Tick < next) {
                    Pump();
                }
            }

            void Pump() {
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 10) {
                    throw new TimeoutException("Loopback benchmark stalled.");
                }
                room.Pump();
                if (room.Step()) {
                    room.Pump();
                }
                a.Pump();
                b.Pump();
            }
        }

        static Match<int, Button, int> Game() => new(2, _ => { }, frame => {
            frame.State += frame.Input(frame.PlayerAt(0)).Value + frame.Input(frame.PlayerAt(1)).Value;
            frame.Emit(frame.State);
        });
    }
}
