# Functional ROM Acceptance

Status: implemented shared contract for functional gameplay observation.
Completed rollout-specific evidence is indexed under `docs/history/`.

This document defines the functional acceptance seam for canonical RetroSharp
sample ROMs. Compilation and final-state checks remain useful, but they cannot
prove sustained gameplay cadence, transient visual integrity, legal video
writes, or correct camera publication. Product acceptance compiles a scenario
once, runs the fresh artifact it produced, and evaluates every retained
observation through one target-neutral contract.

Smooth frame pacing is the first gameplay gate. A visually or semantically
ideal frame that repeatedly delays useful gameplay work is not an acceptable
result. Named corruption, reset, and unsafe-write checks remain strict; other
fidelity checks must not silently override an observed cadence defect.

## Ownership

`RetroSharp.FunctionalAcceptance` is validation infrastructure. It does not
belong to the language, portable SDK, or either target runtime, and it does not
add gameplay APIs. Target-specific test CPUs and MCP sessions remain responsible
for executing hardware behavior; the shared runner owns scenario timing,
integrity rules, and reports.

```text
checked-in scenario + freshly compiled ROM
                  |
         FunctionalScenarioRunner
                  |
   GB adapter / NES adapter / SMS adapter
                  |
 test machine, Zafiro.GameBoy.Debug, Zafiro.Nes.Debug, Zafiro.MasterSystem.Debug, or emulator session
                  |
       per-frame observations
                  |
 shared timing checks + strict integrity checks
                  |
       JSON report + text report
```

The runner accepts a `FunctionalRomArtifact` and passes its bytes unchanged to
`IFunctionalRomMachineFactory`. The acceptance fact is that the observer runs
the artifact produced for the scenario; commit ids, hashes, and equality with a
committed golden do not establish gameplay acceptance. Scenario code cannot
compile a different source, substitute camera state, or silently select another
ROM.

## Checked-in scenario contract

Scenarios live under `validation/scenarios/` and conform to
`functional-scenario.schema.json`. Each scenario is keyed by a stable `sampleId`
plus `target` (`gb`, `nes` or `sms`). The scenario `id` identifies one concrete
sample/target/input combination.

| Field | Meaning |
| --- | --- |
| `warmUpFrames` | Physical frames executed before timing measurements. |
| `observationFrames` | Exact steady-state measurement window. |
| `inputs` | Frame-based held-button spans; an optional `responseSignal` enables input-to-state latency. |
| `checkpoints` | Exact state-signal expectations for stable authored states, not incidental pose or tick phase. An optional `frameTolerance` accepts the state within that many frames of `frame`. |
| `expectedFeatures` | Observations the adapter must supply for this scenario. |
| `audio` | Scenario-owned service expectation plus explicit authored-silence spans. |
| `budgetEvidence` | Reviewed known-good behavior, hardware rationale, and production-trace rationale. |
| `budgets` | Reviewed absolute timing limits, including optional spawn-to-visible latency; never learned from the current build. |

`FunctionalScenarioLoader` rejects malformed values, duplicate input/checkpoint
ids, out-of-window events, unknown JSON properties, missing audio budgets, and
camera scenarios without a relevant residency or visibility deadline.
`validation/scenarios/fixtures/contract-probe.json` is the minimal complete
example; it is a contract fixture, not a canonical sample migration.

## Timing semantics

Warm-up affects timing only. The runner captures frame zero, executes every
physical frame, and subtracts the cumulative counters at the warm-up boundary
from those at the end of the observation window.

- Gameplay ratio is `gameplay tick delta / observation frames`.
- A missed gameplay frame is a frame with no positive gameplay-counter delta; the longest consecutive streak is checked.
- Audio service and audible progression are separate. When service is enabled,
  every physical frame requires its heartbeat; authored silence cannot excuse a
  missing `Audio.Update`. Authored-silence spans apply only to ordered
  register-event gap expectations. Active frames check the longest zero-service
  streak and absolute cumulative drift.
- Input latency starts on the first frame of an input span and ends on the first change of its declared response signal.
- Spawn latency starts at each monotonically sequenced logical activation and
  ends when that same sequence first appears in retained OAM. An unresolved
  activation, a visibility sequence that overtakes an earlier spawn, or a gap in
  either sequence fails independently of the numeric deadline. The numeric limit
  is scenario-owned: retained-OAM samples that accept a projectile after their
  draw phase may legally declare a two-frame limit when the next draw and
  following VBlank are both required by source order.
