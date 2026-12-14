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
        Console.WriteLine("Two loopback clients and one referee, alternating input, including both corrections and state checks");
        foreach (var transport in new[] { RoomTransport.Tcp, RoomTransport.Datagram }) {
            MeasureRoom(transport, 1);
            MeasureRoom(transport, 2);
        }

        static void MeasureRoom(RoomTransport transport, int controllers) {
            int seats = controllers + 1;
            using var referee = Game(seats);
            using var left = Game(seats);
            using var right = Game(seats);
            var rules = new Protocol<Button>(1, 64, seats, StateHash.Match);
            using var room = new LocalServer<Button, int>(referee.Session, rules, options: new() { Transport = transport, HistoryBytes = 0 });
            using var a = new LocalClient<Button, int>(left.Session, rules, transport: transport, localPlayers: controllers);
            using var b = new LocalClient<Button, int>(right.Session, rules, transport: transport);
            long start = Stopwatch.GetTimestamp();
            a.Connect(room.Port);
            b.Connect(room.Port);
            while (!a.Connected || !b.Connected) {
                Pump();
            }
            int ticks = Measure($"{transport} {controllers}+1 tick", 16, Step);
            Check(room.Tick == ticks && left.Verified == (seats + 1) * ticks && right.Verified == left.Verified);
            Check(left.Session.ReplayedTicks == ticks && right.Session.ReplayedTicks == ticks);
            Check(StateHash.Match(left.Session.Verified) == StateHash.Match(referee.Session.Verified));

            void Step() {
                int next = room.Tick + 1;
                byte value = (byte)(1 + (next & 1));
                bool sent = controllers == 1 ? a.Advance(new(value)) : a.AdvanceParty([new(value), new(1)]);
                Check(sent && b.Advance(new Button((byte)(3 - value))));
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

        static Match<int, Button, int> Game(int seats) => new(seats, _ => { }, frame => {
            for (int i = 0; i < frame.SlotCount; i++) {
                frame.State += frame.Input(i).Value;
            }
            frame.Emit(frame.State);
        });
    }
}
