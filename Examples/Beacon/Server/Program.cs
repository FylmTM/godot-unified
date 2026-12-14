using System.Diagnostics;
using Beacon;
using Unified;
using Unified.Net;

try {
    switch (args) {
        case [] or ["check"]:
            Verification.Check();
            break;
        case ["bench"]:
            Verification.Measure();
            break;
        case ["serve", var path, ..] when args.Length <= 3:
            Serve(path, args.Length == 3 ? int.Parse(args[2]) : Network.Port);
            break;
        case ["replay", var path]:
            Replay(path);
            break;
        default:
            Console.Error.WriteLine("Use check, bench, serve <new-file> [port], or replay <file>.");
            return 2;
    }
    return 0;
} catch (Exception error) {
    Console.Error.WriteLine(error);
    return 1;
}

static void Serve(string path, int port) {
    using var game = Battle.Start(Rules.Standard);
    var protocol = Network.Protocol(Rules.Standard);
    using var server = new LocalServer<Controls, Effect>(game.Session, protocol, port);
    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    using var record = new Recording<Controls>(stream, protocol);
    game.Session.Finalized += record.Append;
    Console.WriteLine($"Beacon listening on 127.0.0.1:{server.Port}, waiting for two players.");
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
    game.Session.Finalized -= record.Append;
    Report(game);
}

static void Replay(string path) {
    using var stream = File.OpenRead(path);
    var replay = new Playback<Controls>(stream, Network.Protocol(Rules.Standard));
    using var game = Battle.Start(Rules.Standard);
    game.Session.Confirmed += notice => {
        if (notice.Value.Kind is EffectKind.Defeat or EffectKind.Victory or EffectKind.Breach) {
            Console.WriteLine($"{notice.Tick,5} {notice.Value.Kind}");
        }
    };
    while (replay.Step(game.Session)) { }
    Report(game);
}

static void Report(Match<BattleState, Controls, Effect> game) {
    ref readonly var state = ref game.Verified;
    var frame = game.Session.Verified;
    Console.WriteLine($"tick={frame.Tick} integrity={state.Integrity} defeated={state.Defeated} digest={StateHash.Match(frame):x16}");
}
