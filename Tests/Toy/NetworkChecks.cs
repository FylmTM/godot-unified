using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    private readonly record struct Tap(byte Power) : IGameInput<Tap> {
        public static int Size => 1;
        public void Encode(Span<byte> destination) => destination[0] = Power;
        public static Tap Decode(ReadOnlySpan<byte> source) =>
            source[0] <= 3 ? new Tap(source[0]) : throw new InvalidDataException("Unknown power.");
    }

    private record struct Counter(int Points);
    private static readonly PlayerRef First = new(7), Second = new(12);
    // These checks drive the room as fast as they like and expect it to wait for every input.
    private static readonly RoomOptions Waiting = new() { LateInput = Timeout.InfiniteTimeSpan };
    private static readonly Protocol<Tap> Rules = new(42, 64, 2, Digest);

    private static ulong Digest(ReadOnlyFrame frame) => StateHash.Match(frame);
    private static Session<Tap> Start() => new([First, Second], frame => frame.Add<Counter>(frame.Create()), frame => {
        ref var state = ref frame.Singleton<Counter>();
        for (int i = 0; i < frame.SlotCount; i++) {
            var member = frame.PlayerAt(i);
            if (member != default) {
                state.Points += member.Id * frame.Input(member).Power;
            }
        }
        frame.Emit(state.Points);
    });

    internal static void Run() {
        RecordAndVerify();
        Loopback();
        BadHandshake();
        NetworkRecovery();
        ImpairedRoom();
    }

    private static void RecordAndVerify() {
        using var live = Start();
        live.VerifyRollback = true;
        using var stream = new MemoryStream();
        using (var record = new Recording<Tap>(stream, Rules)) {
            live.Finalized += record.Append;
            for (int tick = 1; tick <= 3; tick++) {
                Check(live.Advance());
            }
            Check(stream.Length == Protocol<Tap>.HeaderSize);
            live.Submit(1, 0, First, new Tap(1));
            live.Submit(1, 1, Second, default);
            live.Submit(2, 0, default, default);
            live.Submit(2, 1, First, new Tap(2));
            live.Submit(3, 0, Second, new Tap(1));
            live.Submit(3, 1, First, new Tap(3));
            live.Reconcile();
            live.Finalized -= record.Append;
        }
        byte[] data = stream.ToArray();
        using var replayed = Start();
        var scores = new List<int>();
        replayed.Events<int>().Confirmed += notice => scores.Add(notice.Value);
        var replay = new Playback<Tap>(new MemoryStream(data), Rules);
        while (replay.Step(replayed)) { }
        Check(scores.SequenceEqual([7, 21, 54]));
        Check(replayed.Verified.PlayerAt(1) == First && Digest(replayed.Verified) == Digest(live.Verified));
        Check(!replay.Step(replayed));
        scores.Clear();
        replay.Seek(replayed, 1);
        Check(replayed.Verified.Singleton<Counter>().Points == 7 && scores.Count == 0);
        Throws<ArgumentOutOfRangeException>(() => replay.Seek(replayed, 4));
        Check(replay.Step(replayed) && scores.SequenceEqual([21]));
        replay.Seek(replayed, 0);
        Check(replayed.Verified.Tick == 0 && replayed.Verified.PlayerAt(0) == First);
        replay.Seek(replayed, 3);
        Check(!replay.Step(replayed) && scores.SequenceEqual([21]) && Digest(replayed.Verified) == Digest(live.Verified));
        Throws<InvalidDataException>(() => new Playback<Tap>(new MemoryStream(data), new(43, 64, 2, Digest)));
        // A refused header names what moved, so a stale recording says whether to re-record or fix the launch.
        Check(Refusal(new(43, 64, 2, Digest)).Contains("rules") && Refusal(new(42, 32, 2, Digest)).Contains("tick rate 64 Hz"));
        Check(Refusal(new(42, 64, 3, Digest)).Contains("player count 2"));
        string Refusal(Protocol<Tap> other) {
            try {
                _ = new Playback<Tap>(new MemoryStream(data), other);
            } catch (InvalidDataException error) {
                return error.Message;
            }
            return "";
        }
        Throws<EndOfStreamException>(() => Replay(data[..^1]));
        Throws<InvalidDataException>(() => Replay([.. data, 0]));
        byte[] badInput = (byte[])data.Clone();
        badInput[Protocol<Tap>.HeaderSize + 8] = 4;
        Throws<InvalidDataException>(() => Replay(badInput));

        // A bad checksum must fail before this tick can award a point or enter a second recording.
        data[Protocol<Tap>.HeaderSize + Rules.RowSize - 1] ^= 1;
        using var broken = Start();
        int published = 0;
        broken.Events<int>().Emitted += _ => published++;
        broken.Events<int>().Retracted += _ => published++;
        broken.Events<int>().Confirmed += _ => published++;
        broken.Finalized += (_, _) => published++;
        var corrupt = new Playback<Tap>(new MemoryStream(data), Rules);
        Throws<InvalidDataException>(() => corrupt.Step(broken));
        Check(published == 0 && broken.Verified.Tick == 0);
        Throws<InvalidOperationException>(() => broken.Advance());
    }

    private static void Replay(byte[] data) {
        using var session = Start();
        var replay = new Playback<Tap>(new MemoryStream(data), Rules);
        while (replay.Step(session)) { }
    }

    private static void Loopback() {
        using var referee = Start();
        using var left = Start();
        using var right = Start();
        using var server = new LocalServer<Tap>(referee, Rules, options: Waiting);
        using var a = new LocalClient<Tap>(left, Rules);
        using var b = new LocalClient<Tap>(right, Rules);
        var awards = new List<int>();
        var confirmations = new List<int>();
        int cancelled = 0;
        right.Events<int>().Retracted += _ => cancelled++;
        right.Events<int>().Confirmed += e => confirmations.Add(e.Value);
        referee.Events<int>().Confirmed += e => awards.Add(e.Value);
        Check(!a.Advance(default));
        a.Connect(server.Port);
        Until(() => a.Connected, () => { server.Pump(); a.Pump(); });
        Check(a.Player == First && !server.Step());
        b.Connect(server.Port);
        Until(() => b.Connected, () => { server.Pump(); b.Pump(); });
        Check(b.Player == Second);
        Throws<InvalidDataException>(() => a.Advance(new Tap(4)));

        for (int i = 0; i < left.PredictionWindow; i++) {
            Check(a.Advance(new Tap(1)) && b.Advance(new Tap(2)));
        }
        Check(!b.Advance(default));
        Until(() => server.Tick == 4, () => { server.Pump(); server.Step(); });
        // B loses the connection with four unreceived final rows and four inputs ahead of the server.
        b.Disconnect();
        Until(() => server.Connected == 1, server.Pump);
        Check(!server.Step() && right.Verified.Tick == 0 && !b.Advance(default));
        using var stranger = Start();
        using var replacement = new LocalClient<Tap>(stranger, Rules);
        replacement.Connect(server.Port);
        Throws<RoomRejectedException>(() => Until(() => replacement.Connected, () => { server.Pump(); replacement.Pump(); }));
        Check(server.Connected == 1);
        b.Connect(server.Port);
        void Drive() {
            server.Pump();
            a.Pump();
            b.Pump();
            server.Step();
        }
        Until(() => left.Verified.Tick == 8 && right.Verified.Tick == 8, Drive);
        Check(b.Player == Second && cancelled > 0);
        using var recording = new MemoryStream();
        using var writer = server.Record(recording);
        Throws<InvalidOperationException>(() => server.Record(Stream.Null));
        for (int i = 9; i <= 80; i++) {
            Check(a.Advance(new Tap((byte)(i % 3))));
            Check(b.Advance(new Tap((byte)(i % 4))));
            Until(() => left.Verified.Tick == i && right.Verified.Tick == i, Drive);
        }
        writer.Dispose();
        recording.Position = 0;
        using var reviewed = Start();
        var replay = new Playback<Tap>(recording, Rules);
        while (replay.Step(reviewed)) { }
        Check(Digest(reviewed.Verified) == Digest(referee.Verified));
        Check(awards.Count == 80 && awards.SequenceEqual(confirmations));
        Check(Digest(left.Verified) == Digest(right.Verified) && Digest(left.Verified) == Digest(referee.Verified));
    }

    private static void BadHandshake() {
        using var session = Start();
        using var server = new LocalServer<Tap>(session, Rules, options: Waiting);
        using var socket = new TcpClient();
        socket.Connect(IPAddress.Loopback, server.Port);
        var stream = socket.GetStream();
        var garbage = new byte[Unified.Net.Channel.HelloSize + 1];
        stream.Write(garbage.AsSpan(0, 3));
        server.Pump();
        Check(server.Connected == 0 && server.Rejected == 0);
        stream.Write(garbage.AsSpan(3));
        Until(() => server.Rejected == 1, server.Pump);
        using var game = Start();
        // A build whose digest differs takes the room's state and then fails to verify it.
        using var mismatched = new LocalClient<Tap>(game, new(42, 64, 2, _ => 99));
        mismatched.Connect(server.Port);
        Throws<InvalidDataException>(() => Until(() => mismatched.Connected, () => { server.Pump(); mismatched.Pump(); }));
        mismatched.Dispose();
        Until(() => server.Connected == 0, server.Pump);
    }

    private static void Until(Func<bool> done, Action drive) {
        long start = Stopwatch.GetTimestamp();
        while (!done()) {
            drive();
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 3) {
                throw new TimeoutException("Loopback session stalled.");
            }
            Thread.Yield();
        }
    }
}
