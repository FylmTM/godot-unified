using Godot;

namespace Horde;

[GlobalClass]
public partial class SwarmSettings : Resource {
    [Export(PropertyHint.Range, "128,8192,128")] public int DroneCount { get; set; }
    [Export(PropertyHint.Range, "10,90,1")] public int Seconds { get; set; }
    [Export] public int Goal { get; set; }

    internal Rules Freeze() {
        if (DroneCount is < 128 or > 8192 || Seconds is < 10 or > 90 || Goal < 1 || Goal > DroneCount * Seconds * 2) {
            throw new InvalidOperationException("Check swarm size, duration and goal in Swarm.tres.");
        }
        return new Rules(DroneCount, Seconds * 60, Goal);
    }
}
