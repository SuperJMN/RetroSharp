# emberwick-regions benchmark

A frozen multi-region adventure, taken on 2026-12-10 (#4574,
roadmap #4565): its manifest, `src/main.rcs`, 9 interconnected maps (`World`,
`Grove`, `Entry`, `WestHall`, `Vault`, `Crypt`, `Hall`, `Chasm`, `Lair`),
26 distinct per-scene 16×16 enemy sprite sheets, 32×32 boss, 76-frame single
shared `hero.aseprite` across all the targets, tilesets and audio. It builds
with the repository's `RetroSharp.Portable2D`, which is part of what it
measures. It changes only by migration; see [../README.md](../README.md).

The earlier `benchmarks/emberwick` copy stays untouched to keep guarding the
single-overworld diagonal-scroll baseline; `emberwick-regions` adds coverage
for multi-region scale: per-scene sprite and palette loading at `Scene.Activate`
across 9 scenes and 26 distinct regional enemy sprite assets, per-actor paged
`Hero` residency on Game Boy, NES, Master System and Game Gear (NES MMC3 R0, Game Boy double-buffered
VBlank, Master System and Game Gear double-buffered VBlank), NES switchable R6
shared user bodies, packed per-scene world tables, and 4 simultaneous enemy
types plus 3+ active shots in `Hall`.

`script.json` collects the Wand in `World`, a Small Key in `WestHall`, and the
Power Glove in `Vault` during its 1,672 warm-up steps, then measures 960 steps
crossing three scenes with distinct enemy sets (`Vault`, `Entry`, `Hall`):
lifting, carrying and throwing pots with the Power Glove, fighting regional
enemies, opening the bag to switch between Potion and Wand, taking a hit and
healing, entering the busiest room (`Hall`, with 4 simultaneous enemy types and
3+ shots alongside the HUD), and exercising every hero animation clip (Walk,
Shield Idle, Push, Sword Slash, Charge and Spin Attack, Wand Cast, Lift/Pull,
Carry and Throw, Dash Hop, Hurt Recoil, and Celebrate).

## What it is held to

Roadmap #4565 requires at least 57 steps in any 60 displayed frames on every
target, 0 resets and 0 unsafe video writes, so `benchmarks/manifest.json` gives
this copy `minimumStepsIn60Frames` of 57 on `gb`, `nes`, `sms`, `gg` and `md`.

| | Game Boy | NES | Master System | Game Gear |
| --- | --- | --- | --- | --- |
| Fewest steps in 60 displayed frames | 59 | 60 | 59 | 59 |
| Minimum in the manifest | 57 | 57 | 57 | 57 |
| Mean step, of one frame | 36,513 of 70,224 | 17,114 of 29,781 | 37,365 of 59,736 | 34,347 of 59,736 |

The baseline's costs, the resets and the unsafe video writes are held as for
every copy.

Bypassing jump chains in the NES linker (#162) lowered the mean and peak.
The previous NES limits of 17,114.4 CPU cycles on average and 27,299 at
the peak were already sufficient.

Direct word comparisons on NES (#163) reduced the mean and peak.
The previous limits of 16,586.1 CPU cycles on average and 25,141 at the
peak were already sufficient.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 16,458.7 CPU cycles on average and 24,874 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 36,513.2 | 81,952 |
| GG | 34,346.6 | 62,816 |
| NES | 16,223.8 | 24,611 |
| SMS | 37,365 | 64,575 |
