using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Unified.Analyzers;

// Writes Size, Encode, Decode, Predict and Layout for a [GameInput] partial struct, as ordinary C# a reader can step into.
[Generator(LanguageNames.CSharp)]
public sealed class InputGenerator : IIncrementalGenerator {
    internal static readonly DiagnosticDescriptor Unsupported = new(
        "UNI100",
        "Unsupported game input",
        "{0}",
        "Unified",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var inputs = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Unified.GameInputAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (attribute, _) => Generate((INamedTypeSymbol)attribute.TargetSymbol, (TypeDeclarationSyntax)attribute.TargetNode)
        );
        context.RegisterSourceOutput(inputs, static (output, result) => {
            foreach (var diagnostic in result.Diagnostics) {
                output.ReportDiagnostic(diagnostic);
            }
            if (result.Source != null) {
                output.AddSource(result.HintName, result.Source);
            }
        });
    }

    private sealed class Result(string hintName, string? source, ImmutableArray<Diagnostic> diagnostics) {
        public string HintName { get; } = hintName;
        public string? Source { get; } = source;
        public ImmutableArray<Diagnostic> Diagnostics { get; } = diagnostics;
    }

    private enum Kind { Bool, Integer, Enum, Fix, Fix2, Player, Nested }

    private sealed class Member {
        public string Name = "";
        public string Type = "";
        public Kind Kind;
        public SpecialType Primitive;
        public int Width;
        public bool Property;
        public bool OneShot;
        public long? Min;
        public long? Max;
        public string Validation = "";
        public string Describe = "";
        public bool DefaultInvalid;
    }

    private static Result Generate(INamedTypeSymbol type, TypeDeclarationSyntax syntax) {
        string hint = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "")
            .Replace('<', '_').Replace('>', '_') + ".GameInput.g.cs";
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var location = syntax.Identifier.GetLocation();

        void Fail(string message) => diagnostics.Add(Diagnostic.Create(Unsupported, location, message));

        if (type.TypeKind != TypeKind.Struct) {
            Fail($"{type.Name} must be a struct to be a game input.");
        }
        if (type.TypeParameters.Length != 0) {
            Fail($"{type.Name} must not be generic to be a game input.");
        }
        bool equatable = type.IsRecord || type.AllInterfaces.Any(contract =>
            contract.OriginalDefinition.ToDisplayString() == "System.IEquatable<T>" &&
            SymbolEqualityComparer.Default.Equals(contract.TypeArguments[0], type));
        if (type.TypeKind == TypeKind.Struct && !equatable) {
            Fail($"Declare {type.Name} as a record struct, or implement IEquatable<{type.Name}>, so rollback can compare inputs.");
        }
        for (var outer = type; outer != null; outer = outer.ContainingType) {
            bool partial = outer.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax() is TypeDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (!partial) {
                Fail($"Declare {outer.Name} as partial so Unified can generate the input format of {type.Name}.");
            }
        }

        var parameters = type.InstanceConstructors
            .Where(constructor => constructor.Parameters.Length != 0 && constructor.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax() is RecordDeclarationSyntax))
            .SelectMany(constructor => constructor.Parameters)
            .ToDictionary(parameter => parameter.Name, parameter => parameter);

        var members = new List<Member>();
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>()) {
            if (field.IsStatic || field.IsConst) {
                continue;
            }
            var property = field.AssociatedSymbol as IPropertySymbol;
            string name = property?.Name ?? field.Name;
            if (name is "Size" or "Layout" or "Encode" or "Decode" or "Predict" or "TryCarry") {
                Fail($"{type.Name}.{name} has the name of a generated member. Rename it.");
                continue;
            }
            var attributes = field.GetAttributes().AddRange(property?.GetAttributes() ?? ImmutableArray<AttributeData>.Empty);
            if (property != null && parameters.TryGetValue(name, out var parameter)) {
                attributes = attributes.AddRange(parameter.GetAttributes());
            }
            if (property != null && property.SetMethod == null) {
                Fail($"{type.Name}.{name} needs a set or init accessor so Decode can restore it.");
                continue;
            }
            var member = Describe(field.Type, name, out string? problem);
            if (problem != null) {
                Fail($"{type.Name}.{name}: {problem}");
                continue;
            }
            member!.Property = property != null;
            foreach (var attribute in attributes) {
                switch (attribute.AttributeClass?.ToDisplayString()) {
                    case "Unified.OneShotAttribute":
                        member.OneShot = true;
                        break;
                    case "Unified.InputRangeAttribute" when attribute.ConstructorArguments.Length == 2:
                        if (member.Kind != Kind.Integer) {
                            Fail($"{type.Name}.{name}: InputRange applies to integer members.");
                        }
                        member.Min = Convert.ToInt64(attribute.ConstructorArguments[0].Value);
                        member.Max = Convert.ToInt64(attribute.ConstructorArguments[1].Value);
                        break;
                }
            }
            if (Check(member) is { } invalid) {
                Fail($"{type.Name}.{name}: {invalid}");
                continue;
            }
            members.Add(member);
        }
        if (members.Count == 0 && diagnostics.Count == 0) {
            Fail($"{type.Name} has no members to send.");
        }
        if (diagnostics.Count != 0) {
            return new Result(hint, null, diagnostics.ToImmutable());
        }
        return new Result(hint, Emit(type, members), diagnostics.ToImmutable());
    }

    // Every row carries every slot, and an empty slot sends the default input, so default must decode.
    private static string? Check(Member member) {
        if (member.Kind == Kind.Enum && member.DefaultInvalid) {
            return $"{member.Describe} has no member with value 0, so an empty slot's default input would not decode. Add one.";
        }
        if (member.Min is not { } min || member.Max is not { } max) {
            return null;
        }
        var (low, high) = Bounds(member.Primitive);
        if (min > max) {
            return $"InputRange({min}, {max}) is empty.";
        }
        if (min < low || max > high) {
            return $"InputRange({min}, {max}) does not fit {member.Describe}.";
        }
        if (min > 0 || max < 0) {
            return $"InputRange({min}, {max}) excludes 0, so an empty slot's default input would not decode. Include 0, or offset the value.";
        }
        return null;
    }

    private static (long Low, long High) Bounds(SpecialType type) => type switch {
        SpecialType.System_Byte => (byte.MinValue, byte.MaxValue),
        SpecialType.System_SByte => (sbyte.MinValue, sbyte.MaxValue),
        SpecialType.System_Int16 => (short.MinValue, short.MaxValue),
        SpecialType.System_UInt16 => (ushort.MinValue, ushort.MaxValue),
        SpecialType.System_Int32 => (int.MinValue, int.MaxValue),
        SpecialType.System_UInt32 => (uint.MinValue, uint.MaxValue),
        SpecialType.System_UInt64 => (0, long.MaxValue),
        _ => (long.MinValue, long.MaxValue)
    };

    private static long Constant(object? value) => value is ulong large ? unchecked((long)large) : Convert.ToInt64(value);

    private static Member? Describe(ITypeSymbol type, string name, out string? problem) {
        problem = null;
        string display = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var member = new Member { Name = name, Type = display };
        switch (type.SpecialType) {
            case SpecialType.System_Boolean:
                member.Kind = Kind.Bool;
                member.Width = 1;
                member.Describe = "bool";
                return member;
            case SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
                SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64:
                member.Kind = Kind.Integer;
                member.Primitive = type.SpecialType;
                member.Width = Width(type.SpecialType);
                member.Describe = type.ToDisplayString();
                return member;
        }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying } enumType) {
            member.Kind = Kind.Enum;
            member.Primitive = underlying.SpecialType;
            member.Width = Width(underlying.SpecialType);
            var values = enumType.GetMembers().OfType<IFieldSymbol>()
                .Where(field => field.HasConstantValue)
                .Select(field => Constant(field.ConstantValue))
                .Distinct()
                .OrderBy(value => value)
                .ToList();
            bool flags = enumType.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
            if (flags) {
                long mask = values.Aggregate(0L, (all, value) => all | value);
                member.Validation = $"(raw & ~{mask}L) != 0";
                member.Describe = $"{enumType.Name} flags {mask}";
            } else {
                member.Validation = values.Count == 0 ? "true" : "!(" + string.Join(" || ", values.Select(value => $"raw == {value}L")) + ")";
                member.Describe = $"{enumType.Name} {{{string.Join(",", values)}}}";
                member.DefaultInvalid = !values.Contains(0);
            }
            return member;
        }
        switch (display) {
            case "global::Unified.Fix":
                member.Kind = Kind.Fix;
                member.Width = 8;
                member.Describe = "Fix";
                return member;
            case "global::Unified.Fix2":
                member.Kind = Kind.Fix2;
                member.Width = 16;
                member.Describe = "Fix2";
                return member;
            case "global::Unified.PlayerRef":
                member.Kind = Kind.Player;
                member.Width = 4;
                member.Describe = "PlayerRef";
                return member;
        }
        bool nested = type.AllInterfaces.Any(contract => contract.OriginalDefinition.ToDisplayString() == "Unified.Net.IGameInput<T>") ||
            type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "Unified.GameInputAttribute");
        if (nested) {
            member.Kind = Kind.Nested;
            return member;
        }
        problem = $"{type.ToDisplayString()} has no input format. Use bool, an integer, an enum, Fix, Fix2, PlayerRef " +
            "or another [GameInput] type.";
        return null;
    }

    private static int Width(SpecialType type) => type switch {
        SpecialType.System_Byte or SpecialType.System_SByte => 1,
        SpecialType.System_Int16 or SpecialType.System_UInt16 => 2,
        SpecialType.System_Int32 or SpecialType.System_UInt32 => 4,
        _ => 8
    };

    private static string Primitive(SpecialType type) => type switch {
        SpecialType.System_Byte => "byte",
        SpecialType.System_SByte => "sbyte",
        SpecialType.System_Int16 => "short",
        SpecialType.System_UInt16 => "ushort",
        SpecialType.System_Int32 => "int",
        SpecialType.System_UInt32 => "uint",
        SpecialType.System_Int64 => "long",
        _ => "ulong"
    };

    private static string Suffix(SpecialType type) => type switch {
        SpecialType.System_Int16 => "Int16",
        SpecialType.System_UInt16 => "UInt16",
        SpecialType.System_Int32 => "Int32",
        SpecialType.System_UInt32 => "UInt32",
        SpecialType.System_Int64 => "Int64",
        _ => "UInt64"
    };

    private static string Write(SpecialType type, string value) => type switch {
        SpecialType.System_Byte => $"destination[offset] = {value};",
        SpecialType.System_SByte => $"destination[offset] = unchecked((byte){value});",
        _ => $"global::System.Buffers.Binary.BinaryPrimitives.Write{Suffix(type)}LittleEndian(destination.Slice(offset), {value});"
    };

    private static string Read(SpecialType type) => type switch {
        SpecialType.System_Byte => "source[offset]",
        SpecialType.System_SByte => "unchecked((sbyte)source[offset])",
        _ => $"global::System.Buffers.Binary.BinaryPrimitives.Read{Suffix(type)}LittleEndian(source.Slice(offset))"
    };

    private static string Emit(INamedTypeSymbol type, List<Member> members) {
        string self = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/> by Unified from [GameInput]. Edit the struct, not this file.");
        code.AppendLine("#nullable enable");
        if (!type.ContainingNamespace.IsGlobalNamespace) {
            code.AppendLine($"namespace {type.ContainingNamespace.ToDisplayString()};");
        }
        code.AppendLine();

        var outers = new Stack<INamedTypeSymbol>();
        for (var outer = type.ContainingType; outer != null; outer = outer.ContainingType) {
            outers.Push(outer);
        }
        string indent = "";
        foreach (var outer in outers) {
            string parameters = outer.TypeParameters.Length == 0 ? "" : $"<{string.Join(", ", outer.TypeParameters.Select(p => p.Name))}>";
            code.AppendLine($"{indent}partial {Keyword(outer)} {outer.Name}{parameters} {{");
            indent += "    ";
        }

        string readOnly = type.IsReadOnly ? "readonly " : "";
        code.AppendLine($"{indent}{readOnly}partial {Keyword(type)} {type.Name} : global::Unified.Net.IGameInput<{self}> {{");
        string body = indent + "    ";
        string inner = body + "    ";

        var fixedWidth = members.Where(member => member.Kind != Kind.Nested).Sum(member => member.Width);
        var size = new List<string> { fixedWidth.ToString() };
        size.AddRange(members.Where(member => member.Kind == Kind.Nested)
            .Select(member => $"global::Unified.Net.InputCodec.Size<{member.Type}>()"));
        code.AppendLine($"{body}public static int Size => {string.Join(" + ", size)};");
        code.AppendLine();

        var layout = members.Select(member => member.Kind == Kind.Nested
            ? $"\"{member.Name}:\" + global::Unified.Net.InputCodec.Layout<{member.Type}>()"
            : $"\"{member.Name}:{member.Describe}{Range(member)}\"");
        code.AppendLine($"{body}public static string Layout => \"{type.Name}(\" + {string.Join(" + \";\" + ", layout)} + \")\";");
        code.AppendLine();

        code.AppendLine($"{body}public readonly void Encode(global::System.Span<byte> destination) {{");
        code.AppendLine($"{inner}if (destination.Length != Size) {{");
        code.AppendLine($"{inner}    throw new global::System.ArgumentException($\"Expected {{Size}} bytes for {type.Name}.\", nameof(destination));");
        code.AppendLine($"{inner}}}");
        code.AppendLine($"{inner}int offset = 0;");
        foreach (var member in members) {
            // Refuse to send what Decode would reject, so the mistake shows on the sender.
            string refuse = $"throw new global::System.ArgumentException(\"Invalid {type.Name}.{member.Name}.\")";
            if (member.Kind == Kind.Integer && member.Min != null) {
                string cast = Primitive(member.Primitive);
                code.AppendLine($"{inner}if (this.{member.Name} < ({cast}){member.Min} || this.{member.Name} > ({cast}){member.Max}) {{ {refuse}; }}");
            } else if (member.Kind == Kind.Enum) {
                code.AppendLine($"{inner}{{");
                code.AppendLine($"{inner}    long raw = unchecked((long)this.{member.Name});");
                code.AppendLine($"{inner}    if ({member.Validation}) {{ {refuse}; }}");
                code.AppendLine($"{inner}}}");
            }
            switch (member.Kind) {
                case Kind.Bool:
                    code.AppendLine($"{inner}destination[offset] = this.{member.Name} ? (byte)1 : (byte)0;");
                    break;
                case Kind.Integer:
                    code.AppendLine($"{inner}{Write(member.Primitive, $"this.{member.Name}")}");
                    break;
                case Kind.Enum:
                    code.AppendLine($"{inner}{Write(member.Primitive, $"({Primitive(member.Primitive)})this.{member.Name}")}");
                    break;
                case Kind.Fix:
                    code.AppendLine($"{inner}{Write(SpecialType.System_Int64, $"this.{member.Name}.Raw")}");
                    break;
                case Kind.Fix2:
                    code.AppendLine($"{inner}{Write(SpecialType.System_Int64, $"this.{member.Name}.X.Raw")}");
                    code.AppendLine($"{inner}{Write(SpecialType.System_Int64, $"this.{member.Name}.Y.Raw").Replace("Slice(offset)", "Slice(offset + 8)")}");
                    break;
                case Kind.Player:
                    code.AppendLine($"{inner}{Write(SpecialType.System_Int32, $"this.{member.Name}.Id")}");
                    break;
                case Kind.Nested:
                    code.AppendLine($"{inner}this.{member.Name}.Encode(destination.Slice(offset, global::Unified.Net.InputCodec.Size<{member.Type}>()));");
                    break;
            }
            code.AppendLine($"{inner}offset += {Advance(member)};");
        }
        code.AppendLine($"{body}}}");
        code.AppendLine();

        code.AppendLine($"{body}public static {self} Decode(global::System.ReadOnlySpan<byte> source) {{");
        code.AppendLine($"{inner}if (source.Length != Size) {{");
        code.AppendLine($"{inner}    throw new global::System.IO.InvalidDataException($\"Expected {{Size}} bytes for {type.Name}.\");");
        code.AppendLine($"{inner}}}");
        code.AppendLine($"{inner}int offset = 0;");
        foreach (var member in members) {
            string local = "value" + member.Name;
            string invalid = $"throw new global::System.IO.InvalidDataException(\"Invalid {type.Name}.{member.Name}.\")";
            switch (member.Kind) {
                case Kind.Bool:
                    code.AppendLine($"{inner}bool {local} = source[offset] switch {{ 0 => false, 1 => true, _ => {invalid} }};");
                    break;
                case Kind.Integer:
                    code.AppendLine($"{inner}{Primitive(member.Primitive)} {local} = {Read(member.Primitive)};");
                    if (member.Min != null) {
                        string cast = Primitive(member.Primitive);
                        code.AppendLine($"{inner}if ({local} < ({cast}){member.Min} || {local} > ({cast}){member.Max}) {{ {invalid}; }}");
                    }
                    break;
                case Kind.Enum:
                    code.AppendLine($"{inner}{{");
                    code.AppendLine($"{inner}    long raw = unchecked((long){Read(member.Primitive)});");
                    code.AppendLine($"{inner}    if ({member.Validation}) {{ {invalid}; }}");
                    code.AppendLine($"{inner}}}");
                    code.AppendLine($"{inner}var {local} = ({member.Type}){Read(member.Primitive)};");
                    break;
                case Kind.Fix:
                    code.AppendLine($"{inner}var {local} = global::Unified.Fix.FromRaw({Read(SpecialType.System_Int64)});");
                    break;
                case Kind.Fix2:
                    code.AppendLine($"{inner}var {local} = new global::Unified.Fix2(");
                    code.AppendLine($"{inner}    global::Unified.Fix.FromRaw({Read(SpecialType.System_Int64)}),");
                    code.AppendLine($"{inner}    global::Unified.Fix.FromRaw({Read(SpecialType.System_Int64).Replace("Slice(offset)", "Slice(offset + 8)")})");
                    code.AppendLine($"{inner});");
                    break;
                case Kind.Player:
                    code.AppendLine($"{inner}int {local}Id = {Read(SpecialType.System_Int32)};");
                    code.AppendLine($"{inner}if ({local}Id < 0) {{ {invalid}; }}");
                    code.AppendLine($"{inner}var {local} = {local}Id == 0 ? default : new global::Unified.PlayerRef({local}Id);");
                    break;
                case Kind.Nested:
                    code.AppendLine($"{inner}var {local} = global::Unified.Net.InputCodec.Decode<{member.Type}>(" +
                        $"source.Slice(offset, global::Unified.Net.InputCodec.Size<{member.Type}>()));");
                    break;
            }
            code.AppendLine($"{inner}offset += {Advance(member)};");
        }
        var properties = members.Where(member => member.Property).ToList();
        code.AppendLine(properties.Count == 0
            ? $"{inner}var result = new {self}();"
            : $"{inner}var result = new {self} {{ {string.Join(", ", properties.Select(member => $"{member.Name} = value{member.Name}"))} }};");
        foreach (var member in members.Where(member => !member.Property)) {
            code.AppendLine($"{inner}global::System.Runtime.CompilerServices.Unsafe.AsRef(in result.{member.Name}) = value{member.Name};");
        }
        code.AppendLine($"{inner}return result;");
        code.AppendLine($"{body}}}");

        var predicted = members.Where(member => member.OneShot || member.Kind == Kind.Nested).ToList();
        if (predicted.Count != 0) {
            code.AppendLine();
            code.AppendLine($"{body}/// <summary>Assume one-shot actions are not repeated.</summary>");
            code.AppendLine($"{body}public static {self} Predict({self} last) {{");
            code.AppendLine($"{inner}var next = last;");
            foreach (var member in predicted) {
                string value = member.OneShot ? "default" : $"global::Unified.Net.InputCodec.Predict(last.{member.Name})";
                code.AppendLine(member.Property
                    ? $"{inner}next = next with {{ {member.Name} = {value} }};"
                    : $"{inner}global::System.Runtime.CompilerServices.Unsafe.AsRef(in next.{member.Name}) = {value};");
            }
            code.AppendLine($"{inner}return next;");
            code.AppendLine($"{body}}}");

            code.AppendLine();
            code.AppendLine($"{body}/// <summary>");
            code.AppendLine($"{body}/// Keep the presses and commands of an input the room played too late. A press already held is kept once.");
            code.AppendLine($"{body}/// Two different one-shot values, or commands past a batch's capacity, wait for the next tick.");
            code.AppendLine($"{body}/// </summary>");
            code.AppendLine($"{body}public static bool TryCarry({self} late, ref {self} next) {{");
            code.AppendLine($"{inner}var carried = next;");
            foreach (var member in predicted) {
                if (member.Kind == Kind.Nested) {
                    code.AppendLine($"{inner}var carried{member.Name} = next.{member.Name};");
                    code.AppendLine($"{inner}if (!global::Unified.Net.InputCodec.TryCarry(late.{member.Name}, ref carried{member.Name})) {{");
                    code.AppendLine($"{inner}    return false;");
                    code.AppendLine($"{inner}}}");
                } else if (member.Kind != Kind.Bool) {
                    string comparer = $"global::System.Collections.Generic.EqualityComparer<{member.Type}>.Default";
                    code.AppendLine($"{inner}if (!{comparer}.Equals(late.{member.Name}, default) && !{comparer}.Equals(next.{member.Name}, default) &&");
                    code.AppendLine($"{inner}    !{comparer}.Equals(late.{member.Name}, next.{member.Name})) {{");
                    code.AppendLine($"{inner}    return false;");
                    code.AppendLine($"{inner}}}");
                }
            }
            foreach (var member in predicted) {
                string value = member.Kind switch {
                    Kind.Nested => $"carried{member.Name}",
                    Kind.Bool => $"late.{member.Name} || next.{member.Name}",
                    _ => $"global::System.Collections.Generic.EqualityComparer<{member.Type}>.Default.Equals(next.{member.Name}, default) " +
                        $"? late.{member.Name} : next.{member.Name}"
                };
                code.AppendLine(member.Property
                    ? $"{inner}carried = carried with {{ {member.Name} = {value} }};"
                    : $"{inner}global::System.Runtime.CompilerServices.Unsafe.AsRef(in carried.{member.Name}) = {value};");
            }
            code.AppendLine($"{inner}next = carried;");
            code.AppendLine($"{inner}return true;");
            code.AppendLine($"{body}}}");
        }

        code.AppendLine($"{indent}}}");
        foreach (var _ in outers) {
            indent = indent.Substring(4);
            code.AppendLine($"{indent}}}");
        }
        return code.ToString();
    }

    private static string Range(Member member) => member.Min == null ? "" : $"[{member.Min}..{member.Max}]";

    private static string Advance(Member member) =>
        member.Kind == Kind.Nested ? $"global::Unified.Net.InputCodec.Size<{member.Type}>()" : member.Width.ToString();

    private static string Keyword(INamedTypeSymbol type) =>
        (type.IsRecord ? "record " : "") + (type.TypeKind == TypeKind.Struct ? "struct" : type.TypeKind == TypeKind.Interface ? "interface" : "class");
}
