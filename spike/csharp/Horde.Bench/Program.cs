// horde's headless binary for the spike: `bench` (the Odin headless bench's rows) and `trace` (a scripted play run's
// per-tick checksums, in the Odin `sim --trace` format, optionally compared with another trace).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Horde;
using Unified.Sim;
using HordeBench = Unified.Sim.Bench<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
using HordeSim = Unified.Sim.Sim<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
long started = Stopwatch.GetTimestamp();

if (args.Length == 0 || args[0] is "help" or "-h" or "--help")
{
    Console.WriteLine("""
        usage: Horde.Bench <mode> [options]
          bench [--entities E] [--window W] [--ticks N] [--seed S] [--players P] [--rounds R] [--json FILE]
              times step, save, checksum, restore and a re-sim at the prediction cap every tick (defaults: horde's
              standard row, 2000 enemies, the 14-tick window, 600 ticks, seed 1, 4 players); --rounds runs the whole
              bench R times in this process, a line each: the first is a session's first seconds (a JIT's tiers
              still compiling), the last the steady state, and the JSON is the last's
          trace --ticks N [--seed S] [--players P] [--out FILE] [--compare FILE]
              a scripted play run (no bench setup); writes each tick's checksum as `tick checksum` lines, and with
              --compare names the first tick that differs from another trace (the Odin binary's `sim --trace`)
        """);
    return 0;
}

var options = new Dictionary<string, string>();
for (int i = 1; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
    {
        Console.Error.WriteLine($"unknown argument: {args[i]}");
        return 2;
    }
    options[args[i][2..]] = args[++i];
}

string runtime = RuntimeFeature.IsDynamicCodeCompiled ? "jit" : "aot";
#if NUMBERS_F32
const string numbers = "f32";
#elif NUMBERS_FIXED32
const string numbers = "fixed32";
#else
const string numbers = "fixed64";
#endif
string platform =
    $"{RuntimeInformation.OSDescription.Split(' ')[0].ToLowerInvariant()}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";

return args[0] switch
{
    "bench" => Bench(),
    "trace" => Trace(),
    _ => Unknown(),
};

int Bench()
{
    int entities = Int("entities", 2000);
    int window = Int("window", HordeSim.PredictionWindow);
    int ticks = Int("ticks", 600);
    ulong seed = (ulong)Int("seed", 1);
    int players = Int("players", Tuning.Players);
    int rounds = Int("rounds", 1);
    string? json = Text("json");
    if (!NoneLeft()) return 2;
    BenchResult? result = null;
    for (int round = 1; round <= rounds; round++)
    {
        result = HordeBench.Run(entities, window, ticks, seed, players);
        Print(result, rounds > 1 ? $"round {round}: " : "", round == 1);
        if (result.Mismatches != 0) return 1;
    }
    if (json != null && result != null) File.WriteAllText(json, Json(result));
    return 0;
}

int Trace()
{
    int ticks = Int("ticks", 0);
    ulong seed = (ulong)Int("seed", 1);
    int players = Int("players", Tuning.Players);
    string? output = Text("out");
    string? compare = Text("compare");
    if (!NoneLeft()) return 2;
    if (ticks <= 0)
    {
        Console.Error.WriteLine("trace: --ticks N is required");
        return 2;
    }
    var sim = new HordeSim(seed);
    var lines = new StringBuilder();
    int matchesOver = 0, heroesDown = 0;
    for (uint tick = 1; tick <= ticks; tick++)
    {
        Inputs<Input, Command> inputs = HordeBench.Scripted(sim, tick, players);
        sim.Step(in inputs);
        foreach (RawEvent raw in sim.EventsAt(tick))
        {
            if (raw.Kind == EventMatchOver.Kind) matchesOver++;
            else if (raw.Kind == EventHeroDown.Kind) heroesDown++;
        }
        lines.Append($"{tick:D6} {sim.Checksum():x16}\n");
    }
    string trace = lines.ToString();
    if (output != null) File.WriteAllText(output, trace);
    string verdict = "";
    bool same = true;
    if (compare != null)
    {
        string[] ours = trace.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] theirs = File.ReadAllText(compare).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int first = -1;
        for (int i = 0; i < Math.Min(ours.Length, theirs.Length) && first < 0; i++)
        {
            if (ours[i].Trim() != theirs[i].Trim()) first = i;
        }
        same = first < 0 && ours.Length == theirs.Length;
        verdict = first >= 0
            ? $",\"same\":false,\"first_difference\":\"{ours[first]} vs {theirs[first].Trim()}\""
            : $",\"same\":{(same ? "true" : "false")},\"compared\":{Math.Min(ours.Length, theirs.Length)}";
    }
    Console.WriteLine(
        $"{{\"mode\":\"trace\",\"numbers\":\"{numbers}\",\"runtime\":\"{runtime}\",\"ticks\":{ticks},\"seed\":{seed},\"players\":{players},\"heroes_down\":{heroesDown},\"matches_over\":{matchesOver},\"final_checksum\":\"{sim.Checksum():x16}\"{verdict}}}");
    return same ? 0 : 1;
}

