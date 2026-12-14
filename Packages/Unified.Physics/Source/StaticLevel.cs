using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unified;

public enum LevelShape { Box, Sphere, Capsule, Convex, Triangles }

public readonly record struct MarkerLink(string Path);

[JsonDerivedType(typeof(MarkerProperty<bool>), "Bool")]
[JsonDerivedType(typeof(MarkerProperty<long>), "Int")]
[JsonDerivedType(typeof(MarkerProperty<float>), "Float")]
[JsonDerivedType(typeof(MarkerProperty<Vector3>), "Vector3")]
[JsonDerivedType(typeof(MarkerProperty<string>), "String")]
[JsonDerivedType(typeof(MarkerProperty<MarkerLink>), "Link")]
[JsonDerivedType(typeof(MarkerProperty<ImmutableArray<Vector3>>), "Path")]
public abstract record MarkerProperty(string Name);

public sealed record MarkerProperty<T>(string Name, T Value) : MarkerProperty(Name);

public readonly record struct LevelMarker(string Path, Vector3 Position, Quaternion Rotation) {
    public string Kind { get; init; } = "";
    public ImmutableArray<MarkerProperty> Properties { get; init; } = [];

    public T Get<T>(string name) {
        foreach (var property in Properties) {
            if (property.Name == name && property is MarkerProperty<T> typed) {
                return typed.Value;
            }
        }
        throw new InvalidDataException($"{Path} needs a {typeof(T).Name} property named '{name}'.");
    }
}

/// <summary>One solid shape in level coordinates. Vertices are local to the pose.</summary>
public readonly record struct LevelCollider(string Path, LevelShape Shape, Vector3 Position, Quaternion Rotation) {
    /// <summary>Box half extents, sphere radius in X, or capsule radius and Y segment half length in XY.</summary>
    public Vector3 Size { get; init; }
    public ImmutableArray<Vector3> Vertices { get; init; } = [];
    public ImmutableArray<int> Indices { get; init; } = [];
    public float Friction { get; init; } = 0.6f;
    public float Restitution { get; init; }
    public ulong Category { get; init; } = 1;
    public ulong Mask { get; init; } = ulong.MaxValue;

    internal void Add(PhysicsWorld world, Entity entity) {
        if (Shape is LevelShape.Convex or LevelShape.Triangles) {
            var surface = Shape == LevelShape.Convex ? Terrain.Convex(Vertices.AsSpan()) : new Terrain(Vertices.AsSpan(), Indices.AsSpan());
            world.Add(entity, surface with {
                Position = Position,
                Rotation = Rotation,
                Friction = Friction,
                Restitution = Restitution,
                Category = Category,
                Mask = Mask
            });
            return;
        }
        var body = Shape switch {
            LevelShape.Box => Body.Box(Position, Size, Motion.Static),
            LevelShape.Sphere => Body.Sphere(Position, Size.X, Motion.Static),
            LevelShape.Capsule => Body.Capsule(Position, Size.X, Size.Y, Motion.Static),
            _ => throw new ArgumentException($"Unsupported level shape {Shape}.")
        };
        world.Add(entity, body with {
            Rotation = Rotation,
            Friction = Friction,
            Restitution = Restitution,
            Category = Category,
            Mask = Mask
        });
    }
}

