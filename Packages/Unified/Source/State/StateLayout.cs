using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Unified;

[AttributeUsage(AttributeTargets.Struct)]
internal sealed class SolverDataAttribute : Attribute;

// Inspect field types once per closed type, including inline array elements and private backing fields.
internal static class StateLayout<T> where T : unmanaged {
    private static readonly string? Problem = Inspect(typeof(T), typeof(T).Name);

    internal static void Validate() {
        if (Problem != null) {
            throw new InvalidOperationException(Problem);
        }
    }

    private static string? Inspect(Type type, string path, bool solver = false) {
        if (type.IsEnum || (solver && type == typeof(float))) {
            return null;
        }
        solver |= type.IsDefined(typeof(SolverDataAttribute));
        if (type == typeof(float) || type == typeof(double) || type == typeof(Half) || type == typeof(decimal) ||
            type == typeof(nint) || type == typeof(nuint) || !type.IsValueType || type.IsAutoLayout || type.IsExplicitLayout) {
            return $"{path} uses {type.Name}. Store integer-backed values and handles in match data.";
        }
        if (!type.IsPrimitive) {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (field.IsDefined(typeof(FixedBufferAttribute))) {
                    return $"{path}.{field.Name} is a fixed buffer. Use an inline array.";
                }
                var problem = Inspect(field.FieldType, $"{path}.{field.Name}", solver);
                if (problem != null) {
                    return problem;
                }
            }
        }
        return null;
    }
}

// A stable description of a state type's fields, including table and member row types, for protocol fingerprints.
internal static class TypeLayout {
    internal static string Describe(Type type) {
        var text = new System.Text.StringBuilder();
        Append(text, type, 0);
        return text.ToString();
    }

    private static void Append(System.Text.StringBuilder text, Type type, int depth) {
        if (depth > 16) {
            throw new InvalidOperationException($"{type.Name} nests too deeply to describe.");
        }
        if (type.IsPrimitive) {
            text.Append(type.Name);
            return;
        }
        if (type.IsEnum) {
            // Members count too: a new enemy kind changes what a recorded value means.
            text.Append(type.Name).Append(':').Append(Enum.GetUnderlyingType(type).Name).Append('[');
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(field => field.MetadataToken)) {
                text.Append(field.Name).Append('=').Append(Convert.ToString(field.GetRawConstantValue(), CultureInfo.InvariantCulture)).Append(',');
            }
            text.Append(']');
            return;
        }
        text.Append(type.Name);
        if (type.IsGenericType) {
            text.Append('<');
            foreach (var argument in type.GetGenericArguments()) {
                Append(text, argument, depth + 1);
                text.Append(',');
            }
            text.Append('>');
        }
        text.Append('{');
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                     .OrderBy(field => field.MetadataToken)) {
            text.Append(field.Name).Append(':');
            Append(text, field.FieldType, depth + 1);
            text.Append(';');
        }
        text.Append('}');
    }
}
