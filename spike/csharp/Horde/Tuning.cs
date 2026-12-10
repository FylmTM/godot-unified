namespace Horde;

/// <summary>What each kind of enemy is.</summary>
public readonly struct EnemyStats(int hp, FP speed, FP radius, int damage, int xp)
{
    public readonly int Hp = hp;
    public readonly FP Speed = speed;
    public readonly FP Radius = radius;

    /// <summary>A touch on a hero.</summary>
    public readonly int Damage = damage;

    /// <summary>Its gem's value.</summary>
    public readonly int Xp = xp;
}

/// <summary>Every rule number, in sim units (a unit is a metre-sized cell) and seconds.</summary>
public static class Tuning
{
    public const int Players = 4;
    public const int TickHz = 64;

    /// <summary>The arena is a square of twice this, centred on the origin.</summary>
    public static readonly FP ArenaHalf = 30;

    // Heroes
    public static readonly FP HeroRadius = FP.FromDouble(0.4);
    public static readonly FP HeroSpeed = 5;
    public static readonly FP HeroSpeedLevelUp = FP.FromDouble(0.5);
    public const int HeroHp = 100;
    public const int HeroHpLevelUp = 25;
    public static readonly FP HeroHurtCooldownS = FP.FromDouble(0.5);
    public static readonly FP HeroRespawnS = 5;
    public static readonly FP HeroSpawnSpacing = FP.FromDouble(1.5);
    public static readonly FP HeroSpawnCentre = FP.FromDouble(1.5); // slot 1.5 stands at the centre

    // Enemies
    public const int MaxEnemies = 4096;
    public static readonly FP SpawnEveryS = FP.FromDouble(0.5);
    public const uint SpawnBase = 6;
    public const uint SpawnPerWave = 4;
    public const uint SpawnCap = 80;
    public const uint EnemyCap = 3000;
    public static readonly FP WaveS = 20;
    public static readonly FP SpawnRing = 26;
    public static readonly FP SpawnJitter = 3;
    public static readonly FP EnemySteer = FP.FromDouble(0.15);
    public static readonly FP EnemyOverspeed = FP.FromDouble(1.4);
    public static readonly FP Separation = FP.FromDouble(0.6);
    public static readonly FP SeparationMinSq = FP.FromDouble(0.0001);
    public const int HpPctPerWave = 15;

    /// <summary>By <see cref="EnemyKind"/>.</summary>
    public static readonly EnemyStats[] Enemy =
    [
        new(hp: 20, speed: FP.FromDouble(1.6), radius: FP.FromDouble(0.35), damage: 6, xp: 1),
        new(hp: 10, speed: FP.FromDouble(2.9), radius: FP.FromDouble(0.28), damage: 4, xp: 1),
        new(hp: 90, speed: FP.FromDouble(1.1), radius: FP.FromDouble(0.6), damage: 14, xp: 4),
    ];

    /// <summary>A burst's kinds, rolled by index: grunts mostly.</summary>
    public static readonly EnemyKind[] SpawnKinds =
    [
        EnemyKind.Grunt, EnemyKind.Grunt, EnemyKind.Grunt, EnemyKind.Runner,
        EnemyKind.Grunt, EnemyKind.Runner, EnemyKind.Grunt, EnemyKind.Brute,
    ];

    // Bolts: auto-aimed at the nearest enemy, a fan of BoltCount, each piercing BoltPierce enemies.
    public const int MaxBolts = 2048;
    public static readonly FP BoltIntervalS = FP.FromDouble(0.5);
    public const uint BoltIntervalMinTicks = 6;
    public const uint BoltIntervalLevelUpTicks = 4;
    public static readonly FP BoltSpeed = 14;
    public static readonly FP BoltLifeS = FP.FromDouble(1.2);
    public static readonly FP BoltRadius = FP.FromDouble(0.15);
    public const int BoltDamage = 12;
    public static readonly FP BoltSpreadTurns = FP.FromDouble(0.02);
    public static readonly FP BoltRange = 14;

    // Chain lightning: from the hero to the nearest enemy in range, then on to the nearest not yet struck.
    public static readonly FP LightningIntervalS = FP.FromDouble(1.2);
    public static readonly FP LightningRange = 8;
    public static readonly FP LightningChainRange = FP.FromDouble(3.5);
    public const int LightningDamage = 18;
    public const byte LightningChains = 3;
    public const int ChainMax = 16;

    // Bombs: lobbed at the nearest enemy, they land after BombFlightS and blast everything within the radius.
    public const int MaxBombs = 128;
    public const int MaxBlasts = 128;
    public static readonly FP BombIntervalS = 2;
    public static readonly FP BombFlightS = FP.FromDouble(0.6);
    public static readonly FP BombRange = 10;
    public static readonly FP BlastRadius = FP.FromDouble(2.2);
    public static readonly FP BlastRadiusLevelUp = FP.FromDouble(0.4);
    public const int BlastDamage = 30;
    public static readonly FP BlastShowS = FP.FromDouble(0.4);

    // Gems and levels
    public const int MaxGems = 4096;
    public static readonly FP GemMagnet = 3;
    public static readonly FP GemSpeed = 10;
    public static readonly FP GemPickup = FP.FromDouble(0.5);
    public const int XpBase = 5;
    public const int XpPerLevel = 5;

    /// <summary>Every hero down: the arena resets after this.</summary>
    public static readonly FP OverHoldS = 3;
}
