using Unified;
using Tick = Unified.GameFrame<Minimal.Race, Minimal.Controls, Minimal.Pickup>;

namespace Minimal;

internal readonly record struct Controls(int X, int Z);
internal readonly record struct Pickup(PlayerRef Winner, Position Where);
internal readonly record struct Position(int X, int Z);
internal record struct Player(PlayerRef Owner, Position Position, int Score = 0);

internal struct Race {
    public Table<Player> Players;
    public Position Shard;
    public int RouteIndex;
    public PlayerRef Winner;
}

internal static class Game {
    public const int TickRate = 64;
    public const int Target = 5;

    // Distances in centimetres. Diagonal movement advances both axes each tick.
    private const int WalkStep = 10;
    private const int DiagonalStep = 7;
    private const int PickupRadius = 60;
    private const int SpawnOffset = 480;
    private const int HalfWidth = 720;
    private const int HalfDepth = 360;

    // Centimetres on the XZ plane. Nine shards guarantee one player reaches five.
    private static readonly Position[] Route = [
        new(0, 0), new(0, -300), new(500, 140), new(-420, 270), new(-540, -270),
        new(510, -240), new(0, 300), new(-630, 0), new(0, 0)
    ];

    public static Match<Race, Controls, Pickup> Start() => new(2, Initialize, Update);

    private static void Initialize(Tick frame) {
        ref var race = ref frame.State;
        race.Shard = Route[0];
        race.Players = frame.CreateTable<Player>(frame.SlotCount);
        var players = frame.Edit(race.Players);
        players.Add(new Player(frame.PlayerAt(0), new Position(-SpawnOffset, 0)));
        players.Add(new Player(frame.PlayerAt(1), new Position(SpawnOffset, 0)));
    }

    private static void Update(Tick frame) {
        ref var race = ref frame.State;
        if (race.Winner != default) {
            return;
        }

        var players = frame.Edit(race.Players);
        Handle<Player> closest = default;
        int best = PickupRadius * PickupRadius;
        foreach (var id in players) {
            ref var player = ref players.Edit(id);
            var input = frame.Input(player.Owner);
            var position = player.Position;
            int step = input.X != 0 && input.Z != 0 ? DiagonalStep : WalkStep;
            int x = Math.Clamp(position.X + Math.Sign(input.X) * step, -HalfWidth, HalfWidth);
            int z = Math.Clamp(position.Z + Math.Sign(input.Z) * step, -HalfDepth, HalfDepth);
            player.Position = new Position(x, z);

            int dx = x - race.Shard.X;
            int dz = z - race.Shard.Z;
            int distance = dx * dx + dz * dz;
            bool winsTie = distance == best && (closest == default || player.Owner.Id < players.Read(closest).Owner.Id);
            if (distance < best || winsTie) {
                closest = id;
                best = distance;
            }
        }

        if (closest != default) {
            ref var winner = ref players.Edit(closest);
            frame.Emit(new Pickup(winner.Owner, race.Shard));
            winner.Score++;
            if (winner.Score == Target) {
                race.Winner = winner.Owner;
            } else {
                race.Shard = Route[++race.RouteIndex];
            }
        }
    }
}
