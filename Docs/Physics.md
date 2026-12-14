# Physics

[Unified.Physics](../Packages/Unified.Physics) is optional. The game calls C# methods
on a frame. A small [C adapter](../Packages/Unified.Physics/Native) runs a pinned Box3D solver. Games
without physics need only Unified. The core build skips the native toolchain,
download, shared library and solver initialization.

## Writing gameplay

See the [physics playground](../Examples/Playground/Simulation/Simulation.cs).
In a typed match use `var frame = game.Frame;` to work with bodies.
Enable physics once in initialization. Each entity can own one body with a sphere, box, vertical
capsule, cylinder, convex hull or static triangle mesh. Positions and velocities use System.Numerics.
Box dimensions are half extents. A capsule's half length excludes both caps.
`Body.Cylinder(position, radius, halfHeight)` makes a 16-sided hull.
`Body.Convex(position, points)` copies 4–44 local points. Both definitions
allocate their point arrays once. Keep a reusable definition with game rules
and set the spawn position with `with { Position = spawn }`. Each body gets
its own mass properties and motion. The solver cooks a solid hull on Add.

```csharp
var physics = frame.EnablePhysics(new Vector3(0, -9.81f, 0));
var crate = frame.Create();
physics.Add(crate, Body.Box(new Vector3(0, 3, 0), new Vector3(0.5f)));
frame.Add(crate, physics.Read(crate));
```

In the update, apply movement or forces, call `frame.Physics().Step()` once
and process `physics.Events`. The default is 1/64 s with four substeps. A
60 Hz simulation passes `1f / 60` explicitly to both movement and stepping. Use
identical settings on every peer. Stepping is synchronous. Keep mutation and
gameplay callbacks outside the solver. Contact processing may call gameplay
methods directly, change bodies or destroy entities before the next step.

The default `workerCount: 1` runs on the calling thread. For a busy scene,
benchmark `frame.EnablePhysics(gravity, workerCount: 4)`. The count includes
the caller and ranges from 1 to 32. The destination keeps its local worker
pool on restore. A fresh copy uses one worker if first materialized by a query.
Worker selection is independent of substeps, which affect gameplay.
The session disposes its worlds. This solver build supports at most 128
simultaneously materialized worlds in one process.

- Process exits, then enters, then ongoing contacts. Within a phase, contacts
  precede sensors. Each group is sorted by the two entity handles. Sensor A
  observes visitor B. For an exit the original owner may already be gone.
  Validate handles when reading gameplay state. Consume events before the
  next step or restore. Emit presentation events explicitly.
- Use `TryContacts(crate, contacts, out count)` to check what supports
  a crate. Each touching entity has one entry. Its normal points toward
  the crate at the strongest contact manifold. Its impulse sums the
  normal impulses for the pair. For a trigger, use
  `TryVisitors(sensor, visitors, out count)` to check occupancy. Both
  queries return the last stepped interactions in entity order and
  work after restoring a checkpoint. Removed or disabled visitors are
  excluded. If the span is too small, retry with `count` slots. Use
  a shape query for the immediate result of a pose change.
- `Weld(a, b)` preserves the current relative pose. Store the returned joint
  in a component. `Release(joint)` removes it immediately and destroying
  either body invalidates it. A replacement grab affects the next step.
  For a breakable latch, compare `physics.ReadLoad(joint).Force` with the
  breaking force after stepping. This reads the latest reaction magnitude,
  so a brief peak earlier in the step may be missed.
- `SetMotion` switches an enabled body between dynamic and kinematic.
  `SetDensity` recomputes mass and inertia. `SetDamping` controls linear
  and angular drag. Use `ApplyTorque` for sustained spin or
  `ApplyAngularImpulse` for a single change. `WorldVector` and
  `LocalVector` rotate directions without translating them.
- Use `LocalPoint` to remember a grab point relative to a rotating crate.
  Resolve it with `WorldPoint` on each tick. `VelocityAt` includes spin.
  Pass the world point as the third argument of `ApplyForce` or `ApplyImpulse`
  to push there. Omitting it pushes through the centre of mass.
