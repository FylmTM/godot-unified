using System.Numerics;

namespace Unified;

/// <summary>Wait at Position, then spend TravelTicks reaching the next point. A return trip reuses the outward travel time.</summary>
public readonly record struct Waypoint(Vector3 Position, int TravelTicks, int WaitTicks = 0);

public enum PathTravel { Once, Loop, PingPong }

/// <summary>Immutable piecewise-linear path sampled by absolute simulation tick. No mutable cursor to save or rewind.</summary>
public sealed class KinematicPath {
    private readonly record struct Leg(int Start, int End, Vector3 From, Vector3 To);
    private readonly Leg[] _legs;
    private readonly bool _repeat;
    private readonly bool _smooth;

    public int Duration => _legs[^1].End;

    public KinematicPath(ReadOnlySpan<Waypoint> points, PathTravel travel = PathTravel.Once, bool smooth = false) {
        if (points.Length < 2 || !Enum.IsDefined(travel)) {
            throw new ArgumentException("Supply at least two waypoints and a valid travel mode.");
        }
        foreach (var point in points) {
            PhysicsWorld.Validate(point.Position);
            if (point.WaitTicks < 0 || point.TravelTicks <= 0) {
                throw new ArgumentException("Travel ticks must be positive and waits nonnegative.", nameof(points));
            }
        }
        _repeat = travel != PathTravel.Once;
        _smooth = smooth;
        int last = points.Length - 1;
        _legs = new Leg[travel switch {
            PathTravel.Once => last,
            PathTravel.Loop => points.Length,
            _ => checked(2 * last)
        }];
        int elapsed = 0;
        for (int i = 0; i < _legs.Length; i++) {
            bool returning = travel == PathTravel.PingPong && i >= last;
            int from = returning ? 2 * last - i : i;
            int to = returning ? from - 1 : (from + 1) % points.Length;
            int start = checked(elapsed + points[from].WaitTicks);
            elapsed = checked(start + points[returning ? to : from].TravelTicks);
            _legs[i] = new Leg(start, elapsed, points[from].Position, points[to].Position);
        }
    }

    /// <summary>Return the start at tick zero. Once holds the final point. Repeating paths wrap at Duration.</summary>
    public Vector3 Sample(int tick) {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        if (_repeat) {
            tick %= Duration;
        } else if (tick >= Duration) {
            return _legs[^1].To;
        }
        int lo = 0, hi = _legs.Length - 1;
        while (lo < hi) {
            int mid = lo + (hi - lo) / 2;
            if (tick < _legs[mid].End) {
                hi = mid;
            } else {
                lo = mid + 1;
            }
        }
        var leg = _legs[lo];
        if (tick <= leg.Start) {
            return leg.From;
        }
        // Keep the interpolation scalar and bounded, including for large opposite-signed coordinates.
        double t = (double)(tick - leg.Start) / (leg.End - leg.Start);
        if (_smooth) {
            t = t * t * (3 - 2 * t);
        }
        float Blend(float a, float b) => (float)(a + ((double)b - a) * t);
        return new Vector3(Blend(leg.From.X, leg.To.X), Blend(leg.From.Y, leg.To.Y), Blend(leg.From.Z, leg.To.Z));
    }
}
