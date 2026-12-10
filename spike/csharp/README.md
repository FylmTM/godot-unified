# C# spike: horde's sim on .NET 11

A throwaway measurement, never merged: what a C# `unified` would cost at run time. It ports the parts of the core
the horde example runs every tick (the sim loop, its ring of saves, the checksum, tables, the grid, keyed rolls,
timers, players, inputs, events) and the horde sim itself, idiomatically. Then it runs horde's standard benchmark
row the way `uni bench horde` does.

## Numbers: fixed point, and an f32 control

The numbers are **Q48.16 fixed point in a `long` struct (`FP`)**: integer arithmetic is the same on every OS, CPU
and code generator, so the sim is deterministic across platforms by construction. C# gives no guarantee about
float code generation: the JIT and NativeAOT may contract, reorder or vectorise differently per target.

Building with `-p:Numbers=F32` swaps in the **f32 control**: the same `FP` API over `float`, computing what
`dmath` computes operation for operation. It is not a cross-platform design. It is there for two things:

- **Proving the port.** The f32 State block is byte for byte the Odin one (404428 bytes, the same fields, order
  and padding), so a scripted play run's per-tick checksums can be compared with the Odin binary's. They are
  identical: 40000 ticks at seed 1 with 4 players, and 20000 at seed 7 with 2, under the JIT and NativeAOT. The
  C# horde computes exactly what the Odin horde does.
- **Separating the costs.** f32 against Odin is C#'s own cost on the same arithmetic. Fixed against f32 is the
  cost of fixed point.

The fixed-point math, in `Unified/Numerics/FPMath.Fixed.cs`:

- `ISqrt` is exact: a hardware double-sqrt estimate settled on ⌊√n⌋ by integer correction. The result never
  depends on how a platform rounds the estimate.
- `Normalize` and `ClampLength` take the length from the raw Q32 squares, at extra precision when the square has
  room, then do one 64-bit division. A short vector normalises as precisely as a long one.
- `SinCos` evaluates dmath's minimax polynomials in Q30. It is within 2e-5 and exact at every eighth of a turn.

The fixed variant is not bit-compatible with Odin. Its play run is pinned by its own golden checksum, and its
math by a sweep hash (`Unified.Tests`). Those pinned values are what a run on another platform would check.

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
- **Hot loops** use spans and refs into the inline buffers. They allocate nothing per tick once the event list
  has grown. Bounds checks stay on, as they do in the Odin release build.

## Running it

.NET SDK 11 (`global.json`). From `spike/csharp/`:

```
dotnet test --project Unified.Tests -c Release                      # fixed point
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

`--rounds N` repeats the whole bench in one process: the first round is a session's first seconds, the last is
the steady state.

## Results

The results are in the PR that carries this spike: they are a measurement of one machine on one day, not a fact
about the code.
