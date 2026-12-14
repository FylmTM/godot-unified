using Unified;
using Unified.Net;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

/// <summary>
/// Survivor: one to four players hold out in an arena against waves of enemies, with crates, barrels and level-ups.
/// The systems run in the order below. Each file holds one feature.
/// </summary>
public static class Game {
    public const int Hz = Tuning.Hz;
    public const int Slots = 4;
    public const string Version = "1";
    public const ulong Seed = 0x5355525649564F52;
    private const ulong SpawnKey = 1;

    /// <summary>The game's name, version, input format, state layout and the arena's content.</summary>
    public static Protocol<Controls> Protocol(ArenaLevel level) =>
        new("Survivor", Version, Hz, Slots, state: typeof(ArenaState), content: level.ContentHash);

    /// <summary>
    /// A match with a changing roster. Pass the starting players, or none for a game that players join. The tuning
    /// defaults to Play at the Setup's difficulty. A population starts an endless match holding that many enemies.
    /// </summary>
    public static Match<ArenaState, Controls> Start(
        ArenaLevel level,
        Setup setup = default,
        PlayerRef[]? roster = null,
        Tuning? tuning = null,
        int population = 0
    ) {
        if (tuning != null && population > 0) {
            throw new ArgumentException("A population brings its own bench tuning. Pass one or the other.");
        }
        var pace = population > 0 ? Tuning.Bench(population) : tuning ?? Tuning.Play.For(setup.Difficulty);
        var scratch = new Scratch();
        return new Match<ArenaState, Controls>(
            roster ?? new PlayerRef[Slots],
            game => Initialize(game, level, setup, pace, population),
            game => Update(game, level, scratch)
        );
    }

    internal static void Initialize(Tick game, ArenaLevel level, Setup setup, Tuning tuning, int population) {
        ref var arena = ref game.State;
        arena.Setup = setup;
        arena.Tuning = tuning;
        arena.BestWave = setup.BestWave;
        arena.Seed = Seed;
        arena.Spawns = RandomStream.For(Seed, SpawnKey);
        arena.Characters = game.CreateMembers<Character>(Tuning.MaxMembers);
        arena.Items = game.CreateTable<Item>(Tuning.MaxItems);
        arena.Wrecks = game.CreateTable<Wreck>(Tuning.MaxItems);
        arena.Enemies = game.CreateTable<Enemy>(Tuning.MaxEnemies);
        arena.Projectiles = game.CreateTable<Projectile>(Tuning.MaxProjectiles);
        arena.Gems = game.CreateTable<Gem>(Tuning.MaxGems);
        Bodies.Enable(game.Frame, level);
        for (int spot = 0; spot < level.ItemCount; spot++) {
            Barrels.Place(game, level, spot);
        }
        if (population > 0) {
            Enemies.Populate(game, population);
        }
    }

    private static void Update(Tick game, ArenaLevel level, Scratch scratch) {
        Dev.Apply(game);
        Players.Arrive(game, level);
        Players.Move(game, level);
        Players.Pick(game);
        Enemies.SpawnWaves(game);
        Enemies.Steer(game, level, scratch);
        Enemies.HurtPlayers(game);
        Weapons.Fire(game);
        Weapons.MoveProjectiles(game, scratch);
        Barrels.Explode(game, level);
        Enemies.Kill(game);
        Players.CollectGems(game);
        Players.LevelUp(game);
        Bodies.Step(game.Frame);
        ReadBack(game);
        Phases.Advance(game, level);
    }

    /// <summary>Mirror the solver's poses into rows, so views and rules can read either timeline without a solver.</summary>
    private static void ReadBack(Tick game) {
        var physics = game.Frame.Physics();
        var characters = game.Edit(game.State.Characters);
        foreach (var player in game.Players) {
            ref var character = ref characters.Edit(player);
            character.Pose = physics.Read(character.Body);
            if (character.Alive) {
                character.Position = Bodies.Position(character.Pose);
            }
        }
        var items = game.Edit(game.State.Items);
        foreach (var id in items) {
            ref var item = ref items.Edit(id);
            item.Pose = physics.Read(item.Body);
            item.Position = Bodies.Position(item.Pose);
        }
    }

    /// <summary>
    /// The scripted player. Stateless: a hash of the player and a block of ticks picks a direction or none, a dash and
    /// a pick at the block's start, so any tick can be asked for in any order. Each player takes another role.
    /// </summary>
    public static Controls Bot(int tick, PlayerRef player) {
        const int period = 24;
        const int idleOneIn = 9;
        const int dashOneIn = 13;
        int block = (tick - 1) / period;
        ulong roll = RandomStream.For(Seed, ((ulong)(uint)player.Id << 32) | (uint)block).NextUInt64();
        sbyte x = 0, z = 0;
        if (roll % idleOneIn != idleOneIn - 1) {
            (x, z) = (roll % 8) switch {
                0 => ((sbyte)1, (sbyte)0),
                1 => ((sbyte)1, (sbyte)1),
                2 => ((sbyte)0, (sbyte)1),
                3 => ((sbyte)-1, (sbyte)1),
                4 => ((sbyte)-1, (sbyte)0),
                5 => ((sbyte)-1, (sbyte)-1),
                6 => ((sbyte)0, (sbyte)-1),
                _ => ((sbyte)1, (sbyte)-1)
            };
        }
        bool start = (tick - 1) % period == 0;
        CommandBatch<Order> orders = default;
        if (start) {
            orders.Add(Order.Choose((Upgrade)(1 + (int)(roll / 8 % 3))));
        }
        return new Controls(x, z, start && roll % dashOneIn == 0, orders, (Role)(player.Id % 3));
    }
}

/// <summary>Per-match working memory, rebuilt from the frame before each use, including on replay.</summary>
internal sealed class Scratch {
    public readonly SpatialGrid<Neighbor> Grid = new(new Fix2(-30, -30), 2, 30, 30, Tuning.MaxEnemies);
    public readonly Fix2[] Velocities = new Fix2[Tuning.MaxEnemies];
}

internal readonly record struct Neighbor(Handle<Enemy> Enemy, Fix Radius);
