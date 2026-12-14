using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unified;

// Save integer fields in metadata order, little endian. Managed layout is local only.
// Marshal.OffsetOf gives interop offsets, which can differ even for a bool followed by a byte.
internal static class ImageLayout<T> where T : unmanaged {
    private readonly record struct Run(int Offset, int Size, bool Boolean);
    private static readonly Run[] Fields;
    internal static readonly ulong Schema;

    static ImageLayout() {
        StateLayout<T>.Validate();
        if (!BitConverter.IsLittleEndian) {
            throw new PlatformNotSupportedException("State images require a little-endian runtime.");
        }
        StateHash key = default;
        var runs = new List<Run>();
        Visit(typeof(T), 0);
        Fields = runs.ToArray();
        Schema = key.Value;

        void Name(string name) {
            key.Add(name.Length);
            foreach (char character in name) {
                key.Add(character);
            }
        }

        void Visit(Type type, int offset) {
            Name(type.FullName!);
            int size = SizeOf(type);
            if (offset < 0 || size > Unsafe.SizeOf<T>() - offset) {
                throw new InvalidOperationException("Invalid field layout.");
            }
            if (type.IsPrimitive || type.IsEnum) {
                if (type == typeof(float)) {
                    throw new NotSupportedException("Solver state requires input replay.");
                }
                bool boolean = type == typeof(bool);
                if (!boolean && runs.Count > 0 && !runs[^1].Boolean && runs[^1].Offset + runs[^1].Size == offset) {
                    var previous = runs[^1];
                    runs[^1] = previous with { Size = previous.Size + size };
                } else {
                    runs.Add(new Run(offset, size, boolean));
                }
                return;
            }
            if (type.IsExplicitLayout) {
                throw new NotSupportedException($"Use sequential field layout for {type.Name}.");
            }

            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (type.GetCustomAttribute<InlineArrayAttribute>() is { } array) {
                var item = fields.Single().FieldType;
                int stride = SizeOf(item);
                key.Add(array.Length);
                for (int i = 0; i < array.Length; i++) {
                    Visit(item, checked(offset + i * stride));
                }
                return;
            }
            foreach (var field in fields) {
                if (field.IsDefined(typeof(FixedBufferAttribute))) {
                    throw new NotSupportedException("Use an inline array for fixed-size collections.");
                }
                Name(field.Name);
                Visit(field.FieldType, checked(offset + OffsetOf(field)));
            }
        }
    }

    private static int SizeOf(Type type) {
        var method = new DynamicMethod("Size", typeof(int), Type.EmptyTypes, true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Sizeof, type);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<int>>()();
    }

    private static int OffsetOf(FieldInfo field) {
        // Evaluate &local.field - &local once, including private and readonly fields.
        var method = new DynamicMethod("Offset", typeof(int), Type.EmptyTypes, true);
        var il = method.GetILGenerator();
        var local = il.DeclareLocal(field.DeclaringType!);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Ldflda, field);
        il.Emit(OpCodes.Conv_I);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Conv_I);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<int>>()();
    }

    internal static void Write(BinaryWriter writer, in T value) {
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
        foreach (var field in Fields) {
            writer.Write(bytes.Slice(field.Offset, field.Size));
        }
    }

    internal static T Read(BinaryReader reader) {
        T value = default;
        var bytes = MemoryMarshal.AsBytes(new Span<T>(ref value));
        foreach (var field in Fields) {
            var part = bytes.Slice(field.Offset, field.Size);
            reader.BaseStream.ReadExactly(part);
            if (field.Boolean && part[0] > 1) {
                throw new InvalidDataException("Invalid Boolean in snapshot.");
            }
        }
        return value;
    }
}
