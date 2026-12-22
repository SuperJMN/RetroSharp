# Game Boy Runner Debugging Workflow

Use the frozen runner to debug camera movement, Tiled map loading, collisions,
sprite animation, input and fall recovery on Game Boy. The project manifest lists
`src/main.rcs` plus helper/state code under `benchmarks/runner/src` and enables
physical project namespaces, so direct CLI builds should use the project file.
It is not automatically portable SDK evidence; check `samples/manifest.json`
before treating a call as portable.

## Goal

Debug from observable behavior back to the responsible layer:

1. Reproduce with the full runner.
2. Isolate the smallest layer that fails, not the whole runner.
3. Capture that failure as the cheapest deterministic in-process test —
   its RED — before editing anything.
4. Cross-check the emulator or debug bridge before blaming the ROM.
5. Fix the narrowest responsible layer until the focused evidence is green and
   the observed symptom is gone.
6. Rebuild the affected ROMs and run validation.

## Starting State

Begin every debugging pass from the repository root:

```bash
git status --short --branch
```

Build the runner benchmark directly from the project manifest.

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out benchmarks/runner/bin/runner.gb \
  benchmarks/runner/runner.retrosharp.json
```

## Reproduce

Use an automated screenshot when the symptom is visual. For cadence, input,
audio, or performance regressions, prefer the matching behavioral timeline or
counter evidence; a screenshot is neither required nor sufficient.

Preview the full runner directly with PyBoy:

```bash
mkdir -p artifacts
PYTHONPATH=/tmp/retrosharp-pyboy-site python3 - <<'PY'
from pyboy import PyBoy
pyboy = PyBoy("benchmarks/runner/bin/runner.gb", window="null")
for _ in range(180):
    pyboy.tick()
pyboy.screen.image.save("artifacts/runner-pyboy.png")
pyboy.stop()
PY
```

Preview with RetroArch/Gambatte when visual output needs an independent emulator check:

```bash
mkdir -p artifacts
flatpak run --command=retroarch org.libretro.RetroArch \
  -L ~/.var/app/org.libretro.RetroArch/config/retroarch/cores/gambatte_libretro.so \
  --max-frames=180 --max-frames-ss \
  --max-frames-ss-path=artifacts/runner-retroarch.png \
  benchmarks/runner/bin/runner.gb
