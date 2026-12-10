using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Unified.Sim;

/// <summary>A timing's mean and nearest-rank p99, in µs.</summary>
public readonly record struct Stat(double Mean, double P99)
{
    /// <summary>The stat of these samples (zeros for none); sorts them in place.</summary>
    public static Stat Of(Span<double> samples)
    {
        if (samples.IsEmpty) return default;
        double sum = 0;
        foreach (double sample in samples) sum += sample;
        samples.Sort();
        int rank = (99 * samples.Length + 99) / 100;
        return new(sum / samples.Length, samples[Math.Max(rank - 1, 0)]);
    }
}

/// <summary>What one bench run measured (<see cref="Bench{TGame, TState, TWorld, TInput, THero, TCommand}.Run"/>).</summary>
public sealed class BenchResult
{
    public int Entities, Window, Ticks, Warmup, Mismatches, SaveBytes;
    public Stat Step, Save, Restore, Resim, ResimFinal, Checksum, ChecksumDeep;

    /// <summary>The forward steps of the untimed first ticks: what a cold start (JIT tiers, caches) costs.</summary>
    public Stat ColdStep;

    /// <summary>Bytes allocated and garbage collections during the timed ticks (the rollback loop's own).</summary>
    public long AllocatedBytes;

    public int Gen0Collections, Gen1Collections, Gen2Collections;

    /// <summary>Each zone's self time per forward step, then "other", from a second pass with a zone clock.</summary>
    public List<(string Name, Stat Stat)> Zones = [];

    /// <summary>The checksum of the last tick.</summary>
    public ulong FinalChecksum;
}

