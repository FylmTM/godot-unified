namespace Unified;

public readonly struct Query {
    private readonly Frame _frame;
    private readonly Condition? _conditions;
    private readonly long _revision;

    internal Query(Frame frame, Condition? conditions) {
        _frame = frame;
        _conditions = conditions;
        _revision = frame.Revision;
    }

    public Query With<C>() where C : unmanaged => Append<C>(false);
    public Query With<A, B>() where A : unmanaged where B : unmanaged => With<A>().With<B>();
    public Query With<A, B, C>() where A : unmanaged where B : unmanaged where C : unmanaged => With<A>().With<B>().With<C>();
    public Query Without<C>() where C : unmanaged => Append<C>(true);

    private Query Append<C>(bool exclude) where C : unmanaged {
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

        public Entity Current {
            get {
                if (_current.Generation == 0 || _candidates.Lease != _lease) {
                    throw new InvalidOperationException("The query has no current entity.");
                }
                return _current;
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
