using Godot;
using Unified;
using Unified.Godot;

namespace Survivor.View;

/// <summary>
/// Sounds, camera shake and gamepad rumble on emitted events, predictions included, like the effects. A retracted
/// event has already played and is left as it was. The sounds are synthesized once at start, so the example ships no
/// audio files.
/// </summary>
internal sealed partial class Feedback : Node {
    private const int Voices = 12;
    private const int SampleRate = 22050;
    private const float BlastReach = 14;

    private readonly Stage _stage;
    private readonly AudioStreamPlayer[] _voices = new AudioStreamPlayer[Voices];
    private readonly AudioStreamWav _pop = Tone(900, 380, 0.06f, noise: 0.1f, volume: 0.25f);
    private readonly AudioStreamWav _boom = Tone(130, 35, 0.55f, noise: 0.7f, volume: 0.9f);
    private readonly AudioStreamWav _blip = Tone(1400, 1900, 0.05f, noise: 0, volume: 0.2f);
    private readonly AudioStreamWav _chime = Tone(660, 990, 0.3f, noise: 0, volume: 0.45f);
    private readonly AudioStreamWav _fall = Tone(240, 70, 0.6f, noise: 0.25f, volume: 0.7f);
    private readonly AudioStreamWav _rise = Tone(320, 640, 0.25f, noise: 0, volume: 0.4f);
    private readonly AudioStreamWav _horn = Tone(440, 440, 0.35f, noise: 0, volume: 0.5f);
    private readonly AudioStreamWav _end = Tone(440, 150, 0.8f, noise: 0.05f, volume: 0.6f);
    private Func<PlayerRef, bool> _local = _ => false;
    private Func<PlayerRef, int> _padOf = _ => -1;
    private Func<IEnumerable<int>> _seatedPads = () => [];

    public Feedback(Stage stage) {
        _stage = stage;
        for (int i = 0; i < Voices; i++) {
            _voices[i] = new AudioStreamPlayer();
            AddChild(_voices[i]);
        }
    }

    /// <summary>Subscribe to a new game. <paramref name="padOf"/> names a local player's joypad, or -1 for none.</summary>
    public void Bind(
        GameHost<ArenaState, Controls> game,
        Func<PlayerRef, bool> local,
        Func<PlayerRef, int> padOf,
        Func<IEnumerable<int>> seatedPads
    ) {
        Played = 0;
        _local = local;
        _padOf = padOf;
        _seatedPads = seatedPads;
        game.Events<EnemyDied>().Emitted += _ => Play(_pop);
        game.Events<GemCollected>().Emitted += _ => Play(_blip);
        game.Events<PlayerRespawned>().Emitted += _ => Play(_rise);
        game.Events<MatchStarted>().Emitted += _ => Play(_horn);
        game.Events<MatchOver>().Emitted += _ => Play(_end);
        game.Events<LeveledUp>().Emitted += up => {
            Play(_chime);
            Rumble(up.Value.Player, 0.3f, 0, 0.15f);
        };
        game.Events<PlayerDied>().Emitted += died => {
            Play(_fall);
            if (_local(died.Value.Player)) {
                _stage.Shake(0.6f);
            }
            Rumble(died.Value.Player, 0.6f, 1, 0.5f);
        };
        game.Events<BarrelExploded>().Emitted += blast => {
            Play(_boom);
            var at = new Vector3(blast.Value.Position.X.ToSingle(), 0, blast.Value.Position.Z.ToSingle());
            float near = Math.Max(0, 1 - at.DistanceTo(_stage.Focus with { Y = 0 }) / BlastReach);
            _stage.Shake(0.8f * near);
            // Every local player shares the camera, so each seated pad feels a blast near it.
            foreach (int pad in _seatedPads()) {
                if (near > 0) {
                    Input.StartJoyVibration(pad, 0.8f * near, 0.6f * near, 0.3f);
                }
            }
        };
    }

    /// <summary>Sounds started since the game was bound, for checks.</summary>
    internal int Played { get; private set; }

    private void Play(AudioStreamWav sound) {
        Played++;
        foreach (var voice in _voices) {
            if (!voice.Playing) {
                voice.Stream = sound;
                voice.Play();
                return;
            }
        }
    }

    private void Rumble(PlayerRef player, float weak, float strong, float seconds) {
        int pad = _padOf(player);
        if (pad >= 0 && (weak > 0 || strong > 0)) {
            Input.StartJoyVibration(pad, weak, strong, seconds);
        }
    }

    /// <summary>A sweep from one pitch to another with some noise, fading out over its length. 16-bit mono.</summary>
    private static AudioStreamWav Tone(float fromHz, float toHz, float seconds, float noise, float volume) {
        int count = (int)(SampleRate * seconds);
        var data = new byte[count * 2];
        var hiss = new Random(count);
        double phase = 0;
        for (int i = 0; i < count; i++) {
            float t = i / (float)count;
            phase += 2 * Math.PI * (fromHz + (toHz - fromHz) * t) / SampleRate;
            float sample = (1 - noise) * MathF.Sin((float)phase) + noise * (hiss.NextSingle() * 2 - 1);
            short value = (short)(sample * volume * (1 - t) * (1 - t) * short.MaxValue);
            data[2 * i] = (byte)value;
            data[2 * i + 1] = (byte)(value >> 8);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = SampleRate, Data = data };
    }
}
