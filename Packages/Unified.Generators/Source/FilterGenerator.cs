using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Unified.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class FilterGenerator : IIncrementalGenerator {
    private static readonly DiagnosticDescriptor InvalidFilter = new(
        "UNI001",
        "Invalid filter declaration",
        "{0}",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var filters = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Unified.FilterAttribute",
            static (syntax, _) => syntax is TypeDeclarationSyntax,
            static (context, token) => Generate(context, token)
        );
        context.RegisterSourceOutput(filters, static (output, result) => {
            if (result.Error != null) {
                output.ReportDiagnostic(result.Error);
            } else {
                output.AddSource(result.File!, result.Source!);
            }
        });
    }

    private readonly struct Result {
        public readonly string? File;
        public readonly string? Source;
        public readonly Diagnostic? Error;

        public Result(string file, string source) {
            File = file;
            Source = source;
            Error = null;
        }

        public Result(ISymbol symbol, string message) {
            File = null;
            Source = null;
            Error = Diagnostic.Create(InvalidFilter, symbol.Locations.FirstOrDefault(), message);
        }
    }

    private static Result Generate(GeneratorAttributeSyntaxContext context, CancellationToken token) {
        var filter = (INamedTypeSymbol)context.TargetSymbol;
        if (!filter.IsRefLikeType) {
            return new Result(filter, $"Declare {filter.Name} as a ref partial struct.");
        }

        var parents = new Stack<string>();
        for (var type = filter; type != null; type = type.ContainingType) {
            if (type.IsGenericType || type.IsFileLocal || type.IsRecord || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)) {
                return new Result(type, "Use a non-generic class or struct without the file modifier for filters and enclosing types.");
            }

            foreach (var reference in type.DeclaringSyntaxReferences) {
                if (reference.GetSyntax(token) is not TypeDeclarationSyntax syntax || !syntax.Modifiers.Any(SyntaxKind.PartialKeyword)) {
                    return new Result(type, $"Add partial to {type.Name} so the compiler can supply the filter binding.");
                }
            }

            if (!SymbolEqualityComparer.Default.Equals(type, filter)) {
                string kind = type.TypeKind == TypeKind.Class ? "class" : "struct";
                parents.Push($"partial {kind} @{type.Name} {{");
            }
        }

        var entity = context.SemanticModel.Compilation.GetTypeByMetadataName("Unified.Entity");
        var components = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var assignments = new StringBuilder();
        var selection = new StringBuilder("query");
        foreach (var member in filter.GetMembers()) {
            if (member.IsImplicitlyDeclared || member.IsStatic || member is IMethodSymbol) {
                continue;
            }

            if (member is not IFieldSymbol field) {
                return new Result(member, "Use fields for filter data.");
            }
            if (SymbolEqualityComparer.Default.Equals(field.Type, entity)) {
                if (field.RefKind != RefKind.None || field.Name != "Entity") {
                    return new Result(field, "Declare the optional entity handle as 'public readonly Entity Entity;'.");
                }
                assignments.AppendLine("        this.Entity = entity;");
                continue;
            }

            if (field.RefKind == RefKind.None) {
                return new Result(field, $"Use ref or ref readonly for {field.Name} to avoid a component copy.");
            }
            var componentType = field.Type;
            bool supported = componentType.TypeKind is TypeKind.Struct or TypeKind.Enum;
            if (!supported || !componentType.IsUnmanagedType || componentType.IsRefLikeType) {
                return new Result(field, $"{field.Name} must reference an unmanaged struct or enum.");
            }
            if (!components.Add(field.Type)) {
                return new Result(field, $"{field.Type.Name} is bound twice in {filter.Name}.");
            }

            string component = field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string operation = field.RefKind == RefKind.Ref ? "Edit" : "Read";
            selection.Append($".With<{component}>()");
            assignments.AppendLine($"        this.@{field.Name} = ref frame.{operation}<{component}>(entity);");
        }
        if (components.Count == 0) {
            return new Result(filter, "Declare at least one component or use frame.Query() for entity handles.");
        }

        var source = new StringBuilder("// <auto-generated/>\n");
        if (!filter.ContainingNamespace.IsGlobalNamespace) {
            source.AppendLine($"namespace {filter.ContainingNamespace.ToDisplayString()};");
        }
        foreach (string declaration in parents) {
            source.AppendLine(declaration);
        }

        string name = "@" + filter.Name;
        string contract = $"global::Unified.IQueryResult<{name}>";
        string plan = $"global::Unified.Query<{name}>";
        source.AppendLine($"ref partial struct {name} : {contract} {{");
        source.AppendLine($"    private {name}(global::Unified.Frame frame, global::Unified.Entity entity) {{");
        source.Append(assignments);
        source.AppendLine("    }");
        source.AppendLine($"    static {plan} {contract}.Select({plan} query) => {selection};");
        source.AppendLine($"    static {name} {contract}.Bind(global::Unified.Frame f, global::Unified.Entity e) => new(f, e);");
        source.AppendLine("}");
        foreach (string _ in parents) {
            source.AppendLine("}");
        }
        return new Result(filter.ToDisplayString() + ".g.cs", source.ToString());
    }
}