```

Use original DMG hardware reports as backend evidence, not as sample quirks. Input bugs that reproduce only on hardware can still be target-runtime bugs, especially around `JOYP` row settling.

### NES physical isolation

When the shared runner fails only on NES, reproduce it first with the in-process
behavioral simulation (`NesTestCpu`) on a freshly compiled ROM. If independent
emulator evidence would help isolate physical PPU/OAM timing, drive the ROM
through the `nes-debug` MCP and inspect retained OAM, sensitive `$2000-$2007`
writes, PPU address/data order, and nametable state. Independent-emulator
evidence is a forensic diagnostic; it is not a sample closeout gate and does not
replace in-process gameplay acceptance. The closed multi-emulator #327
differential is preserved in
[`NesRunnerVisualParityAcceptance.md`](history/NesRunnerVisualParityAcceptance.md).

## Check The Debug Tool First

Do not rewrite runner logic because one debug backend shows a blank screen.

If SameBoy or a Game Boy debug MCP session renders white or blank output:

- Inspect LCD/PPU state first.
- A suspicious state is `LCDC=0x00` and `LY=0x00` after boot.
- A valid post-boot rendering path for this runner has reached `LCDC=0x97` in prior debugging.
- If the emulator bridge did not apply post-boot state correctly, fix the bridge before changing the ROM.

If PyBoy and RetroArch agree but the debug MCP disagrees, treat the debug bridge
as suspect until register state proves otherwise. If hardware disagrees with
emulators, inspect backend timing and I/O semantics before assuming the sample
source is wrong.

## Classify The Bug

Use this table to avoid fixing the wrong layer:

| Symptom | Start with |
| --- | --- |
| Blank or white screen | LCD state, startup code, tilemap setup, emulator/debug bridge. |
| Scroll or player movement stutters/judders — motion is jerky though the pixels themselves are clean | Frame-pacing/cadence, not a VRAM glitch. This is usually a **confirmed report** (see "Gameplay acceptance" in `docs/workflow/Gameplay.md`): reproduce it on physical playback (PyBoy/RetroArch/hardware) and treat that scene as the acceptance observer even if the in-process cadence harness reports clean deltas. Check that camera scroll advances a **fixed** pixels-per-displayed-frame: variable per-frame work (row/column streaming, collision, audio service) that overruns VBlank drops or duplicates displayed frames; confirm `Input.Poll()` and the game tick run exactly once per frame, that each frame wait writes the `SCX`/`SCY` that `Camera.Apply()` kept, right after the OAM DMA (#1566), and that scroll velocity plus streaming amortize evenly rather than bursting on tile-boundary frames. Isolate camera cadence alone, with a program that only moves the camera over flat ground, before blaming the full scene's load. |
| Background shifted or missing under terrain | `GameBoyTiledMapImporter`, `GameBoyRomCompiler` initial tilemap fill, `retrosharpSceneY`, `retrosharpStreamY`. |
| Background decorations above the band ghost/repeat every ~32 tiles while scrolling | Background-row streaming in the camera's steps (`Portable2DGameBoyCamera`) and `PopulateBackgroundStreamRows` in `GameBoyBackgroundWorld`. |
| Background blocks tear/glitch only while crossing a tile boundary (especially on heavy frames such as jumping or landing on a platform) | Camera tile streaming writing VRAM during active display, starting too late in the current VBlank, or writing the wrong visible edge for the current `SCX`/`SCY`; confirm `Camera.Apply()` runs after a fresh VBlank edge and compare the 20x18 visible tile projection against the imported scene map. Read `0xFF44` directly for `LY`; some debug bridges report a stale `LY` in compact PPU state. |
| Player sprite pieces flicker, appear at fixed screen positions, or remain as non-scrolling "stickers" | Treat these as OAM/sprite artifacts first, not background tiles. Logical `Sprite.Draw(...)` must update the `$C200` shadow and publish one `$FF46` DMA at the frame's accepted VBlank boundary; check the DMA source page, physical OAM slot order, and that CPU fetch remains in HRAM during transfer. |
| Collision does not match visible tiles | Scene flags, tileset `objectgroup`, explicit collision layer, `Camera.AabbOverlaps(...)` vs `Scene.AabbTiles(...)`, actor camera/world coordinates. |
| Player cannot jump in one zone | Frame order, reset before input, collision state clearing, `Input.WasPressed(...)`. |
| Jump apex is not about 21/71/85/100 px for tap/standing/run/maximum-speed input | Inspect the 4.4 velocity of `game.player.vertical` plus subpixel remainder, the `-$38/-$3A/-$3C/-$40` takeoff tier selected from `HorizontalMotion.speed`, and whether held A receives `+1` gravity only below `-$20`; release or velocity `>= -$20` must use `+5` without clamping. Use the CPU tests in `KinematicControllerTests` rather than inferring height from OAM Y while the vertical camera is following. |
| Player walks into a pipe and snaps onto its top | Horizontal movement is missing or bypassing a lower-body wall probe; block camera motion before vertical landing resolution can reinterpret the side overlap as floor. |
| Player passes up through a solid block / lands on top from below | Missing ceiling response and/or a landing search window that reaches above the feet. Add a head probe (`Camera.AabbOverlaps(...)` above the head while rising) that bounces the actor down, and keep the landing search window feet-relative so descent cannot magnetise the actor up onto a block it just hit. |
| Player snaps to platform while rising | Landing/support should be gated to non-rising motion, for example `player.velocityY >= 0` (signed `i8`; positive means falling, zero checks grounded support). |
| Player reaches a floor below world Y 255 but falls through it and later resets | Check the storage type of every derived world-Y probe. A `let` that does arithmetic on byte values with constants in -128..255 is a `u8`; declare values such as `footWorldY`, ceiling probes, and wall-probe Y as `i16` before passing them to `Camera.AabbOverlaps(...)` or `Camera.AabbHitTop(...)`. |
| Player teleports from top to ground | Byte-backed Y wrap; clamp before collision/reset checks. |
| D-pad triggers A/B behavior on hardware | `JOYP` row settling in backend input lowering. |
| Mirrored sprite shifts sideways | Logical sprite width vs padded hardware width in flip math. |
| Palette looks darker/lighter than intended | Verify visible output, then adjust palette mapping rather than only register math. |
| NES or portable sample regresses | Check capability diagnostics and sample classification before copying runner behavior. |

## Fix In The Narrowest Layer

Prefer the smallest layer that explains the failure:

- Source gameplay policy: `benchmarks/runner/src/main.rcs`, its constants in `benchmarks/runner/src/level` and its player state in `benchmarks/runner/src/player`.
- Frozen map data: complete `benchmarks/runner/assets/maps/stage1.tmx`;
  tileset: `stage1.tsx`. The historical `stage1.playable.tmj` fixture
  was removed and is no longer part of the repository.
- Tiled import: `src/RetroSharp.Sdk.Portable2D.GameBoy/GameBoyTiledMapImporter.cs`.
- Game Boy ROM lowering/runtime: `src/RetroSharp.GameBoy/GameBoyRomCompiler.cs` and nearby target code.
- CLI/sample tooling: `src/RetroSharp.Cli/Program.cs`.
- Tests: `src/RetroSharp.GameBoy.Tests/GameBoyRomCompilerTests.cs` and `src/RetroSharp.Cli.Tests/CrossTargetCliAcceptanceTests.cs`.
- Architecture docs: `docs/GameBoyTarget.md`, `docs/Portable2DSdk.md`, and `docs/ArchitectureOverview.md`.

Do not move gameplay behavior into the language layer. Do not add portable SDK behavior without a target capability check.

## Test The Fix

The exact regenerated GB/NES landing and jump evidence for issue #319 is
recorded in [`RunnerLandingAcceptance.md`](history/RunnerLandingAcceptance.md).

The fix is complete when the focused reproduction turns GREEN and the observed
symptom is gone. Use broader validation on the final
candidate rather than after every edit. If a deterministic test cannot capture
the symptom, validate the named physical scenario and do not invent an easier
proxy.

Use focused tests; `issue.py submit` and `publish` run the merge gate:

```bash
python3 tools/test/suite.py focus --project FunctionalAcceptance --filter "FullyQualifiedName~FunctionalScenarioRunnerTests|FullyQualifiedName~FunctionalActorProjectileLifecycleTrackerTests"
python3 tools/test/suite.py focus --project GameBoy --project NES --filter FullyQualifiedName~ActorProjectileFunctionalAcceptanceTests
```

Measure the runner with its frozen input script.

```bash
python3 tools/perf/frame_budget.py --benchmarks runner
```

Always finish with:

```bash
git diff --check
git status --short --branch
```

## Debug Report Format

When handing off or opening an issue, include:

- Symptom and expected behavior.
- Full runner result: emulator/tool, frame count, input scenario, screenshot path.
- Failing scenario.
- External-emulator or hardware observations, if any; these are not required.
- Suspected layer and why.
- Files changed.
- Validation commands and results.
