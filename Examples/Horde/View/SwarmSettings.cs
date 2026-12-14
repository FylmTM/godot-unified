using Godot;

namespace Horde;

[GlobalClass]
public partial class SwarmSettings : Resource {
    [Export(PropertyHint.Range, "128,8192,128")] public int DroneCount { get; set; }
    [Export(PropertyHint.Range, "10,90,1")] public int Seconds { get; set; }
    [Export] public int Goal { get; set; }
    [Export] public string[] MazeRows { get; set; } = [];

    internal Rules Freeze(bool chase) {
        if (DroneCount is < 128 or > 8192 || Seconds is < 10 or > 90) {
            throw new InvalidOperationException("Check swarm size and duration in Swarm.tres.");
        }
        int ticks = Seconds * Swarm.TicksPerSecond;
        if (Goal < 1 || Goal > DroneCount * (ticks / Swarm.Interval)) {
            throw new InvalidOperationException("The goal must be positive and within the available volleys.");
        }
        return new Rules(DroneCount, ticks, Goal, chase ? new Maze(MazeRows) : null);
    }
}
