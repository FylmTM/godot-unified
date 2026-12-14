using Godot;
using Unified;
using Unified.Net;

namespace Deckbuilder;

public partial class Main {
    // One tick per turn. Bump the rules ID when the cards or resolution rules change.
    private const ulong RulesId = 0x454D424552_01;
    private static readonly Protocol<Play> Format = new(RulesId, tickRate: 1, slots: 2, StateHash.Match);
    private string _saveStatus = "";

    private void Bookmark(Key key, string path) {
        try {
            if (key == Key.F5) {
                Save(path);
                _saveStatus = $"Saved after round {_match.Session.Verified.Tick}";
            } else {
                Load(path);
                _saveStatus = $"Loaded after round {_match.Session.Verified.Tick}";
            }
        } catch (FileNotFoundException) {
            _saveStatus = "No saved game";
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) {
            _saveStatus = key == Key.F5 ? "Could not save" : "Could not load";
            GD.PushWarning(error.Message);
        }
        QueueRedraw();
    }

    private void Save(string path) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try {
            using (var stream = File.Create(temporary)) {
                Snapshot.Save(stream, _match.Session, Format);
            }
            File.Move(temporary, path, overwrite: true);
        } finally {
            File.Delete(temporary);
        }
    }

    private void Load(string path) {
        using var stream = File.OpenRead(path);
        var restored = Encounter.Start();
        try {
            Snapshot.Load(stream, restored.Session, Format);
        } catch {
            restored.Dispose();
            throw;
        }
        Begin(restored);
    }
}
