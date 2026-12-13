# Authoring and views

## Working direction

Use C# across gameplay, presentation and tests. Keep simulation independent
of the host so a gameplay test can run without opening Godot. Integrate the
authoring and presentation layers closely with Godot's scenes, resources,
inspector and ordinary nodes. Keep library source separate from game source.

Declare gameplay types in ordinary C#. Use automatic source generation for
infrastructure when it eliminates meaningful boilerplate. Generated files
stay out of version control. Avoid a separate declaration language, manual
generation commands and a collection of required configuration files.
Use compiler diagnostics or analyzers for mistakes that can be detected early.

Evaluate integration through a small game that depends on the library.
Try binding a scene node to a typed view, editing an asset in the inspector
and starting a headless test of the same feature. Check what the author
must configure, how a renamed node fails and how long a small edit takes
to compile. Compare any proposed generator with ordinary Godot C# code.

Keep inspector exports in handwritten C# for now.
In a build test, a property generated from a game type compiled but was
missing from Godot's property and serialization metadata. Check that the
editor can save and reload an exported value before relying on it.

## Developing a game alongside Unified

During development, import [Unified.props](../Unified.props) in each
project that declares filters. For a simulation project one directory
below a game checkout next to this repository, put this inside `Project`.

```xml
<Import Project="../../godot-unified/Unified.props" />
```

The import supplies a runtime project reference and a compiler analyzer
reference. Build the game normally to pick up changes to either. A project
reference to the runtime alone does not run generators in the game.
For a different checkout layout, use an MSBuild property for the directory
and set it locally. Keep machine-specific paths out of the game.

To try a pinned build, run `dotnet pack Packages/Unified -c Release -o .out/feed`
and use that local feed with a single `Unified` package reference in
place of the import. Give each new package a distinct version to avoid
the NuGet cache. The package carries the generator under `analyzers/dotnet/cs`.

For optional [physics](Physics.md), set the property before the import.

```xml
<PropertyGroup>
  <UnifiedPhysics>true</UnifiedPhysics>
</PropertyGroup>
<Import Project="../../godot-unified/Unified.props" />
```

For a packaged game, pack both projects with the same version and reference
only `Unified.Physics`. It brings in the runtime and filter generator.

```sh
dotnet pack Packages/Unified -c Release -o .out/feed -p:Version=0.1.0-local.1
dotnet pack Packages/Unified.Physics -c Release -o .out/feed -p:Version=0.1.0-local.1
```

### Switching without editing the game

When both modes are useful, configure the package feed once. Use a conditional
import in the simulation project in place of the unconditional import above.
Pin the package version available in that feed.

```xml
<PropertyGroup>
  <UnifiedPhysics>true</UnifiedPhysics>
</PropertyGroup>
<Import Project="$(UnifiedCheckout)/Unified.props" Condition="'$(UnifiedCheckout)' != ''" />
<ItemGroup Condition="'$(UnifiedCheckout)' == ''">
  <PackageReference Include="Unified.Physics" Version="[0.1.0-local.1]" />
</ItemGroup>
```

Set `UnifiedCheckout` to an absolute checkout directory in the environment
used by the game and IDE. Clear it to return to the package. For one build,
pass `-p:UnifiedCheckout=/path/to/godot-unified` to `dotnet build`.
Allow restore when switching. A Godot host referencing that simulation
project needs no additional import unless it declares filters of its own.

### Build dependencies

The runtime targets .NET 11 with no package dependencies. The generator
targets .NET Standard 2.0 and uses Microsoft's MIT-licensed Roslyn C#
package privately. Pinning the compiler API keeps the generator compatible
with compiler hosts without depending on the SDK installation layout. Its compiler
and support packages are build inputs and stay out of the game's output.

### Export checks

Keep a [solution](../Examples/Minimal/Minimal.slnx) next to the Godot
project with the same base name as its C# assembly. Godot 4.8 uses it to
find the managed project during export. A direct `dotnet build` can pass
without it. The exporter can even write an executable and return zero
after a managed build error.

When building a solution, include locally referenced projects in it.
Otherwise MSBuild can silently build dependencies in Debug during an
`ExportRelease` build. If the checkout is optional, build the host
`.csproj` directly for performance tests and check the dependency paths.

Use the matching .NET export templates and a preset for the target.
Check the export log for errors, then run the exported game with
`--headless --audio-driver Dummy -- --check` and check its success message.
For a physics game, also verify the native library and license in the
exported files.

## Assets and levels

Typed assets hold configuration shared across frames. Gameplay refers to an
asset by identity. Its contents must remain stable during play and agree
across participants. Mutable per-instance values belong in the frame.

For a single configuration asset, start with the
[crowd settings](../Examples/Horde/View/SwarmSettings.cs). Godot edits a
Resource. At startup, `Freeze()` validates it and returns a small immutable
record struct. Gameplay captures that value, so a later edit to the
Resource cannot change replay. A shared asset registry remains open.

An author should be able to place a pressure plate and a door in a scene,
edit the required player count, link the door, then run a headless test of
the same interaction. If converting the scene to simulation data requires
baking, make that step automatic and ensure stale data is detectable.

Open questions include how to identify assets, express polymorphic behavior,
turn scene references into simulation references and validate content.

## Presentation

Use ordinary Godot nodes for entity views and UI. A view reads the frame
appropriate to the effect. The intended boundary prevents presentation code
from mutating gameplay state. UI actions enter the simulation through inputs
or commands.

The host currently places the nodes. The agreed first version of the
library's entity views gives each view two independent choices.

- **Timeline.** Read the target pose from `Predicted` for responsive local
  movement or `Verified` to avoid displaying guesses about a remote player.
  Verified movement starts later. Check interactions across timelines. A
  predicted projectile can appear to hit a remote player before the player
  reaches the impact point on screen.
- **Smoothing.** Use exponential decay by default or apply the target
  directly. Each render update, blend the displayed position and rotation
  toward the target with weight `1 - exp(-renderDelta / smoothTime)`.
  Default to one simulation tick for `smoothTime` and allow a per-view
  override. Snap on spawn, teleport or change of identity. Drive locomotion
  from simulation movement so a settling view cannot keep running in place.

These choices need only the displayed pose and the current target. They
leave input prediction and rollback unchanged. Defer partial prediction
and snapshot interpolation until a game needs transform history.

Use individual nodes for a few animated actors. For a crowd of identical
objects, the [2D example](../Examples/Horde/View/Display.cs) builds transforms
in a reusable array and submits them to a MultiMesh once per update.

Distinguish persistent state from one-shot effects. A door's pose follows
its current state. Its sound can wait for confirmation or play immediately
if the view handles a [retraction](Frames.md#events).
