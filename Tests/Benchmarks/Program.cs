using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Benchmarks;

internal static partial class Program {
    private const int Warmup = 12;
    private const int Samples = 41;

    private static void Main() {
        string runtime = $"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.RuntimeIdentifier}";
        Console.WriteLine($"{runtime}, {Warmup} warmup + {Samples} timed batches, median and p95 in us/op");
        foreach (int count in new[] { 2048, 16384 }) {
            Console.WriteLine($"{count} entities");
            Storage(count);
            Simulation(count);
        }
        Console.WriteLine("Player handoff with unchanged controls");
        Handoff();
        Console.WriteLine("256 events per tick, including input and prediction");
        Events(speculative: false);
        Events(speculative: true);
        Console.WriteLine("Growing history");
        Measure("4096 ticks, one spawn each", 1, Grow);
    }

    private static int Measure(string label, int batch, Action run, Action? prepare = null) {
        Span<double> elapsed = stackalloc double[Samples];
        long allocated = 0;
        for (int i = -Warmup; i < elapsed.Length; i++) {
            prepare?.Invoke();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int n = 0; n < batch; n++) {
                run();
            }
            long end = Stopwatch.GetTimestamp();
            if (i >= 0) {
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                elapsed[i] = (end - start) * 1e6 / Stopwatch.Frequency / batch;
            }
        }
        elapsed.Sort();
        double bytes = (double)allocated / (Samples * batch);
        int p95 = (int)Math.Ceiling(Samples * 0.95) - 1;
        Console.WriteLine($"  {label,-30} {elapsed[Samples / 2],9:F2} {elapsed[p95],9:F2}    {bytes,10:F2} B/op  {allocated} B total");
        return (Warmup + elapsed.Length) * batch;
    }

    private static void Require(bool condition, [CallerArgumentExpression(nameof(condition))] string? check = null) {
        if (!condition) {
            throw new InvalidOperationException($"Benchmark check failed for {check}.");
        }
    }
}
