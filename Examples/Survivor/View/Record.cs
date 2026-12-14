using Godot;

namespace Survivor.View;

/// <summary>The save: the best wave reached at each difficulty. The next hosted match starts its Setup from it.</summary>
internal sealed class Record(string path) {
    private const string Section = "record";

    public string Path => path;

    public int Best(Difficulty difficulty) {
        using var file = new ConfigFile();
        return file.Load(path) == Error.Ok ? file.GetValue(Section, Key(difficulty), 0).AsInt32() : 0;
    }

    public void Save(Difficulty difficulty, int best) {
        using var file = new ConfigFile();
        file.Load(path);
        file.SetValue(Section, Key(difficulty), best);
        var result = file.Save(path);
        if (result != Error.Ok) {
            throw new IOException($"Cannot save the record to {path}: {result}.");
        }
    }

    private static string Key(Difficulty difficulty) => difficulty == Difficulty.Hard ? "hard" : "normal";
}