- After dropping a crate, restore gravity with `SetGravityScale(crate, 1)`
  and change which shapes it collides with using `SetFilter(crate, category, mask)`.
  The new filter applies immediately to queries. The next step can report
  exits and fresh enters as the solver rebuilds contacts.
- `Raycast` takes an origin and a translation. `SphereCast` sweeps a sphere
  for interactions with width. Both ignore initial overlaps. Exact distance
  ties favor the smaller entity index. `TryOverlapSphere` reports entities in index order.
  An undersized span gets no partial results. Retry with the required count.
  Queries see the current world, including changes since the last step.
  Supply `ignore: player` to skip your own body and `includeSensors: false`
  to skip triggers. A query's category must pass the target mask, and the
  target category must pass the query mask.
- `ShapeCast` and `TryOverlap` accept a `Body` definition. Give a box,
  capsule or hull the desired pose, category and mask. The sweep keeps
  its orientation fixed. These queries require no temporary entity.
  Check the [interaction cases](../Tests/Physics/InteractionChecks.cs)
  for a rotating box probe, barrel spin and sensor slot reuse.
- Get `frame.Physics()` in each update. A saved world handle expires when
  the callback returns. Mirror poses into components after stepping so views
  can read either session frame. Session views expose no spatial queries.

For a top-down game on a flat plane, use zero gravity and try
`Body.Sphere(position, radius) with { Locks = MotionLocks.PlaneXZ }`.
There is no need to maintain a floor contact for every actor. Dynamic
bodies still collide with each other and with walls. Use `PlaneXY` for a
side view. Both presets allow rotation about the normal to the plane.
These are constrained 3D bodies. Keep a real floor for slopes, jumps and falling.
Reducing substeps can change contact timing and grazing hits. Treat that
as a rule change when comparing performance.

## Running and jumping

Press 3 in Playground. Run right, jump onto the moving platform, jump
again to the high ledge and push through the swinging door to the green
pad. Use WASD or the arrow keys to move and Space to jump. P pauses,
period advances one step and L delays jumps and retries. The runner
parks on the pad after finishing. Q returns just that runner to the
start. R restarts the entire local scene.
The [course](../Examples/Playground/Simulation/Course.cs) uses a separate
runner per input slot. Compare the predicted grounded indicator with the
verified finish count.

Share an immutable `CharacterMotor` configuration. In initialization,
store `motor.Spawn(physics, player, feet)` in a `CharacterState` field
on the runner. Before stepping once for the whole world, call
`motor.Move(physics, ref runner.Motion, stick, jumpPressed, stepTime)`.
The fixed-point stick's X and Y map to world X and Z. Jump is a press
for one tick. Keep the buffered press and grace period in rollback state.
The motor drives an upright dynamic capsule with limited acceleration.
It sweeps a smaller sphere below the feet to test support, rejects steep
normals and uses the platform's velocity at the support point. Ground
reports what the last Move found.

Set `StepHeight = 0.3f` on a motor to walk up static stairs with risers
up to 30 cm. The default of zero leaves the capsule to climb by contact
alone. While grounded and walking, the motor probes the lip for a
walkable top on the same collider. It checks clearance overhead, over
the lip and along the next movement before lifting the capsule. The solver handles
horizontal motion. Leave an extra 5% of the capsule radius above each
tread for clearance over the edge. Jumping takes priority. The motor
does not snap down drops or climb moving props automatically.

Use `motor.SetMode(physics, ref runner.Motion, CharacterMode.Limp)`
when another player carries a runner. Gravity and collisions still
apply, and Move ignores steering and jump presses. `Dormant` parks
a solid kinematic body. Switch to `Active` to resume control. Call
`Teleport` with the destination of the feet to reset velocity, support
and buffered jumps. The `Teleports` counter lets a view discard stale
interpolation. `Launch` assigns a world velocity without leaving a
jump available from the previous support.

Use a shared `KinematicPath` for a platform or sliding door. Each
`Waypoint` specifies a position, ticks to reach the next point and
an optional wait before departing. Choose `Once`, `Loop` or `PingPong`.
Return trips use the travel times of the outward legs. With
`smooth: true`, the platform accelerates and slows at each stop.
Sample the simulation tick to reverse time during a correction.

