# Arithmetic in gameplay

Use integers for ticks, counts and exact units. Use `Fix`, `Fix2` and
`Fix3` for fractional simulation values. These types work in match state,
tables, inputs and events.

## Catch mistakes at build time

The compiler checks in the Unified package apply to every file under a
`Simulation` folder of the project, in any letter case, and fail the
build. To check another file, or exempt one, set the option in its
`.editorconfig` section.

```ini
[Rules/**.cs]
unified_simulation = true
```

UNI002 catches common floating-point expressions, including a vector lerp
or a multiplier written as `1.5`. UNI003 catches common clock and randomness
sources such as `DateTime.UtcNow` and `Random.Shared`, and string hashes,
which change between processes. UNI005 catches Godot API such as
`GD.Randi` or `Input.IsKeyPressed`; printing and integer vectors are
allowed. UNI006 catches a static field the rules write, and a shared
static list or array they change. UNI007 asks for a named event type
instead of a bare `int`. UNI004 applies everywhere: it catches a row
taken from `Edit` into a `var` copy and then changed, by assignment,
`ref`, `with` or a method such as `Countdown.Start`, which leaves the
stored row as it was. Writing the copy back with `rows.Edit(id) = copy`
is fine. UNI008 also applies everywhere: it catches a method that changes
a struct returned by a property, such as `pressed.Orders.TryAdd(order)`
on a positional record, which adds to the getter's copy. Use a field
there. Use a tick counter
and store the random generator state in the frame. The checks inspect
operations in the selected files. They cannot see through other assemblies,
detect all mutable globals or prove determinism. The optional native physics
boundary still uses floats and needs its own [tests](Physics.md).

## Roll a die or shuffle a deck

Put a mutable `RandomStream` in the frame and initialize it with the game
seed. To keep loot independent of enemy spawns, give each sequence a
stable key. [Beacon](../Examples/Beacon/Simulation/Battle.cs) needs just one
sequence for spawning.

```csharp
frame.State.Loot = RandomStream.For(seed, lootKey);
frame.State.Spawns = RandomStream.For(seed, spawnKey);
```

In the update, edit the stream in place. Copying a stream copies its
current position. Restoring a checkpoint rewinds every stream.

```csharp
ref var loot = ref frame.State.Loot;
int roll = loot.Next(1, 7); // 1 through 6
loot.Shuffle(cards); // Span<Card>
```

The sequence uses SplitMix64. A draw changes all later results in the
same sequence. For an independent roll, derive a temporary stream with
a stable key for the specific encounter or reward. Avoid runtime hash codes.

## Can the runner reach the shard?

Move at five metres per second. Normalize diagonal input so pressing two
keys doesn't make the runner faster. A zero direction leaves them still.

```csharp
const int tickRate = 64;
Fix speed = 5;
Fix reach = Fix.FromRatio(3, 4);
var direction = new Fix2(input.X, input.Y).Normalized();
position += direction * (speed / tickRate);
bool collected = position.IsWithin(shard, reach);
```

`IsWithin` includes the boundary. It compares squared coordinate differences
at full precision. A tiny nonzero distance can round to zero when using
`LengthSquared()` instead. For repeated movement with steady controls,
compute the direction once when the controls change.

## When the unit matters

Fixed point rounds. A pickup travelling 64 cm in 64 ticks reaches 57 cm
on tick 57. Converting the endpoint to fixed-point metres before moving
it puts it one raw unit short of the converted threshold.

```csharp
Fix progress = Fix.FromRatio(57, 64);
Fix metres = Fix.Lerp(0, Fix.FromRatio(64, 100), progress); // Raw 37355
Fix line = Fix.FromRatio(57, 100);                          // Raw 37356
```

For an exact centimetre rule, keep the endpoints and threshold in
[centimetres until after the comparison](Frames.md#arithmetic-across-peers).
For fractional speeds, quantize once at the intended rate. A displacement
smaller than half a raw unit per tick rounds to zero. Switch units or carry
the remainder in state if that movement matters.

## Representation

- One signed 64-bit integer with 16 fractional bits per coordinate.
  `Fix.One.Raw` is 65,536. An integer literal converts implicitly.
  Use `Fix.FromRatio(1, 10)` to specify a tenth.
- Scalar arithmetic, square root, dot products and interpolation round to
  nearest with ties away from zero. `Lerp` clamps progress to [0, 1].
  Normalization uses an integer estimate of the length with extra fractional
  precision for small inputs. A rounded direction can differ slightly from
  unit length.
- Overflow throws, including an unrepresentable result of `LengthSquared()`.
  Division by zero and negative square roots or radii also throw.
  `ToInt32()` truncates toward zero. `FromRaw` restores a stored value.
- Call `ToSingle()` at a display or native physics boundary. It may lose
  precision. The [optional solver](Physics.md) uses floating point. Running
  fixed-point gameplay around a solver does not establish solver determinism.

## Verification

The [toy](../Tests/Toy/ArithmeticChecks.cs) checks a corrected pickup and
compares a movement digest covering 1,024 ticks. [Physics tests](../Tests/Physics/BodyChecks.cs)
also move a body across a threshold with a late input. Run both in Release
on each target, then repeat in a fresh process with
`DOTNET_EnableHWIntrinsic=0`. Compare the printed digests. This variation
exercises managed instruction selection only. Compare native builds and
architectures separately.

A typed match checks state, table rows, inputs, events and component types.
The low-level session checks component layouts when hashing them. It cannot catch a floating-point
intermediate, a platform-specific helper or an unordered collection used
inside an update. Check real gameplay traces across peers too.
