namespace Unified.Godot;

/// <summary>
/// The rows a crowd without nodes draws each render, such as one MultiMesh per kind. By default it follows the same
/// policy as <see cref="TableViews{T, TNode}"/>: a predicted row appears once confirmed, and a confirmed row that
/// prediction removed stays, read from the verified frame, until its removal is confirmed. Rules choose rows: a
/// player's own shots can spawn at once, while the mites a predicted split leaves wait for the split to be confirmed.
/// </summary>
/// <example><code>
/// var gems = new CrowdRows&lt;Gem&gt;(predicted.Read(arena.Gems), verified.Read(confirmedArena.Gems));
/// foreach (var id in gems) {
///     ref readonly var gem = ref gems.Read(id);
/// }
/// </code></example>
public readonly ref struct CrowdRows<T> where T : unmanaged {
    /// <summary>Whether a rule applies to a row.</summary>
    public delegate bool Rule(in T row);

    /// <summary>A rule for no row: spawns show at once, or removals go with prediction.</summary>
    public static readonly Rule Never = static (in T _) => false;

    private readonly TableReader<T> _predicted;
    private readonly TableReader<T> _confirmed;
    private readonly Rule? _confirmSpawn;
    private readonly Rule? _confirmRemoval;

    /// <param name="predicted">The table from the predicted frame.</param>
    /// <param name="confirmed">The same table from the verified frame.</param>
    /// <param name="confirmSpawn">Rows whose spawn waits for confirmation. Null means every row.</param>
    /// <param name="confirmRemoval">Rows whose removal waits for confirmation. Null means every row.</param>
    public CrowdRows(TableReader<T> predicted, TableReader<T> confirmed, Rule? confirmSpawn = null, Rule? confirmRemoval = null) {
        _predicted = predicted;
        _confirmed = confirmed;
        _confirmSpawn = confirmSpawn;
        _confirmRemoval = confirmRemoval;
    }

    /// <summary>The predicted row, or the confirmed one while its predicted removal waits.</summary>
    public ref readonly T Read(Handle<T> id) => ref _predicted.Contains(id) ? ref _predicted.Read(id) : ref _confirmed.Read(id);

    /// <summary>Whether the row is drawn from the verified frame because prediction already removed it.</summary>
    public bool Held(Handle<T> id) => !_predicted.Contains(id);

    public Enumerator GetEnumerator() => new(this);

    /// <summary>Predicted rows in slot order, then held rows in slot order.</summary>
    public ref struct Enumerator {
        private readonly CrowdRows<T> _rows;
        private TableReader<T>.Enumerator _predicted;
        private TableReader<T>.Enumerator _confirmed;
        private bool _holding;

        internal Enumerator(CrowdRows<T> rows) {
            _rows = rows;
            _predicted = rows._predicted.GetEnumerator();
            _confirmed = rows._confirmed.GetEnumerator();
        }

        public Handle<T> Current { get; private set; }

        public bool MoveNext() {
            while (!_holding && _predicted.MoveNext()) {
                var id = _predicted.Current;
                if (_rows._confirmed.Contains(id) || !Applies(_rows._confirmSpawn, _rows._predicted.Read(id))) {
                    Current = id;
                    return true;
                }
            }
            _holding = true;
            while (_confirmed.MoveNext()) {
                var id = _confirmed.Current;
                if (!_rows._predicted.Contains(id) && Applies(_rows._confirmRemoval, _rows._confirmed.Read(id))) {
                    Current = id;
                    return true;
                }
            }
            return false;
        }

        private static bool Applies(Rule? rule, in T row) => rule == null || rule(row);
    }
}