```csharp
physics.MoveTo(platform, route.Sample(frame.Tick), stepTime);
motor.Move(physics, ref runner.Motion, stick, jumpPressed, stepTime);
physics.Step(stepTime);
```

Set the target before moving riders on every tick, including stops.
`MoveTo` computes velocity for one step. The solver limits very fast
motion and approximates angular targets. Use `SetPose` for instant moves.

The door uses a `Hinge` between the landing and the door panel, with a
spring returning to the starting angle. Give pivots, axes and distance
anchors in world coordinates. Use `Slider` for an elevator, `Socket` for
a shoulder and `Distance` to hold two points apart. A spring frequency
above zero allows motion toward the reference pose or length. Angles are
radians. The maximum socket swing half angle is π/2. Store the returned
`Joint` for release or adjustment. `Drive` sets speed and maximum torque
on a hinge or speed and maximum force on a slider. `Travel` reports the
angle, translation or current distance. Connected bodies skip mutual
collisions. `IgnoreCollision` only suppresses that pair.

For a fall, remove the player's capsule and spawn
`Ragdoll.Spawn(frame, feet, velocity)`. Its eleven bodies start upright,
facing negative Z. Read poses as for any other body. Save the returned
entity references in the frame. `doll.SetVelocity(physics, linear, angular)`
gives each bone its velocity around the hips. Call `doll.Destroy(frame)` to remove
the whole assembly. The [articulation checks](../Tests/Physics/ConstraintChecks.cs)
compare a four-worker fall with a restored one-worker world.

## Authoring a level

Set both `UnifiedPhysics` and `UnifiedGodot` in the Godot host, or use
the `Unified.Physics.Godot` package there. Keep `Unified.Physics` in the
simulation. Run `LevelBaker.Bake(root)` once on a scene instance. Distribute
the bytes from `level.Encode()` to all clients and the server. They load
`StaticLevel.Decode(bytes)` and mix `level.ContentHash` into protocol
rules. This lets a changed marker or surface reject a recording before
play begins. Bake the geometry outside gameplay. The headless server
needs neither the authoring scene nor Godot.

Edit [Bumpers.tscn](../Examples/Playground/View/Bumpers.tscn), build the
host, then try the following from the repository root.

```powershell
$level = Join-Path $PWD ".out/bumpers.json"
godot --headless --audio-driver Dummy --path Examples/Playground -- --bake $level
godot --path Examples/Playground -- --level $level
```

In initialization, call `level.AddTo(frame)` after enabling physics. It
returns one entity per collider, in scene order. Loading validates the
geometry in a temporary world. Count that extra world when budgeting
concurrent loads. Positions and local vertices are bounded to ±32767 m.

- Use enabled CollisionShape3D children of stationary StaticBody3D nodes.
  The baker combines transforms, rejects mirrors and shear, and preserves
  collision layers, masks, simple friction and bounce. Give spheres and
  capsules uniform scale. Use boxes for walls and convex polygons of 4–44
  points for solid props. Cylinders become 16-sided hulls. Height maps
  and one-sided concave shapes become triangle meshes.
- Place Marker3D nodes at spawn points, goals or door pivots. A marker
  carries a root-relative path, rotation, position and optional kind.
  Set `unified_kind` in metadata or as an export, or use a script constant
  `UNIFIED_KIND`. Export bool, integer, float, Vector3, string and NodePath
  properties on a marker script. Alternatively prefix metadata names with
  `unified_`, as in the launcher's impulse. Read a value with
  `level.Marker("Launcher").Get<Vector3>("impulse")`. A NodePath links
  to another marker. Use `trigger.Get<MarkerLink>("door").Path` with
  `level.Marker(path)`. An empty path denotes no target.
- A Path3D child on a marker contributes its control points in level
  coordinates, in authored order. The baker ignores Bézier handles.
  Read `marker.Get<ImmutableArray<Vector3>>("Track")` for a child named
  Track. In the baked Playground course the Shuttle marker supplies
  the stops for the moving platform.
