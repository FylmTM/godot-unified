# C# spike: horde's sim on .NET 11

A throwaway measurement, never merged: what a C# `unified` would cost at run time. It ports the parts of the core
the horde example runs every tick (the sim loop, its ring of saves, the checksum, tables, the grid, keyed rolls,
timers, players, inputs, events) and the horde sim itself, idiomatically. Then it runs horde's standard benchmark
row the way `uni bench horde` does.

## Numbers: fixed point, and an f32 control

`-p:Numbers=` picks the sim's number type. All three share one `FP` API, so the sim code is the same.

- **`FP` (the default): Q48.16 fixed point in a `long`.** Integer arithmetic gives the same bits on every OS, CPU
  and code generator, so determinism holds by construction.
- **`Fixed32`: the same arithmetic stored in an `int` (Q16.16).** Every operation still widens to `long`, so the
  values are the same as `FP`'s wherever they fit in ±32768. The state block is the f32 size. A value outside that
  range wraps when stored, and a Debug build asserts it. `FP` and `Fixed32` differ only in storage: one byte
  layout against another.
- **`F32`: the f32 control.** The same API over `float`, computing what `dmath` computes, operation for operation.
  Its State block is byte for byte the Odin one: the same fields, order and padding.

The f32 control is there for two things.

**It proves the port.** A scripted play run's per-tick checksums can be compared with the Odin binary's, and they
are identical:
- 40000 ticks at seed 1 with 4 players, and 20000 at seed 7 with 2;
- the bench's own scenario (`bench_prepare`, the held population, the boosted heroes): Odin's bench ends on the
  checksum the C# bench prints;
- under the JIT, NativeAOT, and NativeAOT for the host's instruction set.

So the C# horde does exactly the Odin horde's work, and a timing difference is code generation and runtime.

**It separates the costs.** f32 against Odin is C#'s own cost on the same arithmetic; fixed against f32 is the cost
of fixed point.

Is f32 itself deterministic across platforms in C#?
- The C# spec permits floats to be computed at higher precision.
- In practice, RyuJIT (JIT and NativeAOT) on x64 and arm64 emits scalar SSE/NEON operations one for one. It does
  not contract `a * b + c` into an FMA unless the code calls `FusedMultiplyAdd`.
- So C# f32 is in practice as reproducible as Odin's f32, which relies on the same property of its compiler.

Fixed point buys a guarantee rather than an observation. This spike measures what that guarantee costs; whether it
is needed is a separate decision. An arm64 run of the f32 trace would be the evidence for it.

The fixed-point math, in `Unified/Numerics/FPMath.Fixed.cs` and `FP.Fixed.cs`:

- **Products round to nearest.** So do `Normalize`'s and `ClampLength`'s scalings: a vector and its mirror image
  scale to mirror images, with no drift toward −x. Quotients truncate toward zero.
- **`ISqrt` is exact for every `ulong`.** A hardware double-sqrt estimate is settled on ⌊√n⌋ by integer
  correction, so the result never depends on how a platform rounds the estimate.
- **`Normalize` and `ClampLength`** take the length from the raw Q32 squares, at extra precision when the square
  has room, then do one 64-bit division. A short vector normalises as precisely as a long one.
- **`SinCos`** evaluates dmath's minimax polynomials in Q30. It is within 2e-5 and exact at every eighth of a turn.
- **Constants** are compile-time where they can be, and `FromDouble` is plain arithmetic. NativeAOT can then
  preinitialise the tuning classes, so a hot loop reads a constant with no class-initialisation check.

Neither fixed variant is bit-compatible with Odin. Each is pinned by its own golden play-run checksum, and the math
by a sweep hash (`Unified.Tests`). JIT and NativeAOT produce identical traces. Those pinned values are what a run on
another platform would check.

## How it maps the Odin design

- **State block.** It is one unmanaged struct with explicit pad fields. The tables are fixed-capacity
  `[InlineArray]` buffers, so a save is a struct copy and the checksum is XXH3-64 over the tick and the block's
  bytes. `LayoutTests` checks that no type in the block has implicit padding. Fixed point's 8-byte `FP` needs a
  few extra pads (`#if !NUMBERS_F32`), so the two variants' blocks differ in size.