int Unknown()
{
    Console.Error.WriteLine($"unknown mode: {args[0]} (help: the modes)");
    return 2;
}

int Int(string name, int fallback) => options.Remove(name, out string? value) ? int.Parse(value) : fallback;

string? Text(string name) => options.Remove(name, out string? value) ? value : null;

bool NoneLeft()
{
    foreach (string name in options.Keys) Console.Error.WriteLine($"unknown option: --{name}");
    return options.Count == 0;
}

void Print(BenchResult r, string prefix, bool first)
{
    double frame = r.Step.P99 + r.Restore.P99 + r.Resim.P99 + r.ChecksumDeep.P99;
    Console.WriteLine(
        $"{prefix}horde ({numbers}, {runtime}, {RuntimeInformation.FrameworkDescription}, {platform}) step {r.Step.P99:F0} us + restore {r.Restore.P99:F0} us + {r.Window}-tick re-sim {r.Resim.P99:F0} us + deep checksum {r.ChecksumDeep.P99:F0} us = {frame / 1000:F2} ms at p99 (means {r.Step.Mean:F0} + {r.Resim.Mean:F0} us); final ticks {r.ResimFinal.P99:F0} us; save {r.Save.P99:F0} us ({r.SaveBytes} bytes), restore {r.Restore.Mean:F0} us, checksum {r.Checksum.Mean:F1} us (deep {r.ChecksumDeep.Mean:F1} us)");
    var zones = new StringBuilder();
    foreach ((string name, Stat stat) in r.Zones) zones.Append($"{(zones.Length > 0 ? ", " : "")}{name} {stat.Mean:F1}");
    Console.WriteLine($"      zones (us per step, mean): {zones}");
    Console.WriteLine(
        $"      {(first ? "cold" : "warm-up, not cold")}: the first {r.Warmup} forward steps {r.ColdStep.Mean:F0} us mean ({r.ColdStep.P99:F0} p99); timed loop allocated {r.AllocatedBytes} bytes, {r.Gen0Collections}/{r.Gen1Collections}/{r.Gen2Collections} gen0/1/2 GCs; {r.Mismatches} mismatches; final checksum {r.FinalChecksum:x16}; {Stopwatch.GetElapsedTime(started).TotalSeconds:F2} s since start");
}

string Json(BenchResult r)
{
    static string S(Stat s) => $"{{\"mean\":{s.Mean:F2},\"p99\":{s.P99:F2}}}";
    var zones = new StringBuilder();
    foreach ((string name, Stat stat) in r.Zones) zones.Append($"{(zones.Length > 0 ? "," : "")}\"{name}\":{S(stat)}");
    return $"{{\"numbers\":\"{numbers}\",\"runtime\":\"{runtime}\",\"framework\":\"{RuntimeInformation.FrameworkDescription}\",\"platform\":\"{platform}\"," +
        $"\"entities\":{r.Entities},\"window\":{r.Window},\"ticks\":{r.Ticks},\"warmup\":{r.Warmup}," +
        $"\"step_us\":{S(r.Step)},\"save_us\":{S(r.Save)},\"restore_us\":{S(r.Restore)},\"resim_us\":{S(r.Resim)}," +
        $"\"resim_final_us\":{S(r.ResimFinal)},\"checksum_us\":{S(r.Checksum)},\"checksum_deep_us\":{S(r.ChecksumDeep)}," +
        $"\"cold_step_us\":{S(r.ColdStep)},\"save_bytes\":{r.SaveBytes},\"allocated_bytes\":{r.AllocatedBytes}," +
        $"\"gc\":[{r.Gen0Collections},{r.Gen1Collections},{r.Gen2Collections}],\"mismatches\":{r.Mismatches}," +
        $"\"final_checksum\":\"{r.FinalChecksum:x16}\",\"zones\":{{{zones}}}}}";
}
