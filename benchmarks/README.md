# Benchmarks

Frozen workloads measure the compiler, SDK and runtime independently of
changes to the playable games. Build each benchmark from its own directory.
The platformers and adventures use [original test media](../tools/assets/README.md).
Their scripts, frame limits and cost tolerances still apply.

| Benchmark | Workload | What its script plays |
| --- | --- | --- |
| [`frost-arena`](frost-arena/README.md) | Single-room platform action | walking both ways across the stage, shooting and jumping among the demons |
| [`runner`](runner/README.md) | Platformer with crawlers in `ActorSlots` | running right fast with jumps over the crawlers while the camera streams, then back left |
| [`runner-lift`](runner-lift/README.md) | Platformer with lifting | landing on a crawler, lifting, carrying and throwing it, running fast right with jumps, then back left |
| [`ship`](ship/README.md) | `games/ship` with its HUD | firing from the middle of the scrolling corridor, while the HUD prints the score |
| [`runner-hud`](runner-hud/README.md) | Platformer with coins and HUD | `runner`'s script: the jumps take coins while the camera follows on both axes, and the HUD prints their count |
| [`emberwick`](emberwick/README.md) | Top-down adventure | taking the wand from the chest, then walking on a diagonal through the overworld past two slimes and a bat while firing wand bolts |
| [`emberwick-regions`](emberwick-regions/README.md) | Multi-region adventure | crossing `Vault`, `Entry` and `Hall` across distinct regional enemy sets (26 enemy assets across 9 scenes, 4 simultaneous types + 3+ shots in `Hall`) while exercising every clip of the 76-frame paged hero |

Each directory holds the copied project (its manifest, `src/` and only the assets
it uses), a `README.md`, its input script `script.json` and its `baseline.json`.
`manifest.json` lists them with the thresholds every benchmark is held to.
The copies are not in `games/manifest.json`, so `tools/roms/build_all.py` and
`tools/roms/diff_roms.py` do not build them.

## What fails

`FrozenBenchmarkTests` (`src/RetroSharp.FrameBudget.Tests`) plays each copy on its
declared targets with its script, measured by the same
tool as `python3 tools/perf/frame_budget.py --benchmarks`, and fails when:

- a measured step of play overruns its frame (the player sees a dropped frame);
- the heaviest step leaves fewer scanlines before its frame ends than
  `minimumMarginLines` for that target;
- instead of those two, for a copy whose entry in `manifest.json` gives
  `minimumStepsIn60Frames` (`emberwick` and `ship` on Mega Drive): any 60 displayed frames of the
  measured play hold fewer steps than that target's minimum (the player sees
  the game slow down), or the script measures no 60 frames of play in a row;
- the mean or the heaviest step work is more than `costTolerancePercent` over
  the target's baseline in `baseline.json`;
