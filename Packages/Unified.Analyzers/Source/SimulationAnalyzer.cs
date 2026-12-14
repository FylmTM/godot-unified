using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Unified.Analyzers;

// Rules apply to gameplay code: files under a Simulation folder, or any file whose .editorconfig section sets
// unified_simulation = true. Set unified_simulation = false to exempt a file. UNI004 applies everywhere.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SimulationAnalyzer : DiagnosticAnalyzer {
    private static readonly DiagnosticDescriptor FloatingPoint = new(
        "UNI002",
        "Floating-point gameplay",
        "Use integer units or fixed point in gameplay. This expression uses '{0}'.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor ExternalState = new(
        "UNI003",
        "External state in gameplay",
        "'{0}' can differ during replay. Use tick inputs or state owned by the frame.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor CopiedReference = new(
        "UNI004",
        "Edited copy",
        "'{0}' returns a reference for editing, and 'var' copies it, so changes to '{1}' are lost. Write 'ref var {1} = ref ...', " +
        "or use Read for a copy.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor EngineApi = new(
        "UNI005",
        "Godot API in gameplay",
        "'{0}' belongs to the engine and can differ between peers or during replay. Read it in the view and send it as input.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor StaticState = new(
        "UNI006",
        "Mutable static state in gameplay",
        "'{0}' is static and writable, so rollback cannot restore it. Keep gameplay state in the frame, or make it const or readonly.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [FloatingPoint, ExternalState, CopiedReference, EngineApi, StaticState];

    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start => {
            var scopes = new ConcurrentDictionary<SyntaxTree, bool>();
            var options = start.Options.AnalyzerConfigOptionsProvider;
            bool Gameplay(SyntaxTree tree) => scopes.GetOrAdd(tree, key => {
                if (options.GetOptions(key).TryGetValue("unified_simulation", out var value)) {
                    return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                }
                var path = key.FilePath.Replace('\\', '/');
                return path.Contains("/Simulation/");
            });
            start.RegisterOperationAction(
                operation => {
                    if (Gameplay(operation.Operation.Syntax.SyntaxTree)) {
                        Inspect(operation);
                    }
                },
                OperationKind.Literal,
                OperationKind.FieldReference,
                OperationKind.PropertyReference,
                OperationKind.LocalReference,
                OperationKind.ParameterReference,
                OperationKind.ArrayElementReference,
                OperationKind.Invocation,
                OperationKind.ObjectCreation,
                OperationKind.Conversion,
                OperationKind.Binary,
                OperationKind.Unary,
                OperationKind.TypeOf
            );
            start.RegisterOperationAction(InspectCopy, OperationKind.VariableDeclarator);
        });
    }

    private static void InspectCopy(OperationAnalysisContext context) {
        var declarator = (IVariableDeclaratorOperation)context.Operation;
        if (declarator.Symbol.RefKind != RefKind.None || declarator.Initializer?.Value is not { } value) {
            return;
        }
        ISymbol? member = value switch {
            IInvocationOperation { TargetMethod: { ReturnsByRef: true } method } => method,
            IPropertyReferenceOperation { Property: { ReturnsByRef: true } property } => property,
            _ => null
        };
        if (member == null || !IsUnified(member.ContainingNamespace)) {
            return;
        }
        // Reading a copy is fine. Changing one is the bug: the stored row keeps its old value.
        var root = declarator;
        IOperation top = root;
        while (top.Parent != null) {
            top = top.Parent;
        }
        foreach (var operation in top.Descendants()) {
            var target = operation switch {
                IAssignmentOperation assignment => assignment.Target,
                IIncrementOrDecrementOperation step => step.Target,
                IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => argument.Value,
                _ => null
            };
            if (target is IMemberReferenceOperation && Root(target) is ILocalReferenceOperation local &&
                SymbolEqualityComparer.Default.Equals(local.Local, declarator.Symbol)) {
                context.ReportDiagnostic(Diagnostic.Create(
                    CopiedReference,
                    declarator.Syntax.GetLocation(),
                    member.Name,
                    declarator.Symbol.Name
                ));
                return;
            }
        }
    }

    private static IOperation Root(IOperation operation) {
        while (operation is IMemberReferenceOperation { Instance: { } instance }) {
            operation = instance;
        }
        return operation;
    }

    private static bool IsUnified(INamespaceSymbol? space) {
        for (; space != null && !space.IsGlobalNamespace; space = space.ContainingNamespace) {
            if (space.ContainingNamespace.IsGlobalNamespace) {
                return space.Name == "Unified";
            }
        }
        return false;
    }

    private static bool IsGodot(INamespaceSymbol? space) {
        for (; space != null && !space.IsGlobalNamespace; space = space.ContainingNamespace) {
            if (space.ContainingNamespace.IsGlobalNamespace) {
                return space.Name == "Godot";
            }
        }
        return false;
    }

    private static void Inspect(OperationAnalysisContext context) {
        var op = context.Operation;
        var parent = op.Parent is IArgumentOperation argument ? argument.Parent : op.Parent;
        if (IsFloating(op.Type) && !IsFloating(parent?.Type) && !(parent is IBinaryOperation comparison &&
            comparison.RightOperand == op && IsFloating(comparison.LeftOperand.Type))) {
            context.ReportDiagnostic(Diagnostic.Create(FloatingPoint, op.Syntax.GetLocation(), op.Type));
        }
        ISymbol? member = op switch {
            IInvocationOperation call => call.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            IMemberReferenceOperation access => access.Member,
            _ => null
        };
        if (member == null) {
            return;
        }
        // Godot math types are reported once as floating point.
        if (IsGodot(member.ContainingNamespace) && !IsFloating(member.ContainingType)) {
            context.ReportDiagnostic(Diagnostic.Create(EngineApi, op.Syntax.GetLocation(), member.ContainingType?.Name + "." + member.Name));
            return;
        }
        if (Writable(member)) {
            context.ReportDiagnostic(Diagnostic.Create(StaticState, op.Syntax.GetLocation(), member.Name));
            return;
        }
        if (member.Name == "Shared" && parent is IInvocationOperation outer &&
            SymbolEqualityComparer.Default.Equals(member.ContainingType, outer.TargetMethod.ContainingType)) {
            return;
        }
        bool external = member.ContainingType?.Name switch {
            "DateTime" or "DateTimeOffset" => member.Name is "Now" or "UtcNow" or "Today",
            "Environment" => member.Name is "TickCount" or "TickCount64",
            "Guid" => member.Name == "NewGuid",
            "Stopwatch" or "Random" or "RandomNumberGenerator" or "TimeProvider" => true,
            _ => false
        };
        if (external && member.ContainingNamespace.ToDisplayString() is "System" or "System.Diagnostics" or "System.Security.Cryptography") {
            context.ReportDiagnostic(Diagnostic.Create(ExternalState, op.Syntax.GetLocation(), member));
        }
    }

    // A writable static in the game's own code survives a rollback with the value of the abandoned prediction.
    private static bool Writable(ISymbol member) => member switch {
        IFieldSymbol field => field.IsStatic && !field.IsReadOnly && !field.IsConst && field.Locations.Any(location => location.IsInSource),
        IPropertySymbol property => property.IsStatic && property.SetMethod != null && property.Locations.Any(location => location.IsInSource),
        _ => false
    };

    private static bool IsFloating(ITypeSymbol? type) {
        if (type?.SpecialType is SpecialType.System_Single or SpecialType.System_Double) {
            return true;
        }
        return type?.Name switch {
            "Half" => type.ContainingNamespace.ToDisplayString() == "System",
            "Vector2" or "Vector3" or "Vector4" or "Quaternion" or "Matrix3x2" or "Matrix4x4" or "Basis" or "Transform3D" or
                "Transform2D" or "Aabb" or "Rect2" or "Plane" =>
                type.ContainingNamespace.ToDisplayString() is "System.Numerics" or "Godot",
            _ => false
        };
    }
}
