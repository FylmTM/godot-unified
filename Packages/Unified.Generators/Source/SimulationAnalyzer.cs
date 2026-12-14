using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Unified.Generators;

// Opt in per simulation folder. A Godot project can contain both rules and views.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SimulationAnalyzer : DiagnosticAnalyzer {
    private static readonly DiagnosticDescriptor FloatingPoint = new(
        "UNI002",
        "Floating-point gameplay",
        "Use integer units or fixed point in gameplay. This expression uses '{0}'.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: false
    );

    private static readonly DiagnosticDescriptor ExternalState = new(
        "UNI003",
        "External state in gameplay",
        "'{0}' can differ during replay. Use tick inputs or state owned by the frame.",
        "Unified",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: false
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [FloatingPoint, ExternalState];

    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(
            Inspect,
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
            OperationKind.Unary
        );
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
        if (member == null || (member.Name == "Shared" && parent is IInvocationOperation outer &&
            SymbolEqualityComparer.Default.Equals(member.ContainingType, outer.TargetMethod.ContainingType))) {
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

    private static bool IsFloating(ITypeSymbol? type) {
        if (type?.SpecialType is SpecialType.System_Single or SpecialType.System_Double) {
            return true;
        }
        return type?.Name switch {
            "Half" => type.ContainingNamespace.ToDisplayString() == "System",
            "Vector2" or "Vector3" or "Vector4" or "Quaternion" or "Matrix3x2" or "Matrix4x4" =>
                type.ContainingNamespace.ToDisplayString() is "System.Numerics" or "Godot",
            _ => false
        };
    }
}
