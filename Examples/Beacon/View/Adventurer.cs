using Godot;
using Unified;

namespace Beacon.View;

internal sealed class Adventurer {
    private readonly Node3D _pivot = new();
    private readonly AnimationPlayer _animator = new();
    private readonly ViewTrack<PlayerRef> _track = new();
    private bool _moving;

    internal Adventurer(Node3D root, string modelName, Animation idle, Animation run, Color color) {
        var model = Load(modelName);
        var rig = model.GetNode<Skeleton3D>("Rig_Medium/Skeleton3D");
        if (rig.GetBoneCount() < 15 || !rig.GetChildren().OfType<MeshInstance3D>().Any()) {
            throw new InvalidDataException($"Missing character rig in {modelName}.");
        }
        root.AddChild(_pivot);
        _pivot.AddChild(model);
        model.AddChild(_animator);
        var animations = new AnimationLibrary();
        animations.AddAnimation("idle", idle);
        animations.AddAnimation("run", run);
        _animator.AddAnimationLibrary("", animations);
        _animator.Play("idle");
        _animator.Advance(0);
        Court.Ring(_pivot, 0.66f, color);
    }

    internal void Reset() => _track.Reset();

    internal void Present(in ViewFrames views, in Hero actor) {
        float weight = _track.BlendWeight(views, actor.Player);
        var target = Court.Position(actor.Position);
        _pivot.Position = _pivot.Position.Lerp(target, weight);
        var heading = actor.Heading;
        _pivot.Rotation = new Vector3(0, Mathf.Atan2(heading.X.ToSingle(), heading.Y.ToSingle()), 0);
        if (_moving != actor.Moving) {
            _moving = actor.Moving;
            _animator.Play(_moving ? "run" : "idle", 0.07);
        }
        _animator.SpeedScale = actor.Dash > 0 ? 2 : 1;
    }

    internal static Animation Clip(string pack, string name) {
        var source = Load("Rig_Medium_" + pack);
        try {
            var clip = source.GetNode<AnimationPlayer>("AnimationPlayer").GetAnimation(name);
            if (clip == null || clip.GetTrackCount() < 10) {
                throw new InvalidDataException($"Missing animation {name}.");
            }
            clip.LoopMode = Animation.LoopModeEnum.Linear;
            return clip;
        } finally {
            source.Free();
        }
    }

    // Embedded resources keep the same asset paths for a clean checkout and an exported game.
    private static Node3D Load(string name) {
        string resource = $"Beacon.Assets.{name}.glb";
        using var stream = typeof(Adventurer).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException($"Missing {resource}.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        using var document = new GltfDocument();
        using var state = new GltfState();
        if (document.AppendFromBuffer(bytes, "", state) != Error.Ok) {
            throw new InvalidDataException($"Cannot load {resource}.");
        }
        return (Node3D)document.GenerateScene(state);
    }
}
