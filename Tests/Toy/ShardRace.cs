using Unified;
using Tick = Unified.GameFrame<Toy.Race, Toy.Input, Toy.Collected>;

namespace Toy;

internal struct Race {
    public Table<Runner> Runners;
    public Table<Shard> Shards;
}

internal record struct Runner(PlayerRef Player, int X, int Points = 0);
internal readonly record struct Shard(int X);
internal readonly record struct Input(int Move, bool Dash = false);
internal readonly record struct Collected(Handle<Shard> Shard, PlayerRef Winner);

internal static class ShardRace {
    private const int WalkDistance = 1;
    private const int DashDistance = 2;
    private const int Finish = 4;

    public static Match<Race, Input, Collected> Start() => new(2, Initialize, Update, predict: last => new Input(last.Move));

    private static void Initialize(Tick frame) {
        ref var state = ref frame.State;
        state.Runners = frame.CreateTable<Runner>(frame.SlotCount);
        state.Shards = frame.CreateTable<Shard>(2);
        var runners = frame.Edit(state.Runners);
        var shards = frame.Edit(state.Shards);

        // Spawn the second player first to exercise the tie-break.
        runners.Add(new Runner(frame.PlayerAt(1), Finish));
        runners.Add(new Runner(frame.PlayerAt(0), 0));
        shards.Add(new Shard(Finish / 2));
        shards.Add(new Shard(Finish));
    }

    private static void Update(Tick frame) {
        var runners = frame.Edit(frame.State.Runners);
        var shards = frame.Edit(frame.State.Shards);
        foreach (var id in runners) {
            ref var runner = ref runners.Edit(id);
            var input = frame.Input(runner.Player);
            int distance = input.Dash ? DashDistance : WalkDistance;
            runner.X += Math.Sign(input.Move) * distance;
        }

        foreach (var shard in shards) {
            int target = shards.Read(shard).X;
            Handle<Runner> winner = default;
            foreach (var id in runners) {
                ref readonly var runner = ref runners.Read(id);
                // Simultaneous pickups go to the lower member ID, independent of spawn order.
                if (runner.X == target && (winner == default || runner.Player.Id < runners.Read(winner).Player.Id)) {
                    winner = id;
                }
            }

            if (winner != default) {
                ref var collector = ref runners.Edit(winner);
                collector.Points++;
                shards.Remove(shard);
                frame.Emit(new Collected(shard, collector.Player));
            }
        }
    }
}
