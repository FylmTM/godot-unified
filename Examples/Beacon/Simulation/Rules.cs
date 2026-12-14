using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beacon;

[method: JsonConstructor]
public readonly record struct Rules(int Duration, int SpawnInterval, int Integrity, uint Seed) {
    public static Rules Standard => new(45 * Battle.Hz, 18, 12, 731);

    public void Validate() {
        if (Duration is < Battle.Hz or > 36000 || SpawnInterval is < 4 or > 128 || Integrity is < 1 or > 1000) {
            throw new ArgumentOutOfRangeException(
                nameof(Rules),
                "Expected 64–36000 ticks, 4–128 ticks between spawns and 1–1000 integrity."
            );
        }
    }

    private static readonly JsonSerializerOptions Format = new() {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    public static Rules Load(string path) {
        var rules = JsonSerializer.Deserialize<Rules>(File.ReadAllText(path), Format);
        rules.Validate();
        return rules;
    }

    public void Save(string path) {
        Validate();
        using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, this, Format);
    }
}
