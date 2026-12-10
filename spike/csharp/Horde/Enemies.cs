using System;

namespace Horde;

/// <summary>The neighbour grid, waves, steering and deaths.</summary>
public static class Enemies
{
    /// <summary>Rebuilds the grid from the alive enemies, walked in index order.</summary>
    public static void BuildGrid(Grid grid, ref EnemyTable enemies)
    {
        grid.Begin(new(World.GridOrigin, World.GridOrigin), World.GridCell, World.GridN, World.GridN);
        foreach (Handle<Enemy> handle in enemies.Live()) grid.Add((int)handle.Index, enemies[handle].Pos);
        grid.End();
    }

    /// <summary>
    /// While the match runs, a burst every SpawnEveryS of min(SpawnBase + SpawnPerWave × wave, SpawnCap) enemies, while
    /// fewer than EnemyCap are alive: each on SpawnRing in one of 8 directions plus up to SpawnJitter along each axis,
    /// its kind from SpawnKinds. The bench refills to its population instead, up to SpawnCap a tick.
    /// </summary>
    public static void SpawnWaves(ref Tick t)
    {
        ref State state = ref t.State;
        if (state.Phase != Phase.Match || t.PresentCount == 0) return;
        uint count, cap;
        if (state.BenchHold > 0)
        {
            cap = state.BenchHold;
            count = Tuning.SpawnCap;
        }
        else
        {
            if ((t.Time - state.MatchTick) % Ticks.Of(Tuning.SpawnEveryS, t.TickHz) != 0) return;
            cap = Tuning.EnemyCap;
            count = Math.Min(Tuning.SpawnBase + state.Wave * Tuning.SpawnPerWave, Tuning.SpawnCap);
        }
        for (int i = 0; i < count; i++)
        {
            if ((uint)state.Enemies.Count >= cap) break;
            FPVector2 direction = FPMath.Dir8[t.RollBelow(8, Roll.SpawnDirection, index: i)];
            var jitter = new FPVector2(t.RollUnit(Roll.SpawnJitterX, index: i), t.RollUnit(Roll.SpawnJitterY, index: i));
            FPVector2 pos = direction * Tuning.SpawnRing + (jitter * 2 - 1) * Tuning.SpawnJitter;
            EnemyKind kind = Tuning.SpawnKinds[t.RollBelow((uint)Tuning.SpawnKinds.Length, Roll.SpawnKind, index: i)];
            Spawn(ref t, kind, pos);
        }
    }

    /// <summary>Spawns an enemy of a kind at a position, its HP HpPctPerWave% more per wave; false when the table is full.</summary>
    public static bool Spawn(ref Tick t, EnemyKind kind, FPVector2 pos)
    {
        ref State state = ref t.State;
        if (!state.Enemies.TrySpawn(out Handle<Enemy> handle)) return false;
        state.Enemies[handle] = Fresh(kind, pos, state.Wave, t.Time);
        return true;
    }

    /// <summary>An enemy of a kind at a position, fresh, as of <paramref name="time"/>.</summary>
    public static Enemy Fresh(EnemyKind kind, FPVector2 pos, uint wave, GameTime time)
    {
        int hp = Tuning.Enemy[(int)kind].Hp * (100 + Tuning.HpPctPerWave * (int)wave) / 100;
        return new Enemy { Pos = pos, Hp = hp, HpMax = hp, SpawnTick = time, Kind = kind };
    }

