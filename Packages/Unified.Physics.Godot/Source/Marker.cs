using System.Collections.Immutable;
using Godot;
using Point = System.Numerics.Vector3;

namespace Unified.Godot;

public static partial class LevelBaker {
    private static LevelMarker Marker(Node root, Marker3D marker, string path, Transform3D transform) {
        const string prefix = "unified_";
        string kind = "";
        List<MarkerProperty> properties = [];
        if (marker.GetScript().AsGodotObject() is Script script) {
            if (script.GetScriptConstantMap().TryGetValue("UNIFIED_KIND", out var value)) {
                kind = value.AsString();
            }
            const PropertyUsageFlags exported = PropertyUsageFlags.Storage | PropertyUsageFlags.ScriptVariable;
            foreach (var item in marker.GetPropertyList()) {
                if (((PropertyUsageFlags)item["usage"].AsInt64() & exported) == exported) {
                    var name = item["name"].AsStringName();
                    Add(name.ToString() == "unified_kind" ? "kind" : name.ToString(), marker.Get(name));
                }
            }
        }
        foreach (var key in marker.GetMetaList()) {
            string name = key.ToString();
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                Add(name[prefix.Length..], marker.GetMeta(key));
            }
        }
        foreach (var child in marker.GetChildren()) {
            if (child is not Path3D track) {
                continue;
            }
            if (track.Curve is not { PointCount: >= 2 } curve) {
                throw new InvalidDataException($"{path}/{track.Name} needs at least two waypoints.");
            }
            var pose = track.TopLevel ? track.Transform : transform * track.Transform;
            var points = ImmutableArray.CreateBuilder<Point>(curve.PointCount);
            for (int i = 0; i < curve.PointCount; i++) {
                points.Add(PointAt(pose * curve.GetPointPosition(i)));
            }
            properties.Add(new MarkerProperty<ImmutableArray<Point>>(track.Name.ToString(), points.MoveToImmutable()));
        }
        return new LevelMarker(path, PointAt(transform.Origin), Orientation(path, transform.Basis, out _)) {
            Kind = kind,
            Properties = [.. properties.OrderBy(property => property.Name, StringComparer.Ordinal)]
        };

        void Add(string name, Variant value) {
            if (name == "kind" && value.VariantType is Variant.Type.String or Variant.Type.StringName) {
                kind = value.AsString();
                return;
            }
            properties.Add(value.VariantType switch {
                Variant.Type.Bool => new MarkerProperty<bool>(name, value.AsBool()),
                Variant.Type.Int => new MarkerProperty<long>(name, value.AsInt64()),
                Variant.Type.Float => new MarkerProperty<float>(name, value.AsSingle()),
                Variant.Type.Vector3 => new MarkerProperty<Point>(name, PointAt(value.AsVector3())),
                Variant.Type.String or Variant.Type.StringName => new MarkerProperty<string>(name, value.AsString()),
                Variant.Type.NodePath => new MarkerProperty<MarkerLink>(name, Link(name, value.AsNodePath())),
                _ => throw new InvalidDataException($"{path}/{name} has unsupported marker data ({value.VariantType}).")
            });
        }

        MarkerLink Link(string name, NodePath link) {
            if (link.IsEmpty) {
                return new MarkerLink("");
            }
            if (link.IsAbsolute() || link.GetSubNameCount() != 0 || marker.GetNodeOrNull<Marker3D>(link) is not { } target ||
                target != root && !root.IsAncestorOf(target)) {
                throw new InvalidDataException($"{path}/{name} needs a relative path to a level marker.");
            }
            return new MarkerLink(root.GetPathTo(target).ToString());
        }
    }
}
