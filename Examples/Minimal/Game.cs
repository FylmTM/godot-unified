using Unified;
using GameFrame = Unified.Frame<Minimal.Controls, Minimal.Pickup>;

namespace Minimal;

internal readonly record struct Controls(int X, int Z);
internal readonly record struct Pickup(int Slot, Position Where);
internal readonly record struct Position(int X, int Z);
internal record struct Player(int Slot, int Score);
internal record struct Shard(int Index);

internal static partial class Game {
    public const int Target = 5;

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
        for (int slot = 0; slot < frame.PlayerCount; slot++) {
            var runner = frame.Create();
            frame.Add(runner, new Player(slot, 0));
            frame.Add(runner, new Position(slot == 0 ? -480 : 480, 0));
        }

        var shard = frame.Create();
        frame.Add<Shard>(shard);
        frame.Add(shard, Route[0]);
    }

    public static void Update(GameFrame frame) {
        foreach (var shard in frame.Query().With<Shard>()) {
            var target = frame.Read<Position>(shard);
            Entity winner = default;
            int bestDistance = 60 * 60;
            int bestSlot = int.MaxValue;

            foreach (var runner in frame.Query<Runner>()) {
                var input = frame.Input(runner.Player.Slot);
                int step = input.X != 0 && input.Z != 0 ? 7 : 10;
                int x = Math.Clamp(runner.Position.X + Math.Sign(input.X) * step, -720, 720);
                int z = Math.Clamp(runner.Position.Z + Math.Sign(input.Z) * step, -360, 360);
                runner.Position = new Position(x, z);

                int dx = x - target.X;
                int dz = z - target.Z;
                int distance = dx * dx + dz * dz;
                if (distance < bestDistance || (distance == bestDistance && runner.Player.Slot < bestSlot)) {
                    winner = runner.Entity;
                    bestDistance = distance;
                    bestSlot = runner.Player.Slot;
                }
            }

            if (winner == default) {
                continue;
            }

            ref var player = ref frame.Edit<Player>(winner);
            frame.Emit(new Pickup(player.Slot, target));
            player.Score++;
            if (player.Score == Target) {
                frame.Destroy(shard);
            } else {
                ref var route = ref frame.Edit<Shard>(shard);
                route.Index++;
                frame.Edit<Position>(shard) = Route[route.Index];
            }
        }
    }
}
