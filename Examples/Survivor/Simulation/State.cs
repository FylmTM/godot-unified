using Unified;

namespace Survivor;

public enum Phase : byte { Lobby, Match, Over }

/// <summary>The session's choices from the host's menu and save: an initializer argument kept in state.</summary>
/// <summary>
/// The session's choice, made by whoever hosts: a difficulty, the host's record and whether dev orders apply. A guest
/// reads it from the state it receives, so every peer agrees on all three.
/// </summary>
public readonly record struct Setup(Difficulty Difficulty = Difficulty.Normal, int BestWave = 0, bool DevOrders = false);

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
/// One player's controls for a tick. The stick and dash steer. Orders are picks and dev requests, applied in the order
/// they were sent and never repeated by prediction. Role matters only as the entry chosen before joining.
/// </summary>
[GameInput]
public readonly partial record struct Controls(
    [InputRange(-1, 1)] sbyte X = 0,
    [InputRange(-1, 1)] sbyte Z = 0,
    [OneShot] bool Dash = false,
    CommandBatch<Order> Orders = default,
    Role Role = Role.Gunner
);

public enum OrderKind : byte { None, Pick, GiveXp, SkipWave, Spawn }

/// <summary>
/// A request that counts once each time it arrives. A pick names the card and the level whose cards were shown, or
/// level zero for the oldest pending level-up. Dev orders give the sender XP, start the next wave early or spawn
/// enemies of a kind on the spawn ring, and apply only when the Setup allows them.
/// </summary>
[GameInput]
public readonly partial record struct Order(
    OrderKind Kind = OrderKind.None,
    Upgrade Pick = Upgrade.None,
    ushort Level = 0,
    EnemyKind Enemy = EnemyKind.Grunt,
    ushort Amount = 0
) {
    public static Order Choose(Upgrade card, int level = 0) => new(OrderKind.Pick, card, (ushort)level);
    public static Order GiveXp(int amount) => new(OrderKind.GiveXp, Amount: (ushort)amount);
    public static Order SkipWave() => new(OrderKind.SkipWave);
    public static Order Spawn(EnemyKind kind, int count) => new(OrderKind.Spawn, Enemy: kind, Amount: (ushort)count);
}
