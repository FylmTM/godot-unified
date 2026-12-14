using Unified;
using static Unified.Tests.Assertions;

namespace Benchmarks;

internal static partial class Program {
    private static void Grow() {
        const int ticks = 4096;
        Entity last = default;
        using var session = new Session<int>(1, _ => { }, frame => {
            last = frame.Create();
            frame.Add(last, frame.Tick);
        });
        for (int tick = 1; tick <= ticks; tick++) {
            session.Submit(tick, 0, tick);
            Check(session.Advance());
        }
        Check(session.Verified.Count == ticks && session.Verified.Read<int>(last) == ticks);
    }

    private static void Simulation(int count) {
        const int depth = 8;
        using var game = new Session<int>(
            2,
            f => Spawn(f, count),
            f => {
                Move(f, f.Input(1));
                f.Emit(f.Input(1));
            },
            predictionWindow: depth
        );
        int confirmed = 0;
        int retracted = 0;
        game.Events<int>().Confirmed += _ => confirmed++;
        game.Events<int>().Retracted += _ => retracted++;
        int forward = Measure("verified tick", 131072 / count, () => {
            int tick = game.Predicted.Tick + 1;
            game.Submit(tick, 0, 0);
            game.Submit(tick, 1, 0);
            Check(game.Advance());
        });

        int boost = 0;
        int net = 0;
        int corrections = Measure("correct 8 incl. saves", 1, game.Reconcile, () => {
            int tick = game.Predicted.Tick;
            boost = boost == 1 ? -1 : 1;
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 0, 0);
                Check(game.Advance());
            }
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 1, boost);
            }
            net += boost * depth;
        });

        Check(confirmed == forward + corrections * depth && retracted == corrections * depth);
        Check(game.ReplayedTicks == retracted && game.Verified.Tick == confirmed);
        ulong expected = StateHash.Match(game.Verified);
        Measure("component digest", 131072 / count, () => Check(StateHash.Match(game.Verified) == expected));
        foreach (var e in game.Verified.Query()) {
            int x = e.Index;
            if (e.Index % 64 != 0) {
                x += (e.Index % 5 + 1) * confirmed + net;
            }
            Check(game.Verified.Read<Position>(e).X == x);
        }
    }

    private static void Handoff() {
        const int depth = 8;
        var local = new PlayerRef(101);
        var first = new PlayerRef(202);
        var second = new PlayerRef(303);
        var owner = first;
        using var game = new Session<int>(
            [local, first],
            _ => { },
            frame => frame.Emit(frame.PlayerAt(1)),
            predictionWindow: depth
        );
        int confirmed = 0;
        int retracted = 0;
        game.Events<PlayerRef>().Confirmed += notice => {
            Check(notice.Value == owner);
            confirmed++;
        };
        game.Events<PlayerRef>().Retracted += _ => retracted++;
        int corrections = Measure("correct 8 owners", 1, game.Reconcile, () => {
            int tick = game.Verified.Tick;
            owner = owner == first ? second : first;
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 0, local, 0);
                Check(game.Advance());
            }
            for (int i = 1; i <= depth; i++) {
                game.Submit(tick + i, 1, owner, 0);
            }
        });
        Check(confirmed == corrections * depth && retracted == confirmed);
        Check(game.ReplayedTicks == confirmed && game.Verified.PlayerAt(1) == owner);
    }

    private readonly record struct Contact(int Index, int Target, int X, int Y, int Z, int Damage);

    private static void Events(bool speculative) {
        const int count = 256;
        using var game = new Session<int>(1, _ => { }, frame => {
            for (int i = 0; i < count; i++) {
                frame.Emit(new Contact(i, frame.Input(0), i, 2, 3, 4));
            }
        });
        int confirmed = 0;
        int emitted = 0;
        int retracted = 0;
        game.Events<Contact>().Confirmed += _ => confirmed++;
        if (speculative) {
            game.Events<Contact>().Emitted += _ => emitted++;
            game.Events<Contact>().Retracted += _ => retracted++;
        }
        string mode = speculative ? "all listeners" : "confirmed only";
        int forward = Measure($"on time, {mode}", 32, () => {
            game.Submit(game.Verified.Tick + 1, 0, game.Verified.Tick + 1);
            Check(game.Advance());
        });
        int corrected = Measure($"late, {mode}", 32, () => {
            int tick = game.Verified.Tick + 1;
            Check(game.Advance());
            game.Submit(tick, 0, tick);
            game.Reconcile();
        });
        Check(game.Verified.Tick == forward + corrected && game.ReplayedTicks == corrected);
        Check(confirmed == count * (forward + corrected));
        Check(retracted == (speculative ? count * corrected : 0));
        Check(emitted == (speculative ? confirmed + retracted : 0));
    }
}
