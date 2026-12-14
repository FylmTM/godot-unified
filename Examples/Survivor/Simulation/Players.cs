using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

/// <summary>An alive present player, gathered once for a pass over many enemies or gems.</summary>
internal readonly record struct Target(PlayerRef Player, Fix2 Position);

internal static class Players {
    private const ulong OfferKey = 2;

    /// <summary>
    /// A player who leaves loses their body and keeps their progress. Someone new starts fresh in the role they chose
    /// before joining. Both get a body at their slot's start spot with full health.
    /// </summary>
    public static void Arrive(Tick game, ArenaLevel level) {
        var characters = game.Edit(game.State.Characters);
        foreach (var player in game.Left) {
            ref var character = ref characters.Edit(player);
            game.Frame.Destroy(character.Body);
            character.Body = default;
            character.Alive = false;
            character.Respawn.Stop();
            character.Dash.Stop();
            game.Emit(new PlayerLeft(player));
        }
        foreach (var player in game.Joined) {
            ref var character = ref characters.GetOrAdd(player, default, out bool added);
            if (added) {
                character = Character.Fresh(game.Input(player).Role);
            }
            Spawn(game, level, ref character, player);
            game.Emit(new PlayerJoined(player, !added));
        }
    }

    /// <summary>Respawns, then movement at the player's speed, faster while dashing. Nobody respawns while the match is over.</summary>
    public static void Move(Tick game, ArenaLevel level) {
        ref var arena = ref game.State;
        var characters = game.Edit(arena.Characters);
        int now = game.Tick;
        foreach (var player in game.Players) {
            ref var character = ref characters.Edit(player);
            if (!character.Alive) {
                if (arena.Phase == Phase.Over || character.Respawn.Running(now)) {
                    continue;
                }
                Spawn(game, level, ref character, player);
                game.Emit(new PlayerRespawned(player, character.Position));
            }
            var input = game.Input(player);
            if (input.Dash && !character.DashCooldown.Running(now)) {
                character.Dash.Start(now, Tuning.DashTicks);
                character.DashCooldown.Start(now, Tuning.DashCooldownTicks);
            }
            var velocity = new Fix2(input.X, input.Z).Normalized() * character.Speed;
            if (character.Dash.Running(now)) {
                velocity *= Tuning.DashSpeedup;
            }
            Bodies.Drive(game.Frame, character.Body, velocity);
        }
    }

    /// <summary>Put a character at their slot's start spot with full health. A returning body is created, a dead one warps.</summary>
    public static void Spawn(Tick game, ArenaLevel level, ref Character character, PlayerRef player) {
        var spot = level.Spawns[game.SlotOf(player)];
        if (character.Body == default) {
            character.Body = Bodies.AddPlayer(game.Frame, spot);
        } else {
            Bodies.Warp(game.Frame, character.Body, spot);
        }
        character.Pose = game.Frame.Physics().Read(character.Body);
        character.Position = spot;
        character.Alive = true;
        character.Health = Tuning.PlayerHealth;
        character.Respawn.Stop();
    }

    /// <summary>The two cards offered for a level-up: a roll keyed by the player and the level, so the HUD can ask any time.</summary>
    public static (Upgrade First, Upgrade Second) Offers(ulong seed, PlayerRef player, int level) {
        var roll = RandomStream.For(seed ^ OfferKey, ((ulong)(uint)player.Id << 32) | (uint)level);
        int first = roll.Next(3);
        int second = roll.Next(2);
        if (second >= first) {
            second++;
        }
        return ((Upgrade)(first + 1), (Upgrade)(second + 1));
    }

    /// <summary>
    /// Each pick, in the order sent, takes the oldest pending level-up when it names that level, or none, and its card
    /// is offered. A pick for a level already taken is a double press and is refused rather than spent on the next level.
    /// </summary>
    public static void Pick(Tick game) {
        ref var arena = ref game.State;
        var characters = game.Edit(arena.Characters);
        foreach (var player in game.Players) {
            var orders = game.Input(player).Orders;
            for (int i = 0; i < orders.Count; i++) {
                if (orders[i].Kind == OrderKind.Pick) {
                    Choose(ref characters.Edit(player), Offers(arena.Seed, player, characters.Read(player).OldestPending), orders[i]);
                }
            }
        }
    }

    private static void Choose(ref Character character, (Upgrade First, Upgrade Second) offers, Order pick) {
        if (character.Pending <= 0 || pick.Level != 0 && pick.Level != character.OldestPending) {
            return;
        }
        if (pick.Pick != offers.First && pick.Pick != offers.Second) {
            return;
        }
        switch (pick.Pick) {
            case Upgrade.FireRate:
                character.FireInterval = Math.Max(character.FireInterval - Tuning.FireLevelUpTicks, Tuning.FireIntervalMinTicks);
                break;
            case Upgrade.Damage:
                character.DamageBonus += Tuning.DamageLevelUp;
                break;
            case Upgrade.MoveSpeed:
                character.Speed += Tuning.SpeedLevelUp;
                break;
        }
        character.Pending--;
    }

    public static bool Damage(Tick game, PlayerRef player, int amount) {
        var characters = game.Edit(game.State.Characters);
        ref var character = ref characters.Edit(player);
        if (!character.Alive) {
            return false;
        }
        character.Health -= amount;
        if (character.Health > 0) {
            return true;
        }
        character.Alive = false;
        character.Respawn.Start(game.Tick, Tuning.RespawnTicks);
        character.Dash.Stop();
        Bodies.Disable(game.Frame, character.Body);
        game.Emit(new PlayerDied(player, character.Position));
        return true;
    }

    /// <summary>The alive present players in slot order.</summary>
    public static int Targets(Tick game, Span<Target> targets) {
        var characters = game.Edit(game.State.Characters);
        int count = 0;
        foreach (var player in game.Players) {
            ref readonly var character = ref characters.Read(player);
            if (character.Alive) {
                targets[count++] = new Target(player, new Fix2(character.Position.X, character.Position.Z));
            }
        }
        return count;
    }

    /// <summary>A gem within reach of an alive player goes to the first in slot order.</summary>
    public static void CollectGems(Tick game) {
        Span<Target> targets = stackalloc Target[Game.Slots];
        targets = targets[..Targets(game, targets)];
        var characters = game.Edit(game.State.Characters);
        var gems = game.Edit(game.State.Gems);
        foreach (var id in gems) {
            var gem = gems.Read(id);
            foreach (var target in targets) {
                if (!gem.Position.IsWithin(target.Position, Tuning.GemReach)) {
                    continue;
                }
                ref var character = ref characters.Edit(target.Player);
                character.Xp += gem.Value;
                game.Emit(new GemCollected(id, target.Player, gem.Value, gem.Position));
                gems.Remove(id);
                break;
            }
        }
    }

    /// <summary>XP past the threshold becomes levels, each a pending level-up to pick.</summary>
    public static void LevelUp(Tick game) {
        ref var arena = ref game.State;
        var characters = game.Edit(arena.Characters);
        foreach (var player in game.Players) {
            ref var character = ref characters.Edit(player);
            while (character.Xp >= arena.Tuning.XpNext(character.Level)) {
                character.Xp -= arena.Tuning.XpNext(character.Level);
                character.Level++;
                character.Pending++;
                game.Emit(new LeveledUp(player, character.Level, character.Position));
            }
        }
    }
}
