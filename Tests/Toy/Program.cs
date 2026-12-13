using System.Runtime.CompilerServices;
using Unified;

namespace Toy;

internal static class Program {
    private static void Main() {
        Correction();
        QueryChecks.Run();
        Console.WriteLine("Toy passed. Corrected pickups, ordered events, queries, storage and frame copies agree.");
    }

    internal static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null) {
        if (!condition) {
            throw new InvalidOperationException($"Failed: {expression}");
        }
    }

    internal static void Throws<T>(Action action) where T : Exception {
        try {
            action();
        } catch (T) {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Correction() {
        var clean = ShardRace.Start();
        var live = ShardRace.Start();
        var checkpoint = new Frame();
        var expected = new List<Collected>();
        var actual = new List<Collected>();

        ShardRace.Update(clean, new Input(1, -1), expected);
        ShardRace.Update(live, new Input(1, -1), actual);
        Check(actual.Count == 0 && expected.Count == 0);
        live.CopyTo(checkpoint);

        // The first player was predicted to stand still, giving the second player the pickup.
        ShardRace.Update(live, new Input(0, -1), actual);
        Check(actual is [{ Slot: 1 }]);
        var contested = actual[0].Shard;
        Check(checkpoint.Exists(contested) && !live.Exists(contested));
        ShardRace.Update(live, new Input(0, 1), actual);

        checkpoint.CopyTo(live);
        Input[] corrected = [new(1, -1), new(1, -1), new(1, -1)];
        foreach (var input in corrected) {
            ShardRace.Update(clean, input, expected);
            ShardRace.Update(live, input, actual);
            Check(expected.SequenceEqual(actual));
            Check(clean.Count == live.Count);
            foreach (var e in clean.Query()) {
                Check(live.Exists(e));
                Check(live.Read<Position>(e) == clean.Read<Position>(e));
                Check(live.Has<Shard>(e) == clean.Has<Shard>(e));
                if (clean.TryRead<Score>(e, out var score)) {
                    Check(live.Read<Score>(e) == score);
                }
            }
        }

        Check(live.Count == 2 && checkpoint.Count == 4);
        foreach (var player in live.Query().With<Player>()) {
            int expectedScore = live.Read<Player>(player).Slot == 0 ? 2 : 0;
            Check(live.Read<Score>(player).Points == expectedScore);
            Check(checkpoint.Read<Score>(player).Points == 0);
        }

        // Two pickups in one tick exercise event ordering and reuse of the saved allocator.
        checkpoint.CopyTo(live);
        var extra = ShardRace.PlaceShard(live, 2);
        ShardRace.Update(live, corrected[0], actual);
        Check(actual.SequenceEqual([new Collected(contested, 0), new Collected(extra, 0)]));
        checkpoint.CopyTo(live);
        Check(ShardRace.PlaceShard(live, 2) == extra);
        ShardRace.Update(live, corrected[0], expected);
        Check(expected.SequenceEqual(actual));
    }
}
