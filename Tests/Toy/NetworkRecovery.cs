using System.Diagnostics;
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

    private static Match<Inventory, Tap> Shop(Func<int, bool>? fault = null) =>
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
        foreach (var transport in new[] { RoomTransport.Tcp, RoomTransport.Datagram }) {
            Admission(transport);
            Retired(transport);
            Buffered(transport);
            Rebase(transport);
        }
        LateJoinAndReplace();
        SlowLink();
        Journal();
        Repair();
        Diagnostics();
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
        loaded.Session.Events<int>().Confirmed += _ => effects++;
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
        game.Events<int>().Retracted += _ => withdrawn++;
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
        using var server = new LocalServer<Tap>(host.Session, Rules, options: Waiting with { MinimumPlayers = 1 });
        using var a = new LocalClient<Tap>(alpha.Session, Rules);
        using var b = new LocalClient<Tap>(beta.Session, Rules);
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
        beta.Session.Events<int>().Confirmed += _ => historical++;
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
        using var returning = new LocalClient<Tap>(restarted.Session, Rules, b.Ticket);
        returning.Connect(server.Port);
        Until(() => returning.Connected, () => { Drive(); returning.Pump(); });
        Check(returning.Player == Second && Digest(restarted.Session.Verified) == Digest(host.Session.Verified));
        Check(server.Release(Second) && !server.Release(Second));
        Check(a.Advance(default));
        Until(() => alpha.Session.Verified.Tick == 22, Drive);
        Check(alpha.Session.Verified.PlayerAt(1) == default);
        using var fresh = Shop();
        using var c = new LocalClient<Tap>(fresh.Session, Rules);
        c.Connect(server.Port);
        Until(() => c.Connected, () => { Drive(); c.Pump(); });
        Check(c.Player.Id > Second.Id && c.Advance(new Tap(3)) && a.Advance(default));
        Until(() => fresh.Session.Verified.Tick == 23 && alpha.Session.Verified.Tick == 23, () => { Drive(); c.Pump(); });
        Check(alpha.Session.Verified.PlayerAt(1) == c.Player && Digest(fresh.Session.Verified) == Digest(host.Session.Verified));
    }

    private static void Admission(RoomTransport transport) {
        using var host = Shop();
        using var server = new LocalServer<Tap>(host.Session, Rules, options: Waiting with { Transport = transport });
        using var game = Shop();
        using var player = new LocalClient<Tap>(game.Session, Rules, transport: transport);
        player.Connect(server.Port);
        Until(() => player.Connected, () => { server.Pump(); player.Pump(); });
        Check(server.IsConnected(First) && server.CanJoin && server.CanWatch);
        server.Open = false;
        Check(!server.CanJoin && !server.CanWatch);
        using var visitor = Shop();
        using var attempt = new LocalClient<Tap>(visitor.Session, Rules, transport: transport);
        attempt.Connect(server.Port);
        try {
            Until(() => attempt.Connected, () => { server.Pump(); attempt.Pump(); });
            throw new InvalidOperationException("Admitted a stranger to a closed room.");
        } catch (RoomRejectedException refusal) {
            Check(refusal.Reason == "Room closed." && !attempt.Connected);
        }
        player.Disconnect();
        player.Connect(server.Port);
        Until(() => player.Connected, () => { server.Pump(); player.Pump(); });
        Check(server.IsConnected(First) && server.Connected == 1 && server.Rejected == 1);
    }

    private static void Retired(RoomTransport transport) {
        using var host = Shop();
        var options = Waiting with { MinimumPlayers = 1, SpectatorLimit = 1, Transport = transport };
        using var room = new LocalServer<Tap>(host.Session, Rules, options: options);
        using var game = Shop();
        using var player = new LocalClient<Tap>(game.Session, Rules, transport: transport);
        player.Connect(room.Port);
        void Drive() {
            room.Pump();
            player.Pump();
        }
        Until(() => player.Connected, Drive);
        player.Disconnect();
        Check(room.Release(First));
        player.Connect(room.Port);
        Throws<RoomRejectedException>(() => Until(() => player.Connected, Drive));
        Check(room.Connected == 0 && room.CanJoin);
        using var view = Shop();
        using var watch = new LocalClient<Tap>(view.Session, Rules, transport: transport);
        watch.Watch("127.0.0.1", room.Port);
        Until(() => watch.Connected, () => { room.Pump(); watch.Pump(); });
        Check(!room.CanWatch);
        watch.Disconnect();
        Until(() => room.CanWatch, room.Pump);
        using var fresh = Shop();
        using var guest = new LocalClient<Tap>(fresh.Session, Rules, transport: transport);
        guest.Connect(room.Port);
        Until(() => guest.Connected, () => { room.Pump(); guest.Pump(); });
        Check(guest.Player != First && room.CanJoin);
        room.Dispose();
        Throws<EndOfStreamException>(() => Until(() => !guest.Connected, guest.Pump));
    }

    // A 300 ms round trip outlasts the first retry. Doubling the wait lets one packet arrive unrepeated,
    // so the link measures the real round trip and stops sending every input several times.
    private static void SlowLink() {
        using var host = Start();
        using var client = Start();
        var options = Waiting with { MinimumPlayers = 1, Transport = RoomTransport.Datagram };
        using var room = new LocalServer<Tap>(host, Rules, options: options);
        using var link = new Unified.Testing.LossyLink(room.Port, new(DelayMs: 150, JitterMs: 0, Loss: 0), seed: 7);
        using var player = new LocalClient<Tap>(client, Rules, transport: RoomTransport.Datagram, inputBuffer: 16);
        player.Connect(link.Port);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(4)) {
            link.Pump();
            room.Pump();
            room.Step();
            player.Pump();
            if (player.CanAdvance && player.InputTick < clock.ElapsedMilliseconds * Rules.TickRate / 1000) {
                player.Advance(new Tap(1));
            }
            Thread.Sleep(1);
        }
        Check(
            player.RoundTripMs is > 250 and < 400 && player.RetryMs > 300,
            $"round trip {player.RoundTripMs:F0} ms, retry {player.RetryMs} ms"
        );
        Check(client.Verified.Tick > 60);
    }

    private static void Buffered(RoomTransport transport) {
        using var host = Start();
        using var client = Start();
        var slow = new Protocol<Tap>(42, 8, 2, Digest);
        var options = Waiting with { MinimumPlayers = 1, Transport = transport, HistoryBytes = 0 };
        using var room = new LocalServer<Tap>(host, slow, options: options);
        // A changing roster plays the entry on the join tick, here tick 1.
        using var player = new LocalClient<Tap>(client, slow, transport: transport, inputBuffer: 8) { Entry = new Tap(1) };
        player.Connect(room.Port);
        void Pump() {
            room.Pump();
            player.Pump();
        }
        Until(() => player.Connected, Pump);
        int awards = 0;
        client.Events<int>().Confirmed += _ => awards++;
        int window = client.PredictionWindow;
        for (int tick = 1; tick <= window; tick++) {
            Check(player.Advance(new Tap(1)));
        }
        Check(!player.CanAdvance);
        // The join tick plays the entry without waiting, so the ones may run a tick past the window.
        int ones = player.InputTick;
        Until(() => room.Step(), room.Pump);
        Until(() => client.Verified.Tick == 1, Pump);
        // Pump makes one or more slots available after the referee consumes its backlog.
        while (!player.CanAdvance) {
            Until(() => room.Step(), room.Pump);
            int next = room.Tick;
            Until(() => client.Verified.Tick == next, Pump);
        }
        while (player.CanAdvance) {
            Check(player.Advance(new Tap(2)));
        }
        int last = player.InputTick;
        Check(last > client.Predicted.Tick && player.Lead == window);
        Until(() => room.Tick == last, () => { room.Pump(); room.Step(); });
        player.Disconnect();
        Until(() => room.Connected == 0, room.Pump);
        player.Connect(room.Port);
        Until(() => client.Verified.Tick == last, Pump);
        Check(awards == last && client.Verified.Singleton<Counter>().Points == First.Id * (ones + (last - ones) * 2));
        Check(Digest(client.Verified) == Digest(host.Verified));
    }

    private static void Journal() {
        using var host = Start();
        using var game = Start();
        using var server = new LocalServer<Tap>(host, Rules, options: Waiting with { MinimumPlayers = 1 });
        using var player = new LocalClient<Tap>(game, Rules);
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
        using var watch = new LocalClient<Tap>(spectator, Rules);
        int rewards = 0;
        spectator.Events<int>().Confirmed += _ => rewards++;
        watch.Watch("127.0.0.1", server.Port);
        Until(() => watch.Connected, () => { Drive(); watch.Pump(); });
        Check(!watch.Advance(default) && rewards == 0 && Digest(spectator.Verified) == Digest(host.Verified));
        Check(player.Advance(default));
        Until(() => spectator.Verified.Tick == 281, () => { Drive(); watch.Pump(); });
        Check(rewards == 1 && spectator.Verified.Tick == host.Verified.Tick);
    }

    private static void Diagnostics() {
        static Match<Inventory, Tap> Inspect(int price, short card) => new(2, frame => {
            ref var bag = ref frame.State;
            bag.Hand[3] = card;
            bag.Items = frame.CreateTable<Loot>(2);
            var items = frame.Edit(bag.Items);
            bag.Last = items.Add(new Loot(First, price, default));
        }, _ => { });
        using var expected = Inspect(17, 4);
        using var same = Inspect(17, 4);
        using var wrongRow = Inspect(18, 4);
        using var wrongCard = Inspect(17, 7);
        var correct = expected.Session.Verified;
        Check(correct.Difference(same.Session.Verified) == null);
        Check(correct.Difference(wrongRow.Session.Verified) == "Loot#1[0].Value 17 vs 18");
        Check(correct.Difference(wrongCard.Session.Verified) == "Inventory.Hand[3] 4 vs 7");
    }

    private static void Rebase(RoomTransport transport) {
        using var host = Shop();
        using var game = Shop(tick => tick is 1 or 3);
        using var room = new LocalServer<Tap>(host.Session, Rules, options: Waiting with { MinimumPlayers = 1, Transport = transport });
        using var player = new LocalClient<Tap>(game.Session, Rules, transport: transport);
        int awards = 0, resets = 0;
        game.Session.Events<int>().Confirmed += _ => awards++;
        player.Resynchronized += _ => resets++;
        player.Connect(room.Port);
        void Drive() {
            room.Pump();
            player.Pump();
        }
        Until(() => player.Connected, Drive);
        Check(player.Advance(default) && player.Advance(new Tap(1)));
        Until(() => room.Step(), room.Pump);
        Until(() => player.Connected && player.Repairs == 1, Drive);
        Check(awards == 0 && resets == 1 && player.InputTick == 2);
        Check(player.LastMismatch?.Contains("Inventory.Active True vs False") == true);
        Check(Digest(game.Session.Verified) == Digest(host.Session.Verified));
        Until(() => room.Step(), room.Pump);
        Until(() => game.Session.Verified.Tick == 2, Drive);
        Check(awards == 1 && Digest(game.Session.Verified) == Digest(host.Session.Verified));

        // Do not repeatedly conceal a broken simulation by pulling new snapshots.
        Check(player.Advance(default));
        Until(() => room.Step(), room.Pump);
        Throws<InvalidDataException>(() => Until(() => game.Session.Verified.Tick == 3, Drive));
        Check(!player.Connected && awards == 1 && resets == 1);
    }

    private static void Repair() {
        using var host = Shop();
        bool fault = true;
        using var game = Shop(tick => tick == 1 && fault);
        using var server = new LocalServer<Tap>(host.Session, Rules, options: Waiting with { MinimumPlayers = 1 });
        using var player = new LocalClient<Tap>(game.Session, Rules);
        int retracted = 0, awarded = 0;
        game.Session.Events<int>().Retracted += e => {
            Check(e.Value == -1);
            retracted++;
        };
        game.Session.Events<int>().Confirmed += e => {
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
        Check(player.LastMismatch?.Contains("Inventory.Active True vs False") == true);
        Check(player.Repairs == 1 && awarded == 1 && retracted == 1 && Digest(game.Session.Verified) == Digest(host.Session.Verified));
    }
}
