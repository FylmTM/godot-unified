using System.Runtime.CompilerServices;

namespace Unified.Tests;

internal static class Assertions {
    // Report the original stack and release the executable even on hosts that launch a crash reporter.
    internal static int RunChecks(Action checks) {
        try {
            checks();
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    internal static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null) {
        if (!condition) {
            throw new InvalidOperationException($"Failed: {expression}");
        }
    }

    internal static void Throws<T>(Action action) where T : Exception {
        try {
            action();
        } catch (T) {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