- the program resets after power-on, or writes video memory while the picture
  is drawn: VRAM, PPU or OAM on Game Boy and NES, and VRAM, CRAM or a VDP
  register on an active line with the display on on Master System and Game
  Gear (the Master System tests' rule, `MasterSystemVideoWriteSafety`), boot
  included. Mega Drive checks VRAM, CRAM, VSRAM and changes to display
  registers on active lines with the display enabled.
- the script no longer changes what the player sees from the first measured
  step on.

The copies of `runner` and `runner-lift` also guard what a player sees. The
perception tests (`GameBoyGameplayPerceptionTests`, `NesGameplayPerceptionTests`
and `MasterSystemGameplayPerceptionTests`, with its Game Gear class, through
`src/RetroSharp.TestSupport/GameplayPerception.cs`) play each copy with its
script on every target and fail when:

- Pilot falls through the floor: the game starts its fall recovery, or he
  stands below the floor he started on;
- a live actor wholly on the screen shows no sprite, or a sprite on the screen
  belongs to no live actor, allowing the frames the picture lags the game;
- Pilot runs right and the camera does not follow him by as much, less a
  quarter of the screen, or he leaves the screen;
- the game runs two displayed frames in a row without a step, hangs, or stops;
- the script no longer exercises one of these (a jump, a run right far enough,
  both runner-lift crawlers on the screen together).

Two more checks of `runner` (`RunnerCrawlers`, on Game Boy, NES and Master
System) set Pilot's state between frames where the scripts never go: held high
above the floor, so the camera rises a whole 256 lines above a live crawler, no
sprite of that crawler may wrap onto the screen; and placed falling beside a
crawler, the stomp is taken at the edges of the V1 actor pool's capture box,
which `runner` used before its migration (the crawler's X less Pilot's from -15
to 17, Pilot's Y + 32 less the crawler's from 1 to 8), and refused one pixel
past them.

On the Game Boy they also play each copy with its main program in switchable
banks of a test-only capacity, searching a fixed sequence of bank sizes for one
where losing A and HL across relaxed jumps between program banks breaks what a
player sees, and require that build to show nothing wrong.

On the NES, `NesColumnLeadTests` runs the camera over the `runner` copy's scene
at 16 pixels a frame, over its animated blocks, and requires every
vertical blank to end its writes, the OAM DMA included, within the 2,273-cycle
window and the frame plan's model of it (ADR 0015).

The baselines are upper bounds with a tolerance, not exact cycles: a change that
makes nothing worse touches no file here, and a change that makes a benchmark
cheaper never fails.

The minimum margins leave honest headroom over the copies as they are
(`emberwick` is not held to them; its README says to what): the
Game Boy minimum is 1 scanline because `runner-lift`'s fast run leaves about
1.3 there (600 T-cycles; it left 936 T, over 2 lines, before the animated tiles
were written tile by tile with a cursor, which costs the frame about 330 T
more; the minimum of 2 was enough until then); the other targets ask for 8, and
every other copy leaves at least 31.

## NES cycles against another emulator

`NesTestCpu` counts the NES cycles of these reports. Two test classes check it
against AprNes, an emulator written by others that shares no code with it (the
`Zafiro.Nes.Debug.Emulator` package, driven by
`src/RetroSharp.TestSupport/AprNesMachine.cs`). Both machines are NTSC, start
from power-on with their RAM cleared and count CPU cycles from the first
instruction. Run both after a change to `NesTestCpu`, to how the NES tool finds
a step, or to the NES linker; each run prints both measurements in its results
file under `out/test-results/`:

```bash
python3 tools/test/suite.py focus --project NES --project FrameBudget --filter NesTimingCalibrationTests
```

- In `RetroSharp.NES.Tests`, pairs of small programs that `NesPrgLinker` places:
  branches taken and not, across a page and out of reach, indexed reads across a
  page, jumps to another bank, and a shorter routine that costs more because its
  loop then spans two banks. Both emulators must run the same path with the same
  cycles in every instruction, equal to the 6502's documented ones. Each case
  prints its instructions but the padding `NOP`s, with address, cost and how far
  the next one is; page crossings, bank switches and the cycles of the bridge
  between banks; and the bytes of code, linker jumps, veneers and padding apart.
- In `RetroSharp.FrameBudget.Tests`, frozen copies and a sample played with their
  script: without sound samples, with them, and with them in scenes that do not
  stream packed columns. The steps are aligned by the same rule for a frame wait,
  warm-up included, and the RAM must be equal at the end of every one. A step's
  cycles run from the end of one frame wait to the start of the next. To compare
  another copy or sample, add its line.

`NesTestCpu` leaves out two things, so a step of a real console may cost more:

- one cycle when the sprite DMA starts on an odd cycle (514, not 513);
- the cycles the sound's sample channel takes from the CPU while it plays, at
  most 4 for each byte, up to one byte every 432 cycles. If one lands on a pad
  read, it spoils it and the runtime reads the pad again, some 230 cycles more,
  and at most once more, when several buttons are held. The heaviest difference
  seen in these copies is 411 cycles in a step of `runner-hud`, 1.4% of a frame.

## Test media measurements

The graphics and audio changed together in the public workloads (#5058).
The table records mean / heaviest cycles per step from
`python3 tools/perf/frame_budget.py --benchmarks` with the new media.
All 28 runs met the existing limits with zero resets or unsafe video writes.
The benchmark files keep their original numerical ceilings and tolerance.

| Workload | Game Boy | NES | Master System | Game Gear |
| --- | ---: | ---: | ---: | ---: |
| `frost-arena` | 40,057.9 / 52,836 | 14,998.8 / 16,711 | 33,011 / 47,883 | 32,066 / 44,843 |
| `runner` | 31,283.1 / 45,656 | 13,128.9 / 20,133 | 17,245.3 / 24,669 | 16,766.3 / 27,284 |
| `runner-lift` | 32,127 / 58,464 | 13,513.7 / 21,716 | 24,857.3 / 39,276 | 21,420.1 / 38,205 |
| `runner-hud` | 46,847.6 / 63,784 | 18,896.2 / 26,255 | 30,072.9 / 41,189 | 29,540.8 / 41,680 |
| `emberwick` | 51,807.3 / 76,212 | 25,424.9 / 35,154 | 46,392.2 / 69,249 | 43,066.6 / 56,107 |
| `emberwick-regions` | 36,051.3 / 71,044 | 16,853.8 / 25,490 | 34,335.3 / 55,518 | 31,615.4 / 53,811 |

## Lowering a baseline

When a change makes a benchmark cheaper on purpose, lower its baseline in the
same change, so the saving is kept, and note in the copy's `README.md` the
previous level, with its figures, and that it was already sufficient:

```bash
python3 tools/perf/frame_budget.py --benchmarks                 # measure every copy on every target
python3 tools/perf/frame_budget.py --benchmarks runner --target gb --write-baseline
```

`--write-baseline` stores the measured mean and heaviest work of the selected
copies and targets. The test output also says when a cost is more than the
tolerance under its baseline. A later change may raise the baseline as a
decision its pull request explains and its review accepts; above the noted
level, the pull request also says why that level no longer suffices.
`/issue` step 2 makes this a technical decision, not the owner's. Raising a
baseline is never a way to make the test pass.

## Migrating a copy

A copy changes only by migration: when the language or the SDK removes an API
the copy uses, the same change migrates it. A migration must not change what the
copy does: measure the copy before and after (`frame_budget.py --benchmarks
<id>` on both sides) and keep the cost equal within the tolerance. The baseline
stays as it is.

The perception tests read the `runner` and `runner-lift` copies
by name: their variables as the build report spells them (`game.player.x`,
`game.player.vertical.y`, `game.player.vertical.grounded`,
`game.frame.respawn.phase`, runner's
`game.enemies.slots[i].health`, `.patrol.x`, `.patrol.y`, and runner-lift's
`game.enemies.slots[i].mode`, `.x`, `.y`), the sizes of the `PilotPlayer` and
`CrawlerSprite` `Sprite.Asset` declarations in `src/main.rcs`, and `script.json`.
`MasterSystemRunnerScenarioTests` also reads runner's
`.animationTick` and `.defeatedTicks` and mirrors its crawler drawing, and
`RunnerCrawlers` reads `.defeatedTicks` and writes `game.player.x`,
`game.player.vertical.y`, `.velocityY`, `.grounded` and `.jumping`. A
migration that renames any of them updates `PerceptionGame` in
`src/RetroSharp.TestSupport/GameplayPerception.cs`, or that test, in the same
change.

The frost-arena tests read the `frost-arena` copy by name too:
`MasterSystemFrostArenaTests` reads `game.hero.motion.x`,
`game.hero.motion.y`, `game.round.lives` and `game.shots.slots[i].active`,
`FrostArenaJumpScrollTests` (Game Boy) reads `game.hero.motion.y` and the NES
`FrostArenaSampleTests` reads `game.hero.motion.x`; the last two also accept
the name without `game.`. A migration that renames any of them updates those
tests in the same change.

The `emberwick-regions` paged-hero latency tests (`EmberwickRegionsLatencyTests`
in `src/RetroSharp.FrameBudget.Tests/EmberwickRegionsLatencyTests.cs`, driven
directly by `GameBoyFrameTarget`, `NesFrameTarget`, and `MasterSystemFrameTarget`)
read `benchmarks/emberwick-regions/script.json`, `assets/sprites/hero.png`, the
`game.player.*` pose and position variables (`step`, `facing`, `strike`, `lift`,
`body.stun`, `celebrate`, `spin`, `hop`, `charge`, `cast`, `carrying`, `throwTicks`,
`pushing`, `idle`, `hurt`, `scene`, `body.x`, `body.y`), `game.mode`,
`game.foes.slots[i].live`, `game.shots.slots[i].kind`, and the follow camera's
`__rs_follow_Camera` coordinates. A migration that renames any of them updates
`EmberwickRegionsLatencyTests` in the same change.

## A new copy

A new copy is an explicit decision, taken when a game gains something that loads
the CPU or the vertical blank and that no copy exercises. Copy the game into a
new directory (for example `runner-2`) with only the assets it uses, write its
script, add it to `manifest.json`, and set its baseline with `--write-baseline`
as part of the reviewed change; the same decision says whether the older copy
stays. An existing copy is never refreshed from its game.
