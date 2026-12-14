using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

internal static class Weapons {
    /// <summary>
    /// Every fire interval, each alive player shoots at the nearest enemy within range. The interval keeps running
    /// while the player is dead.
    /// </summary>
    public static void Fire(Tick game) {
        ref var arena = ref game.State;
        var characters = game.Edit(arena.Characters);
        var enemies = game.Edit(arena.Enemies);
        var projectiles = game.Edit(arena.Projectiles);
        foreach (var player in game.Players) {
            ref var character = ref characters.Edit(player);
            if (!character.Alive || character.FireCooldown.Running(game.Tick)) {
                continue;
            }
            var from = new Fix2(character.Position.X, character.Position.Z);
            Fix range = Tuning.FireRange;
            var closest = range * range;
            Fix2? target = null;
            foreach (var id in enemies) {
                var position = enemies.Read(id).Position;
                var distance = (position - from).LengthSquared();
                if (distance < closest) {
                    target = position;
                    closest = distance;
                }
            }
            if (target is not { } aim) {
                continue;
            }
            var heading = (aim - from).Normalized();
            if (heading == Fix2.Zero) {
                continue;
            }
            var shot = new Projectile(
                character.Position,
                heading * Tuning.ProjectileSpeed,
                Tuning.ProjectileLifeTicks,
                Tuning.ProjectileDamage + character.DamageBonus
            );
            if (projectiles.TryAdd(shot, out _)) {
                character.FireCooldown.Start(game.Tick, character.FireInterval);
            }
        }
    }

    /// <summary>
    /// A projectile hits the lowest-slot enemy it reaches, else whatever its path crosses: the level, a crate or a
    /// barrel, which takes the damage. It expires after its life.
    /// </summary>
    public static void MoveProjectiles(Tick game, Scratch scratch) {
        ref var arena = ref game.State;
        var enemies = game.Edit(arena.Enemies);
        var projectiles = game.Edit(arena.Projectiles);
        var items = game.Edit(arena.Items);
        Enemies.Fill(scratch.Grid, enemies);
        foreach (var id in projectiles) {
            ref var shot = ref projectiles.Edit(id);
            var step = shot.Velocity / Tuning.Hz;
            var next = new Fix2(shot.Position.X, shot.Position.Z) + step;
            Handle<Enemy> hit = default;
            foreach (var near in scratch.Grid.Within(next, Tuning.ProjectileRadius + Tuning.LargestEnemyRadius)) {
                var enemy = near.Value.Enemy;
                bool lower = hit == default || enemy.Index < hit.Index;
                if (lower && enemies.Read(enemy).Health > 0 && next.IsWithin(near.Position, near.Value.Radius + Tuning.ProjectileRadius)) {
                    hit = enemy;
                }
            }
            if (hit != default) {
                ref var enemy = ref enemies.Edit(hit);
                enemy.Health -= shot.Damage;
                enemy.HitAt = game.Tick;
                projectiles.Remove(id);
                continue;
            }
            var path = new Fix3(step.X, Fix.Zero, step.Y);
            if (Bodies.Cast(game.Frame, shot.Position, path, out var body)) {
                foreach (var prop in items) {
                    ref var item = ref items.Edit(prop);
                    if (item.Body == body && item.Kind == ItemKind.Barrel) {
                        item.Health -= shot.Damage;
                    }
                }
                projectiles.Remove(id);
                continue;
            }
            shot.Position += path;
            shot.Life--;
            if (shot.Life <= 0) {
                projectiles.Remove(id);
            }
        }
    }
}
