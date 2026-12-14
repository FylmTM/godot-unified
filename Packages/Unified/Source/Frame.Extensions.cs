using System.Diagnostics.CodeAnalysis;

namespace Unified;

/// <summary>State owned by one frame, including any resources needed to restore that state.</summary>
internal interface IFrameExtension : IDisposable {
    IFrameExtension CreateCopy();
    void CopyTo(IFrameExtension destination);
    void OnDestroy(Frame frame, Entity entity) { }
    bool TryAppendDigest(ref StateHash hash) => false;
    // Whether a snapshot can carry this extension to a late joiner instead of replaying the match.
    bool CanSave => false;
    void Save(BinaryWriter writer) => throw new NotSupportedException($"{GetType().Name} cannot be saved.");
    void Load(BinaryReader reader) => throw new NotSupportedException($"{GetType().Name} cannot be loaded.");
}

public partial class Frame {
    private OrderedDictionary<Type, IFrameExtension>? _extensions;

    internal T Attach<T>(T extension) where T : class, IFrameExtension {
        RequireWrite();
        ArgumentNullException.ThrowIfNull(extension);
        _extensions ??= [];
        if (!_extensions.TryAdd(typeof(T), extension)) {
            throw new InvalidOperationException($"A {typeof(T).Name} is already attached.");
        }
        return extension;
    }

    internal bool TryGetExtension<T>([NotNullWhen(true)] out T? value) where T : class, IFrameExtension {
        ThrowIfDisposed();
        if (_extensions != null && _extensions.TryGetValue(typeof(T), out var extension)) {
            value = (T)extension;
            return true;
        }

        value = null;
        return false;
    }

    internal T Extension<T>() where T : class, IFrameExtension =>
        TryGetExtension<T>(out var value) ? value : throw new InvalidOperationException($"No {typeof(T).Name} is attached.");

    private void CopyExtensionsTo(Frame destination) {
        if (_extensions == null && destination._extensions == null) {
            return;
        }

        // OnDestroy runs in attachment order. Reproduce the source order even when restoring
        // over a different prediction, while retaining resources such as the local worker pool.
        var target = destination._extensions ??= [];
        int count = _extensions?.Count ?? 0;
        for (int i = 0; i < count; i++) {
            var (type, source) = _extensions!.GetAt(i);
            if (i < target.Count && target.GetAt(i).Key == type) {
                source.CopyTo(target.GetAt(i).Value);
            } else if (target.Remove(type, out var existing)) {
                target.Insert(i, type, existing);
                source.CopyTo(existing);
            } else {
                target.Insert(i, type, source.CreateCopy());
            }
        }
        while (target.Count > count) {
            int last = target.Count - 1;
            var unused = target.GetAt(last).Value;
            target.RemoveAt(last);
            unused.Dispose();
        }
    }
}
