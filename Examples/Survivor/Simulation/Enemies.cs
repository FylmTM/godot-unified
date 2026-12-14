using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

internal static class Enemies {
    private static readonly Fix Diagonal = Fix.Sqrt(Fix.FromRatio(1, 2));

    private static Fix2 Direction(int index) => index switch {
        0 => new(1, 0),
        1 => new(Diagonal, Diagonal),
        2 => new(0, 1),
        3 => new(-Diagonal, Diagonal),
        4 => new(-1, 0),
        5 => new(-Diagonal, -Diagonal),
        6 => new(0, -1),
        _ => new(Diagonal, -Diagonal)
    };

    /// <summary>
    /// During a match, a burst every SpawnEvery ticks on the spawn ring, growing with the wave up to a cap and with each
    /// present player past the first, never past the enemy cap. Direction, jitter and kind come from the spawn stream.
    /// </summary>
    public static void SpawnWaves(Tick game) {
        ref var arena = ref game.State;
        var tuning = arena.Tuning;
        if (arena.Phase != Phase.Match || (game.Tick - arena.MatchStart) % tuning.SpawnEvery != 0) {
            return;
        }
        int present = Math.Max(game.Players.Count, 1);
        int count = Math.Min(tuning.SpawnBase + arena.Wave * tuning.SpawnPerWave, tuning.SpawnCap);
        count = count * (100 + tuning.ExtraPlayerPercent * (present - 1)) / 100;
        for (int i = 0; i < count; i++) {
            SpawnOnRing(game, Tuning.SpawnKind(arena.Spawns.Next(10)));
        }
    }

    /// <summary>One enemy at a jittered point of the spawn ring, unless the enemy cap is reached.</summary>
    public static void SpawnOnRing(Tick game, EnemyKind kind) {
        ref var arena = ref game.State;
        if (game.Edit(arena.Enemies).Count >= arena.Tuning.EnemyCap) {
            return;
        }
        const int steps = 1024;
        var direction = Direction(arena.Spawns.Next(8));
        var jitter = new Fix2(
            Fix.FromRatio(arena.Spawns.Next(-steps, steps + 1), steps),
            Fix.FromRatio(arena.Spawns.Next(-steps, steps + 1), steps)
        );
        Add(game, kind, direction * Tuning.SpawnRing + jitter * Tuning.SpawnJitter);
    }

    /// <summary>Health grows by the tuning's percentage per wave.</summary>
    private static void Add(Tick game, EnemyKind kind, Fix2 position) {
        ref var arena = ref game.State;
        int health = Tuning.Stats(kind).Health * (100 + arena.Tuning.HealthPercentPerWave * arena.Wave) / 100;
        var enemies = game.Edit(arena.Enemies);
        enemies.TryAdd(new Enemy { Position = position, Kind = kind, Health = health, Born = game.Tick }, out _);
    }

    /// <summary>Spread a fixed population over the arena for an endless match.</summary>
    public static void Populate(Tick game, int population) {
        ref var arena = ref game.State;
        arena.Phase = Phase.Match;
        var place = RandomStream.For(arena.Seed, (ulong)population);
        const int centimetres = 100;
        for (int i = 0; i < population; i++) {
            var x = Fix.FromRatio(place.Next(-Tuning.BenchHalf * centimetres, Tuning.BenchHalf * centimetres), centimetres);
            var z = Fix.FromRatio(place.Next(-Tuning.BenchHalf * centimetres, Tuning.BenchHalf * centimetres), centimetres);
            Add(game, Tuning.SpawnKind(place.Next(10)), new Fix2(x, z));
        }
    }

    /// <summary>
    /// Each enemy seeks the nearest alive player, kept apart from overlapping neighbours, then moves, pushed out of the
    /// pillars and kept inside the walls. One standing on a crate or barrel is slowed. Each enemy checks that every
    /// ClimbCheckTicks, staggered by its slot, and casts a ray only where an item stands.
    /// </summary>
    public static void Steer(Tick game, ArenaLevel level, Scratch scratch) {
        ref var arena = ref game.State;
        var enemies = game.Edit(arena.Enemies);
        Fill(scratch.Grid, enemies);
        Span<Target> targets = stackalloc Target[Game.Slots];
        targets = targets[..Players.Targets(game, targets)];
        foreach (var id in enemies) {
            ref var enemy = ref enemies.Edit(id);
            var stats = Tuning.Stats(enemy.Kind);
            if ((game.Tick + id.Index) % Tuning.ClimbCheckTicks == 0) {
                enemy.Climbing = OnItem(game, enemy.Position);
            }
            var speed = enemy.Climbing ? stats.Speed * Tuning.ClimbSlowdown : stats.Speed;
            var desired = Fix2.Zero;
            if (Nearest(targets, enemy.Position) is int nearest and >= 0) {
                desired = (targets[nearest].Position - enemy.Position).Normalized() * speed;
            }
            var separation = Fix2.Zero;
            foreach (var other in scratch.Grid.Within(enemy.Position, stats.Radius + Tuning.LargestEnemyRadius)) {
                if (other.Value.Enemy == id) {
                    continue;
                }
                var away = enemy.Position - other.Position;
                var reach = stats.Radius + other.Value.Radius;
                var distance = away.LengthSquared();
                if (distance > Fix.Zero && distance < reach * reach) {
                    separation += away * (Tuning.Separation / distance);
                }
            }
            var velocity = enemy.Velocity * (Fix.One - Tuning.Steer) + (desired + separation) * Tuning.Steer;
            var limit = speed * Tuning.Overspeed;
            if (velocity.LengthSquared() > limit * limit) {
                velocity = velocity.Normalized() * limit;
            }
            scratch.Velocities[id.Index] = velocity;
        }
        foreach (var id in enemies) {
            ref var enemy = ref enemies.Edit(id);
            var radius = Tuning.Stats(enemy.Kind).Radius;
            enemy.Velocity = scratch.Velocities[id.Index];
            var position = enemy.Position + enemy.Velocity / Tuning.Hz;
            foreach (var pillar in level.Pillars) {
                position = PushOut(position, pillar, radius);
            }
            var edge = level.Inner - radius;
            enemy.Position = new Fix2(Fix.Clamp(position.X, -edge, edge), Fix.Clamp(position.Y, -edge, edge));
        }
    }

