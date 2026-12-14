using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

/// <summary>
/// Dev orders run first in the tick, before anyone moves, and only when the host's Setup allows them. A shipped host
/// never does, so a guest that sends one changes nothing.
/// </summary>
internal static class Dev {
    /// <summary>The most enemies one spawn order adds. The enemy cap still applies.</summary>
    public const int SpawnMax = 64;

    public static void Apply(Tick game) {
        ref var arena = ref game.State;
        if (!arena.Setup.DevOrders) {
            return;
        }
        var characters = game.Edit(arena.Characters);
        foreach (var player in game.Players) {
            var orders = game.Input(player).Orders;
            for (int i = 0; i < orders.Count; i++) {
                var order = orders[i];
                switch (order.Kind) {
                    case OrderKind.GiveXp when characters.Contains(player):
                        characters.Edit(player).Xp += order.Amount;
                        break;
                    case OrderKind.SkipWave when arena.Phase == Phase.Match:
                        arena.MatchStart -= arena.Tuning.WaveTicks;
                        arena.Wave = (game.Tick - arena.MatchStart) / arena.Tuning.WaveTicks;
                        break;
                    case OrderKind.Spawn when arena.Phase == Phase.Match:
                        for (int spawned = 0; spawned < Math.Min((int)order.Amount, SpawnMax); spawned++) {
                            Enemies.SpawnOnRing(game, order.Enemy);
                        }
                        break;
                }
            }
        }
    }
}
