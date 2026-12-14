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
            public static class GD { public static uint Randi() => 4; public static void Print(object value) { } }
            public static class Time { public static ulong GetTicksMsec() => 0; }
            public static class GD2 { }
            public struct Vector2I { public int X; public int Length() => X; }
            public struct Vector3 { public float X; }
        }
        """;

    private static int Main() => RunChecks(() => {
        EditedCopies();
        CopiedMethodsAndWriteBacks();
        NamedEvents();
        EngineAndStatics();
        GameplayScope();
        GeneratedInputs();
        ChangedTemporaries();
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

    // A command queued on a positional record's property lands on the getter's copy. Fields, ref returns, readonly
    // members, enums and inherited members are fine.
    private static void ChangedTemporaries() {
        const string source = """
            using Unified;
            enum Mode { Idle, Busy }
            struct Tap : System.IEquatable<Tap> {
                public byte Power;
                public bool Equals(Tap other) => Power == other.Power;
            }
            struct Queue {
                public int Count;
                public void Add() => Count++;
                public readonly int Peek() => Count;
                public override string ToString() => "queue";
            }
            record struct Pressed(bool Dash, Queue Orders);
            struct Held { public Queue Orders; }
            class Hud {
                private Pressed[] _pressed = new Pressed[2];
                private Held[] _held = new Held[2];
                private Queue _queue;
                private ref Queue Shared => ref _queue;
                private Mode Mode => Mode.Idle;
                void Send() {
                    _pressed[0].Orders.Add();
                    _held[0].Orders.Add();
                    Shared.Add();
                    int count = _pressed[0].Orders.Peek();
                    string text = _pressed[0].Orders.ToString() + Mode.ToString();
                }
            }
            """;
        var found = Run((View, source)).Where(d => d.Id == "UNI008").ToList();
        Check(found.Count == 1 && found[0].GetMessage().Contains("'Orders'") && found[0].GetMessage().Contains("'Add'"), string.Join("\n", found));
    }

    private static void EngineAndStatics() {
        const string source = """
            static class Rules {
                static int _spawned;
                static readonly int[] Waves = [1, 2];
                static readonly int[] Counts = new int[4];
                static readonly System.Collections.Generic.List<int> Scratch = [];
                const int Limit = 3;
                static int Roll() => (int)Godot.GD.Randi() + (int)Godot.Time.GetTicksMsec();
                static int Count() => ++_spawned + Waves[0] + Limit + Scratch.Count;
                static void Fill() { Counts[1]++; Scratch.Add(1); }
                static long Clock() => System.DateTime.Now.Ticks;
                static int Hash(string name) => name.GetHashCode() + System.HashCode.Combine(1, 2);
                static int Cell(Godot.Vector2I cell) { Godot.GD.Print(cell.X); return cell.Length(); }
            }
            """;
        var found = Run((Rules, source), ("C:/game/Engine.cs", Engine));
        Check(found.Count(d => d.Id == "UNI005") == 2, string.Join("\n", found));
        Check(found.Count(d => d.Id == "UNI006") == 3, string.Join("\n", found));
        Check(found.Count(d => d.Id == "UNI003") == 3, string.Join("\n", found));
    }

    // Methods that change a struct, ref arguments and with-copies of an edited row lose their changes too.
    private static void CopiedMethodsAndWriteBacks() {
        const string source = """
            using Unified;
            struct Hero { public int Health; public Countdown Rest; public void Hurt() => Health--; }
            struct Spot { public int X; }
            struct Arena { public Table<Hero> Heroes; public Handle<Hero> Lead; public Clock Clock; public Spot Spawn; }
            static class Rules {
                static void Heal(ref Hero hero) => hero.Health++;
                static void Aim(Spot spot) { }
                static void Update(GameFrame<Arena, int> game) {
                    var heroes = game.Edit(game.State.Heroes);
                    var resting = heroes.Edit(game.State.Lead);
                    resting.Rest.Start(1, 5);
                    var hurt = heroes.Edit(game.State.Lead);
                    hurt.Hurt();
                    var healed = heroes.Edit(game.State.Lead);
                    Heal(ref healed);
                    var replaced = heroes.Edit(game.State.Lead);
                    replaced = replaced with { Health = 1 };
                    Hero later;
                    later = heroes.Edit(game.State.Lead);
                    later.Health++;
                    var clock = game.State;
                    clock.Clock.Advance();
                    var kept = heroes.Edit(game.State.Lead);
                    kept.Health = 2;
                    heroes.Edit(game.State.Lead) = kept;
                    var read = heroes.Edit(game.State.Lead);
                    bool running = read.Rest.Running(3);
                    var timer = game.State.Clock;
                    timer.Advance();
                    var restored = game.State.Clock;
                    restored.Advance();
                    game.State.Clock = restored;
                    var glance = heroes.Edit(game.State.Lead).Rest;
                    bool waiting = glance.Running(3);
                    var aim = game.State.Spawn;
                    aim.X += 2;
                    Aim(aim);
                }
            }
            """;
        var found = Run((Rules, source)).Where(d => d.Id == "UNI004").Select(d => d.GetMessage()).ToList();
        foreach (var name in new[] { "resting", "hurt", "healed", "replaced", "later", "clock", "timer" }) {
            Check(found.Any(message => message.Contains($"'{name}'")), name + "\n" + string.Join("\n", found));
        }
        Check(found.Count == 7, string.Join("\n", found));
    }

    private static void NamedEvents() {
        const string source = """
            using Unified;
            readonly record struct Scored(PlayerRef Player, int Points);
            static class Rules {
                static void Update(GameFrame<int, int> game) {
                    game.Emit(new Scored(default, 1));
                    game.Emit(3);
                    game.Emit(new PlayerRef(1));
                }
            }
            """;
        Check(Run((Rules, source)).Count(d => d.Id == "UNI007") == 2);
        Check(!Run((View, source)).Any(d => d.Id == "UNI007"));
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
        // Only folders inside the project count, but a rules project may itself be the Simulation folder.
        int Count(string project, string path) =>
            Run(new Options([], project), (path, source), ("C:/game/Engine.cs", Engine)).Count(d => d.Id is "UNI002" or "UNI005");
        Check(Count("C:/Simulation/game/", "C:/Simulation/game/View/Hud.cs") == 0);
        Check(Count("C:/game/", "C:/game/simulation/Rules.cs") == 2);
        Check(Count("C:/game/Simulation/", "C:/game/Simulation/Rules.cs") == 2);
        Check(Count("C:\\game\\Simulation\\", "C:/game/Simulation/Combat/Rules.cs") == 2);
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

        // Unusual but valid: a 64-bit enum, members named like generated locals, a generic outer type.
        const string unusual = """
            using Unified;
            public enum Wide : ulong { None = 0, Far = 18_000_000_000_000_000_000 }
            public partial class Outer<T> {
                [GameInput] public partial record struct Odd(Wide Reach, int offset, byte source, [InputRange(0, 255)] byte Full);
            }
            """;
        var (oddDiagnostics, oddCompiled) = Generate(unusual);
        Check(oddDiagnostics.IsEmpty, string.Join("\n", oddDiagnostics));
        Check(oddCompiled.IsEmpty, string.Join("\n", oddCompiled));

        const string invalid = """
            using Unified;
            [GameInput] public partial struct Aim { public float Yaw; }
            [GameInput] public struct Closed { public int Value; }
            [GameInput] public partial struct Locked : System.IEquatable<Locked> {
                public int Value { get; }
                public bool Equals(Locked other) => Value == other.Value;
            }
            public enum Stance : byte { Low = 1, High = 2 }
            [GameInput] public partial record struct Gear([InputRange(1, 4)] byte Value);
            [GameInput] public partial record struct Pose(Stance Stance);
            [GameInput] public partial record struct Empty([InputRange(3, -3)] int Value);
            [GameInput] public partial record struct Wide([InputRange(0, 300)] byte Value);
            [GameInput] public partial record struct Named(int Size);
            [GameInput] public partial struct Plain { public int Value; }
            """;
        var (reported, _) = Generate(invalid);
        Check(reported.Count(d => d.Id == "UNI100") == 11, string.Join("\n", reported));
        foreach (var text in new[] { "excludes 0", "Stance", "is empty", "does not fit", "generated member", "record struct" }) {
            Check(reported.Any(d => d.GetMessage().Contains(text)), text + "\n" + string.Join("\n", reported));
        }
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

    private sealed class Options(Dictionary<string, string> simulation, string? project = null) : AnalyzerConfigOptionsProvider {
        public override AnalyzerConfigOptions GlobalOptions => project == null ? Empty.Instance : new Project(project);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            simulation.TryGetValue(tree.FilePath, out var value) ? new Single(value) : Empty.Instance;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty.Instance;

        private sealed class Single(string value) : AnalyzerConfigOptions {
            public override bool TryGetValue(string key, out string result) {
                result = value;
                return key == "unified_simulation";
            }
        }

        private sealed class Project(string directory) : AnalyzerConfigOptions {
            public override bool TryGetValue(string key, out string result) {
                result = directory;
                return key == "build_property.projectdir";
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
