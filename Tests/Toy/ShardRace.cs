using Unified;

namespace Toy;

internal record struct Position(int X);
internal readonly record struct Player(int Slot);
internal record struct Score(int Points);
internal readonly struct Shard;

internal readonly record struct Input(int First, int Second);
internal readonly record struct Collected(Entity Shard, int Slot);

internal static partial class ShardRace {
    [Filter]
    private ref partial struct Runner {
        public readonly Entity Entity;
        public ref readonly Player Player;
        public ref Position Position;
    }

    public static Frame Start() {
        var frame = new Frame();
        // Spawn the second player first to exercise the tie-break.
        Spawn(frame, 1, 4);
        Spawn(frame, 0, 0);
        PlaceShard(frame, 2);
        PlaceShard(frame, 4);
        return frame;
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

    public static void Update(Frame frame, Input input, List<Collected> events) {
        events.Clear();
        foreach (var runner in frame.Query<Runner>()) {
            runner.Position.X += runner.Player.Slot == 0 ? input.First : input.Second;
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
                events.Add(new Collected(shard, slot));
            }
        }
    }
}
