using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Unified.Analyzers;
using static Unified.Tests.Assertions;

namespace Unified.Tests.Analyzers;

// Compile small gameplay files and check which rules report. Paths decide whether a file is gameplay.
internal static class Program {
    private const string Rules = "C:/game/Simulation/Rules.cs";
    private const string View = "C:/game/View/Hud.cs";

    // Stand-ins for engine types. The rules match the Godot namespace, not the assembly.
    private const string Engine = """
        namespace Godot {
            public static class GD { public static uint Randi() => 4; }
            public static class Time { public static ulong GetTicksMsec() => 0; }
            public struct Vector3 { public float X; }
        }
        """;

    private static int Main() => RunChecks(() => {
        EditedCopies();
        EngineAndStatics();
        GameplayScope();
        GeneratedInputs();
        Console.WriteLine("Analyzers passed. Edited copies, engine reads, statics, scopes and input formats report as expected.");
    });

    private static void EditedCopies() {
        const string source = """
            using Unified;
            struct Hero { public int Health; }
            struct Arena { public Table<Hero> Heroes; public Handle<Hero> Lead; }
            static class Rules {
                static void Update(GameFrame<Arena, int> game) {
                    var heroes = game.Edit(game.State.Heroes);
                    var lead = heroes.Edit(game.State.Lead);
                    lead.Health--;
                    var peek = heroes.Edit(game.State.Lead);
                    int health = peek.Health;
                    ref var kept = ref heroes.Edit(game.State.Lead);
                    kept.Health++;
                    var arena = game.State;
                    arena.Lead = default;
                }
            }
            """;
        var found = Run((Rules, source));
        Check(found.Count(d => d.Id == "UNI004") == 2);
        Check(found.Any(d => d.Id == "UNI004" && d.GetMessage().Contains("'lead'")));
        Check(found.Any(d => d.Id == "UNI004" && d.GetMessage().Contains("'arena'")));
        // Views copy rows on purpose, but an edited copy is the same mistake anywhere.
        Check(Run((View, source)).Count(d => d.Id == "UNI004") == 2);
    }

    private static void EngineAndStatics() {
        const string source = """
            static class Rules {
                static int _spawned;
                static readonly int[] Waves = [1, 2];
                const int Limit = 3;
                static int Roll() => (int)Godot.GD.Randi() + (int)Godot.Time.GetTicksMsec();
                static int Count() => ++_spawned + Waves[0] + Limit;
                static long Clock() => System.DateTime.Now.Ticks;
            }
            """;
        var found = Run((Rules, source), ("C:/game/Engine.cs", Engine));
        Check(found.Count(d => d.Id == "UNI005") == 2);
        Check(found.Count(d => d.Id == "UNI006") == 1);
        Check(found.Count(d => d.Id == "UNI003") == 1);
    }

    private static void GameplayScope() {
        const string source = """
            static class Rules {
                static float Speed() => 1.5f;
                static uint Roll() => Godot.GD.Randi();
            }
            """;
        Check(Run((Rules, source), ("C:/game/Engine.cs", Engine)).Count(d => d.Id is "UNI002" or "UNI005") == 2);
        Check(!Run((View, source), ("C:/game/Engine.cs", Engine)).Any(d => d.Id is "UNI002" or "UNI005"));
        // An editorconfig section can opt a file in or out.
        var options = new Options(new() { [View] = "true", [Rules] = "false" });
        Check(Run(options, (View, source), ("C:/game/Engine.cs", Engine)).Count(d => d.Id is "UNI002" or "UNI005") == 2);
        Check(!Run(options, (Rules, source), ("C:/game/Engine.cs", Engine)).Any(d => d.Id is "UNI002" or "UNI005"));
    }

    private static void GeneratedInputs() {
        const string valid = """
            using Unified;
            namespace Game;
            [System.Flags] public enum Buttons : byte { None = 0, Dash = 1, Pulse = 2 }
            [GameInput] public partial record struct Tap(byte Card);
            public static partial class Holder {
                [GameInput] public readonly partial record struct Controls(
                    [InputRange(-1, 1)] sbyte X,
                    [OneShot] Buttons Pressed,
                    CommandBatch<Tap> Taps,
                    PlayerRef Target,
                    Fix2 Aim,
                    bool Crouch
                );
            }
            """;
        var (diagnostics, compiled) = Generate(valid);
        Check(diagnostics.IsEmpty);
        Check(compiled.IsEmpty, string.Join("\n", compiled));

        const string invalid = """
            using Unified;
            [GameInput] public partial struct Aim { public float Yaw; }
            [GameInput] public struct Closed { public int Value; }
            [GameInput] public partial struct Locked { public int Value { get; } }
            """;
        var (reported, _) = Generate(invalid);
        Check(reported.Count(d => d.Id == "UNI100") == 3);
        Check(reported.Any(d => d.GetMessage().Contains("Aim.Yaw")));
        Check(reported.Any(d => d.GetMessage().Contains("partial")));
        Check(reported.Any(d => d.GetMessage().Contains("set or init")));
    }

    private static CSharpCompilation Compile(params (string Path, string Source)[] files) => CSharpCompilation.Create(
        "Game",
        files.Select(file => CSharpSyntaxTree.ParseText(file.Source, new CSharpParseOptions(LanguageVersion.Preview), file.Path)),
        References.Value,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
    );

    private static ImmutableArray<Diagnostic> Run(params (string Path, string Source)[] files) => Run(new Options([]), files);

    private static ImmutableArray<Diagnostic> Run(Options options, params (string Path, string Source)[] files) {
        var compilation = Compile(files);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Check(errors.Count == 0, string.Join("\n", errors));
        var analyzers = new AnalyzerOptions([], options);
        return compilation.WithAnalyzers([new SimulationAnalyzer()], analyzers).GetAnalyzerDiagnosticsAsync().Result;
    }

    private static (ImmutableArray<Diagnostic> Generator, ImmutableArray<Diagnostic> Compiled) Generate(string source) {
        var compilation = Compile(("C:/game/Simulation/Input.cs", source));
        var driver = CSharpGeneratorDriver.Create(new InputGenerator())
            .WithUpdatedParseOptions(new CSharpParseOptions(LanguageVersion.Preview));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
        return (diagnostics, errors);
    }

    private static readonly Lazy<MetadataReference[]> References = new(() => [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(Match<,>).Assembly.Location)
    ]);

    private sealed class Options(Dictionary<string, string> simulation) : AnalyzerConfigOptionsProvider {
        public override AnalyzerConfigOptions GlobalOptions => Empty.Instance;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            simulation.TryGetValue(tree.FilePath, out var value) ? new Single(value) : Empty.Instance;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty.Instance;

        private sealed class Single(string value) : AnalyzerConfigOptions {
            public override bool TryGetValue(string key, out string result) {
                result = value;
                return key == "unified_simulation";
            }
        }

        private sealed class Empty : AnalyzerConfigOptions {
            internal static readonly Empty Instance = new();
            public override bool TryGetValue(string key, out string value) {
                value = "";
                return false;
            }
        }
    }
}
