#if DEBUG
using Godot;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

public partial class Main {
    private CanvasLayer _diagnostics = null!;
    private MemoryStream? _buffer;
    private Recording<Controls>? _history;
    private string? _lastReport;
    private int _savedTick;
    private int? _reviewTick;

    private void BeginCapture() {
        EndCapture();
        _reviewTick = null;
        if (_game.Mode == PlayMode.Local) {
            // Rules cap each battle at 36,000 ticks. Keep this one match until a restart, even after a loss.
            _buffer = new MemoryStream();
            _history = _game.RecordLocal(_buffer, Network.Protocol(_rules));
        }
    }

    private void EndCapture() {
        _history?.Dispose();
        _history = null;
        _buffer?.Dispose();
        _buffer = null;
    }

    private void SaveReport() {
        if (_game.VerifiedTick == 0) {
            _hud.Notify("Wait for the first verified tick.");
            return;
        }
        try {
            string id = Guid.NewGuid().ToString("N")[..8];
            string name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{id}";
            string directory = Path.Combine(OS.GetUserDataDir(), "Reports", name);
            Directory.CreateDirectory(directory);
            _rules.Save(Path.Combine(directory, "rules.json"));
            using (var file = File.Open(Path.Combine(directory, "match.uni"), FileMode.CreateNew, System.IO.FileAccess.Write)) {
                _history!.CopyTo(file);
            }
            _lastReport = directory;
            _savedTick = _game.VerifiedTick;
            _hud.Notify($"Saved tick {_savedTick} in user://Reports/{name}     F4   Leave solo and review");
            GD.Print($"Beacon saved tick {_savedTick} in {directory}");
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            _hud.Notify("Could not save this replay. Check the user data directory.");
            GD.PushWarning(error.Message);
        }
    }

    private void ReviewReport() {
        if (_lastReport == null) {
            _hud.Notify("Press F3 to save a replay first.");
            return;
        }
        const int lead = 3 * Battle.Hz;
        try {
            var play = new GameLaunch(PlayMode.Replay, "", 0, ReplayPath: Path.Combine(_lastReport, "match.uni"));
            var next = Create(play);
            try {
                next.Seek(Math.Max(0, _savedTick - lead));
            } catch {
                next.Dispose();
                throw;
            }
            Activate(next);
            _reviewTick = _savedTick;
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentOutOfRangeException) {
            _hud.Notify("Could not open the saved replay.");
            GD.PushWarning(error.Message);
        }
    }
}
#endif