- **Generics.** The game is a `readonly struct` implementing static-abstract interfaces. `Sim<TGame, …>` is
  specialised per game and its calls inline, which is the C# way to get Odin's compile-time polymorphism. C# has
  no associated types, so each generic name carries every type parameter. `global using` aliases hide that
  inside the game, but each assembly needs its own.
- **The tick.** The tick is a `ref struct` holding a `ref` to the state, the input view and the event list. The
  systems are static methods taking `ref Tick`.
- **Hot loops** use spans and refs into the inline buffers. Bounds checks stay on, as they do in the Odin release
  build. `Grid.Near` and `Grid.Box` hand back a run of ids per row, as `grid_near` does, so the inner loop is a
  plain span walk.
- **NativeAOT inlining.** The calls on the steering path are marked for inlining, because NativeAOT has no runtime
  profile to decide by. `-p:AotDisasm=Steer` on a publish prints its code: nothing in it calls out but the throw
  helpers.

## What the bench does differently from Odin's

These differences are measured or bounded, and none moves a headline number by more than noise.

- **The snapshot rows are not ported.** Odin's bench encodes, compresses and decompresses a snapshot inside its
  timed loop every 16th tick, between the forward checksum and the rollback. That runs over about 400 KB, so on
  those ticks Odin's restore and re-sim start with colder caches than C#'s. This favours C# on 1 tick in 16.
- **Odin's step does a little more.** Its release build keeps its asserts (the grid's, the inputs'), and its step
  checks and decodes the inputs. Together that is well under a microsecond a step.
- **The checksum is streamed** (`XxHash3.Append`) and hashes the same bytes as Odin's. Odin copies the block into a
  buffer first, because its streaming XXH3 is unreliable for some lengths.
- **Instruction sets.** Odin's release build and NativeAOT both target x86-64-v2 by default. The JIT targets the
  host CPU (AVX2 here), which widens the hash and the copies. The `IlcInstructionSet=native` rows show NativeAOT
  with the host's instruction set.
- **Event lists grow** to the most a tick emits, then stay that size, as Odin's do. The timed loop allocates a few
  tens of KB once, and collects nothing.
- **The bench stats are Odin's:** the mean and nearest-rank p99 over the timed ticks. The workload is not
  stationary, because the held population packs tighter as it chases the heroes. So the mean is over a ramp, and a
  single run's p99 is mostly the last ticks plus the OS. The comparison is the median of the means over
  interleaved, pinned runs.

## Running it

.NET SDK 11 (`global.json`). From `spike/csharp/`:

```
dotnet test --project Unified.Tests -c Release                      # Q48.16 fixed point
dotnet test --project Unified.Tests -c Release -p:Numbers=Fixed32   # Q16.16 storage
dotnet test --project Unified.Tests -c Release -p:Numbers=F32       # the f32 control
dotnet run --project Horde.Bench -c Release -- bench --rounds 3     # JIT
dotnet publish Horde.Bench -c Release -r win-x64 -p:PublishAot=true # NativeAOT, then:
.out/FP/publish/Horde.Bench/release_win-x64/Horde.Bench.exe bench
.out/F32/bin/Horde.Bench/release/Horde.Bench.dll trace --ticks 40000 --compare <odin trace>
```

`Horde.Bench help` lists the modes and options. The Odin trace to compare with comes from
`.out/release/horde.exe sim --ticks 40000 --seed 1 --players 4 --trace <file>` (after `./uni build horde`).

The bench does what Odin's `src/headless/modes/bench.odin` does:

- Per tick, a step, a save and a checksum.
- Then a rollback to 14 ticks back and a re-sim to now, compared with the forward checksums.
- Then the same rollback again with every re-simmed tick saved: the deep checksum.
- 78 warm-up ticks are untimed, followed by a second pass for the zone times.
- The snapshot rows (encode, compress) are not ported.

`--rounds N` repeats the whole bench in one process. Only the first round's untimed steps are a cold start. Its
timed means already match later rounds', because the JIT reaches tier 1 within the warm-up.

## Results

The results are in the PR that carries this spike: they are a measurement of one machine on one day, not a fact
about the code.
