using System.Runtime.InteropServices;

namespace Horde;

// The whole simulation state: one pointer-free, padding-free block. Everything a tick reads across ticks lives here.
// Pads are explicit fields, so a byte the checksum reads is always a field's. In the f32 control they reproduce the
// Odin layout byte for byte; fixed point's 8-byte numbers need a few more (the `#if` pads), which LayoutTests checks.

[StructLayout(LayoutKind.Sequential)]
public struct State : IGameState<State, Hero, Input>
{
    public Clock Clock; // game time (no pause: a horde game runs on)
    public Phase Phase;
    private byte _pad0, _pad1, _pad2;
    public GameTime MatchTick; // the tick the current match started
    public Timer OverHold; // over: the hold before the reset
    public uint Wave; // 0-based wave of the current match
    public uint BenchHold; // the bench's population: the waves refill to it; 0: play
    public uint Kills; // enemies killed this match
#if !NUMBERS_F32 && !NUMBERS_FIXED32
    private uint _pad3;
#endif
    public Players<Hero, Input> Players;
    public EnemyTable Enemies;
    public BoltTable Bolts;
    public BombTable Bombs;
    public BlastTable Blasts;
    public GemTable Gems;

    public static ref Players<Hero, Input> PlayersOf(ref State state) => ref state.Players;

    public static ref Clock ClockOf(ref State state) => ref state.Clock;
}

/// <summary>Match: waves run. Over: every present hero is down, and the arena resets after OverHoldS.</summary>
public enum Phase : byte
{
    Match,
    Over,
}

/// <summary>A hero's state and progress: zeroed for someone new, kept while they are away.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Hero
{
    public FPVector2 Pos;
    public FPVector2 Vel; // this tick's move, for the views
    public int Hp;
    public int HpMax;
    public FP Speed;
    public int Level;
    public int Xp;
    public int PendingLevelUps;
    public Timer Hurt; // no hit while it runs; a view flashes
    public Timer Respawn; // a downed hero stands up when it runs out
    public Timer BoltReady;
    public Timer LightningReady;
    public Timer BombReady;
    public uint BoltInterval; // ticks between fans
    public FP BlastRadius;
    public byte BoltCount; // bolts per fan
    public byte BoltPierce; // enemies one bolt hits
    public byte Chains; // enemies one lightning strike reaches
    public bool Alive;
    public bool Started; // set up once: a returning hero keeps their progress
    public byte Warp; // bumped by each respawn: a view snaps to the new spot
    private byte _pad0, _pad1;
}

public enum EnemyKind : byte
{
    Grunt,
    Runner,
    Brute,
}

/// <summary>An enemy on the arena's plane.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Enemy
{
    public FPVector2 Pos;
    public FPVector2 Vel;
    public int Hp;
    public int HpMax;
    public GameTime SpawnTick; // for the views (a pop-in)
    public GameTime HitTick; // the last tick it took damage (0: never)
    public EnemyKind Kind;
    private byte _pad0, _pad1, _pad2;
#if !NUMBERS_F32 && !NUMBERS_FIXED32
    private uint _pad3;
#endif
}

/// <summary>A bolt in flight until its life runs out or it has pierced its last enemy.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Bolt
{
    public FPVector2 Pos;
    public FPVector2 Vel;
    public uint Life; // ticks left
    public int LastHit; // the enemy index it hit last (-1: none)
    public byte Pierce; // enemies it may still hit
    public byte Slot; // the hero's slot when fired, for its colour
    private byte _pad0, _pad1;
#if !NUMBERS_F32 && !NUMBERS_FIXED32
    private uint _pad2;
#endif
}

/// <summary>A bomb in the air, from From to To, landing when Flight runs out.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Bomb
{
    public FPVector2 From;
    public FPVector2 To;
    public Timer Flight;
    public FP Radius;
    public byte Slot;
    private byte _pad0, _pad1, _pad2;
#if !NUMBERS_F32 && !NUMBERS_FIXED32
    private uint _pad3;
#endif
}

/// <summary>A blast where a bomb landed: it hurt every enemy within Radius on its first tick and stays for the views.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Blast
{
    public FPVector2 Pos;
    public FP Radius;
    public Timer Show; // gone when it runs out
    public byte Slot;
    private byte _pad0, _pad1, _pad2;
#if !NUMBERS_F32 && !NUMBERS_FIXED32
    private uint _pad3;
#endif
}

/// <summary>An XP gem dropped by an enemy.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Gem
{
    public FPVector2 Pos;
    public int Value;
    public GameTime SpawnTick;
}

/// <summary>The world outside the block: scratch, rebuilt every tick and never saved.</summary>
public sealed class World
{
    public const int GridN = 41; // cells along each axis: the arena and a margin
    public static readonly FP GridCell = FP.FromDouble(1.5); // about two enemies across
    public static readonly FP GridOrigin = -(FP)GridN * GridCell / 2; // the grid's corner (x and y)

    public readonly Grid Grid = new(GridN * GridN, Tuning.MaxEnemies);
    public readonly FPVector2[] NewVel = new FPVector2[Tuning.MaxEnemies];
    public readonly int[] Struck = new int[Tuning.ChainMax]; // one lightning strike's enemies so far
}

/// <summary>What the keyed rolls are for.</summary>
public enum Roll : byte
{
    SpawnDirection,
    SpawnJitterX,
    SpawnJitterY,
    SpawnKind,
    UpgradeOffer,
}
