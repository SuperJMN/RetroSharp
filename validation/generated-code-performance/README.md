# Generated-code performance baseline

This directory owns the `GCP-0.1` actor characterization fixture and its
refreshable diagnostic report. It is validation input, not a sample or a
public benchmark API.

`fixture.retrosharp.json`, `src/main.rcs`, and `assets/` are a complete valid
two-target project. The validation materializer preserves that full program
and changes only the isolated discovery dimension, the capacity of its
`ActorSlots<Enemy, 2> enemies` pool and the objects of its `actors` layer:

- `wide-spawn-{3,8,16,24,32,48,64,96,128}` keeps pool capacity 2 and places
  `Crawler` objects at `x = 1000 + i * 200`, `y = 8`;
- `active-pool-{1,2,4,8}` gives the pool and object layer the same count and
  places objects at `x = 16 + i * 16`, `y = 8`.

Every logical iteration retains this order: `pool.SpawnLayer`, then for each
active slot its `Step()`, `Scene.AabbTiles` and `Scene.AabbHitTop` on its box
and its `Settle`, then `enemies.Draw`. The one-piece actor sprite means the
pool capacity is also the declared hardware-sprite and worst-case scanline
count; each report row records that declaration beside the target limit.

Each materialized project is compiled by `CliRunner` to a temporary ROM. Both
the Game Boy and NES tests live in `RetroSharp.FrameBudget.Tests` and read the
selected cartridge profile from the CLI's build report; the Game Boy test also
compiles the composed source directly through `GameBoyRomCompiler` and requires
byte equality with the CLI ROM. No synthetic ROM is checked in.

The observation protocol is 20 physical warm-up frames followed by 100
physical observation frames on `GameBoyTestCpu` or `NesTestCpu`. A logical tick
is the delta of the CPU's completed VBlank/frame waits. `longest-miss` is the
longest consecutive physical-frame run without a new completed wait.
`observation-cycles` is the modeled test-CPU cycle delta across only the 100
observed frames; it is not wall-clock time or a whole-program WCET claim. Game
Boy's normal reset baseline is 0 and NES's boot reset baseline is 1. Failure to
reach warm-up, reset-vector re-entry, or zero completed waits is an explicit
protocol failure and cannot become a performance row.

`baseline.tsv` contains exactly 26 data rows: the 13 fixtures for Game Boy and
then the same 13 for NES. Tests run every target matrix twice and require
matching observable cadence and safety results. Against the baseline, completed
logical waits may stay equal or improve and the longest miss may stay equal or
decrease. ROM hashes, byte sizes, selected profiles, CPU models, and exact
modeled cycle totals remain useful diagnostics in the report, but are not test
gates and do not require a refresh when behavior remains within budget.

The 2026-07-17 GCP-1.1 refresh records the expected ROM-byte changes from
constant-cost spawn columns. NES now sustains 100/100 through the 128-record
wide-spawn case. Game Boy sustains 100/100 through 64 records and 50/100 at 96
and 128 records; its remaining complete-layer activation scan is owned by
AF-5.10 / #244. Active-pool cadence is unchanged because GCP-1.1 does not alter
pool-phase traversal.

The later 2026-07-17 AF-5.10 / #244 refresh records the ROM-byte/hash changes
from camera-window spawn candidate indexes. The wide-spawn matrix now sustains
100/100 through the 128-record case on both Game Boy and NES. Active-pool rows
remain unchanged; their remaining eight-slot cadence work belongs to the
GCP-2.x actor-phase/struct-addressing path.

The TSV serializer always writes literal LF line endings so diagnostic reports
are independent of the host operating system.

GCP-2.3 deliberately refreshes the NES rows after bounding runtime
struct-array address materialization. Capacities 1, 2, and 4 retain 100/100;
capacity 8 improves from 50/100 with a one-frame longest miss to 100/100 with
no miss. The NES ROM container remains 40,976 bytes, while the active-pool
fixed payload is 3,132 bytes smaller at every recorded capacity. Game Boy rows
remain the independent target snapshot.

GCP-3.2 deliberately refreshes the Game Boy rows after bounding screen-space
camera AABB collision checks on small maps with compile-time row facts. The
canonical active-pool map has an empty row and a fully solid row for the
requested flags, so the screen-space camera queries can skip flag-table column probes when the row
alone determines the result (#4133 removed the screen queries and this
shortcut). The Game Boy `active-pool-8` row improves from
77/100 with a one-frame longest miss to 100/100 with no miss; the wide-spawn
128 row remains 100/100. NES rows remain the independent target snapshot from
GCP-2.3.

The 2026-07-30 #470 refresh records the NES ROM-byte and modeled cycle-phase
changes from amortized packed-column preparation and fixed-bank helper dedup.
All 13 NES rows retain 100/100 logical waits with no missed physical frame, the
40,976-byte ROM container, and the same declared hardware limits.

## GCP-0.1 on ActorSlots

#1472 rewrote the fixture on `ActorSlots` before V1 was removed (#1438). The
three V1 `Enemies.Def` kinds became the cases of `union Enemy(Crawler, Bat,
Drake)`, so each slot still dispatches on its kind: the `Crawler` walks right,
the `Bat` flies down and the `Drake` paces with a turn every 24 steps, one
pixel a step, as the V1 `Walker`, `Flyer` and `Patrol` behaviors did. The V1
`TouchTiles(0, 1)` and `LandOnTiles(4, 12, 1)` became `Scene.AabbTiles` on the
8 x 8 box and `Scene.AabbHitTop` over the 12 lines from 4 above it, and the
pool draws itself with `enemies.Draw`. The layer still holds only `Crawler`
objects. `pool.SpawnLayer` on `ActorSlots` scans only from the first spawn of
the camera window's 256 px page up to the first one past its right edge, so the
`wide-spawn-*` rows, whose spawns lie at x 1000 and beyond while the camera
stays at 0, all exercise the same discovery work whatever their spawn count,
unlike V1, whose cost grew with it. The cadence gates are unaffected. The new snapshot keeps every row at 100/100 logical waits with no
missed physical frame on both targets, the 32,768-byte Game Boy and
40,976-byte NES ROM containers, and the same declared hardware limits; only
ROM hashes and modeled cycle totals changed.
