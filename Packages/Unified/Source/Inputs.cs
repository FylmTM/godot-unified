using System.Reflection;
using Unified.Net;

namespace Unified;

/// <summary>
/// Generate a canonical wire format, validation and prediction for a partial input struct. Supported members:
/// bool, integers, enums, <see cref="Fix"/>, <see cref="Fix2"/>, <see cref="PlayerRef"/> and other game inputs,
/// such as <see cref="CommandBatch{T}"/>. Enums accept only declared values, or declared flags for a flags enum.
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class GameInputAttribute : Attribute;

/// <summary>An action that happens once, such as a button press. Prediction assumes it is not repeated.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class OneShotAttribute : Attribute;

/// <summary>Reject a decoded integer outside this inclusive range.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class InputRangeAttribute(long min, long max) : Attribute {
    public long Min { get; } = min;
    public long Max { get; } = max;
}

// A session predicts a missing input with the type's own rule unless the match supplies one.
internal static class InputPrediction<T> where T : unmanaged, IEquatable<T> {
    internal static readonly Func<T, T>? Default = Create();

    private static Func<T, T>? Create() {
        if (!typeof(T).GetInterfaces().Any(type => type.IsGenericType &&
            type.GetGenericTypeDefinition() == typeof(IGameInput<>) && type.GetGenericArguments()[0] == typeof(T))) {
            return null;
        }
        var make = typeof(InputPrediction<T>).GetMethod(nameof(Make), BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Func<T, T>)make.MakeGenericMethod(typeof(T)).Invoke(null, null)!;
    }

    private static Func<TInput, TInput> Make<TInput>() where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> =>
        TInput.Predict;
}
