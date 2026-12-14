using Unified;

namespace Survivor;

public enum Phase : byte { Lobby, Match, Over }

/// <summary>The session's choices from the host's menu and save: an initializer argument kept in state.</summary>
public readonly record struct Setup(Difficulty Difficulty = Difficulty.Normal, int BestWave = 0);

public struct ArenaState {
    public Setup Setup;
    public Tuning Tuning;
    public Phase Phase;
    public int MatchStart;
    public int Wave;
    /// <summary>The most waves survived. Starts from the Setup and rises when a match ends past it.</summary>
    public int BestWave;
    public Countdown OverHold;
    /// <summary>How the last match ended, kept for the match-over panel, including for a guest who joins during it.</summary>
    public MatchOver Result;
    public ulong Seed;
    public RandomStream Spawns;
    public Members<Character> Characters;
    public Table<Item> Items;
    public Table<Wreck> Wrecks;
    public Table<Enemy> Enemies;
    public Table<Projectile> Projectiles;
    public Table<Gem> Gems;
}

/// <summary>A player's body and progress. Kept while they are away, so a returning player keeps their level.</summary>
public struct Character {
    public Entity Body;
    /// <summary>The solver's pose after the last step, for views. Warp is the tick of the last respawn.</summary>
    public BodyState Pose;
    public Fix3 Position;
    public bool Alive;
    public int Health;
    public Role Role;
    public Countdown Respawn;
    public Countdown Dash;
    public Countdown DashCooldown;
    public Countdown FireCooldown;
    public int FireInterval;
    public int DamageBonus;
    public Fix Speed;
    public int Level;
    public int Xp;
    public int Pending;

    /// <summary>Fresh progress in a role, without a body.</summary>
    public static Character Fresh(Role role) => new() {
        Role = role,
        Level = 1,
        FireInterval = Tuning.FireIntervalTicks - (role == Role.Gunner ? Tuning.RoleFireTicks : 0),
        DamageBonus = role == Role.Bruiser ? Tuning.RoleDamage : 0,
        Speed = Tuning.PlayerSpeed + (role == Role.Runner ? Tuning.RoleSpeed : Fix.Zero)
    };

    /// <summary>The level the oldest pending level-up reached. A pick goes to this one.</summary>
    public readonly int OldestPending => Level - Pending + 1;
}

/// <summary>A crate or barrel at one of the level's item markers.</summary>
public struct Item {
    public int Spot;
    public ItemKind Kind;
    public Entity Body;
    public BodyState Pose;
    public Fix3 Position;
    public int Health;
}

/// <summary>A destroyed barrel waiting to come back at its spot.</summary>
public record struct Wreck(int Spot, Countdown Back);

/// <summary>Enemies have no bodies. They move on the ground plane, X and Z.</summary>
public struct Enemy {
    public Fix2 Position;
    public Fix2 Velocity;
    public EnemyKind Kind;
    public int Health;
    public int Born;
    public int HitAt;
    public int Cooldown;
    public bool Climbing;
}

public record struct Projectile(Fix3 Position, Fix2 Velocity, int Life, int Damage);
public record struct Gem(Fix2 Position, int Value, int Born);

public readonly record struct PlayerJoined(PlayerRef Player, bool Returning);
public readonly record struct PlayerLeft(PlayerRef Player);
public readonly record struct PlayerDied(PlayerRef Player, Fix3 Position);
public readonly record struct PlayerRespawned(PlayerRef Player, Fix3 Position);
public readonly record struct EnemyDied(Handle<Enemy> Enemy, EnemyKind Kind, Fix2 Position);
public readonly record struct BarrelExploded(int Spot, Fix3 Position);
public readonly record struct GemCollected(Handle<Gem> Gem, PlayerRef Player, int Xp, Fix2 Position);
public readonly record struct LeveledUp(PlayerRef Player, int Level, Fix3 Position);
public readonly record struct MatchStarted(PlayerRef Player, Fix3 Position);
/// <summary>The match's length in ticks, the waves it reached and the record after it.</summary>
/// <summary>A match ended. Raised says it beat the record the match started with.</summary>
public readonly record struct MatchOver(int Ticks, int Waves, int BestWave, bool Raised);

/// <summary>
/// One player's controls for a tick. The stick and dash steer. A pick names the card and the level whose cards were
/// shown, or level zero for the oldest pending level-up. Role matters only as the entry chosen before joining.
/// </summary>
[GameInput]
public readonly partial record struct Controls(
    [InputRange(-1, 1)] sbyte X = 0,
    [InputRange(-1, 1)] sbyte Z = 0,
    [OneShot] bool Dash = false,
    [OneShot] Upgrade Pick = Upgrade.None,
    [OneShot] ushort PickLevel = 0,
    Role Role = Role.Gunner
);
