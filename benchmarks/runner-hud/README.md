# runner-hud benchmark

This platformer freezes the 2026-11-17 HUD workload (#3393). It includes
the `PilotPlatformer` library under `lib/pilot`.
It builds with the repository's `RetroSharp.Portable2D` and
`sdk/RetroSharp.Kinematics`. See [the benchmark rules](../README.md).

It is the copy whose HUD is printed under a camera that follows the player on
both axes: Pilot collects the coins of `stage1.tmx`, and `Hud.Print` shows their
count, `COINS 000`, on the screen's last row whenever it changes. The HUD is the
window on the Game Boy and Mega Drive, an MMC3 scanline split on the NES and sprites on the
Master System and the Game Gear, while the camera streams columns and scrolls
vertically. `benchmarks/runner`, without coins or a HUD, stays: the perception
tests read it by name.

`script.json` is `benchmarks/runner`'s: it waits 60 steps for the game to start,
then runs right with B held for 240 steps, jumping every 32 steps, and runs back
left for 120 steps. The jumps take the coins over the stage's first block
stairs, so the count prints in the measured steps. The first 120 steps are
warm-up; the next 300 are measured.

#4505 lowered the Game Boy baseline by placing the scoped locals, which the generated
code reads and writes most, in high RAM first, where a read or a write costs 12 T-cycles
instead of 16. The previous level was already sufficient for the game: a mean of
49,486.9 and a heaviest step of 66,848 T-cycles (now 47,664 and 63,980). A change
that loses the saving back may raise the baseline up to that level, as an explicit
decision it states.

Bypassing jump chains in the NES linker (#162) lowered the peak.
The previous NES limits of 18,651.1 CPU cycles on average and 26,423 at
the peak were already sufficient. The mean limit stays unchanged.

Direct word comparisons on NES (#163) reduced the peak.
The previous limits of 18,651.1 CPU cycles on average and 26,003 at the
peak were already sufficient. The stricter mean limit stays in place.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 18,651.1 CPU cycles on average and 25,995 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 47,664 | 63,980 |
| GG | 33,516.9 | 42,305 |
| NES | 18,527.6 | 25,804 |
| SMS | 35,155.9 | 43,209 |
