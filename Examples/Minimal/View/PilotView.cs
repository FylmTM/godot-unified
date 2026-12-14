using Godot;
using Unified;

namespace Minimal;

public partial class PilotView : Node3D {
    [Export] public ViewTimeline Timeline { get; set; }
    [Export(PropertyHint.Range, "0,6,0.25,or_greater")] public float SmoothTicks { get; set; } = 1;

    private readonly ViewTrack<(Entity, PlayerRef, ViewTimeline)> _motion = new();

    internal void Reset() => _motion.Reset();

    internal void Present(in ViewFrames frames, Entity entity) {
        var frame = frames[Timeline];
        var player = frame.Read<Player>(entity);
        var position = frame.Read<Position>(entity);
        var target = Arena.World(position);
        float weight = _motion.BlendWeight(frames, (entity, player.Owner, Timeline), SmoothTicks);
        Position = weight == 1 ? target : Position.Lerp(target, weight);
    }
}