- Camera latency starts when a new request sequence appears and ends when the
  same sequence becomes resident or visible. Every machine reports what the
  screen shows, so a request counts as resident, committed and visible once the
  shown camera reaches it; the report keeps the four counts, which are equal.
- If the final observation-window request is still in flight, the runner drains
  only the declared request-to-resident/request-to-visible budget. Drain frames
  receive no input, cannot improve gameplay or integrity measurements, and are
  counted separately in `totalPhysicalFrames`; they exist only so a legal final
  request can prove its bounded completion.

Every timing result records the observed value, reviewed limit, comparison,
remaining headroom, and pass/fail result. The report records warm-up,
observation, and total executed physical frames separately, so a stable ratio
cannot hide a longer startup. Limits must be calibrated from named known-good
behavior, hardware timing, and production-path traces, never from a commit id
or artifact hash. Relaxing a budget is a source review change; the runner has
no baseline-learning mode.

## Integrity semantics

Integrity is strict for the safety and authored observations explicitly named
by the scenario and is reported separately from timing tolerance. A later
correct frame never erases an earlier corrupt retained frame. Cosmetic parity
that the scenario does not name is not promoted into a gate.

- Any additional reset fails.
- An independent scenario oracle supplies authored background and logical-sprite expectations; the machine adapter supplies only actual retained state.
- Expected and observed background tile plus palette identities must match at every retained location.
- Logical sprite visibility, assigned hardware slot, and complete OAM
  projections must match; stale, missing, reordered, or unexpected sprites fail.
  The oracle declares the slot instead of allowing the adapter to match
  identical sprites by content.
- Unsafe visible-time VRAM/PPU or OAM writes fail. Every reported write retains its address, safety verdict, absolute cycle, scanline, dot, PPU/LCD phase, and display-enabled state.
- Selected bank/mapper state must match its expected shadow/restored state.
- Required observations that an adapter omits fail explicitly.
- Checkpoint state signals must match at the declared frame, or at some frame
  within its `frameTolerance`. Use a tolerance when boot length or frame phase
  is incidental to the authored state; cadence, latency, and integrity budgets
  still guard perceptible stalls and glitches.
- Directional sample traces should assert progress, bounded stalls/steps,
  projection coherence, and publication latency across the retained window
  instead of pinning an incidental absolute camera pose to one physical frame.

The target adapter declares its observation capabilities before execution. The
runner refuses a scenario whose required camera, audio, bank, background,
sprite, input, or write-timing observations are unavailable, preventing a
reduced adapter from passing by omission.

Both JSON and text reports retain every observation-window frame after
validation. Each evidence row includes cumulative gameplay/audio/reset counters
and any required state signals, camera lifecycle, bank/mapper state, actual
background and sprite/OAM projections, timed writes, plus the independent visual
expectation. Successful transient commit windows therefore remain auditable
instead of disappearing into a final aggregate.

## Adapter contract

`GameBoyFunctionalRomAdapter`, `NesFunctionalRomAdapter`, and
`MasterSystemFunctionalRomAdapter` share `IFunctionalRomMachineFactory` and
`IFunctionalRomMachine`. Each accepts in-process and external-emulator sources
plus only its own target's MCP debugger. A machine receives the exact ROM bytes,
captures frame zero, applies the runner's held-input set for each requested
physical frame, and returns one actual `FunctionalFrameObservation` with the
matching frame number and monotonic cumulative counters. Visual scenarios also
supply a separate `IFunctionalFrameOracle`, normally derived from authored map
and sprite intent rather than emulator memory.

The adapters deliberately do not introduce target-specific acceptance rules:

- Fast Game Boy scenarios wrap the existing production-ROM `GameBoyTestCpu` instrumentation.
- Fast mapper-0 NES scenarios wrap the deterministic production-ROM execution
  path in `NesTestCpu`, including reset-vector re-entry detection, CPU
  execution, an integer PPU-dot clock with rendering-dependent odd-frame skip,
  controller reads, nametable/attribute/palette/OAM state, scroll state, and
  cycle-positioned PPU/OAM writes.