- Save one enabled NavigationRegion3D with its mesh baked in the scene.
  Vertices become fixed-point level coordinates before welding. Convex
  polygons are triangulated and validated for shared edges. Pass the
  resulting `level.Navigation` to `MeshRoutes`. Rebuild navigation when
  walkable geometry changes.

## Play and replay the stack

Build `dotnet build Examples/Playground`. Run the following in separate
terminals using the Godot 4.8 .NET console executable for `godot`.
Choose a new recording path each time.

```powershell
dotnet run --project Examples/Playground/Server -c Release -- serve .out/stack.uni
godot --path Examples/Playground -- --join 32718
godot --path Examples/Playground -- --join 32718 --bot
```

Both players share a launcher. Press Space to fire. Two presses in the
same tick launch once. The server stops after 600 verified ticks. Use
`--watch 32718` in place of `--join 32718` to spectate. Append `--gates`
to every command, including replay, to try the trigger course, or
`--course` for two runners. Append `--level $level` to every command to
add the authored bumpers. For a player-hosted match replace the server
and first client with `godot --path Examples/Playground -- --listen 32718`.
Append `--udp` to each live process to switch transport.

```powershell
dotnet run --project Examples/Playground/Server -c Release -- replay .out/stack.uni
godot --path Examples/Playground -- --replay (Resolve-Path .out/stack.uni).Path
```

[Networking](Networking.md) checks `StateHash.Match` on every finalized tick.
Keep the simulation assembly name and component type names the same on
every peer. The hash includes their identities. Keep game rules and inputs
integer-backed. The engine allows `BodyState` pose mirrors with finite float
fields and compares their exact bits. Use native point transforms for
gameplay and reserve visual interpolation for the view.

For physics, a late join or cold reconnect replays the server's verified
inputs in a temporary world and installs the result without publishing past
effects. Recovery time grows with match duration. Budget `RoomOptions.HistoryBytes`
for the entire match, including one digest per tick. Once this space is
exhausted, the room can keep playing but cannot recover a fresh physics
client. Use a recording for persistence. The table snapshot API rejects
frames with bodies.

## Building and distributing

