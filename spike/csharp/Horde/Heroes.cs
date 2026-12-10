using System;
using System.Runtime.CompilerServices;

namespace Horde;

/// <summary>Joins, level-up picks, movement, damage, respawns and the phase.</summary>
public static class Heroes
{
    /// <summary>
    /// Someone new starts at level 1 near the centre, HeroSpawnSpacing apart by slot; someone who comes back keeps
    /// their hero.
    /// </summary>
    public static void PlaceNew(ref Tick t)
    {
        foreach (Player player in t.Joined)
        {
            ref Hero hero = ref t.Data(player);
            if (hero.Started) continue;
            Start(ref t, ref hero, t.SlotOf(player));
        }
    }

    /// <summary>A hero at level 1 (the bench's: with every weapon high), alive at its slot's start spot.</summary>
    public static void Start(ref Tick t, ref Hero hero, int slot)
    {
        byte warp = hero.Warp;
        hero = new Hero
        {
            Pos = new(((FP)slot - Tuning.HeroSpawnCentre) * Tuning.HeroSpawnSpacing, 0),
            Hp = Tuning.HeroHp,
            HpMax = Tuning.HeroHp,
            Speed = Tuning.HeroSpeed,
            Level = 1,
            BoltInterval = Ticks.Of(Tuning.BoltIntervalS, t.TickHz),
            BlastRadius = Tuning.BlastRadius,
            BoltCount = 1,
            BoltPierce = 1,
            Chains = Tuning.LightningChains,
            Alive = true,
            Started = true,
            Warp = (byte)(warp + 1),
        };
        if (t.State.BenchHold > 0)
        {
            hero.BoltCount = 5;
            hero.BoltPierce = 3;
            hero.BoltInterval = Tuning.BoltIntervalMinTicks * 2;
            hero.Chains = 8;
            hero.BlastRadius = Tuning.BlastRadius + 4 * Tuning.BlastRadiusLevelUp;
        }
        // Each hero's weapons start out of step with each other and with the other heroes'.
        t.StartTicks(ref hero.BoltReady, 1 + (uint)slot * 3);
        t.StartTicks(ref hero.LightningReady, 10 + (uint)slot * 7);
        t.StartTicks(ref hero.BombReady, 20 + (uint)slot * 11);
    }

