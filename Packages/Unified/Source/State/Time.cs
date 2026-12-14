namespace Unified;

/// <summary>
/// Gameplay time kept in state. Advance it once at the top of the update. While it is paused it stands still, so
/// countdowns measured on it wait out the pause. A game that never pauses can measure countdowns on the frame's tick instead.
/// </summary>
public struct Clock {
    private int _now;

    /// <summary>Ticks advanced so far, not counting paused ticks.</summary>
    public readonly int Now => _now;
    public bool Paused;

    public void Advance() {
        if (!Paused) {
            _now = checked(_now + 1);
        }
    }

    /// <summary>True on one tick out of every <paramref name="period"/>, offset by <paramref name="phase"/>. Never while paused.</summary>
    public readonly bool Every(int period, int phase = 0) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period);
        return !Paused && _now % period == ((phase % period) + period) % period;
    }
}

/// <summary>
/// A deadline: a cooldown, a respawn delay or a buff. The default countdown has never started. Pass the same notion of
/// now everywhere, either a <see cref="Clock"/>'s Now or the frame's Tick.
/// </summary>
public struct Countdown {
    private int _end;
    private bool _started;

    public void Start(int now, int ticks) {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        _end = checked(now + ticks);
        _started = true;
    }

    public void Stop() => this = default;

    public readonly bool Started => _started;

    /// <summary>Started and not yet expired.</summary>
    public readonly bool Running(int now) => _started && now < _end;

    /// <summary>Started and expired. Stays true until started again or stopped.</summary>
    public readonly bool Expired(int now) => _started && now >= _end;

    public readonly int Remaining(int now) => Running(now) ? _end - now : 0;
}