/// <summary>Immutable authored geometry. Bake once, then distribute the same file to the server and players.</summary>
public sealed class StaticLevel {
    private const int Version = 1;
    private readonly record struct Point(long X, long Y, long Z);
    private sealed record FileData(
        int Version,
        ImmutableArray<LevelCollider> Colliders,
        ImmutableArray<LevelMarker> Markers,
        ImmutableArray<Point> WalkVertices,
        ImmutableArray<int> WalkTriangles
    );
    private static readonly JsonSerializerOptions Format = new() {
        IncludeFields = true,
        IgnoreReadOnlyProperties = true,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<LevelShape>(allowIntegerValues: false) }
    };

    private readonly FileData _data;
    public ImmutableArray<LevelCollider> Colliders => _data.Colliders;
    public ImmutableArray<LevelMarker> Markers => _data.Markers;
    public WalkMesh? Navigation { get; }
    public ulong ContentHash { get; }

    public StaticLevel(ReadOnlySpan<LevelCollider> colliders, ReadOnlySpan<LevelMarker> markers, WalkMesh? navigation = null) {
        Navigation = navigation;
        var points = ImmutableArray.CreateBuilder<Point>(navigation?.Vertices.Length ?? 0);
        if (navigation != null) {
            foreach (var point in navigation.Vertices) {
                points.Add(new Point(point.X.Raw, point.Y.Raw, point.Z.Raw));
            }
        }
        _data = new FileData(
            Version,
            [.. colliders],
            [.. markers],
            points.MoveToImmutable(),
            navigation == null ? [] : [.. navigation.Triangles]
        );
        Validate();
        ContentHash = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encode()));
    }

    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(_data, Format);

    public LevelMarker Marker(string path) {
        foreach (var marker in Markers) {
            if (marker.Path == path) {
                return marker;
            }
        }
        throw new InvalidDataException($"Missing level marker '{path}'.");
    }

    public static StaticLevel Decode(ReadOnlySpan<byte> bytes) {
        try {
            var data = JsonSerializer.Deserialize<FileData>(bytes, Format);
            if (data is not { Version: Version } || data.Colliders.IsDefault || data.Markers.IsDefault ||
                data.WalkVertices.IsDefault || data.WalkTriangles.IsDefault) {
                throw new InvalidDataException("Expected static level version 1.");
            }
            WalkMesh? navigation = null;
            if (!data.WalkVertices.IsEmpty || !data.WalkTriangles.IsEmpty) {
                var points = data.WalkVertices.Select(p => new Fix3(Fix.FromRaw(p.X), Fix.FromRaw(p.Y), Fix.FromRaw(p.Z))).ToArray();
                try {
                    navigation = new WalkMesh(points, data.WalkTriangles.AsSpan());
                } catch (ArgumentException error) {
                    throw new InvalidDataException("Invalid walk mesh.", error);
                }
            }
            return new StaticLevel(data.Colliders.AsSpan(), data.Markers.AsSpan(), navigation);
        } catch (JsonException error) {
            throw new InvalidDataException($"Malformed static level at {error.Path}.", error);
        } catch (NotSupportedException error) {
            throw new InvalidDataException("Unsupported level property type.", error);
        }
    }

    /// <summary>Create one entity per collider in authored order. Use the same index to identify the shape on contact.</summary>
    public Entity[] AddTo(Frame frame) {
        var world = frame.Physics();
        var entities = new Entity[Colliders.Length];
        for (int i = 0; i < entities.Length; i++) {
            entities[i] = frame.Create();
            Colliders[i].Add(world, entities[i]);
        }
        return entities;
    }

    private void Validate() {
        HashSet<string> paths = new(StringComparer.Ordinal);
        void Pose(string path, Vector3 position, Quaternion rotation) {
            if (string.IsNullOrWhiteSpace(path) || !paths.Add(path)) {
                throw new InvalidDataException($"Missing or duplicate level path '{path}'.");
            }
            CheckBounds(path, position);
            try {
                PhysicsWorld.Validate(rotation);
            } catch (ArgumentException error) {
                throw new InvalidDataException($"{path} needs a unit rotation.", error);
            }
        }

        foreach (var marker in Markers) {
            Pose(marker.Path, marker.Position, marker.Rotation);
        }
        foreach (var marker in Markers) {
            if (marker.Properties.IsDefault || marker.Kind == null) {
                throw new InvalidDataException($"{marker.Path} needs valid marker data.");
            }
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var property in marker.Properties) {
                if (property == null || string.IsNullOrWhiteSpace(property.Name) || !names.Add(property.Name)) {
                    throw new InvalidDataException($"{marker.Path} has a missing or duplicate property name.");
                }
                switch (property) {
                    case MarkerProperty<bool> or MarkerProperty<long> or MarkerProperty<string> { Value: not null }:
                    case MarkerProperty<float> number when float.IsFinite(number.Value):
                        break;
                    case MarkerProperty<MarkerLink> link when link.Value.Path == "" || paths.Contains(link.Value.Path):
                        break;
                    case MarkerProperty<ImmutableArray<Vector3>> path when !path.Value.IsDefault && path.Value.Length >= 2:
                        foreach (var point in path.Value) {
                            CheckBounds(marker.Path, point);
                        }
                        break;
                    case MarkerProperty<Vector3> vector:
                        CheckBounds(marker.Path, vector.Value);
                        break;
                    default:
                        throw new InvalidDataException($"{marker.Path} has an invalid value or link for '{property.Name}'.");
                }
            }
        }
        // Validate against the same hull and mesh builders as the game before mutating any gameplay frame.
        using var scratch = new OwnedFrame();
        var world = scratch.EnablePhysics(Vector3.Zero);
        foreach (var shape in Colliders) {
            Pose(shape.Path, shape.Position, shape.Rotation);
            CheckBounds(shape.Path, shape.Size);
            if (shape.Vertices.IsDefault || shape.Indices.IsDefault ||
                shape.Shape != LevelShape.Triangles && shape.Indices.Length != 0 ||
                (shape.Shape is LevelShape.Convex or LevelShape.Triangles ? shape.Size != default : shape.Vertices.Length != 0) ||
                shape.Shape == LevelShape.Sphere && shape.Size.Y != 0 ||
                shape.Shape is LevelShape.Sphere or LevelShape.Capsule && shape.Size.Z != 0) {
                throw new InvalidDataException($"{shape.Path} has inconsistent geometry for {shape.Shape}.");
            }
            foreach (var vertex in shape.Vertices) {
                CheckBounds(shape.Path, vertex);
            }
            try {
                shape.Add(world, scratch.Create());
            } catch (ArgumentException error) {
                throw new InvalidDataException($"{shape.Path} has invalid {shape.Shape} geometry or material. {error.Message}", error);
            }
        }
    }

    private static void CheckBounds(string path, Vector3 value) {
        const float extent = 32767;
        if (!(MathF.Abs(value.X) <= extent && MathF.Abs(value.Y) <= extent && MathF.Abs(value.Z) <= extent)) {
            throw new InvalidDataException($"{path} lies outside the supported +/-32767 metre range.");
        }
    }
}
