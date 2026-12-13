using Unified;
using GameFrame = Unified.Frame<Toy.Input, Toy.Collected>;

namespace Toy;

internal record struct Position(int X);
internal record struct Score(int Points);
internal readonly struct Shard;

internal readonly record struct Input(int Move, bool Dash = false);
internal readonly record struct Collected(Entity Shard, PlayerRef Winner);

internal static partial class ShardRace {
    private const int WalkDistance = 1;
    private const int DashDistance = 2;
    private const int Finish = 4;

    [Filter]
    private ref partial struct Runner {
        public readonly Entity Entity;
        public ref readonly PlayerRef Player;
        public ref Position Position;
    }

    public static Session<Input, Collected> Start() => new(2, Initialize, Update, predict: last => new Input(last.Move));

    public static void Initialize(GameFrame frame) {
        // Spawn the second player first to exercise the tie-break.
        Spawn(frame, frame.PlayerAt(1), Finish);
        Spawn(frame, frame.PlayerAt(0), 0);
        PlaceShard(frame, Finish / 2);
        PlaceShard(frame, Finish);
    }

    private static void Spawn(Frame frame, PlayerRef owner, int x) {
        var player = frame.Create();
        frame.Add(player, owner);
        frame.Add(player, new Position(x));
        frame.Add<Score>(player);
    }

    public static Entity PlaceShard(Frame frame, int x) {
        var shard = frame.Create();
        frame.Add<Shard>(shard);
        frame.Add(shard, new Position(x));
        return shard;
    }

    public static void Update(GameFrame frame) {
        foreach (var runner in frame.Query<Runner>()) {
            var input = frame.Input(runner.Player);
            ref var position = ref runner.Position;

            int direction = Math.Sign(input.Move);
            int distance = input.Dash ? DashDistance : WalkDistance;
            position.X += direction * distance;
        }

        foreach (var shard in frame.Query().With<Shard, Position>()) {
            var target = frame.Read<Position>(shard);
            PlayerRef collector = default;
            Entity winner = default;
            foreach (var runner in frame.Query<Runner>().With<Score>()) {
                // Simultaneous pickups go to the lower member ID, independent of spawn order.
                if (runner.Position.X == target.X && (collector == default || runner.Player.Id < collector.Id)) {
                    collector = runner.Player;
                    winner = runner.Entity;
                }
            }

            if (winner == default) {
                continue;
            }

            ref var score = ref frame.Edit<Score>(winner);
            score.Points++;
            frame.Destroy(shard);
            frame.Emit(new Collected(shard, collector));
        }
    }
}
