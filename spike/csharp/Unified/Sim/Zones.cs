using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Unified.Sim;

/// <summary>
/// The timing zones' clock (the bench's zone pass, a dev UI's graph): each zone's total Stopwatch ticks. A simulation
/// without one times nothing, and a zone scope costs a null check.
/// </summary>
public sealed class ZoneClock
{
    /// <summary>The most zones a game may have.</summary>
    public const int MaxZones = 16;

    /// <summary>Each zone's total Stopwatch ticks so far.</summary>
    public readonly long[] Totals = new long[MaxZones];
}

/// <summary>One zone's timing: from <see cref="Tick{TState, TWorld, TInput, THero, TCommand}.Zone"/> to Dispose.</summary>
public readonly ref struct ZoneScope
{
    private readonly ZoneClock? _clock;
    private readonly int _zone;
    private readonly long _start;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ZoneScope(ZoneClock? clock, int zone)
    {
        _clock = clock;
        _zone = zone;
        _start = clock != null ? Stopwatch.GetTimestamp() : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_clock != null) _clock.Totals[_zone] += Stopwatch.GetTimestamp() - _start;
    }
}
