# Working on Unified

Start with [Docs](Docs/README.md). This is a fresh C# design. The developer is
the architect and the primary user of the toolkit.

## Design together

- Discuss one consequential decision at a time in chat. Explain the tradeoffs
  with a gameplay example, recommend an option and ask before settling it.
  Clarify ambiguous intent early. Show what changed with before and after
  examples when useful. Test practical alternatives before recommending
  one and distinguish measurements from theory.
- Keep design in `Docs/`. Update the relevant page as decisions are made.
  Distinguish agreements, proposals and open questions. Replace superseded
  guidance in place. Git keeps the history.
- Design the experience of writing and testing a feature first. Prefer one
  obvious way to do it, ordinary C# and execution order visible in source.
  Most gameplay will be written by agents. Make mistakes easy to diagnose.
- Start games with a typed match, game-owned state and tables. Use entity
  components for varying membership or physics. Give each scene one host.
  Views read frames. Keep prediction separate from presentation smoothing.
- Design and implement v2 from scratch. Consult older checkouts only to
  understand prior behavior, costs and mistakes. Verify claims independently.
- Before recommending a design, trace relevant behavior through the reference
  implementation, official samples, real games and v1 consumers. Use the local
  index in `.out/References.md` when available. Explain in chat what the
  examples establish, what remains an inference and why we would follow or
  depart from them. Test assumptions that affect the decision.
- Keep external comparisons and research notes local. In tracked files and
  commit messages, explain decisions through Unified's own gameplay examples,
  tradeoffs and tests.

## C# style

Keep examples and test games readable as gameplay code. Name tuning values.
Bind components to locals at the start of the scope that uses them. Use
`ref var score = ref frame.Edit<Score>(winner);` for in-place changes.

Use a soft limit of 140 characters. For multiline parameter and argument
lists, break after `(`, put one item per line and start the closing `)`
at the indentation of the opening line. Use `) {` for a method body and
`);` for a standalone call. Apply this to constructors too. Write these
breaks by hand because `dotnet format` preserves existing wrapping.

## Work on the rewrite

- Work directly on `v2`. Commit and push coherent changes there as we go.
  Keep the work on this branch without opening pull requests or merging.
  End commits with a co-author trailer.
- Leave `main` and `spike/csharp-horde` intact. The nearby
  `../godot-unified-main` checkout is for reference. Use Git to inspect the spike.
- Keep generated files, local settings and experiments out of commits. Use
  `.out/` for scratch work. Preserve other worktrees and local files.
- Use the built-in .NET formatter for C#. Keep iteration fast. Measure
  compilation time when adding build steps, analyzers or generators.
  Add a dependency only for a demonstrated need. Review its alternatives,
  license, maintenance, transitive costs and impact on game builds first.
- Test observable behavior and failure cases. Include replay and correction
  when a change can affect simulation results or presentation events.
  For simulation math, compare identical inputs across builds or CPU
  feature sets. [Local replay alone can miss differences](Docs/Frames.md#arithmetic-across-peers).
  Keep documentation and tooling small enough to maintain alongside code.
- Run relevant checks before committing. Keep benchmarks short and report the
  workload, environment and limits of the evidence.
- Never take over the developer's screen or keyboard. Keep checks headless.
  If a game window is needed, start it muted on the leftmost display without
  focus. Open the editor only on request.

## Checks

- From PowerShell 7.2+ run `./Tests/Check.ps1`. It compares the output of
  separate Release processes with hardware intrinsics on and off. Add
  `-Godot <console-path>` for Godot and short TCP and UDP room tests,
  `-Physics` for the native solver and Playground, and `-Bench` for timings.
- Use the pinned .NET 11 SDK. Run `dotnet build -c Release -warnaserror`,
  `dotnet run --project Tests/Toy -c Release --no-build` and
  `dotnet format Unified.slnx --no-restore --verify-no-changes`.
  Toy is a headless executable. A failed check exits with an error.
- Run `dotnet run --project Tests/Benchmarks -c Release --no-build` for the
  short table, component, navigation, session and room workloads. Only this executable disables JIT tiering.
  It prints median and p95 batch averages and current-thread managed
  allocations per operation and across timed batches. Eight-tick corrections
  time reconciliation alone. Event workloads include input, prediction and
  delivery. Check normal game builds too.
- Use Godot 4.8 stable .NET for host checks. Use `--headless --audio-driver Dummy`.
  Build `dotnet build Examples/Minimal -warnaserror` and run the Godot console
  executable with `--headless --audio-driver Dummy --path Examples/Minimal -- --check`.
  The same commands work with `Examples/Deckbuilder`, `Examples/Beacon` and `Examples/Horde`.
  Horde accepts `-- --bench` for early and warmed simulation timings after
  its checks. Use an ExportRelease build to measure shipping behavior.
  Check both local and packaged consumption when changing project wiring.
- Keep the optional solver out of the default solution build. After a
  physics or frame lifecycle change, run
  `dotnet run --project Tests/Physics -c Release`. Append `-- --bench`
  for stack, terrain and worker comparisons. See [physics](Docs/Physics.md)
  for prerequisites. Build and check `Examples/Playground` and
  `Examples/Survivor` like Minimal. Survivor accepts `-- --bench`.
  Run `dotnet format <project.csproj> --no-restore --verify-no-changes`
  on each changed C# project outside the solution.
