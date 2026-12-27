# ship benchmark

A frozen copy of `games/ship`, taken on 2026-11-17 (#3355) when the game gained
its HUD: its manifest, `src/` and `LICENSE` as they were, with the assets it
loads. It changes only by migration; see [../README.md](../README.md).

It is the copy whose HUD is printed while the camera moves: the corridor scrolls
down a pixel a frame, and the score, the high score and GAME OVER are printed
with `Hud.Print` as they change. The HUD uses the window on Game Boy and Mega Drive, an MMC3
scanline split on the NES and sprites on the Master System and the Game Gear, so
the copy measures each of them under a scrolling camera.

`script.json` flies right for 30 steps and back left for 30, then stays in the
middle of the corridor, holding A throughout: the laser fires whenever it is
free and hits the enemy as it patrols above, so the score's row prints several
times in the measured steps. The first 120 steps are warm-up; the next 300 are
measured. A ship may be lost in them (on the Game Boy one is), and A deploys the
next one, but never the last, so GAME OVER and the new game's prints are not
measured; they go through the same per-frame text feed as the score's, at most 8
cells a frame on the NES.

On Mega Drive, run `python3 tools/perf/frame_budget.py --benchmarks ship --target md`
from the repository root. The baseline is 16,628.9 cycles on average and
25,130 at the peak. The minimum is 57 steps in every 60 frames.
A separate test, `MegaDriveShipTests`, checks the ship, laser, score,
GAME OVER and the next game against both memory and the rendered picture.
See [how to play the cartridge](../../docs/MegaDriveTarget.md#play-and-measure-ship).

On the NES the baseline's heaviest step was raised from 10,875 to 11,775 CPU
cycles (#3477): the HUD ends on row 28 and keeps row 29, which a television may
crop, blank, so the print's walk over the HUD's kept cells covers 32 more. The
heaviest step still leaves 158 of 262 lines; the mean dropped from 6,093 to
5,653 with the shorter playfield, and the baseline keeps that.

Direct word comparisons on NES (#163) reduced the mean and peak.
The previous limits of 5,653 CPU cycles on average and 11,775 at the
peak were already sufficient.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 5,355.6 CPU cycles on average and 11,393 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 12,916.4 | 32,032 |
| GG | 20,052.6 | 28,276 |
| NES | 5,347.5 | 11,382 |
| SMS | 22,979.5 | 30,961 |
