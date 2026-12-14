using Unified;
using GameFrame = Unified.Frame<Minimal.Controls, Minimal.Pickup>;

namespace Minimal;

internal readonly record struct Controls(int X, int Z);
internal readonly record struct Pickup(PlayerRef Winner, Position Where);
internal readonly record struct Position(int X, int Z);
internal record struct Player(PlayerRef Owner, int Score);
internal record struct Shard(int Index);

internal static partial class Game {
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

    [Filter]
    private ref partial struct Runner {
        public readonly Entity Entity;
        public ref readonly Player Player;
        public ref Position Position;
    }

    public static void Initialize(GameFrame frame) {
        for (int slot = 0; slot < frame.SlotCount; slot++) {
            var runner = frame.Create();
            frame.Add(runner, new Player(frame.PlayerAt(slot), 0));
            frame.Add(runner, new Position(slot == 0 ? -SpawnOffset : SpawnOffset, 0));
        }

        var shard = frame.Create();
        frame.Add<Shard>(shard);
        frame.Add(shard, Route[0]);
    }

    public static bool Finished(ReadOnlyFrame frame) {
        foreach (var runner in frame.Query().With<Player>()) {
            if (frame.Read<Player>(runner).Score == Target) {
                return true;
            }
        }
        return false;
    }

    public static void Update(GameFrame frame) {
        foreach (var shard in frame.Query().With<Shard>()) {
            ref var target = ref frame.Edit<Position>(shard);
            Entity winner = default;
            int bestDistanceSquared = PickupRadius * PickupRadius;
            PlayerRef collector = default;

            foreach (var runner in frame.Query<Runner>()) {
                var owner = runner.Player.Owner;
                var input = frame.Input(owner);
                ref var position = ref runner.Position;

                int step = input.X != 0 && input.Z != 0 ? DiagonalStep : WalkStep;
                int x = Math.Clamp(position.X + Math.Sign(input.X) * step, -HalfWidth, HalfWidth);
                int z = Math.Clamp(position.Z + Math.Sign(input.Z) * step, -HalfDepth, HalfDepth);
                position = new Position(x, z);

                int dx = x - target.X;
                int dz = z - target.Z;
                int distanceSquared = dx * dx + dz * dz;
                bool winsTie = distanceSquared == bestDistanceSquared && (collector == default || owner.Id < collector.Id);
                if (distanceSquared < bestDistanceSquared || winsTie) {
                    winner = runner.Entity;
                    bestDistanceSquared = distanceSquared;
                    collector = owner;
                }
            }

            if (winner == default) {
                continue;
            }

            ref var player = ref frame.Edit<Player>(winner);
            frame.Emit(new Pickup(collector, target));
            player.Score++;
            if (player.Score == Target) {
                frame.Destroy(shard);
            } else {
                ref var route = ref frame.Edit<Shard>(shard);
                route.Index++;
                target = Route[route.Index];
            }
        }
    }
}
