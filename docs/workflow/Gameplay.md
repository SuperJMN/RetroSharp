# Gameplay and benchmarks

How gameplay work is judged, how performance is measured, and how the frozen
copies of the reference games guard both.

## Gameplay acceptance

Judge gameplay by the named visible or audible behaviour, not by
byte-for-byte output.

- When fidelity and one useful step per displayed frame conflict, keep play
  fluid and document the bounded compromise. Resets, corruption and unsafe
  writes are never acceptable.
- Name the action and scene, the target, the unwanted symptom, the safety
  constraints and the non-goals.
- For a confirmed report, the named physical playtest is the authority: a
  quiet deterministic harness (`GameBoyTestCpu`, `NesTestCpu`,
  `MasterSystemTestMachine`) does not disprove a defect the reporter still
  sees.
- Exact bytes or cycles, incidental pose or tick values and parity between
  emulators are diagnostics, not gates; CPU cost is an upper-bound budget.
- Tests protect what a player perceives, not absolute precision or a solid
  frame rate: perceptible frame drops under normal play,
  avoidable glitches, stutter, resets and unsafe writes. They do not fail on a
  delay that does not break play (one more boot frame, an isolated
  imperceptible dropped frame, a checkpoint pinned to an absolute frame);
  prefer relative checks, and treat a strict every-frame cadence assertion as
  suspect. A test that catches a real stutter or glitch keeps protecting: fix
  the defect or track it.
- Game priorities: `runner` and `runner-lift` first, by their frozen copies in
  `benchmarks/`; `games/` does not hold them. A Game Boy cadence regression in `frost-arena`, or any defect a change exposes in
  `falling-blocks`, goes to its own low-priority issue instead of blocking the
  change; a safety regression blocks in every game.
- A change that alters the colours a player sees is shown to the owner with
  captures from before and after.
- Stop when the named defect is gone, corruption and unsafe writes are zero,
  and focused evidence confirms it. Add diagnostics only when they can change
  a decision; unrelated failures do not expand the task.
- The games in `games/` are editable, not fixtures: no automated test reads
  them. A game's tests use its frozen copy ("Benchmarks"); what no copy can
  express uses a sample or a synthetic program.

## Measuring performance

Performance numbers in documents, issues and pull requests come from
`python3 tools/perf/frame_budget.py` (`--help`): it builds each game, which
`src/RetroSharp.FrameBudget` plays with an input script and, by its `compare`
command, reports per step: mean and heaviest CPU work, margin to the frame,
overruns, resets and unsafe video writes. A step with the display off loads a
scene: named on its own line, it is left out of the work, margins and overruns.
`--compare origin/master` measures the merge base too, with the base's own
game source when the change edits the game, and says whether both showed the
same picture, by the pixels on the screen and not by where a build keeps its
tiles: a change meant to keep a game as it was must show the same
picture on every step. When the pictures differ, it names the step of the
script where they first differ, during the warm-up or on which measured step,
and which of that step and the one before it ran late on each side (its frame
wait did not wait), and gives the mean and heaviest work, the overruns and the
fewest steps in 60 frames also over the measured steps that show the same
picture on both sides, wherever they fall, "same play": a change that moves
when a game's steps end can change what it plays, and on the steps that differ
the rows compare different play, not the change's cost. `--profile` charges
the cycles to the code's owners, per step on the mean and on the heaviest step,
and with `--compare` lists what changed most on both. `--benchmarks` measures
the frozen copies with their own scripts, judged as `FrozenBenchmarkTests` does.
A script that does not drive gameplay gets no numbers; pass one with `--script`.

## Benchmarks

`benchmarks/` holds frozen copies of the reference games (`frost-arena`,
`runner`, `runner-lift`, `ship`, `runner-hud`, `emberwick`,
`emberwick-regions`), each with its input script and baseline (`benchmarks/README.md`). They carry the real tests
of those games:
`FrozenBenchmarkTests` for cost and safety on every target, and the perception
tests of `runner` and `runner-lift` for what a player sees. The copies do not
change with their games, so a change in their cost is the compiler's, the
SDK's or the runtime's.

- **Baselines are upper bounds.** A change that makes nothing worse touches no
  file under `benchmarks/`. "Lowering a baseline" in `benchmarks/README.md`
  says when to lower one and who may raise it.
- **Migrating a copy.** A copy changes only when the language or the SDK
  removes an API it uses; that change migrates it without changing what it
  does (`frame_budget.py --benchmarks <id>` before and after, cost equal within
  the tolerance) and keeps its baseline and the names the tests read.
- **A new copy** is an explicit decision, when a game gains something that
  loads the CPU or the vertical blank and no copy exercises it. Never refresh a
  copy from its game.
