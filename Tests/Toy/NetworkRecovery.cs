using System.Runtime.CompilerServices;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    [InlineArray(4)]
    private struct Cards {
        private short _first;
    }

    private struct Inventory {
        public bool Active;
        public byte Draw;
        public Cards Hand;
        public Table<Loot> Items;
        public Handle<Loot> Last;
        public RandomStream Stream;
    }

    private readonly record struct Loot(PlayerRef Owner, int Value, Fix2 Position);

    private static Match<Inventory, Tap, int> Shop(Func<int, bool>? fault = null) =>
        new([First, Second], frame => {
            ref var bag = ref frame.State;
            bag.Active = true;
            bag.Items = frame.CreateTable<Loot>(8);
            bag.Stream = new RandomStream(123);
        }, frame => {
            ref var bag = ref frame.State;
            var items = frame.Edit(bag.Items);
            var member = frame.PlayerAt(1);
            int power = member == default ? 0 : frame.Input(member).Power;
            bag.Draw = (byte)((bag.Draw + 1) % 4);
            bag.Hand[bag.Draw] = (short)(bag.Stream.Next(-100, 100) + power);
            if (frame.Tick % 3 == 0) {
                items.Remove(bag.Last);
            }
            if (items.Count < 7 && (frame.Tick % 3 != 0 || frame.Tick == 3)) {
                bag.Last = items.Add(new Loot(member, power, new Fix2(frame.Tick, bag.Hand[bag.Draw])));
            }
            if (fault?.Invoke(frame.Tick) == true) {
                bag.Active = false;
            }
            frame.Emit(bag.Active ? power : -1);
        });

    private static void NetworkRecovery() {
        PortableSave();
        Burst();
        LateJoinAndReplace();
        Journal();
        Repair();
    }

    private static void PortableSave() {
        using var shop = Shop();
        var session = shop.Session;
        for (int tick = 1; tick <= 15; tick++) {
            session.Submit(tick, 0, First, default);
            session.Submit(tick, 1, Second, new Tap(2));
            Check(session.Advance());
        }
        Check(session.Advance());
        using var save = new MemoryStream();
        Snapshot.Save(save, session, Rules);
        using var loaded = Shop();
        int effects = 0;
        loaded.Session.Confirmed += _ => effects++;
        var bytes = save.ToArray();
        Throws<EndOfStreamException>(() => Snapshot.Load(new MemoryStream(bytes[..^1]), loaded.Session, Rules));
        foreach (int index in new[] { 0, 29, 38, 70, bytes.Length - 1 }) {
            var damaged = (byte[])bytes.Clone();
            damaged[index] ^= 1;
            Throws<InvalidDataException>(() => Snapshot.Load(new MemoryStream(damaged), loaded.Session, Rules));
            Check(loaded.Session.Predicted.Tick == 0);
        }
        save.Position = 0;
        Snapshot.Load(save, loaded.Session, Rules);
        Check(loaded.Session.Verified.Tick == 15 && effects == 0);
        Check(Digest(loaded.Session.Verified) == Digest(session.Verified));
        Check(loaded.Session.Advance() && Digest(loaded.Session.Predicted) == Digest(session.Predicted));
        for (int tick = 16; tick <= 30; tick++) {
            foreach (var target in new[] { session, loaded.Session }) {
                target.Submit(tick, 0, First, default);
                target.Submit(tick, 1, Second, new Tap(1));
                if (tick == 16) {
                    target.Reconcile();
                } else {
                    Check(target.Advance());
                }
            }
            Check(Digest(loaded.Session.Verified) == Digest(session.Verified));
        }
        Check(effects == 15);
    }

    private static void Burst() {
        using var referee = Start();
        using var game = Start();
        var receiver = new Authority<Tap>(Rules);
        byte[] row = new byte[Rules.RowSize];
        referee.Finalized += (frame, inputs) => Rules.EncodeRow(row, frame, inputs);
        for (int tick = 1; tick <= 8; tick++) {
            game.Submit(tick, 0, First, default);
            Check(game.Advance());
        }
        int withdrawn = 0;
        game.Retracted += _ => withdrawn++;
        for (int tick = 1; tick <= 8; tick++) {
            referee.Submit(tick, 0, First, default);
            referee.Submit(tick, 1, Second, new Tap((byte)(tick % 2)));
            Check(referee.Advance());
            receiver.Queue(game, row, 0, default);
        }
        Check(!receiver.Commit(game));
        Check(game.ReplayedTicks == 8 && withdrawn == 8 && Digest(game.Verified) == Digest(referee.Verified));
    }

    private static void LateJoinAndReplace() {
        using var host = Shop();
        using var alpha = Shop();
        using var beta = Shop();
        using var server = new LocalServer<Tap, int>(host.Session, Rules, options: new() { MinimumPlayers = 1 });
        using var a = new LocalClient<Tap, int>(alpha.Session, Rules);
        using var b = new LocalClient<Tap, int>(beta.Session, Rules);
        a.Connect("localhost", server.Port);
        void Drive() {
            server.Pump();
            server.Step();
            a.Pump();
        }
        Until(() => a.Connected, Drive);
        for (int i = 1; i <= 20; i++) {
            Check(a.Advance(default));
            Until(() => alpha.Session.Verified.Tick == i, Drive);
        }
        int historical = 0, restored = 0;
        beta.Session.Confirmed += _ => historical++;
        b.Resynchronized += tick => restored = tick;
        b.Connect(server.Port);
        Until(() => b.Connected, () => { Drive(); b.Pump(); });
        Check(b.Player == Second && restored == 20 && historical == 0);
        Check(Digest(beta.Session.Verified) == Digest(host.Session.Verified));
        Check(b.Advance(new Tap(3)) && a.Advance(default));
        Until(() => beta.Session.Verified.Tick == 21 && alpha.Session.Verified.Tick == 21, () => { Drive(); b.Pump(); });
        Check(historical == 1);

        b.Disconnect();
        Until(() => server.Connected == 1, server.Pump);
        using var restarted = Shop();
        using var returning = new LocalClient<Tap, int>(restarted.Session, Rules, b.Ticket);
        returning.Connect(server.Port);
        Until(() => returning.Connected, () => { Drive(); returning.Pump(); });
        Check(returning.Player == Second && Digest(restarted.Session.Verified) == Digest(host.Session.Verified));
        Check(server.Release(Second) && !server.Release(Second));
        Check(a.Advance(default));
        Until(() => alpha.Session.Verified.Tick == 22, Drive);
        Check(alpha.Session.Verified.PlayerAt(1) == default);
        using var fresh = Shop();
        using var c = new LocalClient<Tap, int>(fresh.Session, Rules);
        c.Connect(server.Port);
        Until(() => c.Connected, () => { Drive(); c.Pump(); });
        Check(c.Player.Id > Second.Id && c.Advance(new Tap(3)) && a.Advance(default));
        Until(() => fresh.Session.Verified.Tick == 23 && alpha.Session.Verified.Tick == 23, () => { Drive(); c.Pump(); });
        Check(alpha.Session.Verified.PlayerAt(1) == c.Player && Digest(fresh.Session.Verified) == Digest(host.Session.Verified));
    }

    private static void Journal() {
        using var host = Start();
        using var game = Start();
        using var server = new LocalServer<Tap, int>(host, Rules, options: new() { MinimumPlayers = 1 });
        using var player = new LocalClient<Tap, int>(game, Rules);
        player.Connect(server.Port);
        void Drive() {
            player.Pump();
            server.Pump();
            server.Step();
        }
        Until(() => player.Connected, Drive);
        for (int i = 1; i <= 280; i++) {
            Check(player.Advance(new Tap(2)));
            Until(() => game.Verified.Tick == i, Drive);
        }
        using var spectator = Start();
        using var watch = new LocalClient<Tap, int>(spectator, Rules);
        int rewards = 0;
        spectator.Confirmed += _ => rewards++;
        watch.Watch("127.0.0.1", server.Port);
        Until(() => watch.Connected, () => { Drive(); watch.Pump(); });
        Check(!watch.Advance(default) && rewards == 0 && Digest(spectator.Verified) == Digest(host.Verified));
        Check(player.Advance(default));
        Until(() => spectator.Verified.Tick == 281, () => { Drive(); watch.Pump(); });
        Check(rewards == 1 && spectator.Verified.Tick == host.Verified.Tick);
    }

    private static void Repair() {
        using var host = Shop();
        bool fault = true;
        using var game = Shop(tick => tick == 1 && fault);
        using var server = new LocalServer<Tap, int>(host.Session, Rules, options: new() { MinimumPlayers = 1 });
        using var player = new LocalClient<Tap, int>(game.Session, Rules);
        int retracted = 0, awarded = 0;
        game.Session.Retracted += e => {
            Check(e.Value == -1);
            retracted++;
        };
        game.Session.Confirmed += e => {
            Check(e.Value == 0);
            awarded++;
        };
        player.Connect(server.Port);
        void Drive() {
            player.Pump();
            server.Pump();
            server.Step();
        }
        Until(() => player.Connected, Drive);
        Check(player.Advance(default));
        fault = false;
        Until(() => game.Session.Verified.Tick == 1, Drive);
        Check(player.Repairs == 1 && awarded == 1 && retracted == 1 && Digest(game.Session.Verified) == Digest(host.Session.Verified));
    }
}
