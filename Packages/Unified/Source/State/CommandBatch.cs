using Unified.Net;

namespace Unified;

/// <summary>Up to four ordered requests from one player on one tick. Prediction never repeats them.</summary>
public record struct CommandBatch<T> : IGameInput<CommandBatch<T>> where T : unmanaged, IEquatable<T>, IGameInput<T> {
    public const int Capacity = 4;
    private T _first, _second, _third, _fourth;

    public int Count { get; private set; }

    public readonly T this[int index] => index switch {
        0 when Count >= 1 => _first,
        1 when Count >= 2 => _second,
        2 when Count >= 3 => _third,
        3 when Count >= 4 => _fourth,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    /// <summary>Leave the batch unchanged when full. Keep the extra request for a later tick or reject it explicitly.</summary>
    public bool TryAdd(T command) {
        switch (Count) {
            case 0: _first = command; break;
            case 1: _second = command; break;
            case 2: _third = command; break;
            case 3: _fourth = command; break;
            default: return false;
        }
        Count++;
        return true;
    }

    public void Add(T command) {
        if (!TryAdd(command)) {
            throw new InvalidOperationException($"A tick can carry at most {Capacity} {typeof(T).Name} commands per slot.");
        }
    }

    public static CommandBatch<T> Predict(CommandBatch<T> last) => default;

    /// <summary>A late batch's commands go before the next tick's when both fit in one batch.</summary>
    public static bool TryCarry(CommandBatch<T> late, ref CommandBatch<T> next) {
        if (late.Count + next.Count > Capacity) {
            return false;
        }
        var carried = late;
        for (int i = 0; i < next.Count; i++) {
            carried.Add(next[i]);
        }
        next = carried;
        return true;
    }

    public static string Layout => $"CommandBatch{Capacity}<{InputCodec.Layout<T>()}>";

    public static int Size => T.Size is >= 1 and <= 63 ? 1 + Capacity * T.Size
        : throw new InvalidOperationException("Each command must encode to 1–63 bytes.");

    public readonly void Encode(Span<byte> destination) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(destination.Length, Size);
        destination.Clear();
        destination[0] = (byte)Count;
        for (int i = 0; i < Count; i++) {
            this[i].Encode(destination.Slice(1 + i * T.Size, T.Size));
        }
    }

    public static CommandBatch<T> Decode(ReadOnlySpan<byte> source) {
        if (source.Length != Size || source[0] > Capacity || source[(1 + source[0] * T.Size)..].ContainsAnyExcept((byte)0)) {
            throw new InvalidDataException("Invalid command count, width or unused command bytes.");
        }
        CommandBatch<T> batch = default;
        for (int i = 0; i < source[0]; i++) {
            batch.Add(Protocol<T>.Decode(source.Slice(1 + i * T.Size, T.Size)));
        }
        return batch;
    }
}
