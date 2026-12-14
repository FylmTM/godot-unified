using Unified;

namespace Survivor;

public enum EnemyKind : byte { Grunt, Runner, Brute }
public enum ItemKind : byte { Crate, Barrel }
public enum Difficulty : byte { Normal, Hard }

/// <summary>What a player plays as. They choose before joining and keep it through resets.</summary>
public enum Role : byte { Gunner, Bruiser, Runner }

/// <summary>A level-up card. None means no pick this tick.</summary>
public enum Upgrade : byte { None, FireRate, Damage, MoveSpeed }

public readonly record struct EnemyStats(int Health, Fix Speed, Fix Radius, int Damage, int Xp);

/// <summary>
/// The pace of a match. It lives in state, so every peer and a late joiner share it. Play is the game, Stress the
/// dense spawner for checks, and Bench an endless match holding a fixed population.
/// </summary>
public record struct Tuning(
    int SpawnEvery,
    int SpawnBase,
    int SpawnPerWave,
    int SpawnCap,
    int ExtraPlayerPercent,
    int WaveTicks,
    int EnemyCap,
    int HealthPercentPerWave,
    int XpFirst,
    int XpStep,
    bool Endless = false
) {
    public const int Hz = 64;

    // Sizes
    public const int MaxEnemies = 1200;
    public const int MaxProjectiles = 512;
    public const int MaxGems = 1024;
    public const int MaxItems = 64;
    public const int MaxMembers = 16;

    // Arena, in metres
    public static readonly Fix StartRadius = Fix.FromRatio(7, 2);
    public const int SpawnRing = 27;
    public const int SpawnJitter = 1;
    public const int BenchHalf = 28;

    // Players
    public const int PlayerHealth = 100;
    public static readonly Fix PlayerSpeed = 6;
    public static readonly Fix PlayerRadius = Fix.FromRatio(45, 100);
    public const int RespawnTicks = 3 * Hz;
    public const int DashTicks = Hz / 8;
    public const int DashCooldownTicks = 3 * Hz / 2;
    public const int DashSpeedup = 3;
    public static readonly Fix GemReach = Fix.FromRatio(3, 2);

    // Level-ups
    public const int DamageLevelUp = 3;
    public static readonly Fix SpeedLevelUp = Fix.FromRatio(1, 2);
    public const int FireLevelUpTicks = 2;

    // Auto-fire
    public const int FireIntervalTicks = 20;
    public const int FireIntervalMinTicks = 6;
    public const int FireRange = 14;
    public const int ProjectileSpeed = 16;
    public static readonly Fix ProjectileRadius = Fix.FromRatio(15, 100);
    public const int ProjectileDamage = 5;
    public const int ProjectileLifeTicks = Hz;

    // Enemies
    public const int ContactCooldownTicks = Hz / 2;
    public static readonly Fix Steer = Fix.FromRatio(1, 5);
    public static readonly Fix Overspeed = Fix.FromRatio(3, 2);
    public static readonly Fix Separation = Fix.FromRatio(1, 2);
    public const int ClimbCheckTicks = Hz / 8;
    public static readonly Fix ClimbSlowdown = Fix.FromRatio(1, 2);
    public static readonly Fix LargestEnemyRadius = Fix.FromRatio(7, 10);

    // Crates and barrels
    public const int BarrelHealth = 30;
    public const int BarrelRespawnTicks = 10 * Hz;
    public static readonly Fix CrateReach = Fix.FromRatio(866, 1000);
    public static readonly Fix BarrelReach = Fix.FromRatio(7, 10);
    public const int BlastRadius = 5;
    public const int BlastEnemyDamage = 25;
    public const int BlastPlayerRadius = 3;
    public const int BlastPlayerDamage = 15;
    public const int BlastImpulse = 12;
    public static readonly Fix BlastLift = Fix.FromRatio(1, 2);

    // Phases
    public const int OverHoldTicks = 5 * Hz;

    // Difficulty and roles
    public const int HardSpawnPercent = 150;
    public const int HardHealthPercentPerWave = 10;
    public const int RoleFireTicks = 3;
    public const int RoleDamage = 3;
    public static readonly Fix RoleSpeed = Fix.FromRatio(3, 4);

    public static EnemyStats Stats(EnemyKind kind) => kind switch {
        EnemyKind.Grunt => new(10, 2, Fix.FromRatio(2, 5), 5, 1),
        EnemyKind.Runner => new(6, Fix.FromRatio(16, 5), Fix.FromRatio(35, 100), 3, 1),
        _ => new(40, Fix.FromRatio(6, 5), Fix.FromRatio(7, 10), 12, 5)
    };

    /// <summary>A spawn's kind by a roll below 10: seven grunts, two runners and a brute.</summary>
    public static EnemyKind SpawnKind(int roll) => roll < 7 ? EnemyKind.Grunt : roll < 9 ? EnemyKind.Runner : EnemyKind.Brute;

    public static Tuning Play => new(
        SpawnEvery: 2 * Hz,
        SpawnBase: 2,
        SpawnPerWave: 1,
        SpawnCap: 20,
        ExtraPlayerPercent: 50,
        WaveTicks: 30 * Hz,
        EnemyCap: MaxEnemies,
        HealthPercentPerWave: 10,
        XpFirst: 8,
        XpStep: 4
    );

    public static Tuning Stress => new(
        SpawnEvery: 20,
        SpawnBase: 4,
        SpawnPerWave: 3,
        SpawnCap: 40,
        ExtraPlayerPercent: 0,
        WaveTicks: 10 * Hz,
        EnemyCap: MaxEnemies,
        HealthPercentPerWave: 0,
        XpFirst: 10,
        XpStep: 5
    );

    /// <summary>Stress pacing in an endless match that refills to a fixed population.</summary>
    public static Tuning Bench(int population) => Stress with { EnemyCap = population, Endless = true };

    /// <summary>Hard spawns bigger bursts of tougher enemies.</summary>
    public readonly Tuning For(Difficulty difficulty) => difficulty == Difficulty.Hard
        ? this with {
            SpawnBase = SpawnBase * HardSpawnPercent / 100,
            SpawnPerWave = SpawnPerWave * HardSpawnPercent / 100,
            HealthPercentPerWave = HealthPercentPerWave + HardHealthPercentPerWave
        }
        : this;

    /// <summary>XP needed to go from this level to the next. Levels start at one.</summary>
    public readonly int XpNext(int level) => XpFirst + (Math.Max(level, 1) - 1) * XpStep;
}
