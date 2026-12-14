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
