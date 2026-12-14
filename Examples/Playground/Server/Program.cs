using System.Diagnostics;
using System.Net;
using Playground;
using Unified;
using Unified.Net;

try {
    var level = Simulation.LoadLevel(ref args);
    var options = new RoomOptions { Transport = args.Contains("--udp") ? RoomTransport.Datagram : RoomTransport.Tcp };
    args = args.Where(arg => arg != "--udp").ToArray();
    var scene = Scene.Stack;
    if (args is [.., "--gates"]) {
        scene = Scene.Gates;
        args = args[..^1];
    } else if (args is [.., "--course"]) {
        scene = Scene.Course;
        args = args[..^1];
    }
    var protocol = Simulation.Protocol(scene, level: level);
    using var game = Simulation.Create(scene, protocol.Slots, level);
    var session = game.Session;
    switch (args) {
        case ["serve", var output, ..] when args.Length <= 4:
            int port = args.Length >= 3 ? int.Parse(args[2]) : 32718;
            var address = args.Length == 4 ? IPAddress.Parse(args[3]) : IPAddress.Loopback;
            using (var room = new LocalServer<Shot, Hit>(session, protocol, new IPEndPoint(address, port), options))
            using (var stream = File.Open(output, FileMode.CreateNew, FileAccess.Write))
            using (var recording = room.Record(stream)) {
                Console.WriteLine($"{scene} waiting for two players on {address}:{room.Port} ({options.Transport}).");
                long period = Stopwatch.Frequency / Simulation.Hz;
                long next = Stopwatch.GetTimestamp();
                while (room.Tick < Simulation.OnlineTicks) {
                    room.Pump();
                    long now = Stopwatch.GetTimestamp();
                    if (now >= next && room.Step()) {
                        room.Pump();
                        next = Math.Max(next + period, now);
                    } else {
                        Thread.Sleep(1);
                    }
                }
                if (!room.Drain(TimeSpan.FromSeconds(1))) {
                    throw new TimeoutException("Timed out delivering the final playground result.");
                }
            }
            break;
        case ["replay", var input]:
            using (var stream = File.OpenRead(input)) {
                var replay = new Playback<Shot>(stream, protocol);
                while (replay.Step(session)) { }
            }
            break;
        default:
            Console.Error.WriteLine("Use serve <new-file> [port] [bind-ip] [--udp] or replay <file>. Append --gates or --course.");
            return 2;
    }
    Console.WriteLine($"{scene} tick={session.Verified.Tick} hits={game.Verified.Hits} digest={StateHash.Match(session.Verified):x16}");
    return 0;
} catch (Exception error) {
    Console.Error.WriteLine(error);
    return 1;
}
