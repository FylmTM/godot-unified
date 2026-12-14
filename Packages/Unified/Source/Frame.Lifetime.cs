using System.Runtime.CompilerServices;

namespace Unified;

// History slots and standalone tests own their storage. A gameplay callback never receives this type.
internal sealed class OwnedFrame : Frame, IDisposable {
    public void Dispose() => Release();
}

public partial class Frame {
    private bool _disposed;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private protected bool Writable { get; set; } = true;
    internal long Revision { get; private set; }

    // Tick alone cannot distinguish a prediction from its replay.
    internal void InvalidateBorrows() => Revision++;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ValidateRevision(long revision) {
        if (Revision != revision) {
            throw StaleBorrow();
        }
    }

    private static InvalidOperationException StaleBorrow() => new("The frame has changed. Reacquire the view, query or physics world.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RequireWrite() {
        if (!Writable) {
            ThrowIfDisposed();
            throw new InvalidOperationException("Frame mutations are only allowed during initialization or update.");
        }
    }

    internal void Release() {
        if (_disposed) {
            return;
        }
        EnsureNoQueries();
        InvalidateBorrows();
        Writable = false;
        _disposed = true;
        _next = _freeCount = 0;
        if (_extensions != null) {
            foreach (var extension in _extensions.Values) {
                extension.Dispose();
            }
            _extensions.Clear();
        }
    }
}
