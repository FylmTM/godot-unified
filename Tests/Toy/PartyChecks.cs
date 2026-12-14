using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    // The highest slot sets bit 31 and one combined row spans several datagrams.
    private readonly record struct Wide(byte Value) : IGameInput<Wide> {
        public static int Size => 256;
        public void Encode(Span<byte> destination) => destination.Fill(Value);
        public static Wide Decode(ReadOnlySpan<byte> source) {
            if (source.ContainsAnyExcept(source[0])) {
                throw new InvalidDataException("Partial controller input.");
            }
            return new(source[0]);
        }
    }

    private static void MaximumParty() {
        const int seats = 32;
        var rules = new Protocol<Wide>(42, 64, seats, Digest);
        static Session<Wide, int> StartGame() => new(seats, frame => frame.Add<Counter>(frame.Create()), frame => {
            ref var counter = ref frame.Singleton<Counter>();
            for (int slot = 0; slot < seats; slot++) {
                counter.Points += frame.Input(slot).Value * (slot + 1);
            }
        });
        using var referee = StartGame();
        using var couch = StartGame();
        using var server = new LocalServer<Wide, int>(referee, rules, options: new() { Transport = RoomTransport.Datagram });
        using var client = new LocalClient<Wide, int>(couch, rules, transport: RoomTransport.Datagram, localPlayers: seats);
        client.Connect(server.Port);
        void Pump() {
            server.Pump();
            server.Step();
            client.Pump();
        }
        Until(() => client.Connected, Pump);
        Check(client.LocalPlayers.Length == seats);
        var samples = new Wide[seats];
        int expected = 0;
        for (int i = 0; i < seats; i++) {
            samples[i] = new Wide((byte)i);
            expected += i * (i + 1);
        }
        Check(client.AdvanceParty(samples));
        Until(() => couch.Verified.Tick == 1, Pump);
        Check(couch.Verified.Singleton<Counter>().Points == expected && Digest(couch.Verified) == Digest(referee.Verified));
    }

    private static void SharedRoom(RoomTransport transport) {
        using var referee = Start();
        using var couch = Start();
        using var server = new LocalServer<Tap, int>(referee, Rules, options: new RoomOptions { Transport = transport });
        using var pair = new LocalClient<Tap, int>(couch, Rules, transport: transport, localPlayers: 2);
        int rewards = 0;
        couch.Confirmed += _ => rewards++;
        void Pump() {
            server.Pump();
            pair.Pump();
        }
        pair.Connect(server.Port);
        Until(() => pair.Connected, Pump);
        int window = couch.PredictionWindow;
        for (int i = 0; i < window; i++) {
            Check(pair.AdvanceParty([new(1), new(2)]));
        }
        Check(!pair.CanAdvance && couch.Verified.Tick == 0 && rewards == 0);
        for (int tick = 1; tick <= window; tick++) {
            Until(server.Step, Pump);
            Until(() => couch.Verified.Tick == tick, Pump);
            Check(rewards == tick && Digest(referee.Verified) == Digest(couch.Verified));
        }
        Check(pair.CanAdvance);
    }

    private static void Party(RoomTransport transport) {
        SharedRoom(transport);
        const int seats = 3;
        var rules = new Protocol<Tap>(42, 64, seats, Digest);
        static Session<Tap, int> Fresh() => Start(new PlayerRef[seats]);
        using var referee = Fresh();
        using var server = new LocalServer<Tap, int>(referee, rules, options: new RoomOptions { Transport = transport });
        using var stream = new MemoryStream();
        using var writer = server.Record(stream);
        using var spare = Fresh();
        using var other = Fresh();
        using var couch = Fresh();
        using var first = new LocalClient<Tap, int>(spare, rules, transport: transport);
        using var remote = new LocalClient<Tap, int>(other, rules, transport: transport);
        using var pair = new LocalClient<Tap, int>(couch, rules, transport: transport, localPlayers: 2);
        void Join(LocalClient<Tap, int> client) {
            client.Connect(server.Port);
            Until(() => client.Connected, () => { server.Pump(); client.Pump(); });
        }
        Check(pair.LocalPlayers.IsEmpty);
        Join(first);
        Join(remote);
        Throws<RoomRejectedException>(() => Join(pair));
        Check(server.Connected == 2 && pair.LocalPlayers.IsEmpty);
        Check(server.Release(first.Player));
        Join(pair);
        var members = pair.LocalPlayers.ToArray();
        Check(server.Connected == seats && members.Length == 2 && !members.Contains(first.Player));
        Throws<ArgumentException>(() => pair.Advance(default));
        Throws<InvalidDataException>(() => pair.AdvanceParty([new(1), new(4)]));
        Check(pair.InputTick == 0 && couch.Predicted.Tick == 0);
        void Pump() {
            server.Pump();
            pair.Pump();
            remote.Pump();
        }
        for (int tick = 1; tick <= 40; tick++) {
            Check(pair.AdvanceParty([new(1), new(2)]));
            if (tick == 5) {
                pair.Disconnect();
                using var fresh = Fresh();
                using var split = new LocalClient<Tap, int>(fresh, rules, pair.Ticket, transport);
                Throws<RoomRejectedException>(() => Join(split));
                Join(pair);
                Check(pair.LocalPlayers.SequenceEqual(members));
            }
            Check(!server.Step());
            Check(remote.Advance(new(3)));
            Until(server.Step, Pump);
            Until(() => couch.Verified.Tick == tick && other.Verified.Tick == tick, Pump);
            Check(couch.Verified.Singleton<Counter>().Points == tick * (members[0].Id + 2 * members[1].Id + 3 * remote.Player.Id));
        }
        Check(referee.Verified.PlayerAt(1) == remote.Player && referee.Verified.PlayerAt(2) == members[1]);
        using var restored = Fresh();
        using var cold = new LocalClient<Tap, int>(restored, rules, pair.Ticket, transport, localPlayers: 2);
        pair.Disconnect();
        Join(cold);
        Check(cold.LocalPlayers.SequenceEqual(members) && Digest(restored.Verified) == Digest(referee.Verified));
        Check(server.Release(members[1]) && !server.IsConnected(members[0]) && server.Connected == 1);
        writer.Dispose();
        using var replayed = Fresh();
        var replay = new Playback<Tap>(new MemoryStream(stream.ToArray()), rules);
        while (replay.Step(replayed)) { }
        Check(Digest(replayed.Verified) == Digest(referee.Verified));
    }
}