    /// <summary>The players' commands: level-up picks and the dev spawns.</summary>
    public static void ApplyCommands(ref Tick t)
    {
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            foreach (Command command in t.Commands(player))
            {
                switch (command.Kind)
                {
                    case CommandKind.Pick:
                        PickUpgrade(ref t, ref hero, player, command.Upgrade);
                        break;
                    case CommandKind.DevSpawn:
                        for (int i = 0; i < command.Count; i++)
                        {
                            if (!Enemies.Spawn(ref t, command.EnemyKind, FPMath.Dir8[i % 8] * Tuning.SpawnRing)) break;
                        }
                        break;
                }
            }
        }
    }

    private const int UpgradeCount = 7;

    /// <summary>
    /// The three upgrades a hero's level-up to <paramref name="level"/> offers: a keyed roll naming no tick, so a HUD
    /// computes the same offer from the state it shows.
    /// </summary>
    public static (Upgrade, Upgrade, Upgrade) Offers(ulong seed, Player player, int level)
    {
        ulong key = player.Key;
        uint first = Rng.RollBelowAt(seed, 0, UpgradeCount, Roll.UpgradeOffer, key, level * 3);
        uint second = Rng.RollBelowAt(seed, 0, UpgradeCount - 1, Roll.UpgradeOffer, key, level * 3 + 1);
        uint third = Rng.RollBelowAt(seed, 0, UpgradeCount - 2, Roll.UpgradeOffer, key, level * 3 + 2);
        // Three distinct of the seven: the second skips the first, the third is the third-th of those left.
        int a = (int)first;
        int b = (a + 1 + (int)second) % UpgradeCount;
        int c = 0, left = (int)third;
        for (int upgrade = 0; upgrade < UpgradeCount; upgrade++)
        {
            if (upgrade == a || upgrade == b) continue;
            if (left == 0)
            {
                c = upgrade;
                break;
            }
            left--;
        }
        return ((Upgrade)a, (Upgrade)b, (Upgrade)c);
    }

    /// <summary>A pick takes the oldest pending level-up when it is one of its offers.</summary>
    public static void PickUpgrade(ref Tick t, ref Hero hero, Player player, Upgrade upgrade)
    {
        if (hero.PendingLevelUps <= 0) return;
        (Upgrade a, Upgrade b, Upgrade c) = Offers(t.Seed, player, hero.Level - hero.PendingLevelUps + 1);
        if (upgrade != a && upgrade != b && upgrade != c) return;
        switch (upgrade)
        {
            case Upgrade.BoltCount:
                hero.BoltCount++;
                break;
            case Upgrade.BoltPierce:
                hero.BoltPierce++;
                break;
            case Upgrade.FireRate:
                hero.BoltInterval = Math.Max(hero.BoltInterval - Tuning.BoltIntervalLevelUpTicks, Tuning.BoltIntervalMinTicks);
                break;
            case Upgrade.Chains:
                hero.Chains = (byte)Math.Min(hero.Chains + 1, Tuning.ChainMax - 1);
                break;
            case Upgrade.BombRadius:
                hero.BlastRadius += Tuning.BlastRadiusLevelUp;
                break;
            case Upgrade.MoveSpeed:
                hero.Speed += Tuning.HeroSpeedLevelUp;
                break;
            case Upgrade.MaxHp:
                hero.HpMax += Tuning.HeroHpLevelUp;
                hero.Hp = Math.Min(hero.Hp + Tuning.HeroHpLevelUp, hero.HpMax);
                break;
        }
        hero.PendingLevelUps--;
    }

    /// <summary>Each alive present hero moves at up to its speed in its stick's direction, kept inside the arena.</summary>
    public static void Move(ref Tick t)
    {
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (!hero.Alive)
            {
                hero.Vel = default;
                continue;
            }
            Input input = t.Input(player);
            hero.Vel = FPMath.Stick(input.Dx, input.Dy) * hero.Speed;
            FPVector2 pos = hero.Pos + hero.Vel * t.Dt;
            FP limit = Tuning.ArenaHalf - Tuning.HeroRadius;
            hero.Pos = FPMath.Clamp(pos, -limit, limit);
        }
    }

    /// <summary>
    /// An enemy touching an alive hero whose hurt cooldown is over deals its kind's damage (the first in grid order);
    /// at 0 HP the hero goes down. The bench's heroes take no damage.
    /// </summary>
    public static void Hurt(ref Tick t)
    {
        if (t.State.BenchHold > 0 || t.State.Phase != Phase.Match) return;
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (!hero.Alive || t.Running(hero.Hurt)) continue;
            int damage = TouchingDamage(ref t, hero.Pos);
            if (damage == 0) continue;
            hero.Hp -= damage;
            t.Start(ref hero.Hurt, Tuning.HeroHurtCooldownS);
            t.Emit(new EventHeroHurt { Player = player, Position = Position.Of(hero.Pos), Damage = damage });
            if (hero.Hp <= 0)
            {
                hero.Hp = 0;
                hero.Alive = false;
                t.Start(ref hero.Respawn, Tuning.HeroRespawnS);
                t.Emit(new EventHeroDown { Player = player, Position = Position.Of(hero.Pos) });
            }
        }
    }

    /// <summary>The damage of the first enemy (grid order) touching a hero at pos, 0 when none does.</summary>
    private static int TouchingDamage(ref Tick t, FPVector2 pos)
    {
        ref State state = ref t.State;
        foreach (ReadOnlySpan<int> row in t.World.Grid.Near(pos))
        foreach (int index in row)
        {
            ref Enemy enemy = ref state.Enemies[index];
            FP reach = Tuning.HeroRadius + Tuning.Enemy[(int)enemy.Kind].Radius;
            if (FPMath.LengthSq(enemy.Pos - pos) < reach * reach) return Tuning.Enemy[(int)enemy.Kind].Damage;
        }
        return 0;
    }

    /// <summary>A downed hero stands up at full HP where they fell when their respawn runs out (while the match runs).</summary>
    public static void RespawnDowned(ref Tick t)
    {
        if (t.State.Phase != Phase.Match) return;
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (hero.Alive || !hero.Started || !t.Fired(hero.Respawn)) continue;
            hero.Alive = true;
            hero.Hp = hero.HpMax;
            hero.Warp++;
        }
    }

    /// <summary>The position of the nearest alive present hero to pos (false: none), the lowest slot on ties.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool NearestPos(ref Tick t, FPVector2 pos, out FPVector2 nearest)
    {
        bool found = false;
        FP bestSq = default;
        nearest = default;
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (!hero.Alive) continue;
            FP distanceSq = FPMath.LengthSq(hero.Pos - pos);
            if (!found || distanceSq < bestSq)
            {
                found = true;
                bestSq = distanceSq;
                nearest = hero.Pos;
            }
        }
        return found;
    }

    /// <summary>
    /// Every present hero down while the match runs: over, and after OverHoldS the arena resets (the heroes start
    /// again at level 1, every table empties) and a new match begins.
    /// </summary>
    public static void AdvancePhase(ref Tick t)
    {
        ref State state = ref t.State;
        switch (state.Phase)
        {
            case Phase.Match:
            {
                state.Wave = (t.Time - state.MatchTick) / Ticks.Of(Tuning.WaveS, t.TickHz);
                bool anyPresent = false, anyAlive = false;
                foreach (Player player in t.Present())
                {
                    anyPresent = true;
                    anyAlive |= t.Data(player).Alive;
                }
                if (anyPresent && !anyAlive)
                {
                    state.Phase = Phase.Over;
                    t.Start(ref state.OverHold, Tuning.OverHoldS);
                    t.Emit(new EventMatchOver
                    {
                        DurationS = t.Dt * (int)(t.Time - state.MatchTick), // exact: no whole-tick count as an FP Wave = state.Wave, Kills = state.Kills,
                    });
                }
                break;
            }
            case Phase.Over:
            {
                if (!t.Fired(state.OverHold)) return;
                state.Phase = Phase.Match;
                state.MatchTick = t.Time;
                state.Wave = 0;
                state.Kills = 0;
                state.Enemies = default;
                state.Bolts = default;
                state.Bombs = default;
                state.Blasts = default;
                state.Gems = default;
                foreach (Player player in t.Present()) Start(ref t, ref t.Data(player), t.SlotOf(player));
                break;
            }
        }
    }
}