- Master System and Game Gear scenarios run on `MasterSystemTestMachine`
  (`RetroSharp.MasterSystem.Testing`), which drives the in-process emulator
  session of the `Zafiro.MasterSystem.Debug.Mcp` debugger
  (`Zafiro.MasterSystem.Debug.Emulator` package): held input, whole frames,
  RAM/VRAM/CRAM/VDP reads, screen capture, per-frame VRAM writes with cycle and
  scanline, and reset-vector re-entry detection. Its shared functional machine
  reports gameplay ticks and program signals from work RAM; a scenario that
  needs background or video-write observations supplies a target-test machine
  built on the same session, as `MasterSystemStaticDrawingTests` does for
  `static-drawing.sms.json`. Its `Debugger` exposes the same breakpoint,
  watchpoint, disassembly, and sprite/tilemap operations as the `sms-debug` MCP
  server.
- Given the Master System audio runtime's music flag and effect channel mask,
  the same functional machine reports audio service and progress without runtime
  cost. A service is the one read of the music flag each `Audio.Update` makes. A
  write to either byte starts the music or the effect (nonzero, a restart when
  it already played) or ends it (zero), and whether it plays is the byte in RAM.
  The frame's PSG writes are its ordered `psg` register events, and DPCM is
  always inactive.
- `Zafiro.GameBoy.Debug`, `Zafiro.Nes.Debug`, and `Zafiro.MasterSystem.Debug`
  transports implement the same machine interface, so they feed the shared
  runner rather than introducing target-specific acceptance logic.
- External-emulator launch scripts may provide transport; the shared .NET
  runner remains the deterministic contract evaluator and report producer.

During iteration, `GameBoyTestCpu` and `NesTestCpu` provide repeatable regression
and safety evidence. For a confirmed visible or audible defect, the named
physical playtest remains product authority: a deterministic adapter cannot
overrule stutter or audio breakup that the reporter still observes. Use the
same named observer before and after the change and keep the deterministic path
as the focused regression gate.

`validation/fixtures/requirement-lifetimes-gb-physical-v1` holds the Game Boy
Home -> StageA -> Home -> StageB -> Home scene-activation tracer (`src/scope-free.rcs`).
Focused tests check `ActiveWorld`, map/flag identity, each scene's own tiles in
video memory, observed VRAM/OAM timing, and reset and bank safety.

Concrete scenarios live under `validation/scenarios/`; stable executable
fixtures live under `validation/fixtures/`. Each scenario enables only the
observations its adapter can actually supply. Completed sample matrices and
their measured evidence are historical background:

- [`SimpleSampleFunctionalAcceptance.md`](history/SimpleSampleFunctionalAcceptance.md)
- [`PackedTiledFunctionalAcceptance.md`](history/PackedTiledFunctionalAcceptance.md)
- [`ActorProjectileFunctionalAcceptance.md`](history/ActorProjectileFunctionalAcceptance.md)
- [`PlatformerLandingFunctionalAcceptance.md`](history/PlatformerLandingFunctionalAcceptance.md)
- [`AudioMixedLoadFunctionalAcceptance.md`](history/AudioMixedLoadFunctionalAcceptance.md)

The active contract is the scenario schema, runner, current adapters, and
executable tests—not the rollout names, old measurements, or artifact
identities in those records.

The production targets retain logical sprites before publication. Game Boy
logical draws update the `$C200` shadow page and a ten-byte HRAM routine starts
one `$FF46` DMA at the accepted VBlank boundary; the CPU remains in HRAM for the
complete transfer. NES logical draws update page `$0200`, publish it once from
`Video.WaitVBlank()`, and reset the statically used call-site bytes to `$FF`
for the next frame so an unexecuted branch cannot retain a sprite. Transitional
raw/direct OAM intrinsics keep their existing compatibility paths and are not
silently reinterpreted as retained logical draws.

## Where scenarios run

1. The merge gate (`suite.py focus --gate`, when the change affects them, see `docs/workflow/Validation.md`) runs the deterministic in-process scenarios and the contract probes. There is no hosted CI.
2. Selected packed, audio, sprite, and runner scenarios execute the same scenario/oracle contract through Zafiro.GameBoy.Debug, Zafiro.Nes.Debug, or Zafiro.MasterSystem.Debug.
3. Parity with slower external emulators must feed the same observations into the .NET runner instead of introducing a second Python oracle.

Focused validation:

```bash
python3 tools/test/suite.py focus --project FunctionalAcceptance --filter FullyQualifiedName~FunctionalScenarioRunnerTests
```

The merge gate is run by `issue.py submit` for each version and, when the code or `origin/master` changed since, by `issue.py publish`. Before it:

```bash
git diff --check
```
