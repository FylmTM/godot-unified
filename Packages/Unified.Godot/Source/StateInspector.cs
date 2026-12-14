using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;

namespace Unified.Godot;

// The tree retains labels and expansion state only. Each refresh borrows both frames anew.
internal sealed class StateInspector {
    private const int RowLimit = 64;
    private readonly Tree _tree;
    private readonly TreeItem _root;
    private readonly Dictionary<Type, DrawTable> _tables = [];
    private delegate void DrawTable(TreeItem item, ViewFrames frames, object? predicted, object? verified);

    public StateInspector(Control parent) {
        _tree = new Tree {
            Name = "State",
            HideRoot = true,
            Columns = 3,
            ColumnTitlesVisible = true,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new(0, 235)
        };
        _tree.AddThemeFontSizeOverride("font_size", 14);
        _tree.SetColumnTitle(0, "State");
        for (int i = 0; i < 3; i++) {
            _tree.SetColumnClipContent(i, true);
            _tree.SetColumnExpandRatio(i, i == 0 ? 4 : 3);
        }
        parent.AddChild(_tree);
        _root = _tree.CreateItem();
    }

    public void Show<TState, TInput>(ViewFrames frames, TInput[]? inputs) where TState : unmanaged where TInput : unmanaged {
        _tree.SetColumnTitle(1, $"Predicted {frames.Predicted.Tick}");
        _tree.SetColumnTitle(2, $"Verified {frames.Verified.Tick}");
        int index = Fields(_root, frames, frames.Predicted.State<TState>(), frames.Verified.State<TState>());
        var controls = Child(_root, index, "Inputs");
        Values(controls, "", inputs == null ? "—" : $"{inputs.Length} slots");
        if (Expanded(controls)) {
            for (int i = 0; i < (inputs?.Length ?? 0); i++) {
                int player = frames.Verified.PlayerAt(i).Id;
                Draw(Child(controls, i, $"Slot {i}  ·  P{player}"), frames, null, inputs![i]);
            }
            Trim(controls, inputs?.Length ?? 0);
        }
    }

    private int Fields(TreeItem item, ViewFrames frames, object? predicted, object? verified) {
        var type = (predicted ?? verified)!.GetType();
        int index = 0;
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
            string name = field.Name;
            if (name.StartsWith('<') && name.EndsWith(">k__BackingField", StringComparison.Ordinal)) {
                name = name[1..name.IndexOf('>')];
            }
            Draw(
                Child(item, index++, name),
                frames,
                predicted == null ? null : field.GetValue(predicted),
                verified == null ? null : field.GetValue(verified)
            );
        }
        return index;
    }

    private void Draw(TreeItem item, ViewFrames frames, object? predicted, object? verified) {
        var type = (predicted ?? verified)!.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Table<>)) {
            if (!_tables.TryGetValue(type, out var show)) {
                var method = typeof(StateInspector).GetMethod(nameof(Rows), BindingFlags.Instance | BindingFlags.NonPublic)!;
                show = method.MakeGenericMethod(type.GenericTypeArguments).CreateDelegate<DrawTable>(this);
                _tables.Add(type, show);
            }
            show(item, frames, predicted, verified);
            return;
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(Fix) || type == typeof(PlayerRef)) {
            Values(item, Text(predicted), Text(verified));
            return;
        }
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } array) {
            Values(item, predicted == null ? "—" : $"[{array.Length}]", verified == null ? "—" : $"[{array.Length}]");
            return;
        }
        Values(item, predicted == null ? "—" : type.Name, verified == null ? "—" : type.Name);
        if (Expanded(item)) {
            Trim(item, Fields(item, frames, predicted, verified));
        }
    }

    private void Rows<T>(TreeItem item, ViewFrames frames, object? predicted, object? verified) where T : unmanaged {
        bool left = predicted is Table<T> { Id: > 0 };
        bool right = verified is Table<T> { Id: > 0 };
        var a = left ? frames.Predicted.Read((Table<T>)predicted!) : default;
        var b = right ? frames.Verified.Read((Table<T>)verified!) : default;
        Values(item, left ? $"{a.Count} / {a.Capacity}" : "—", right ? $"{b.Count} / {b.Capacity}" : "—");
        item.SetTooltipText(0, $"Live rows / capacity. Showing up to {RowLimit} rows by slot, generation and table ID.");
        if (!Expanded(item)) {
            return;
        }
        int index = 0;
        if (left) {
            foreach (var handle in a) {
                if (index == RowLimit) {
                    break;
                }
                var row = Child(item, index++, $"[{handle.Index}] #{handle.Generation}  ·  T{handle.TableId}");
                Draw(row, frames, a.Read(handle), right && b.Contains(handle) ? b.Read(handle) : null);
            }
        }
        if (right) {
            foreach (var handle in b) {
                if (index == RowLimit) {
                    break;
                }
                if (!left || !a.Contains(handle)) {
                    Draw(Child(item, index++, $"[{handle.Index}] #{handle.Generation}  ·  T{handle.TableId}"), frames, null, b.Read(handle));
                }
            }
        }
        Trim(item, index);
    }

    private static string Text(object? value) => value switch {
        null => "—",
        PlayerRef player => player == default ? "None" : $"P{player.Id}",
        _ => value.ToString()!
    };

    private static void Values(TreeItem item, string predicted, string verified) {
        if (item.GetText(1) != predicted || item.GetText(2) != verified) {
            item.SetText(1, predicted);
            item.SetText(2, verified);
            item.SetCustomColor(1, new Color(predicted == verified ? "C5D8EB" : "FFD18D"));
        }
    }

    // Follow the same generation when a lower slot vanishes. Never transfer expansion to a new occupant.
    private static TreeItem Child(TreeItem parent, int index, string name) {
        var first = index < parent.GetChildCount() ? parent.GetChild(index) : null;
        for (var item = first; item != null; item = item.GetNext()) {
            if (item.GetText(0) == name) {
                if (item != first) {
                    item.MoveBefore(first);
                }
                return item;
            }
        }
        var child = parent.CreateChild(index);
        child.SetText(0, name);
        child.Collapsed = true;
        return child;
    }

    private static bool Expanded(TreeItem item) {
        if (item.GetChildCount() == 0) {
            item.CreateChild();
        }
        return !item.Collapsed;
    }

    private static void Trim(TreeItem parent, int count) {
        while (parent.GetChildCount() > count) {
            parent.GetChild(count).Free();
        }
    }
}
