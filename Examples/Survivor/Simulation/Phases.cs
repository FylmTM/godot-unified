using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

internal static class Phases {
    /// <summary>
    /// Lobby to match on the tick an alive player's centre leaves the start circle. Match to over when every present
    /// player is dead at once, or back to the lobby when nobody is present. Over to the lobby after the hold.
    /// </summary>
    public static void Advance(Tick game, ArenaLevel level) {
        ref var arena = ref game.State;
        var characters = game.Edit(arena.Characters);
        int present = 0, alive = 0;
        foreach (var player in game.Players) {
            present++;
            alive += characters.Read(player).Alive ? 1 : 0;
        }
        switch (arena.Phase) {
            case Phase.Lobby:
                foreach (var player in game.Players) {
                    ref readonly var character = ref characters.Read(player);
                    var at = new Fix2(character.Position.X, character.Position.Z);
                    if (character.Alive && !at.IsWithin(Fix2.Zero, Tuning.StartRadius)) {
                        arena.Phase = Phase.Match;
                        arena.MatchStart = game.Tick;
                        arena.Wave = 0;
                        arena.OverHold.Stop();
                        game.Emit(new MatchStarted(player, character.Position));
                        break;
                    }
                }
                break;
            case Phase.Match:
                arena.Wave = (game.Tick - arena.MatchStart) / arena.Tuning.WaveTicks;
                if (present == 0) {
                    Reset(game, level);
                } else if (alive == 0 && !arena.Tuning.Endless) {
                    arena.Phase = Phase.Over;
                    arena.OverHold.Start(game.Tick, Tuning.OverHoldTicks);
                    bool raised = arena.Wave + 1 > arena.BestWave;
                    arena.BestWave = Math.Max(arena.BestWave, arena.Wave + 1);
                    arena.Result = new MatchOver(game.Tick - arena.MatchStart, arena.Wave + 1, arena.BestWave, raised);
                    game.Emit(arena.Result);
                }
                break;
            case Phase.Over:
                if (arena.OverHold.Expired(game.Tick)) {
                    Reset(game, level);
                }
                break;
        }
    }

    /// <summary>
    /// Back to the lobby. Every known player's progress starts fresh in their role, the items are rebuilt at their
    /// spots, present players warp to their start spots, and enemies, projectiles and gems go.
    /// </summary>
    public static void Reset(Tick game, ArenaLevel level) {
        ref var arena = ref game.State;
        var items = game.Edit(arena.Items);
        foreach (var id in items) {
            game.Frame.Destroy(items.Read(id).Body);
            items.Remove(id);
        }
        Clear(game.Edit(arena.Wrecks));
        Clear(game.Edit(arena.Enemies));
        Clear(game.Edit(arena.Projectiles));
        Clear(game.Edit(arena.Gems));
        for (int spot = 0; spot < level.ItemCount; spot++) {
            Barrels.Place(game, level, spot);
        }
        var characters = game.Edit(arena.Characters);
        foreach (var player in characters) {
            ref var character = ref characters.Edit(player);
            var body = character.Body;
            character = Character.Fresh(character.Role) with { Body = body, Pose = character.Pose };
        }
        foreach (var player in game.Players) {
            ref var character = ref characters.Edit(player);
            Players.Spawn(game, level, ref character, player);
            game.Emit(new PlayerRespawned(player, character.Position));
        }
        arena.Phase = Phase.Lobby;
        arena.MatchStart = 0;
        arena.Wave = 0;
        arena.OverHold.Stop();
    }

    private static void Clear<T>(TableEditor<T> rows) where T : unmanaged {
        foreach (var id in rows) {
            rows.Remove(id);
        }
    }
}
