using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    private readonly record struct Controls(byte Move, CommandBatch<Tap> Plays) : IGameInput<Controls> {
        public static int Size => 1 + CommandBatch<Tap>.Size;

        public void Encode(Span<byte> destination) {
            destination[0] = Move;
            Plays.Encode(destination[1..]);
        }

        public static Controls Decode(ReadOnlySpan<byte> source) =>
            source[0] <= 1 ? new(source[0], CommandBatch<Tap>.Decode(source[1..])) : throw new InvalidDataException("Unknown move.");
    }

    private readonly record struct Paid(PlayerRef Player, byte Cost);

    private static Match<int, Controls> StartShop() => new(
        2,
        _ => { },
        frame => {
            const int sharedFocus = 6;
            int remaining = sharedFocus;
            for (int slot = 0; slot < frame.SlotCount; slot++) {
                ref readonly var input = ref frame.Input(slot);
                frame.State += input.Move;
                var plays = input.Plays;
                for (int i = 0; i < plays.Count; i++) {
                    byte cost = plays[i].Power;
                    if (cost > 0 && cost <= remaining) {
                        remaining -= cost;
                        frame.Emit(new Paid(frame.PlayerAt(slot), cost));
                    }
                }
            }
        },
        predictionWindow: 1,
        predict: last => last with { Plays = default }
    );

    internal static void CommandTicks() {
        CommandBatch<Tap> orders = default;
        orders.Add(new Tap(2));
        orders.Add(new Tap(2));
        orders.Add(new Tap(1));
        orders.Add(new Tap(1));
        var overflow = new Tap(3);
        Check(!orders.TryAdd(overflow));
        Throws<InvalidOperationException>(() => orders.Add(overflow));
        Throws<ArgumentOutOfRangeException>(() => _ = orders[4]);
        var buffer = new byte[CommandBatch<Tap>.Size];
        orders.Encode(buffer);
        Check(buffer.SequenceEqual(new byte[] { 4, 2, 2, 1, 1 }) && CommandBatch<Tap>.Decode(buffer) == orders);
        Throws<InvalidDataException>(() => CommandBatch<Tap>.Decode([5, 0, 0, 0, 0]));
        Throws<InvalidDataException>(() => CommandBatch<Tap>.Decode([1, 4, 0, 0, 0]));
        Throws<InvalidDataException>(() => CommandBatch<Tap>.Decode([1, 1, 0, 0, 3]));
        Throws<InvalidDataException>(() => CommandBatch<Tap>.Decode([]));

        var rules = new Protocol<Controls>(32, 60, 2, StateHash.Match);
        using var host = StartShop();
        using var left = StartShop();
        using var right = StartShop();
        using var room = new LocalServer<Controls>(host.Session, rules);
        using var a = new LocalClient<Controls>(left.Session, rules);
        using var b = new LocalClient<Controls>(right.Session, rules);
        a.Connect(room.Port);
        Until(() => a.Connected, () => { room.Pump(); a.Pump(); });
        b.Connect(room.Port);
        Until(() => b.Connected, () => { room.Pump(); b.Pump(); });

        var confirmed = new List<Paid>();
        var cancelled = new List<Paid>();
        right.Session.Events<Paid>().Confirmed += notice => confirmed.Add(notice.Value);
        right.Session.Events<Paid>().Retracted += notice => cancelled.Add(notice.Value);
        CommandBatch<Tap> competing = default;
        competing.Add(new Tap(3));
        Check(b.Advance(new Controls(0, competing)));
        Check(a.Advance(new Controls(1, orders)));

        // The extra request waits for the next accepted tick, even if the client has to stall.
        CommandBatch<Tap> pending = default;
        pending.Add(overflow);
        var next = new Controls(1, pending);
        Check(!a.Advance(next));
        void Drive() {
            room.Pump();
            room.Step();
            a.Pump();
            b.Pump();
        }
        Until(() => left.Session.Verified.Tick == 1 && right.Session.Verified.Tick == 1, Drive);
        Check(cancelled is [{ Player: var other, Cost: 3 }] && other == b.Player);
        Check(confirmed.SequenceEqual([new(a.Player, 2), new(a.Player, 2), new(a.Player, 1), new(a.Player, 1)]));
        Check(b.Advance(default) && right.Predicted == 2);
        Check(a.Advance(next));
        Until(() => left.Session.Verified.Tick == 2 && right.Session.Verified.Tick == 2, Drive);
        Check(confirmed.Count == 5 && confirmed[^1] == new Paid(a.Player, 3) && cancelled.Count == 1);
        ulong expected = Digest(host.Session.Verified);
        Check(expected == Digest(left.Session.Verified) && expected == Digest(right.Session.Verified));
    }
}