Use the [local import or a packaged build](Authoring.md#developing-a-game-alongside-unified).
Source builds need CMake 3.24+, Ninja and a C17 compiler. On Windows use
Clang on PATH and the MSVC tools and Windows SDK. The first physics build
fetches the archive pinned by revision and SHA-256 in
[CMakeLists.txt](../Packages/Unified.Physics/Native/CMakeLists.txt). For an offline build, configure the
same build directory with a local checkout of that revision first.

```sh
cmake -S Packages/Unified.Physics/Native -B .out/Native/cmake/win-x64 -G Ninja -DCMAKE_BUILD_TYPE=Release -DUP_RID=win-x64 -DFETCHCONTENT_SOURCE_DIR_BOX3D=/path/to/box3d
```

Configuration checks the solver tree fingerprint even for cached downloads.
The package carries the
binary for the build machine's runtime identifier and the
[MIT notice](../Packages/Unified.Physics/Native/Box3D.LICENSE.txt). Ship that notice with the game.
A consumer of the binary package does not need the native compiler.
Use the same solver revision and build settings on every peer. The
[replay checks](../Tests/Check.ps1) compare each CI target with shared
digests for movement, contacts, joints, terrain and rollback. Recheck
each exported game on its target hardware. Check
[managed gameplay arithmetic](Frames.md#arithmetic-across-peers) separately from the solver.

## What survives rollback

A live world owns bodies, contacts, sensors, sleeping state, warm starts,
joints and the broad phase. Checkpoints retain serialized solver state.
The adapter preserves additional state needed by gameplay, including
joint generations, active pair owners and queued exits. Only the live
world needs workers. Fresh checkpoints are data until a world is requested.
Treat the format as private to the pinned solver revision and process.

Each save also records a [digest](../Packages/Unified.Physics/Native/digest.c)
of the live solver. This includes the pinned source fingerprint, queued
forces, contact caches, shape filters and geometry, ordering of solver sets,
sleeping islands, free lists, active pairs and pending exits. Reading a
checkpoint hash requires no extra solver. Exclude worker count, addresses,
local world IDs, spare storage and transient output buffers. Hash immutable
geometry by its content fingerprint. Review the field ranges and active
union members alongside the serializer on each solver upgrade.

Budget for the retained capacity of each checkpoint. The solver also
rebuilds internal arrays during restore, including the lists of bodies
and contacts in each island. A zero managed allocation count can hide
thousands of native allocations. Measure restores separately from ordinary
steps and check the whole correction before optimizing either.

The serializer uses private solver APIs, including the keyframe writer
in [terrain.c](../Packages/Unified.Physics/Native/terrain.c). Immutable terrain is reference counted
across checkpoints. Saves refer to existing geometry without hashing or
copying every triangle. Retest the serializer integration, ID lifetimes,
compiler parity, worker counts and ordered events on each solver update.
Maintaining that boundary costs less code here than translating and
maintaining the complete solver. Native packaging and platform verification
are the tradeoffs.

## Regression cases

Start with the [gate correction](../Tests/Physics/Program.cs). The other
checks cover [body and contact lifetimes](../Tests/Physics/BodyChecks.cs),
[grabs and releases](../Tests/Physics/JointChecks.cs) and
[queries and terrain replacement](../Tests/Physics/SpatialChecks.cs).
Include a matching uninterrupted run with each new rollback case.

[Network replay](../Tests/Physics/NetworkReplay.cs) drives two clients,
a late spectator and playback through two sensor crossings over TCP and
datagrams. Changing an
unapplied force must reject the first tick while every pose still matches.

[Mixed replay](../Tests/Physics/MixedReplay.cs) compares each verified tick
of a delayed four-worker game against an on-time one-worker game. Compare
the printed digest across builds of the same revision. It uses explicit
float bits, entity identities and ordered events. A match covers this
workload only. A compiler can replay its own results exactly and still
disagree with another build, so check both local replay and the digest.

### Pending exits across a save

Test a body overlapping a trigger. Repeat with two bodies in physical
contact. First observe one enter, then test both save boundaries.

| Sequence | Expected on the first step after restore |
|---|---|
| Save, predict destruction, step, restore and keep both bodies | No exit from the discarded prediction |
| Destroy a body, save before the next step, advance two steps and restore | Exactly one exit for the original pair |

A solver may queue exits between steps. Preserve pending events in order
and clear stale output buffers on restore. Check which entity owned each
shape even if a slot has since been reused. Compare ordered payloads with
an uninterrupted run. A matching pose and velocity checksum can miss both
errors. Test restoring in place separately from loading a fresh world.

**Destroy the visitor as well as testing trigger destruction.** An exit
may first be discovered on the next step from the previous overlap, even
when no exit was queued at save time. Reuse the visitor's slot immediately.
The exit must identify the old visitor and the enter must identify the new
one. Keep the old shape's owner and generation available through event
delivery and restore that mapping along with the solver state.

### Geometry and query ordering

Test a shared catalog of immutable meshes. Resolve the geometry once and
save its identity and scale per shape. Avoid hashing an unchanged terrain
mesh at every save. Keep geometry alive while a live world or checkpoint
can still reference it. Replace a mesh on an existing shape, restore an
older tick, then compare ground heights and contact events. Body motion
alone can remain unchanged across the swap.

For two colliders at exactly the same distance, reverse creation order
and verify the same gameplay target wins. A ray can keep the best hit by
distance, entity and collider key while visiting all ties. Returning the
first hit or clipping off equal hits can change the winner. Compare stable
asset IDs and logical results across worlds. Local catalog indices and
addresses may differ.

### Future interaction tests

A one-way platform may need to reject a contact before the solver responds.
Try a narrow filter for that use case before introducing general callbacks.
If views eventually need casts, query an index for the exact tick being
displayed. Test after destruction and slot reuse, while the verified view
is behind prediction, and after correcting that prediction.
