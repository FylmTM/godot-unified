namespace Unified;

public enum ViewTimeline {
    Predicted,
    Verified
}

/// <summary>Borrowed simulation frames for one render pass. Finish reading before the host drives the session again.</summary>
public readonly ref struct ViewFrames {
    private readonly double _elapsedTicks;
    private readonly float _defaultWeight;

    public ReadOnlyFrame Predicted { get; }
    public ReadOnlyFrame Verified { get; }

    /// <summary>Seconds since the last render, for easing camera and other view-only motion at any frame rate.</summary>
    public double DeltaSeconds { get; }

    public ViewFrames(ReadOnlyFrame predicted, ReadOnlyFrame verified, double deltaSeconds, int tickRate) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        }
        Predicted = predicted;
        Verified = verified;
        DeltaSeconds = deltaSeconds;
        _elapsedTicks = deltaSeconds * tickRate;
        _defaultWeight = (float)(1 - Math.Exp(-_elapsedTicks));
    }

    public ReadOnlyFrame this[ViewTimeline timeline] => timeline switch {
        ViewTimeline.Predicted => Predicted,
        ViewTimeline.Verified => Verified,
        _ => throw new ArgumentOutOfRangeException(nameof(timeline))
    };

    internal float Weight(double smoothTicks) {
        if (smoothTicks == 1) {
            return _defaultWeight;
        }
        if (!double.IsFinite(smoothTicks) || smoothTicks < 0) {
            throw new ArgumentOutOfRangeException(nameof(smoothTicks));
        }
        return smoothTicks == 0 ? 1 : (float)(1 - Math.Exp(-_elapsedTicks / smoothTicks));
    }
}

/// <summary>One per displayed actor. Keep the actual pose in the view.</summary>
public sealed class ViewTrack<TKey> where TKey : unmanaged, IEquatable<TKey> {
    private bool _bound;
    private TKey _identity;
    private uint _teleport;

    /// <summary>
    /// Call once per render and use the same weight for position and rotation.
    /// One tick is the default decay time. Zero snaps. Change teleport for discontinuous movement: a counter in simulation state, or a body's BodyState.Warp.
    /// </summary>
    public float BlendWeight(in ViewFrames frames, TKey identity, double smoothTicks = 1, uint teleport = 0) {
        float weight = frames.Weight(smoothTicks);
        bool snap = !_bound || !_identity.Equals(identity) || _teleport != teleport;
        _bound = true;
        _identity = identity;
        _teleport = teleport;
        return snap ? 1 : weight;
    }

    /// <summary>Forget a despawned actor or a previous session even when the next key could be identical.</summary>
    public void Reset() => _bound = false;
}
