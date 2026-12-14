using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unified;

public readonly partial struct ReadOnlyFrame {
    /// <summary>First stored difference, expected then actual. Diagnostic only. Ignores padding, views and scratch buffers.</summary>
    public string? Difference(ReadOnlyFrame actual) => Source.Compare(actual.Source);
}

public partial class Frame {
    internal string? Compare(Frame actual) {
        ThrowIfDisposed();
        actual.ThrowIfDisposed();
        if (Tick != actual.Tick) {
            return $"Tick {Tick} vs {actual.Tick}";
        }
        if (!Roster.AsSpan().SequenceEqual(actual.Roster)) {
            return "Player assignments differ";
        }
        if (TryGetExtension<IGameStorage>(out var game)) {
            if (!actual.TryGetExtension<IGameStorage>(out var other)) {
                return "Missing game state";
            }
            if (game.Compare(other) is { } difference) {
                return difference;
            }
        }
        if (_next != actual._next || !_generations.AsSpan(0, _next).SequenceEqual(actual._generations.AsSpan(0, actual._next)) ||
            !_free.AsSpan(0, _freeCount).SequenceEqual(actual._free.AsSpan(0, actual._freeCount))) {
            return "Entity generations or reuse order differ";
        }
        for (int p = 0; p < Math.Max(_pools.Length, actual._pools.Length); p++) {
            var a = p < _pools.Length ? _pools[p] : null;
            var b = p < actual._pools.Length ? actual._pools[p] : null;
            if (a == null && b == null) {
                continue;
            }
            for (int i = 0; i < _next; i++) {
                if (a != null && a.Contains(i)) {
                    if (a.Compare(b, i) is { } difference) {
                        return difference;
                    }
                } else if (b != null && b.Contains(i)) {
                    return $"Unexpected {b.Key} on entity {i}";
                }
            }
        }
        return MatchDigest() == actual.MatchDigest() ? null : "Frame extensions differ";
    }
}

internal sealed partial class GameStorage<TState> {
    public string? Compare(IGameStorage actual) {
        if (actual is not GameStorage<TState> other || _tables.Count != other._tables.Count) {
            return "Game schema differs";
        }
        if (ImageLayout<TState>.Compare(in Value, in other.Value, typeof(TState).Name) is { } difference) {
            return difference;
        }
        for (int i = 0; i < _tables.Count; i++) {
            if (_tables[i].Compare(other._tables[i]) is { } row) {
                return row;
            }
        }
        return null;
    }
}

internal sealed partial class TableRows<T> {
    public string? Compare(ITableRows actual) {
        string name = $"{typeof(T).Name}#{Id}";
        if (actual is not TableRows<T> other || Capacity != other.Capacity || Length != other.Length || Generation != other.Generation ||
            !_free.AsSpan(0, _freeCount).SequenceEqual(other._free.AsSpan(0, other._freeCount))) {
            return $"{name} type, size or reuse order differs";
        }
        for (int i = 0; i < Length; i++) {
            if (Births[i] != other.Births[i]) {
                return $"{name}[{i}] generation {Births[i]} vs {other.Births[i]}";
            }
            if (Births[i] != 0 && ImageLayout<T>.Compare(in _items[i], in other._items[i], name, i) is { } difference) {
                return difference;
            }
        }
        return null;
    }
}

internal static partial class ImageLayout<T> {
    internal static string? Compare(in T expected, in T actual, string path, int row = -1) {
        var left = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in expected));
        var right = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in actual));
        foreach (var run in Fields) {
            int index = left.Slice(run.Offset, run.Size).CommonPrefixLength(right.Slice(run.Offset, run.Size));
            if (index != run.Size) {
                return Describe(typeof(T), left, right, run.Offset + index, row < 0 ? path : $"{path}[{row}]");
            }
        }
        return null;
    }

    private static string Describe(Type type, ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, int index, string path) {
        if (type.IsPrimitive || type.IsEnum) {
            return $"{path} {Format(type, left)} vs {Format(type, right)}";
        }
        var members = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (type.IsDefined(typeof(InlineArrayAttribute))) {
            var element = members.Single().FieldType;
            int stride = Measure(element);
            int start = index / stride * stride;
            return Describe(element, left[start..], right[start..], index - start, $"{path}[{index / stride}]");
        }
        foreach (var member in members) {
            int start = OffsetOf(member);
            if ((uint)(index - start) < Measure(member.FieldType)) {
                string name = member.Name;
                if (name.StartsWith('<') && name.EndsWith(">k__BackingField", StringComparison.Ordinal)) {
                    name = name[1..name.IndexOf('>')];
                }
                return Describe(member.FieldType, left[start..], right[start..], index - start, $"{path}.{name}");
            }
        }
        throw new InvalidOperationException($"Unexpected padding at {path} byte {index}.");
    }

    private static object Format(Type type, ReadOnlySpan<byte> data) => Type.GetTypeCode(type) switch {
        TypeCode.Boolean => data[0] != 0,
        TypeCode.Byte => data[0],
        TypeCode.SByte => (sbyte)data[0],
        TypeCode.Int16 => BitConverter.ToInt16(data),
        TypeCode.UInt16 or TypeCode.Char => BitConverter.ToUInt16(data),
        TypeCode.Int32 => BitConverter.ToInt32(data),
        TypeCode.UInt32 => BitConverter.ToUInt32(data),
        TypeCode.Int64 => BitConverter.ToInt64(data),
        TypeCode.UInt64 => BitConverter.ToUInt64(data),
        TypeCode.Single => $"0x{BitConverter.ToUInt32(data):x8}",
        _ => throw new NotSupportedException(type.Name)
    };
}
