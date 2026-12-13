using System.Diagnostics.CodeAnalysis;

namespace Unified;

/// <summary>State owned by one frame, including any resources needed to restore that state.</summary>
public interface IFrameExtension : IDisposable {
    IFrameExtension CreateCopy();
    void CopyTo(IFrameExtension destination);
    void OnDestroy(Frame frame, Entity entity) { }
}

public partial class Frame : IDisposable {
    private Dictionary<Type, IFrameExtension>? _extensions;
    private bool _disposed;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public T Attach<T>(T extension) where T : class, IFrameExtension {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(extension);
        _extensions ??= [];
        if (!_extensions.TryAdd(typeof(T), extension)) {
            throw new InvalidOperationException($"A {typeof(T).Name} is already attached.");
        }
        return extension;
    }

    public bool TryGetExtension<T>([NotNullWhen(true)] out T? value) where T : class, IFrameExtension {
        ThrowIfDisposed();
        if (_extensions != null && _extensions.TryGetValue(typeof(T), out var extension)) {
            value = (T)extension;
            return true;
        }

        value = null;
        return false;
    }

    public T Extension<T>() where T : class, IFrameExtension =>
        TryGetExtension<T>(out var value) ? value : throw new InvalidOperationException($"No {typeof(T).Name} is attached.");

    private void CopyExtensionsTo(Frame destination) {
        if (destination._extensions != null) {
            foreach (var (type, extension) in destination._extensions) {
                if (_extensions == null || !_extensions.ContainsKey(type)) {
                    destination._extensions.Remove(type);
                    extension.Dispose();
                }
            }
        }
        if (_extensions == null) {
            return;
        }

        destination._extensions ??= [];
        foreach (var (type, extension) in _extensions) {
            if (destination._extensions.TryGetValue(type, out var existing)) {
                extension.CopyTo(existing);
            } else {
                destination._extensions.Add(type, extension.CreateCopy());
            }
        }
    }

    internal void EnsureNoQueries() {
        if (_depth != 0) {
            throw new InvalidOperationException("Finish active queries before driving or disposing the session or frame.");
        }
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        EnsureNoQueries();
        _disposed = true;
        _next = _freeCount = 0;
        if (_extensions != null) {
            foreach (var extension in _extensions.Values) {
                extension.Dispose();
            }
            _extensions.Clear();
        }
        GC.SuppressFinalize(this);
    }
}
