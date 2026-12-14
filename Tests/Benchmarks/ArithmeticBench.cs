using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace Benchmarks;

internal static partial class Program {
    private static void Arithmetic() {
        const int count = 2048;
        const int batch = 32;
        const int tickRate = 64;
        var fixedPoints = new Fix3[count];
        var fixedVelocity = new Fix3[count];
        var points = new Vector3[count];
        var velocity = new Vector3[count];
        for (int i = 0; i < count; i++) {
            int x = i % 11 - 5, y = i % 5 - 2, z = i % 7 - 3;
            fixedVelocity[i] = new Fix3(x, y, z);
            velocity[i] = new Vector3(x, y, z);
        }

        Console.WriteLine($"{count} positions, exact 1/{tickRate} second steps");
        Fix delta = Fix.FromRatio(1, tickRate);
        Measure("Fix3 movement", batch, () => {
            for (int i = 0; i < count; i++) {
                fixedPoints[i] += fixedVelocity[i] * delta;
            }
        });
        Measure("Vector3 movement", batch, () => {
            for (int i = 0; i < count; i++) {
                points[i] += velocity[i] * (1f / tickRate);
            }
        });
        for (int i = 0; i < count; i++) {
            var value = fixedPoints[i];
            Check(points[i] == new Vector3(value.X.ToSingle(), value.Y.ToSingle(), value.Z.ToSingle()));
        }

        const int radius = 64;
        int hits = 0;
        Measure("Fix3 inclusive radius", batch, () => {
            int inside = 0;
            for (int i = 0; i < count; i++) {
                if (fixedPoints[i].IsWithin(Fix3.Zero, radius)) {
                    inside++;
                }
            }
            hits = inside;
        });
        Check(hits == points.Count(point => point.LengthSquared() <= radius * radius));

        Measure("Fix3 unit direction", 2, () => {
            for (int i = 0; i < count; i++) {
                fixedPoints[i] = fixedVelocity[i].Normalized();
            }
        });
        for (int i = 0; i < count; i++) {
            Fix expected = fixedVelocity[i] == Fix3.Zero ? 0 : 1;
            Check(Fix.Abs(fixedPoints[i].Length() - expected) <= Fix.FromRaw(1));
        }
    }
}
