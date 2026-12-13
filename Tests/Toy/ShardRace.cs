using Unified;
using GameFrame = Unified.Frame<Toy.Input, Toy.Collected>;

namespace Toy;

internal record struct Position(int X);
internal readonly record struct Player(int Slot);
internal record struct Score(int Points);
internal readonly struct Shard;

internal readonly record struct Input(int Move, bool Dash = false);
internal readonly record struct Collected(Entity Shard, int Slot);

internal static partial class ShardRace {
    [Filter]
    private ref partial struct Runner {
        public readonly Entity Entity;
        public ref readonly Player Player;
        public ref Position Position;
    }

    public static Session<Input, Collected> Start() => new(2, Initialize, Update, predict: last => new Input(last.Move));

    public static void Initialize(GameFrame frame) {
        // Spawn the second player first to exercise the tie-break.
        Spawn(frame, 1, 4);
        Spawn(frame, 0, 0);
        PlaceShard(frame, 2);
        PlaceShard(frame, 4);
    }

    private static void Spawn(Frame frame, int slot, int x) {
        var player = frame.Create();
        frame.Add(player, new Player(slot));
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
            var input = frame.Input(runner.Player.Slot);
            runner.Position.X += Math.Clamp(input.Move, -1, 1) * (input.Dash ? 2 : 1);
        }

        foreach (var shard in frame.Query().With<Shard, Position>()) {
            int x = frame.Read<Position>(shard).X;
            int slot = int.MaxValue;
            Entity winner = default;
            foreach (var runner in frame.Query<Runner>().With<Score>()) {
                if (runner.Position.X == x && runner.Player.Slot < slot) {
                    slot = runner.Player.Slot;
                    winner = runner.Entity;
                }
            }

            if (winner != default) {
                frame.Edit<Score>(winner).Points++;
                frame.Destroy(shard);
                frame.Emit(new Collected(shard, slot));
            }
        }
    }
}