    /// <summary>Index the enemies by position. Projectiles rebuild it after enemies have moved.</summary>
    public static void Fill(SpatialGrid<Neighbor> grid, TableEditor<Enemy> enemies) {
        grid.Clear();
        foreach (var id in enemies) {
            ref readonly var enemy = ref enemies.Read(id);
            grid.Add(new Neighbor(id, Tuning.Stats(enemy.Kind).Radius), enemy.Position);
        }
    }

    /// <summary>The index of the nearest target, the lowest slot on ties, or -1 without targets.</summary>
    public static int Nearest(ReadOnlySpan<Target> targets, Fix2 from) {
        int best = -1;
        var closest = Fix.Zero;
        for (int i = 0; i < targets.Length; i++) {
            var distance = (targets[i].Position - from).LengthSquared();
            if (best < 0 || distance < closest) {
                best = i;
                closest = distance;
            }
        }
        return best;
    }

    /// <summary>Move a circle out of a box along the axis it is least deep in.</summary>
    private static Fix2 PushOut(Fix2 position, Footprint box, Fix radius) {
        var extent = new Fix2(box.Half.X + radius, box.Half.Y + radius);
        var offset = position - box.Center;
        var depthX = extent.X - Fix.Abs(offset.X);
        var depthZ = extent.Y - Fix.Abs(offset.Y);
        if (depthX <= Fix.Zero || depthZ <= Fix.Zero) {
            return position;
        }
        if (depthX < depthZ) {
            var x = offset.X >= Fix.Zero ? box.Center.X + extent.X : box.Center.X - extent.X;
            return new Fix2(x, position.Y);
        }
        var z = offset.Y >= Fix.Zero ? box.Center.Y + extent.Y : box.Center.Y - extent.Y;
        return new Fix2(position.X, z);
    }

    /// <summary>Whether an enemy here stands on a crate or barrel. The ray is cast only inside an item's footprint.</summary>
    private static bool OnItem(Tick game, Fix2 at) {
        var items = game.Edit(game.State.Items);
        foreach (var id in items) {
            ref readonly var item = ref items.Read(id);
            var reach = item.Kind == ItemKind.Barrel ? Tuning.BarrelReach : Tuning.CrateReach;
            if (Fix.Abs(at.X - item.Position.X) <= reach && Fix.Abs(at.Y - item.Position.Z) <= reach) {
                return Bodies.StandsHigh(game.Frame, at);
            }
        }
        return false;
    }

    /// <summary>
    /// An enemy touching an alive player hurts them, then waits out its contact cooldown. A player who fell earlier in
    /// the tick is skipped, so the enemy hurts the next one it touches.
    /// </summary>
    public static void HurtPlayers(Tick game) {
        Span<Target> targets = stackalloc Target[Game.Slots];
        targets = targets[..Players.Targets(game, targets)];
        var enemies = game.Edit(game.State.Enemies);
        foreach (var id in enemies) {
            ref var enemy = ref enemies.Edit(id);
            if (enemy.Cooldown > 0) {
                enemy.Cooldown--;
                continue;
            }
            var stats = Tuning.Stats(enemy.Kind);
            foreach (var target in targets) {
                if (enemy.Position.IsWithin(target.Position, stats.Radius + Tuning.PlayerRadius) &&
                    Players.Damage(game, target.Player, stats.Damage)) {
                    enemy.Cooldown = Tuning.ContactCooldownTicks;
                    break;
                }
            }
        }
    }

    /// <summary>An enemy at zero health dies and drops a gem worth its XP. With no room for a gem, the nearest player gets it.</summary>
    public static void Kill(Tick game) {
        ref var arena = ref game.State;
        Span<Target> targets = stackalloc Target[Game.Slots];
        targets = targets[..Players.Targets(game, targets)];
        var characters = game.Edit(arena.Characters);
        var enemies = game.Edit(arena.Enemies);
        var gems = game.Edit(arena.Gems);
        foreach (var id in enemies) {
            var enemy = enemies.Read(id);
            if (enemy.Health > 0) {
                continue;
            }
            game.Emit(new EnemyDied(id, enemy.Kind, enemy.Position));
            enemies.Remove(id);
            int xp = Tuning.Stats(enemy.Kind).Xp;
            if (!gems.TryAdd(new Gem(enemy.Position, xp, game.Tick), out _) && Nearest(targets, enemy.Position) is int nearest and >= 0) {
                characters.Edit(targets[nearest].Player).Xp += xp;
            }
        }
    }
}
