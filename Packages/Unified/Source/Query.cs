using System.ComponentModel;

namespace Unified;

[AttributeUsage(AttributeTargets.Struct)]
public sealed class FilterAttribute : Attribute;

// Implemented by generated filters and by Entity for queries without bound fields.
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IQueryResult<T> where T : IQueryResult<T>, allows ref struct {
    static abstract Query<T> Select(Query<T> query);
    static abstract T Bind(Frame frame, Entity entity);
}

public readonly struct Query<T> where T : IQueryResult<T>, allows ref struct {
    private readonly Frame _frame;
    private readonly Condition? _conditions;
    private readonly long _revision;

    internal Query(Frame frame, Condition? conditions) {
        _frame = frame;
        _conditions = conditions;
        _revision = frame.Revision;
    }

    public Query<T> With<C>() where C : unmanaged => Append<C>(false);
    public Query<T> With<A, B>() where A : unmanaged where B : unmanaged => With<A>().With<B>();
    public Query<T> With<A, B, C>() where A : unmanaged where B : unmanaged where C : unmanaged => With<A>().With<B>().With<C>();
    public Query<T> Without<C>() where C : unmanaged => Append<C>(true);

    private Query<T> Append<C>(bool exclude) where C : unmanaged {
        _frame.ValidateRevision(_revision);
        return new(_frame, _frame.Append<C>(_conditions, exclude));
    }

    public Enumerator GetEnumerator() {
        _frame.ValidateRevision(_revision);
        return new(_frame, _conditions);
    }

    public ref struct Enumerator {
        private readonly Frame _frame;
        private readonly Candidates _candidates;
        private readonly long _lease;
        private Entity _current;

        internal Enumerator(Frame frame, Condition? conditions) {
            _frame = frame;
            _candidates = frame.Begin(conditions);
            _lease = _candidates.Lease;
        }

        public T Current {
            get {
                if (_current.Generation == 0 || _candidates.Lease != _lease) {
                    throw new InvalidOperationException("The query has no current entity.");
                }
                return T.Bind(_frame, _current);
            }
        }

        public bool MoveNext() {
            if (_candidates.Lease != _lease) {
                throw new ObjectDisposedException(nameof(Enumerator));
            }
            return _frame.Next(_candidates, out _current);
        }

        public void Dispose() {
            if (_candidates.Lease == _lease) {
                _frame.End(_candidates);
            }
        }
    }
}
