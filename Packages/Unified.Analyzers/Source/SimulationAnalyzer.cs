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
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor ExternalState = new(
        "UNI003",
        "External state in gameplay",
        "'{0}' can differ during replay. Use tick inputs or state owned by the frame.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor CopiedReference = new(
        "UNI004",
        "Edited copy",
        "'{0}' returns a reference for editing, and 'var' copies it, so changes to '{1}' are lost. Write 'ref var {1} = ref ...', " +
        "or use Read for a copy.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor EngineApi = new(
        "UNI005",
        "Godot API in gameplay",
        "'{0}' belongs to the engine and can differ between peers or during replay. Read it in the view and send it as input.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor StaticState = new(
        "UNI006",
        "Mutable static state in gameplay",
        "'{0}' is static and writable, so rollback cannot restore it. Keep gameplay state in the frame, or make it const or readonly.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor UnnamedEvent = new(
        "UNI007",
        "Unnamed event",
        "Emit a named event type such as 'readonly record struct Scored(PlayerRef Player, int Points)', not '{0}'. " +
        "Listeners subscribe by type, so every '{0}' would reach the same listener.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor ChangedTemporary = new(
        "UNI008",
        "Change lost on a copy",
        "'{0}' returns a copy of a struct, so '{1}' changes the copy and the change is lost. Make '{0}' a field, or copy it " +
        "to a local, change that and assign it back.",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [FloatingPoint, ExternalState, CopiedReference, EngineApi, StaticState, UnnamedEvent, ChangedTemporary];

    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start => {
            var scopes = new ConcurrentDictionary<SyntaxTree, bool>();
            var options = start.Options.AnalyzerConfigOptionsProvider;
            options.GlobalOptions.TryGetValue("build_property.projectdir", out var project);
            project = project?.Replace('\\', '/').TrimEnd('/');
            // A rules project can itself live in a Simulation folder, as Beacon.Simulation.csproj does.
            bool rulesProject = !string.IsNullOrEmpty(project) &&
                project!.EndsWith("/Simulation", StringComparison.OrdinalIgnoreCase);
            bool Gameplay(SyntaxTree tree) => scopes.GetOrAdd(tree, key => {
                if (options.GetOptions(key).TryGetValue("unified_simulation", out var value)) {
                    return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                }
                // Look for a Simulation folder inside the project, in any case, so a parent folder never counts.
                var path = key.FilePath.Replace('\\', '/');
                if (!string.IsNullOrEmpty(project) && path.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase)) {
                    if (rulesProject) {
                        return true;
                    }
                    path = path.Substring(project!.Length);
                }
                return path.IndexOf("/Simulation/", StringComparison.OrdinalIgnoreCase) >= 0;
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
            start.RegisterOperationAction(InspectCopy, OperationKind.VariableDeclarator, OperationKind.SimpleAssignment);
            start.RegisterOperationAction(InspectTemporary, OperationKind.Invocation);
        });
    }

    // queued.Orders.TryAdd(order) compiles when Orders is a property of a struct, but adds to the getter's copy. The
    // compiler is silent because the property could be meant to be read. Applies everywhere, views included.
    private static void InspectTemporary(OperationAnalysisContext context) {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        // Only the struct's own methods: ToString and other inherited or overridden members do not change it.
        if (method.IsStatic || method.IsReadOnly || method.IsOverride || method.MethodKind != MethodKind.Ordinary ||
            call.Instance is not IPropertyReferenceOperation { Property.ReturnsByRef: false } instance ||
            instance.Type is not INamedTypeSymbol { IsValueType: true, IsReadOnly: false, IsRefLikeType: false, TypeKind: TypeKind.Struct } type ||
            !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, type.OriginalDefinition)) {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(ChangedTemporary, call.Syntax.GetLocation(), instance.Property.Name, method.Name));
    }

    private static void InspectCopy(OperationAnalysisContext context) {
        ILocalSymbol? copy;
        IOperation? value;
        if (context.Operation is IVariableDeclaratorOperation declarator) {
            copy = declarator.Symbol;
            value = declarator.Initializer?.Value;
        } else {
            var assignment = (ISimpleAssignmentOperation)context.Operation;
            copy = assignment.IsRef ? null : (assignment.Target as ILocalReferenceOperation)?.Local;
            value = assignment.Value;
        }
        if (copy == null || copy.RefKind != RefKind.None || value == null) {
            return;
        }
        // A field of a stored row or of the game state is a copy too: var clock = game.State.Clock. Arithmetic on such a
        // copy, such as an offset from a stored spawn point, is ordinary, so only a method that changes it counts.
        var root = value;
        while (root is IFieldReferenceOperation { Instance: { } instance, Field.ContainingType.IsValueType: true }) {
            root = instance;
        }
        ISymbol? member = root switch {
            IInvocationOperation { TargetMethod: { ReturnsByRef: true } method } => method,
            IPropertyReferenceOperation { Property: { ReturnsByRef: true } property } => property,
            _ => null
        };
        if (member == null || !IsUnified(member.ContainingNamespace)) {
            return;
        }
        // Reading a copy is fine. Changing one is the bug: the stored row keeps its old value.
        IOperation top = context.Operation;
        while (top.Parent != null) {
            top = top.Parent;
        }
        bool changed = false;
        foreach (var operation in top.Descendants()) {
            if (operation is IAssignmentOperation { Value: var stored } write && IsLocal(stored, copy) && write.Target is IInvocationOperation
                or IPropertyReferenceOperation or IFieldReferenceOperation) {
                // A deliberate copy written back through the reference.
                return;
            }
            changed |= Changes(operation, copy, methodsOnly: !ReferenceEquals(root, value));
        }
        if (changed) {
            context.ReportDiagnostic(Diagnostic.Create(CopiedReference, context.Operation.Syntax.GetLocation(), member.Name, copy.Name));
        }
    }

    private static bool Changes(IOperation operation, ILocalSymbol copy, bool methodsOnly) {
        if (methodsOnly && operation is not IInvocationOperation) {
            return false;
        }
        switch (operation) {
            case IAssignmentOperation assignment:
                // A field of the copy, or the whole copy replaced by an edited version of itself.
                return assignment.Target is IMemberReferenceOperation && IsLocal(Root(assignment.Target), copy) ||
                    IsLocal(assignment.Target, copy) && assignment.Value is IWithOperation with && IsLocal(with.Operand, copy);
            case IIncrementOrDecrementOperation step:
                return step.Target is IMemberReferenceOperation && IsLocal(Root(step.Target), copy);
            case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument:
                return IsLocal(Root(argument.Value), copy);
            case IInvocationOperation { Instance: { } instance, TargetMethod: var method }:
                // A method that can change a struct, such as Countdown.Start, called on the copy or one of its fields.
                return !method.IsStatic && !method.IsReadOnly && method.ContainingType.IsValueType &&
                    !method.ContainingType.IsReadOnly && IsLocal(Root(instance), copy);
            default:
                return false;
        }
    }

    private static bool IsLocal(IOperation? operation, ILocalSymbol local) =>
        operation is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local);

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
        if (op is IInvocationOperation { TargetMethod: { Name: "Emit", IsGenericMethod: true } emit } &&
            IsUnified(emit.ContainingNamespace) && emit.TypeArguments[0] is { } kind &&
            (kind.SpecialType != SpecialType.None || kind.TypeKind == TypeKind.Enum || IsUnified(kind.ContainingNamespace))) {
            context.ReportDiagnostic(Diagnostic.Create(UnnamedEvent, op.Syntax.GetLocation(), kind.Name));
        }
        // Godot math types are reported once as floating point. Printing and integer vectors are harmless.
        if (IsGodot(member.ContainingNamespace) && !IsFloating(member.ContainingType) && !Harmless(member)) {
            context.ReportDiagnostic(Diagnostic.Create(EngineApi, op.Syntax.GetLocation(), member.ContainingType?.Name + "." + member.Name));
            return;
        }
        if (Writable(member) || ChangesSharedObject(op, parent)) {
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
            // String hashes and HashCode are seeded per process.
            "String" or "Object" => member.Name == "GetHashCode" && op is IInvocationOperation { Instance.Type.SpecialType: SpecialType.System_String },
            "HashCode" => true,
            "Stopwatch" or "Random" or "RandomNumberGenerator" or "TimeProvider" => true,
            _ => false
        };
        if (external && member.ContainingNamespace.ToDisplayString() is "System" or "System.Diagnostics" or "System.Security.Cryptography") {
            context.ReportDiagnostic(Diagnostic.Create(ExternalState, op.Syntax.GetLocation(), member));
        }
    }

    private static bool Harmless(ISymbol member) =>
        member.ContainingType?.Name is "Vector2I" or "Vector3I" or "Vector4I" or "Rect2I" ||
        member.ContainingType?.Name == "GD" && member.Name.StartsWith("Print", StringComparison.Ordinal) ||
        member.ContainingType?.Name == "GD" && member.Name is "PushWarning" or "PushError";

    private static readonly ImmutableHashSet<string> Mutators = ImmutableHashSet.Create(
        "Add", "AddRange", "Clear", "Insert", "Remove", "RemoveAt", "RemoveAll", "Push", "Pop", "Enqueue", "Dequeue",
        "TryAdd", "TryRemove", "TryPop", "TryDequeue", "Sort", "Reverse", "Fill", "set_Item"
    );

    // A readonly static still shares one mutable object across rollback: a scratch list or a cached array.
    private static bool ChangesSharedObject(IOperation op, IOperation? parent) {
        if (op is not IFieldReferenceOperation { Field: { IsStatic: true } field } || !field.Locations.Any(location => location.IsInSource)) {
            return false;
        }
        if (op.Parent is IArrayElementReferenceOperation element && element.ArrayReference == op) {
            return element.Parent is IAssignmentOperation assignment && assignment.Target == element ||
                element.Parent is IIncrementOrDecrementOperation;
        }
        return parent is IInvocationOperation call && call.Instance == op && Mutators.Contains(call.TargetMethod.Name) ||
            op.Parent is IPropertyReferenceOperation { Property.IsIndexer: true } indexer && indexer.Parent is IAssignmentOperation write &&
            write.Target == indexer;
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
