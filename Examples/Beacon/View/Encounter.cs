using Godot;

namespace Beacon.View;

[GlobalClass]
public partial class Encounter : Resource {
    [Export(PropertyHint.Range, "1,540,1")] public int Seconds { get; set; } = Rules.Standard.Duration / Battle.Hz;
    [Export(PropertyHint.Range, "4,128,1")] public int SpawnInterval { get; set; } = Rules.Standard.SpawnInterval;
    [Export(PropertyHint.Range, "1,1000,1")] public int Integrity { get; set; } = Rules.Standard.Integrity;
    [Export] public uint Seed { get; set; } = Rules.Standard.Seed;

    internal Rules Freeze() {
        var rules = new Rules(checked(Seconds * Battle.Hz), SpawnInterval, Integrity, Seed);
        rules.Validate();
        return rules;
    }
}
