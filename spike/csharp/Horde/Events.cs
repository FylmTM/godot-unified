namespace Horde;

// Every event the sim emits besides the library's joins and leaves. Hits, arcs and gem pickups come by the hundred
// per second at full load: the load a view's event path carries.

/// <summary>What dealt a hit (a damage number's colour).</summary>
public enum Source : byte
{
    Bolt,
    Lightning,
    Blast,
}

/// <summary>Enemy took Damage at Position.</summary>
public struct EventEnemyHit : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 0;
    public Handle<Enemy> Enemy;
    public Position Position;
    public int Damage;
    public Source Source;
}

/// <summary>Enemy died at Position.</summary>
public struct EventEnemyDied : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 1;
    public Handle<Enemy> Enemy;
    public Position Position;
    public EnemyKind EnemyKind;
}

/// <summary>One link of a lightning strike, From the hero or the enemy before To; Link 0 is the first.</summary>
public struct EventArc : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 2;
    public Player Player;
    public Position From;
    public Position To;
    public byte Link;
}

/// <summary>Player fired a fan of Count bolts.</summary>
public struct EventBoltFired : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 3;
    public Player Player;
    public Position Position;
    public byte Count;
}

/// <summary>A bomb landed and blasted Radius around Position.</summary>
public struct EventBombLanded : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 4;
    public Position Position;
    public FP Radius;
}

/// <summary>Player picked up a gem worth Xp.</summary>
public struct EventGemCollected : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 5;
    public Handle<Gem> Gem;
    public Position Position;
    public int Xp;
    public Player Player;
}

/// <summary>Player reached Level.</summary>
public struct EventLevelUp : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 6;
    public Player Player;
    public Position Position;
    public int Level;
}

/// <summary>Player lost Damage HP.</summary>
public struct EventHeroHurt : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 7;
    public Player Player;
    public Position Position;
    public int Damage;
}

/// <summary>Player went down.</summary>
public struct EventHeroDown : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 8;
    public Player Player;
    public Position Position;
}

/// <summary>Every present hero is down: the match lasted DurationS, reached Wave and killed Kills.</summary>
public struct EventMatchOver : IEvent
{
    public static byte Kind => IEvent.FirstGameKind + 9;
    public FP DurationS;
    public uint Wave;
    public uint Kills;
}
