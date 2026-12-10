using System;

namespace Horde;

/// <summary>Bolts, lightning, bombs and blasts.</summary>
public static class Weapons
{
    /// <summary>
    /// Each alive present hero's weapons fire on their own timers while the match runs: a fan of bolts at the nearest
    /// enemy within BoltRange, a lightning strike from the nearest within LightningRange, a bomb at the nearest within
    /// BombRange. A weapon with no target waits for one.
    /// </summary>
    public static void Fire(ref Tick t)
    {
        if (t.State.Phase != Phase.Match) return;
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (!hero.Alive) continue;
            byte slot = (byte)t.SlotOf(player);
            if (t.Done(hero.BoltReady)) FireBolts(ref t, ref hero, player, slot);
            if (t.Done(hero.LightningReady)) StrikeLightning(ref t, ref hero, player);
            if (t.Done(hero.BombReady)) ThrowBomb(ref t, ref hero, slot);
        }
    }

    /// <summary>A fan of BoltCount bolts centred on the nearest enemy, BoltSpreadTurns apart.</summary>
    private static void FireBolts(ref Tick t, ref Hero hero, Player player, byte slot)
    {
        ref State state = ref t.State;
        int target = Enemies.Nearest(ref t, hero.Pos, Tuning.BoltRange);
        if (target < 0) return;
        FPVector2 aim = FPMath.Normalize(state.Enemies[target].Pos - hero.Pos);
        for (int i = 0; i < hero.BoltCount; i++)
        {
            if (!state.Bolts.TrySpawn(out Handle<Bolt> handle)) break;
            FP offset = ((FP)i - (FP)(hero.BoltCount - 1) / 2) * Tuning.BoltSpreadTurns;
            state.Bolts[handle] = new Bolt
            {
                Pos = hero.Pos,
                Vel = FPMath.Rotate2(aim, offset) * Tuning.BoltSpeed,
                Life = Ticks.Of(Tuning.BoltLifeS, t.TickHz),
                LastHit = -1,
                Pierce = hero.BoltPierce,
                Slot = slot,
            };
        }
        t.StartTicks(ref hero.BoltReady, hero.BoltInterval);
        t.Emit(new EventBoltFired { Player = player, Position = Position.Of(hero.Pos), Count = hero.BoltCount });
    }

    /// <summary>
    /// From the hero to the nearest enemy in range, then on to the nearest not yet struck within LightningChainRange,
    /// up to Chains enemies: each takes LightningDamage, each link is an EventArc.
    /// </summary>
    private static void StrikeLightning(ref Tick t, ref Hero hero, Player player)
    {
        int[] struckBuffer = t.World.Struck;
        FPVector2 from = hero.Pos;
        FP range = Tuning.LightningRange;
        int struck = 0;
        while (struck < hero.Chains)
        {
            int target = Enemies.Nearest(ref t, from, range, struckBuffer.AsSpan(0, struck));
            if (target < 0) break;
            FPVector2 to = t.State.Enemies[target].Pos;
            t.Emit(new EventArc { Player = player, From = Position.Of(from), To = Position.Of(to), Link = (byte)struck });
            Enemies.Hit(ref t, target, Tuning.LightningDamage, Source.Lightning);
            struckBuffer[struck++] = target;
            from = to;
            range = Tuning.LightningChainRange;
        }
        if (struck > 0) t.Start(ref hero.LightningReady, Tuning.LightningIntervalS);
    }

    /// <summary>A bomb lobbed at the nearest enemy's spot, landing after BombFlightS.</summary>
    private static void ThrowBomb(ref Tick t, ref Hero hero, byte slot)
    {
        ref State state = ref t.State;
        int target = Enemies.Nearest(ref t, hero.Pos, Tuning.BombRange);
        if (target < 0) return;
        if (!state.Bombs.TrySpawn(out Handle<Bomb> handle)) return;
        ref Bomb bomb = ref state.Bombs[handle];
        bomb = new Bomb { From = hero.Pos, To = state.Enemies[target].Pos, Radius = hero.BlastRadius, Slot = slot };
        t.Start(ref bomb.Flight, Tuning.BombFlightS);
        t.Start(ref hero.BombReady, Tuning.BombIntervalS);
    }

    /// <summary>
    /// Each bolt moves, then hits the first enemy (grid order) it overlaps that it did not hit last: BoltDamage, one
    /// pierce spent. A bolt out of pierces or life, or out of the arena, is gone.
    /// </summary>
    public static void MoveBolts(ref Tick t)
    {
        ref State state = ref t.State;
        foreach (Handle<Bolt> handle in state.Bolts.Live())
        {
            ref Bolt bolt = ref state.Bolts[handle];
            bolt.Pos += bolt.Vel * t.Dt;
            bolt.Life--;
            int hit = BoltHit(ref t, in bolt);
            if (hit >= 0)
            {
                Enemies.Hit(ref t, hit, Tuning.BoltDamage, Source.Bolt);
                bolt.LastHit = hit;
                bolt.Pierce--;
            }
            bool outside = FPMath.Abs(bolt.Pos.X) > Tuning.ArenaHalf || FPMath.Abs(bolt.Pos.Y) > Tuning.ArenaHalf;
            if (bolt.Life == 0 || bolt.Pierce == 0 || outside) state.Bolts.Despawn(handle);
        }
    }

    /// <summary>The first alive enemy (grid order) a bolt overlaps, other than the one it hit last (-1: none).</summary>
    private static int BoltHit(ref Tick t, ref readonly Bolt bolt)
    {
        ref State state = ref t.State;
        foreach (ReadOnlySpan<int> row in t.World.Grid.Near(bolt.Pos))
        foreach (int index in row)
        {
            ref Enemy enemy = ref state.Enemies[index];
            if (index == bolt.LastHit || enemy.Hp <= 0) continue;
            FP reach = Tuning.BoltRadius + Tuning.Enemy[(int)enemy.Kind].Radius;
            if (FPMath.LengthSq(enemy.Pos - bolt.Pos) < reach * reach) return index;
        }
        return -1;
    }

    /// <summary>A bomb whose flight ran out lands: a blast that deals BlastDamage to every alive enemy within its radius.</summary>
    public static void FlyBombs(ref Tick t)
    {
        ref State state = ref t.State;
        foreach (Handle<Bomb> handle in state.Bombs.Live())
        {
            ref Bomb bomb = ref state.Bombs[handle];
            if (!t.Done(bomb.Flight)) continue;
            FPVector2 pos = bomb.To;
            FP radius = bomb.Radius;
            byte slot = bomb.Slot;
            state.Bombs.Despawn(handle);
            foreach (ReadOnlySpan<int> row in t.World.Grid.Box(pos - radius, pos + radius))
            foreach (int index in row)
            {
                ref Enemy enemy = ref state.Enemies[index];
                FP reach = radius + Tuning.Enemy[(int)enemy.Kind].Radius;
                if (FPMath.LengthSq(enemy.Pos - pos) < reach * reach) Enemies.Hit(ref t, index, Tuning.BlastDamage, Source.Blast);
            }
            t.Emit(new EventBombLanded { Position = Position.Of(pos), Radius = radius });
            if (state.Blasts.TrySpawn(out Handle<Blast> blastHandle))
            {
                ref Blast blast = ref state.Blasts[blastHandle];
                blast = new Blast { Pos = pos, Radius = radius, Slot = slot };
                t.Start(ref blast.Show, Tuning.BlastShowS);
            }
        }
    }

    /// <summary>A blast is gone once it has been shown for BlastShowS.</summary>
    public static void AgeBlasts(ref Tick t)
    {
        ref State state = ref t.State;
        foreach (Handle<Blast> handle in state.Blasts.Live())
        {
            if (t.Done(state.Blasts[handle].Show)) state.Blasts.Despawn(handle);
        }
    }
}
