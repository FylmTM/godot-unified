using Godot;

namespace Beacon.View;

[Tool, GlobalClass]
public partial class Encounter : Resource {
    [Export(PropertyHint.Range, "1,540,1")] public int Seconds { get; set; } = Rules.Standard.Duration / Battle.Hz;
    [Export(PropertyHint.Range, "4,128,1")] public int SpawnInterval { get; set; } = Rules.Standard.SpawnInterval;
    [Export(PropertyHint.Range, "1,1000,1")] public int Integrity { get; set; } = Rules.Standard.Integrity;
    [Export] public uint Seed { get; set; } = Rules.Standard.Seed;
    [ExportToolButton("Check match rules")] public Callable CheckRules => Callable.From(Preview);

    private void Preview() {
        try {
            var rules = Freeze();
            ulong key = Network.Protocol(rules).Rules;
            GD.Print($"Beacon {Seconds}s at {Battle.Hz} Hz, one wisp every {SpawnInterval} ticks. Rules {key:x16}.");
        } catch (Exception error) {
            GD.PushError(error.Message);
        }
    }

    internal Rules Freeze() {
        var rules = new Rules(checked(Seconds * Battle.Hz), SpawnInterval, Integrity, Seed);
        rules.Validate();
        return rules;
    }
}
