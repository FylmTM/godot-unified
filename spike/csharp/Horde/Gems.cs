namespace Horde;

/// <summary>XP gems and level-ups.</summary>
public static class Gems
{
    /// <summary>A gem within GemMagnet of an alive hero flies to the nearest at GemSpeed; within GemPickup it is theirs.</summary>
    public static void Pull(ref Tick t)
    {
        ref State state = ref t.State;
        foreach (Handle<Gem> handle in state.Gems.Live())
        {
            ref Gem gem = ref state.Gems[handle];
            Player best = default;
            FP bestSq = Tuning.GemMagnet * Tuning.GemMagnet;
            foreach (Player player in t.Present())
            {
                ref Hero hero = ref t.Data(player);
                if (!hero.Alive) continue;
                FP distanceSq = FPMath.LengthSq(hero.Pos - gem.Pos);
                if (distanceSq < bestSq)
                {
                    best = player;
                    bestSq = distanceSq;
                }
            }
            if (best == default) continue;
            ref Hero nearest = ref t.Data(best);
            if (bestSq < Tuning.GemPickup * Tuning.GemPickup)
            {
                nearest.Xp += gem.Value;
                t.Emit(new EventGemCollected { Gem = handle, Position = Position.Of(gem.Pos), Xp = gem.Value, Player = best });
                state.Gems.Despawn(handle);
                continue;
            }
            gem.Pos += FPMath.Normalize(nearest.Pos - gem.Pos) * (Tuning.GemSpeed * t.Dt);
        }
    }

    /// <summary>The XP a hero at <paramref name="level"/> needs for the next.</summary>
    public static int XpToNext(int level) => Tuning.XpBase + Tuning.XpPerLevel * level;

    /// <summary>A hero with enough XP levels up (one level a tick): a pending pick, its event.</summary>
    public static void LevelUp(ref Tick t)
    {
        foreach (Player player in t.Present())
        {
            ref Hero hero = ref t.Data(player);
            if (!hero.Started || hero.Xp < XpToNext(hero.Level)) continue;
            hero.Xp -= XpToNext(hero.Level);
            hero.Level++;
            hero.PendingLevelUps++;
            t.Emit(new EventLevelUp { Player = player, Position = Position.Of(hero.Pos), Level = hero.Level });
        }
    }
}