    /// <summary>
    /// Seek the nearest alive hero plus separation from the enemies in the 3×3 grid cells around (old positions),
    /// blended in by EnemySteer and capped at EnemyOverspeed times the kind's speed; then move, kept inside the arena.
    /// </summary>
    public static void Steer(ref Tick t)
    {
        ref State state = ref t.State;
        Grid grid = t.World.Grid;
        Span<FPVector2> newVel = t.World.NewVel;
        EnemyStats[] stats = Tuning.Enemy;
        Span<Enemy> enemies = state.Enemies.Items;
        foreach (Handle<Enemy> handle in state.Enemies.Live())
        {
            ref Enemy enemy = ref enemies[(int)handle.Index];
            ref readonly EnemyStats kind = ref stats[(int)enemy.Kind];
            FPVector2 desired = default;
            if (Heroes.NearestPos(ref t, enemy.Pos, out FPVector2 heroPos))
            {
                desired = FPMath.Normalize(heroPos - enemy.Pos) * kind.Speed;
            }
            FPVector2 separation = default;
            int index = (int)handle.Index;
            foreach (ReadOnlySpan<int> row in grid.Near(enemy.Pos))
            foreach (int otherIndex in row)
            {
                if (otherIndex == index) continue;
                ref Enemy other = ref enemies[otherIndex];
                FPVector2 away = enemy.Pos - other.Pos;
                FP distanceSq = FPMath.LengthSq(away);
                FP reach = kind.Radius + stats[(int)other.Kind].Radius;
                if (distanceSq < reach * reach && distanceSq > Tuning.SeparationMinSq)
                {
                    separation += away * (Tuning.Separation / distanceSq);
                }
            }
            FPVector2 velocity = enemy.Vel * (1 - Tuning.EnemySteer) + (desired + separation) * Tuning.EnemySteer;
            newVel[index] = FPMath.ClampLength(velocity, kind.Speed * Tuning.EnemyOverspeed);
        }
        foreach (Handle<Enemy> handle in state.Enemies.Live())
        {
            ref Enemy enemy = ref state.Enemies[handle];
            enemy.Vel = newVel[(int)handle.Index];
            FPVector2 pos = enemy.Pos + enemy.Vel * t.Dt;
            FP limit = Tuning.ArenaHalf - stats[(int)enemy.Kind].Radius;
            enemy.Pos = FPMath.Clamp(pos, -limit, limit);
        }
    }

    /// <summary>
    /// Damages an enemy (its hit flash, a damage number). Its death waits for Kill, so a pass that hits several sees
    /// every enemy where it was.
    /// </summary>
    public static void Hit(ref Tick t, int index, int damage, Source source)
    {
        ref State state = ref t.State;
        ref Enemy enemy = ref state.Enemies[index];
        if (enemy.Hp <= 0) return; // already dying this tick
        enemy.Hp -= damage;
        enemy.HitTick = t.Time;
        t.Emit(new EventEnemyHit
        {
            Enemy = state.Enemies.HandleAt(index), Position = Position.Of(enemy.Pos), Damage = damage, Source = source,
        });
    }

    /// <summary>Each enemy at 0 HP dies: its event, a gem of its kind's XP where it stood (none when the gems are full).</summary>
    public static void Kill(ref Tick t)
    {
        ref State state = ref t.State;
        foreach (Handle<Enemy> handle in state.Enemies.Live())
        {
            ref Enemy enemy = ref state.Enemies[handle];
            if (enemy.Hp > 0) continue;
            FPVector2 pos = enemy.Pos;
            EnemyKind kind = enemy.Kind;
            t.Emit(new EventEnemyDied { Enemy = handle, Position = Position.Of(pos), EnemyKind = kind });
            state.Enemies.Despawn(handle);
            state.Kills++;
            if (state.Gems.TrySpawn(out Handle<Gem> gem))
            {
                state.Gems[gem] = new Gem { Pos = pos, Value = Tuning.Enemy[(int)kind].Xp, SpawnTick = t.Time };
            }
        }
    }

    /// <summary>
    /// The alive enemy nearest to pos within range (-1: none), the lowest index on ties, skipping those in skip.
    /// </summary>
    public static int Nearest(ref Tick t, FPVector2 pos, FP range, ReadOnlySpan<int> skip = default)
    {
        ref State state = ref t.State;
        int best = -1;
        FP bestSq = range * range;
        foreach (ReadOnlySpan<int> row in t.World.Grid.Box(pos - range, pos + range))
        foreach (int index in row)
        {
            ref Enemy enemy = ref state.Enemies[index];
            if (enemy.Hp <= 0 || skip.Contains(index)) continue;
            FP distanceSq = FPMath.LengthSq(enemy.Pos - pos);
            if (distanceSq < bestSq || (distanceSq == bestSq && best >= 0 && index < best))
            {
                best = index;
                bestSq = distanceSq;
            }
        }
        return best;
    }
}
