using Godot;
using Unified;

namespace Minimal;

public partial class PilotView : Node3D {
    [Export] public ViewTimeline Timeline { get; set; }
    [Export(PropertyHint.Range, "0,6,0.25,or_greater")] public float SmoothTicks { get; set; } = 1;

    private readonly ViewTrack<(Handle<Player>, PlayerRef, ViewTimeline)> _motion = new();

    internal void Reset() => _motion.Reset();

    internal void Present(in ViewFrames frames, Handle<Player> id) {
        var frame = frames[Timeline];
        var players = frame.Read(frame.State<Race>().Players);
        ref readonly var player = ref players.Read(id);
        var target = Arena.World(player.Position);
        float weight = _motion.BlendWeight(frames, (id, player.Owner, Timeline), SmoothTicks);
        Position = weight == 1 ? target : Position.Lerp(target, weight);
    }
}
