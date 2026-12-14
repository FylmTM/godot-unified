using System.Diagnostics;
using Godot;
using Unified;
using static Survivor.View.Driver;

namespace Survivor.View;

public partial class Main {
    private const int BenchPopulation = 1000;
    private const int BenchWarmup = 240;
    private const int BenchBatch = 64;
    private const int BenchBatches = 20;

    /// <summary>
    /// Simulation cost at a fixed crowd: four scripted players in an endless match holding the population, every
    /// input on time, no rollback, no views.
    /// </summary>
    private void Bench() {
        try {
            using var run = new Driver(Game.Start(_level, roster: [P1, P2, P3, P4], population: BenchPopulation), P1, P2, P3, P4);
            // Time the game as it ships, without the second run of each tick that checks use.
            run.Session.VerifyRollback = false;
            run.Step(BenchWarmup);
            var batches = new double[BenchBatches];
            long allocated = 0;
            int enemies = 0;
            for (int batch = 0; batch < BenchBatches; batch++) {
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                run.Step(BenchBatch);
                batches[batch] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / BenchBatch;
                allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
                enemies += run.Frame.Read(run.State.Enemies).Count;
            }
            Array.Sort(batches);
            string engine = OS.IsDebugBuild() ? "debug engine" : "release engine";
#if DEBUG
            string build = $"Debug assemblies, {engine}";
#else
            string build = $"optimized assemblies, {engine}";
#endif
            GD.Print(
                $"Bench: {BenchPopulation} enemies held (mean {enemies / BenchBatches} present), 4 bots, {_level.ItemCount} items, " +
                $"ticks {BenchWarmup + 1}-{run.Tick}. Median {batches[BenchBatches / 2]:0} µs/tick, " +
                $"p95 {batches[(int)(BenchBatches * 0.95)]:0} µs/tick over {BenchBatches} batches of {BenchBatch}, " +
                $"{allocated / (BenchBatches * BenchBatch)} B/tick allocated. {build}, {System.Environment.ProcessorCount} threads, " +
                $".NET {System.Environment.Version}, {OS.GetName()}."
            );
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
