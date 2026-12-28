# Four-slot fixed-collection canary

Sample Layer: `target-acceptance`

This stable portable canary proves custom four-slot gameplay without coupling
the test to the Frost Arena benchmark. The game keeps four `FixedSlot`
actors in an `ActorSlots<FixedSlot, 4>` pool and places them itself, with no
Tiled spawn. It uses `countof(enemies.slots)` for every bounded loop and passes
runtime-selected elements to ordinary `ref` helpers. `AdvanceSlot` updates the
selected actor and `Contacts` reads its contact count in a sum. The pool's `Draw` draws
them; `FixedSlot` is a `struct` that satisfies `IActor` with receiver helpers.

Each slot has its own world position, state, presentation tick, and facing.
The pairwise phase compares all ordered, non-self pairs in ascending index
order. Slots with the same authored contact group transition independently;
the accepted four-slot scene therefore executes exactly twelve directed
comparisons while publishing four visible 8x8 actors. Every slot turns round on
each step, and its marker is drawn mirrored while it faces left; `slot.png` is
symmetric, so the mirror does not change the picture. Four sprites are within
every target's total and per-scanline sprite budgets.

Until #1440 the sample published the slots through a V1 `Actors.Pool` with
`Place`, which mirrored them the same way.

The shared `slot.png` asset is deliberately outside this sample and outside
Frost Arena and runner-owned assets. It has one 8x8 frame shared by every
cartridge target.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out four-slot.gb four-slot.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out four-slot.nes four-slot.rcs
```

Build the Master System ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out four-slot.sms four-slot.rcs
```
