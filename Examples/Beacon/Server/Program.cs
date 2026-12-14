using System.Diagnostics;
using System.Net;
using Beacon;
using Unified;
using Unified.Net;

try {
    var room = new RoomOptions { Transport = args.Contains("--udp") ? RoomTransport.Datagram : RoomTransport.Tcp };
    args = args.Where(arg => arg != "--udp").ToArray();
    var rules = Rules.Standard;
    if (args is [.., "--rules", var file]) {
        rules = Rules.Load(file);
        args = args[..^2];
    }
    switch (args) {
        case [] or ["check"]:
            Verification.Check();
            break;
        case ["bench"]:
            Verification.Measure();
            break;
        case ["serve", var path, ..] when args.Length <= 4:
            int port = args.Length >= 3 ? int.Parse(args[2]) : Network.Port;
            var address = args.Length == 4 ? IPAddress.Parse(args[3]) : IPAddress.Loopback;
            Serve(path, new IPEndPoint(address, port), rules, room);
            break;
        case ["replay", var path]:
            Replay(path, rules);
            break;
        default:
            Console.Error.WriteLine("Use check, bench, serve <new-file> [port] [bind-ip] [--udp] or replay <file>. Append --rules <json>.");
            return 2;
    }
    return 0;
} catch (Exception error) {
    Console.Error.WriteLine(error);
    return 1;
}

static void Serve(string path, IPEndPoint endpoint, Rules rules, RoomOptions room) {
    using var game = Battle.Start(rules);
    var protocol = Network.Protocol(rules);
    using var server = new LocalServer<Controls>(game.Session, protocol, endpoint, room);
    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    using var record = server.Record(stream);
    Console.WriteLine($"Beacon listening on {endpoint.Address}:{server.Port} ({room.Transport}), waiting for two players.");
    Console.WriteLine($"Rules {protocol.Rules:x16}.");
    long period = Stopwatch.Frequency / Battle.Hz;
    long next = Stopwatch.GetTimestamp();
    int lastCount = 0;
    while (game.Verified.FinishedAt == 0) {
        server.Pump();
        if (server.Connected != lastCount) {
            lastCount = server.Connected;
            Console.WriteLine($"Tick {server.Tick}, {lastCount}/2 players connected.");
        }
        long now = Stopwatch.GetTimestamp();
        if (now >= next && server.Step()) {
            server.Pump();
            // Pause during a disconnect. Never spend the time away simulating a burst of catch-up ticks.
            next = Math.Max(next + period, now);
        } else {
            Thread.Sleep(1);
        }
    }
    if (!server.Drain(TimeSpan.FromSeconds(1))) {
        throw new TimeoutException("Timed out delivering the final battle result.");
    }
    Report(game);
}

static void Replay(string path, Rules rules) {
    using var stream = File.OpenRead(path);
    var replay = new Playback<Controls>(stream, Network.Protocol(rules));
    using var game = Battle.Start(rules);
    game.Session.Events<Effect>().Confirmed += notice => {
        if (notice.Value.Kind is EffectKind.Defeat or EffectKind.Victory or EffectKind.Breach) {
            Console.WriteLine($"{notice.Tick,5} {notice.Value.Kind}");
        }
    };
    while (replay.Step(game.Session)) { }
    Report(game);
}

static void Report(Match<BattleState, Controls> game) {
    ref readonly var state = ref game.Verified;
    var frame = game.Session.Verified;
    Console.WriteLine($"tick={frame.Tick} integrity={state.Integrity} defeated={state.Defeated} digest={StateHash.Match(frame):x16}");
}
