# Physics

[Unified.Physics](../Packages/Unified.Physics) is optional. The game calls C# methods
on a frame. A small [C adapter](../Packages/Unified.Physics/Native) runs a pinned Box3D solver. Games
without physics need only Unified. The core build skips the native toolchain,
download, shared library and solver initialization.

## Writing gameplay

See the [gate race](../Tests/Physics/Gates.cs) and
[physics playground](../Examples/Playground/Simulation/Simulation.cs). Enable physics once
in initialization. Each entity can own one body with a sphere, box, vertical
capsule or static triangle mesh. Positions and velocities use System.Numerics.
Box dimensions are half extents. A capsule's half length excludes both caps.

```csharp
var physics = frame.EnablePhysics(new Vector3(0, -9.81f, 0));
var crate = frame.Create();
physics.Add(crate, Body.Box(new Vector3(0, 3, 0), new Vector3(0.5f)));
frame.Add(crate, physics.Read(crate));
```

In the update, apply movement or forces, call `frame.Physics().Step()` once
and process `physics.Events`. The default is 1/60 s with four substeps. Use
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
- `Weld(a, b)` preserves the current relative pose. Store the returned joint
  in a component. `Release(joint)` removes it immediately and destroying
  either body invalidates it. A replacement grab affects the next step.
- `Raycast` takes an origin and a translation. `SphereCast` sweeps a sphere
  for interactions with width. Both ignore initial overlaps. Exact distance
  ties favor the smaller entity index. `TryOverlapSphere` reports entities in index order.
  An undersized span gets no partial results. Retry with the required count.
  Queries see the current world, including changes since the last step.
- Get `frame.Physics()` in each update. A saved world handle expires when
  the callback returns. Mirror poses into components after stepping so views
  can read either session frame. Session views expose no spatial queries.

For a top-down game on a flat plane, use zero gravity and try
`Body.Sphere(position, radius) with { Locks = MotionLocks.LinearY }`.
There is no need to maintain a floor contact for every actor. Dynamic
bodies still collide with each other and with walls. Add angular locks
for an upright character. Keep a real floor for slopes, jumps and falling.
Reducing substeps can change contact timing and grazing hits. Treat that
as a rule change when comparing performance.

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

The build verifies the local source fingerprint. The package carries the
binary for the build machine's runtime identifier and the
[MIT notice](../Packages/Unified.Physics/Native/Box3D.LICENSE.txt). Ship that notice with the game.
A consumer of the binary package does not need the native compiler.
Windows x64 is the tested target. Distribute the same solver build to all
participants. Other CPUs, platforms, compiler settings and exported games
need their own replay checks. Check [managed gameplay arithmetic](Frames.md#arithmetic-across-peers)
separately from the solver.

## What survives rollback

A live world owns bodies, contacts, sensors, sleeping state, warm starts,
joints and the broad phase. Checkpoints retain serialized solver state.
The adapter preserves additional state needed by gameplay, including
joint generations, active pair owners and queued exits. Only the live
world needs workers. Fresh checkpoints are data until a world is requested.
Treat the format as private to the pinned solver revision and process.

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
