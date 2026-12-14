using Unified;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

public partial class Main {
    private static void CheckParty(RoomTransport transport) {
        var rules = Rules.Standard with { Duration = Battle.Hz };
        var protocol = Network.Protocol(rules);
        int accepted = 0;
        var samples = new Dictionary<PlayerRef, int>();
        Controls Read(int tick, PlayerRef player) {
            if (tick != samples.GetValueOrDefault(player) + 1) {
                throw new InvalidOperationException("Controller sampled out of order.");
            }
            samples[player] = tick;
            return Controls.Companion(tick, player);
        }
        using var game = Battle.Start(rules).Listen(
            protocol,
            Read,
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0),
            state => state.FinishedAt > 0,
            new RoomOptions { Transport = transport },
            localPlayers: 2
        );
        game.Accepted += () => accepted++;
        long deadline = Environment.TickCount64 + 5000;
        while (!game.Finished && Environment.TickCount64 < deadline) {
            game.Tick();
        }
        if (!game.Finished || game.VerifiedTick != rules.Duration || game.LocalPlayers.Length != 2 || samples.Count != 2 ||
            game.LocalPlayers[0] != game.LocalPlayer || samples.Values.Any(count => count != accepted)) {
            throw new InvalidOperationException($"Shared controller sampling failed with {transport}.");
        }
    }
}
