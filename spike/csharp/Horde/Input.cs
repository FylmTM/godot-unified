using System.Runtime.InteropServices;

namespace Horde;

/// <summary>One player's input for one tick: the stick, each axis -127..127. Weapons fire on their own.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Input
{
    public sbyte Dx; // right
    public sbyte Dy; // down
}

/// <summary>The level-up options (three are offered per level).</summary>
public enum Upgrade : byte
{
    BoltCount, // one more bolt per fan
    BoltPierce, // each bolt pierces one more enemy
    FireRate, // fans come BoltIntervalLevelUpTicks sooner
    Chains, // lightning reaches one more enemy
    BombRadius, // blasts grow by BlastRadiusLevelUp
    MoveSpeed, // HeroSpeedLevelUp faster
    MaxHp, // HeroHpLevelUp more, healed as much
}

public enum CommandKind : byte
{
    Pick,
    DevSpawn,
}

/// <summary>
/// Every command a player can send, as one tagged struct (C# has no unions of structs): Pick takes the oldest pending
/// level-up when Upgrade is one of its offers; DevSpawn puts Count enemies of EnemyKind on the spawn ring.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Command
{
    public CommandKind Kind;
    public Upgrade Upgrade;
    public EnemyKind EnemyKind;
    private byte _pad;
    public ushort Count;

    public static Command Pick(Upgrade upgrade) => new() { Kind = CommandKind.Pick, Upgrade = upgrade };

    public static Command DevSpawn(ushort count, EnemyKind kind) =>
        new() { Kind = CommandKind.DevSpawn, Count = count, EnemyKind = kind };
}
