# Author a game in Godot

Start with [Minimal](../Examples/Minimal). Its [rules](../Examples/Minimal/Simulation/Game.cs)
are ordinary C#. The [scene](../Examples/Minimal/View/Main.tscn) holds two pilot
nodes, a camera and lights. Each pilot's [script](../Examples/Minimal/View/PilotView.cs)
exports a timeline and smoothing time. In the Inspector, drag each pilot onto
the root node's matching property. A missing reference fails at startup with
the names of the properties to fix.

Use [Beacon](../Examples/Beacon) when a game needs a separate executable.
Its [simulation project](../Examples/Beacon/Simulation/Beacon.Simulation.csproj)
references Unified. A [console server](../Examples/Beacon/Server/Program.cs)
and [Godot game](../Examples/Beacon/View/Main.cs) share those rules. The
server runs without Godot. Both clients read the same typed game state as
headless tests.

## Start a new game

With the .NET 11 SDK and Godot 4.8 .NET installed, run the following
from the Unified checkout. Use the Godot console executable for `godot`.

```sh
dotnet new install ./Examples/Minimal
dotnet new unified-game -n OpalRun -o ../OpalRun
dotnet build ../OpalRun -warnaserror
godot --headless --audio-driver Dummy --path ../OpalRun -- --check
```

Open the new `project.godot` in Godot to play. The template copies the
tested race, scene and checks. It renames the C# namespace, project,
solution and Godot assembly. Choose a valid C# name. Change the route
in `Simulation/Game.cs`, rebuild, and rerun the same headless check.

The default checkout path is `../godot-unified` from the generated game.
Pass `--checkout ../another-name` for another layout. For a standalone
game use `--packageVersion 0.1.0-local.1` after
[configuring the feed](#switching-without-editing-the-game).

## Developing a game alongside Unified

Use the pinned .NET 11 SDK and Godot 4.8 .NET. In a separate simulation
project one directory below a game checkout next to this repository, put
this inside `Project`.

```xml
<Import Project="../../godot-unified/Unified.props" />
```

For a Godot game in the game checkout root, add the host to the Godot
project. Omit the `ItemGroup` for a single project like Minimal.

```xml
<PropertyGroup>
  <UnifiedGodot>true</UnifiedGodot>
</PropertyGroup>
<Import Project="../godot-unified/Unified.props" />
<ItemGroup>
  <Compile Remove="Simulation/**/*.cs;Server/**/*.cs" />
  <ProjectReference Include="Simulation/MyGame.Simulation.csproj" />
</ItemGroup>
```

Keep a `.gdignore` in each nested .NET project so the editor skips that
project's build products. See [Beacon.csproj](../Examples/Beacon/Beacon.csproj).
For an optional solver, set `<UnifiedPhysics>true</UnifiedPhysics>` in
the simulation project before the import. To bake a 3D level, enable both
`UnifiedGodot` and `UnifiedPhysics` on the host. This adds the Godot level
adapter, while a dedicated server keeps its ordinary simulation reference.

The import supplies the runtime and a compiler analyzer. Enable the
[arithmetic checks](Arithmetic.md) in the simulation's `.editorconfig`.
Keep the section scoped to gameplay so ordinary Godot rendering math can
use floats. Adjust the glob to fit the location of your file.

```ini
[Simulation/**.cs]
dotnet_diagnostic.UNI002.severity = error
dotnet_diagnostic.UNI003.severity = error
```

### Switching without editing the game

Pack the projects you use with a shared version. Change the version for
each new build to avoid a stale NuGet cache. Add the output directory to
your NuGet sources.

```sh
dotnet pack Packages/Unified -c Release -o .out/feed -p:Version=0.1.0-local.1
dotnet pack Packages/Unified.Godot -c Release -o .out/feed -p:Version=0.1.0-local.1
dotnet pack Packages/Unified.Physics -c Release -o .out/feed -p:Version=0.1.0-local.1
dotnet pack Packages/Unified.Physics.Godot -c Release -o .out/feed -p:Version=0.1.0-local.1
```

Replace the unconditional import with a conditional import in each project.
Use `Unified.Godot` in the host (or `Unified.Physics.Godot` with level baking), `Unified` in a standalone simulation or
`Unified.Physics` in a simulation with the solver. Each package brings
in the runtime. Keep the corresponding local properties above the import.

```xml
<Import Project="$(UnifiedCheckout)/Unified.props" Condition="'$(UnifiedCheckout)' != ''" />
<ItemGroup Condition="'$(UnifiedCheckout)' == ''">
  <PackageReference Include="Unified.Godot" Version="[0.1.0-local.1]" />
</ItemGroup>
```

Set `UnifiedCheckout` to an absolute checkout directory in the environment
used by the game and IDE. Clear it to return to the package. For one build,
pass `-p:UnifiedCheckout=/path/to/godot-unified` to `dotnet build`.
Allow restore when switching. The runtime has no package dependencies.
The analyzer uses Roslyn privately. The host uses GodotSharp 4.8, the
same managed API as the games. No editor plugin or generation command is
required.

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

## Edit and share a match

Open [Beacon's scene](../Examples/Beacon/View/Main.tscn). Expand the
[Encounter resource](../Examples/Beacon/View/Standard.tres), edit the
spawn interval and use **Check match rules**. The output shows the
rules fingerprint to compare with the server. Save the resource. The
[script](../Examples/Beacon/View/Encounter.cs) freezes these properties
into [Rules](../Examples/Beacon/Simulation/Rules.cs) once at startup.
Editing the resource later leaves the running simulation unchanged.

On the scene root, **Play** selects local, listen, online, watch or replay.
The host can also take [command-line overrides](Networking.md). Set
**Wisp** to a [PackedScene](../Examples/Beacon/View/Wisp.tscn) with a
`MeshInstance3D` root to change how enemies look. Editing this scene has
no effect on simulation state.

To use Inspector values in a separate process, write the validated rules
to a new file. Use the Godot .NET console executable for `godot`.
Use a fresh filename for each export.

```powershell
dotnet build Examples/Beacon
$rules = Join-Path (Get-Location) 'encounter.json'
godot --headless --audio-driver Dummy --path Examples/Beacon -- --save-rules $rules
godot --headless --audio-driver Dummy --path Examples/Beacon -- --check --rules $rules
dotnet run --project Examples/Beacon/Server -c Release -- serve battle.uni --rules $rules
```

Pass `--rules $rules` to the players, spectators and replay readers too.
The file holds duration in ticks, spawn interval, integrity and seed.
The reader rejects malformed settings. A mismatched fingerprint prevents
a client or recording from silently running different rules.

Keep Inspector exports in handwritten C#. The
[presentation checks](../Examples/Minimal/Checks/CheckPresentation.cs)
save and reload a packed scene to catch properties that compile but
disappear from Godot serialization. For more examples, follow the
[crowd resource](../Examples/Horde/View/SwarmSettings.cs) and
[view lifecycle](Views.md). For colliders and shared level data, see
[physics](Physics.md).
