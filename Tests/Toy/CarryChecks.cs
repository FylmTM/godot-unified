using System.Diagnostics;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

[GameInput]
internal readonly partial record struct Coin([InputRange(0, 9)] byte Value = 1);

internal enum Emote : byte { None, Wave, Cheer }

[GameInput]
internal readonly partial record struct Purse(
    [InputRange(-1, 1)] sbyte Step = 0,
    [OneShot] bool Jump = false,
    [OneShot] Emote Emote = Emote.None,
    CommandBatch<Coin> Coins = default
);

// Commands and presses from an input that reaches the room after its tick was played land on a later tick.
internal static class CarryChecks {
    private struct Wallet {
        public int Coins;
    }

    private struct Bank {
        public Members<Wallet> Wallets;
    }

    private const int Hz = 60;
    private const int CoinsPerTick = 2;
    private static readonly Protocol<Purse> Rules = new("Toy bank", "1", Hz, 2, state: typeof(Bank));

    public static void Run() {
        Folds();
        LatePayer(RoomTransport.Tcp);
        LatePayer(RoomTransport.Datagram);
    }

    private static Purse Pay(params byte[] values) {
        CommandBatch<Coin> coins = default;
        foreach (byte value in values) {
            coins.Add(new Coin(value));
        }
        return new Purse(Coins: coins);
    }

    // A late input's presses and commands fold in ahead of the next tick's. What does not fit waits.
    private static void Folds() {
        var next = Pay(3) with { Step = 1 };
        Check(Purse.TryCarry(Pay(1, 2) with { Step = -1, Jump = true, Emote = Emote.Wave }, ref next));
        Check(next.Step == 1 && next.Jump && next.Emote == Emote.Wave && next.Coins.Count == 3);
        Check(next.Coins[0].Value == 1 && next.Coins[1].Value == 2 && next.Coins[2].Value == 3);
        var full = next;
        Check(!Purse.TryCarry(Pay(4, 5), ref full) && full == next);
        var cheering = new Purse(Emote: Emote.Cheer);
        Check(!Purse.TryCarry(new Purse(Emote: Emote.Wave), ref cheering) && cheering.Emote == Emote.Cheer);
        Check(Purse.TryCarry(new Purse(Emote: Emote.Cheer), ref cheering) && cheering.Emote == Emote.Cheer);
    }

    private static Match<Bank, Purse> Start() =>
        new([new PlayerRef(1), new PlayerRef(2)], frame => frame.State.Wallets = frame.CreateMembers<Wallet>(2), game => {
            var wallets = game.Edit(game.State.Wallets);
            foreach (var player in game.Joined) {
                wallets.GetOrAdd(player);
            }
            foreach (var player in game.Players) {
                var coins = game.Input(player).Coins;
                ref var wallet = ref wallets.Edit(player);
                for (int i = 0; i < coins.Count; i++) {
                    wallet.Coins += coins[i].Value;
                }
            }
        });

    // The second player stops sending for half a second while paying two coins a tick. The room plays on with
    // predicted input, then folds every late payment into the ticks after, so the bank counts each coin sent.
    private static void LatePayer(RoomTransport transport) {
        using var referee = Start();
        using var room = new LocalServer<Purse>(referee.Session, Rules, options: new() { MinimumPlayers = 2, Transport = transport });
        using var first = Start();
        using var second = Start();
        using var a = new LocalClient<Purse>(first.Session, Rules, transport: transport);
        using var b = new LocalClient<Purse>(second.Session, Rules, transport: transport);
        a.Connect(room.Port);
        b.Connect(room.Port);
        const int ticks = 160;
        long period = Stopwatch.Frequency / Hz;
        long next = 0, hitch = long.MaxValue, dueA = 0, dueB = 0;
        var paid = new Dictionary<PlayerRef, int>();
        var timeout = Stopwatch.StartNew();
        void Drive(LocalClient<Purse> client, ref long due, long now) {
            client.Pump();
            if (client.Connected && due == 0) {
                due = now;
            }
            if (client.Connected && client.CanAdvance && client.InputTick < ticks && now >= due) {
                int tick = client.InputTick + 1;
                // The first tick plays the entry, so its input never counts.
                if (tick > 1) {
                    paid[client.Player] = paid.GetValueOrDefault(client.Player) + CoinsPerTick;
                }
                client.Advance(Pay(1, 1));
                due += period;
            }
        }
        while (referee.Session.Verified.Tick < ticks || first.Session.Verified.Tick < ticks || second.Session.Verified.Tick < ticks) {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(20), $"{transport} bank stalled at {room.Tick}");
            long now = Stopwatch.GetTimestamp();
            room.Pump();
            if (room.Connected == 2 && next == 0) {
                next = now;
            }
            if (next != 0 && room.Tick < ticks && now >= next && room.Step()) {
                next = Math.Max(next + period, now);
                if (room.Tick == 40) {
                    hitch = now + Stopwatch.Frequency / 2;
                }
            }
            Drive(a, ref dueA, now);
            if (room.Tick < 40 || now >= hitch) {
                Drive(b, ref dueB, now);
            }
            Thread.Sleep(1);
        }
        var bank = referee.Session.Verified.Read(referee.Verified.Wallets);
        int late = b.Player.Id;
        Check(
            room.Replaced > 10 && room.Carried > 10 && bank.Read(b.Player).Coins == paid[b.Player] &&
            bank.Read(a.Player).Coins == paid[a.Player],
            $"{transport}: {room.Replaced} replaced, {room.Carried} carried, P{late} banked {bank.Read(b.Player).Coins} of {paid[b.Player]}"
        );
        Check(Rules.Digest(second.Session.Verified) == Rules.Digest(referee.Session.Verified));
    }
}
