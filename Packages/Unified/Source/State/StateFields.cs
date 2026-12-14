using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unified;

// Compile field reads once per value type. Read stored values, including private backing fields,
// without calling gameplay properties, hashing padding, or boxing each row.
internal static class StateFields<T> where T : unmanaged {
    internal delegate StateHash Fold(StateHash hash, in T value);
    internal static readonly Fold Append = Build();

    private static Fold Build() {
        StateLayout<T>.Validate();
        var hash = Expression.Parameter(typeof(StateHash));
        var value = Expression.Parameter(typeof(T).MakeByRefType());
        var add = typeof(StateHash).GetMethod(nameof(StateHash.Add), [typeof(ulong)])!;
        var calls = new List<Expression>();
        Visit(value);
        calls.Add(hash);
        return Expression.Lambda<Fold>(Expression.Block(calls), hash, value).Compile();

        void Visit(Expression item) {
            var type = item.Type;
            if (type.IsPrimitive || type.IsEnum) {
                Expression bits = type == typeof(bool)
                    ? Expression.Condition(item, Expression.Constant(1UL), Expression.Constant(0UL))
                    : type == typeof(float)
                        ? Expression.Call(typeof(StateFields<T>), nameof(SolverBits), null, item)
                        : Expression.Convert(item, typeof(ulong));
                calls.Add(Expression.Call(hash, add, bits));
                return;
            }

            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (type.GetCustomAttribute<InlineArrayAttribute>() is { } array) {
                var append = typeof(StateFields<T>).GetMethod(nameof(AppendArray), BindingFlags.Static | BindingFlags.NonPublic)!;
                var method = append.MakeGenericMethod(type, fields.Single().FieldType);
                calls.Add(Expression.Call(method, hash, item, Expression.Constant(array.Length)));
                return;
            }
            foreach (var field in fields) {
                if (field.IsDefined(typeof(FixedBufferAttribute))) {
                    throw new NotSupportedException($"Use an inline array in place of {type.Name}.{field.Name} for field hashing.");
                }
                Visit(Expression.Field(item, field));
            }
        }
    }

    private static ulong SolverBits(float value) => float.IsFinite(value)
        ? BitConverter.SingleToUInt32Bits(value)
        : throw new InvalidOperationException("Non-finite physics state.");

    private static void AppendArray<TArray, TElement>(ref StateHash hash, in TArray array, int length)
        where TArray : unmanaged where TElement : unmanaged {
        // Only called for an InlineArray, with its declared element type and length.
        ReadOnlySpan<TElement> elements = MemoryMarshal.CreateReadOnlySpan(
            ref Unsafe.As<TArray, TElement>(ref Unsafe.AsRef(in array)),
            length
        );
        foreach (ref readonly var element in elements) {
            hash = StateFields<TElement>.Append(hash, in element);
        }
    }
}