/// <summary>
/// The bench (the Odin headless `bench` mode's, without the snapshot rows): prepares the game's population, and every
/// tick measures the forward step, the save, the checksum, a restore <c>window</c> ticks back and the re-sim to the
/// present (step and save per tick, a client rollback at the prediction cap), then the same re-sim of final ticks
/// (no save but the last). Re-sim checksums must match the forward ones. The first window + 64 ticks are untimed.
/// </summary>
public static class Bench<TGame, TState, TWorld, TInput, THero, TCommand>
    where TGame : struct, IGame<TState, TWorld, TInput, THero, TCommand>
    where TState : unmanaged, IGameState<TState, THero, TInput>
    where TWorld : class
    where TInput : unmanaged
    where THero : unmanaged
    where TCommand : unmanaged
{
    /// <summary>Ticks run untimed after the first window: caches warm and the population settles.</summary>
    public const int WarmupTicks = 64;

    /// <summary>The checksum ticks peers compare (the "deep" ones).</summary>
    public const int DeepChecksumEvery = 16;

    /// <summary>The inputs of a scripted tick: <paramref name="players"/> scripted members in the first slots.</summary>
    public static Inputs<TInput, TCommand> Scripted(Sim<TGame, TState, TWorld, TInput, THero, TCommand> sim, uint tick,
        int players)
    {
        var inputs = new Inputs<TInput, TCommand>();
        ref Players<THero, TInput> seated = ref TState.PlayersOf(ref sim.State);
        for (int slot = 0; slot < Math.Min(players, Players<THero, TInput>.Count); slot++)
        {
            inputs.Seat(in seated, slot, (ushort)(slot + 1));
            inputs.Input[slot] = TGame.ScriptedInput(sim.Seed, slot, tick);
            TGame.ScriptedCommands(sim.Seed, slot, tick, ref inputs);
        }
        return inputs;
    }

    public static BenchResult Run(int entities, int window, int ticks, ulong seed, int players)
    {
        if (window < 1 || window > Sim<TGame, TState, TWorld, TInput, THero, TCommand>.PredictionWindow)
            throw new ArgumentOutOfRangeException(nameof(window));
        var sim = new Sim<TGame, TState, TWorld, TInput, THero, TCommand>(seed);
        TGame.BenchPrepare(ref sim.State, sim.World, entities);
        sim.Save();
        var result = new BenchResult { Entities = entities, Window = window, Ticks = ticks };
        var step = new double[ticks];
        var save = new double[ticks];
        var restore = new double[ticks];
        var resim = new double[ticks];
        var resimFinal = new double[ticks];
        var checksum = new double[ticks];
        var checksumDeep = new double[ticks];
        var cold = new double[ticks];
        var recorded = new Inputs<TInput, TCommand>[ticks + 1];
        var forward = new ulong[ticks + 1];
        int warmup = window + WarmupTicks;
        if (warmup >= ticks) warmup = 0;
        result.Warmup = warmup;
        int steps = 0, colds = 0, rollbacks = 0, checksums = 0, deepChecksums = 0;
        long allocatedBefore = 0;
        int gen0 = 0, gen1 = 0, gen2 = 0;
        for (uint tick = 1; tick <= ticks; tick++)
        {
            bool timed = tick > warmup;
            if (tick == warmup + 1)
            {
                allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                gen0 = GC.CollectionCount(0);
                gen1 = GC.CollectionCount(1);
                gen2 = GC.CollectionCount(2);
            }
            recorded[tick] = Scripted(sim, tick, players);
            long stepStart = Stopwatch.GetTimestamp();
            sim.Step(in recorded[tick], save: false);
            long stepEnd = Stopwatch.GetTimestamp();
            sim.Save();
            long saveEnd = Stopwatch.GetTimestamp();
            forward[tick] = sim.Checksum();
            long checksumEnd = Stopwatch.GetTimestamp();
            if (timed)
            {
                if (tick % DeepChecksumEvery == 0) checksumDeep[deepChecksums++] = Micros(saveEnd, checksumEnd);
                else checksum[checksums++] = Micros(saveEnd, checksumEnd);
                step[steps] = Micros(stepStart, stepEnd);
                save[steps] = Micros(stepEnd, saveEnd);
                steps++;
            }
            else
            {
                cold[colds++] = Micros(stepStart, stepEnd);
            }
            if (tick < window) continue;
            uint rollbackTo = tick - (uint)window;
            // The final-tick burst first: it leaves rollbackTo + 1 .. tick - 1 unsaved, and the saved re-sim after it
            // saves them again, so the next tick's restore target is in the ring.
            if (!sim.Restore(rollbackTo)) throw new InvalidOperationException($"tick {rollbackTo} left the ring");
            long finalStart = Stopwatch.GetTimestamp();
            for (uint again = rollbackTo + 1; again < tick; again++) sim.Step(in recorded[again], save: false);
            sim.Step(in recorded[tick]);
            long finalEnd = Stopwatch.GetTimestamp();
            if (sim.Checksum() != forward[tick]) result.Mismatches++;
            long restoreStart = Stopwatch.GetTimestamp();
            if (!sim.Restore(rollbackTo)) throw new InvalidOperationException($"tick {rollbackTo} left the ring");
            long restoreEnd = Stopwatch.GetTimestamp();
            for (uint again = rollbackTo + 1; again <= tick; again++) sim.Step(in recorded[again]);
            long resimEnd = Stopwatch.GetTimestamp();
            if (sim.Checksum() != forward[tick]) result.Mismatches++;
            if (timed)
            {
                restore[rollbacks] = Micros(restoreStart, restoreEnd);
                resim[rollbacks] = Micros(restoreEnd, resimEnd);
                resimFinal[rollbacks] = Micros(finalStart, finalEnd);
                rollbacks++;
            }
        }
        result.AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        result.Gen0Collections = GC.CollectionCount(0) - gen0;
        result.Gen1Collections = GC.CollectionCount(1) - gen1;
        result.Gen2Collections = GC.CollectionCount(2) - gen2;
        result.FinalChecksum = forward[ticks];
        result.Step = Stat.Of(step.AsSpan(0, steps));
        result.Save = Stat.Of(save.AsSpan(0, steps));
        result.Restore = Stat.Of(restore.AsSpan(0, rollbacks));
        result.Resim = Stat.Of(resim.AsSpan(0, rollbacks));
        result.ResimFinal = Stat.Of(resimFinal.AsSpan(0, rollbacks));
        result.Checksum = Stat.Of(checksum.AsSpan(0, checksums));
        result.ChecksumDeep = Stat.Of(checksumDeep.AsSpan(0, deepChecksums));
        result.ColdStep = Stat.Of(cold.AsSpan(0, colds));
        result.SaveBytes = Sim<TGame, TState, TWorld, TInput, THero, TCommand>.SaveBytes;
        Zones(entities, seed, recorded, warmup, result);
        return result;
    }

    // The zone pass: the same forward ticks with a zone clock, each zone's time per step and the rest as "other".
    private static void Zones(int entities, ulong seed, Inputs<TInput, TCommand>[] recorded, int warmup,
        BenchResult result)
    {
        string[] names = TGame.ZoneNames;
        if (names.Length == 0) return;
        var sim = new Sim<TGame, TState, TWorld, TInput, THero, TCommand>(seed);
        TGame.BenchPrepare(ref sim.State, sim.World, entities);
        sim.Save();
        var clock = new ZoneClock();
        sim.Zones = clock;
        int timed = recorded.Length - 1 - warmup;
        var samples = new double[names.Length + 1][];
        for (int i = 0; i < samples.Length; i++) samples[i] = new double[Math.Max(timed, 0)];
        var before = new long[ZoneClock.MaxZones];
        int count = 0;
        for (uint tick = 1; tick < recorded.Length; tick++)
        {
            clock.Totals.CopyTo(before, 0);
            long start = Stopwatch.GetTimestamp();
            sim.Step(in recorded[tick], save: false);
            long end = Stopwatch.GetTimestamp();
            sim.Save();
            if (tick <= warmup) continue;
            long zoned = 0;
            for (int zone = 0; zone < names.Length; zone++)
            {
                long spent = clock.Totals[zone] - before[zone];
                zoned += spent;
                samples[zone][count] = Ticks(spent);
            }
            samples[names.Length][count] = Ticks(end - start - zoned);
            count++;
        }
        for (int zone = 0; zone < names.Length; zone++) result.Zones.Add((names[zone], Stat.Of(samples[zone].AsSpan(0, count))));
        result.Zones.Add(("other", Stat.Of(samples[names.Length].AsSpan(0, count))));
    }

    private static double Micros(long from, long to) => Ticks(to - from);

    private static double Ticks(long ticks) => ticks * 1_000_000.0 / Stopwatch.Frequency;
}
