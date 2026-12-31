# Validation

How tests run, how the merge gate works, how to write tests, and how to check
emitted code.

## Running tests

Every test run goes through `tools/test/suite.py` (a hook enforces it in Claude
Code). It builds in Release, runs the selected projects with hang and heap
limits, and prints failures along with the slowest tests and test classes; logs
stay under `out/test-results/` (`suite.py --help` documents all options).

```bash
python3 tools/test/suite.py focus --list                           # affected projects and why
python3 tools/test/suite.py focus --filter Camera                  # cheap projects whole, slow ones narrowed
python3 tools/test/suite.py focus --project GameBoy --filter Camera  # one project, narrowed
python3 tools/test/suite.py focus --project GameBoy                # one project, whole
python3 tools/test/suite.py focus --project tools/test             # Python tests of a tool package
```

`focus` selects the test projects and tool packages reached by changes against
the merge base with `origin/master` (paths tests read at run time, including C#
source read as text, belong in `RUNTIME_DATA` in `suite.py`). Paths under
`samples/` and `benchmarks/` are narrowed by `samples/manifest.json` and
`benchmarks/manifest.json` to only the target test projects their entry lists
(plus `CrossTarget` when 2+ target projects apply; shared/unregistered paths
and manifest edits fall back to all targets), so a target's tests and
cross-sample references must stay within each entry's declared targets.

Runs in the same results directory take turns. The Python tests run beside
the .NET projects, which run up to `--jobs` at a time (one per 12 GB of memory
by default, never more than `--cores`) and share `--cores` evenly: each
project's share is its xUnit threads and its collector's heaps. The last whole
run of each project supplies its duration across checkouts. Cheap projects run
first, shortest first, then slow projects longest first and those without
a record. On failure the runner lets jobs near completion finish and lists
the others as not run. The runner reaps orphaned processes on exit, leaving
the shared compiler server alive.

Without `--filter`, `focus` runs all selected projects whole (including slow
projects, so affected slow suites can be verified before publishing). With
`--filter` and no `--project`, cheap projects (under 60 s) and tool tests run
whole while slow projects run narrowed plus any applicable `GUARDS`.

The merge gate, `focus --gate`, runs on the code merged with `origin/master`,
serialized across checkouts for slow projects: `issue.py submit` starts it for
each version (`gate-<v>`), so its failures reach the author and the reviewer in
the same round, and `issue.py publish` runs it again only when HEAD or
`origin/master` changed what it passed on. When a gate fails, nothing is
pushed; commit the fix with `submit -m` and send it to the reviewer before
publishing again.

- Stop a run with SIGTERM or through its process group, never with
  `subprocess.run(timeout=...)`, which kills only the script.
- Do not edit a worktree while a test run in it is in progress: some tests copy
  the working tree.
- The tests of a run write to one new temporary directory, their `TMPDIR`,
  which the run deletes when it ends. The next run of the checkout deletes the
  one that a run killed outright left.
- Concurrency belongs to xUnit: no threads, `Parallel.ForEach` or background
  loops inside tests.

## Writing tests

Tests follow Vladimir Khorikov's doctrine (*Unit Testing: Principles,
Practices, and Patterns*): a test protects against regressions, resists
refactoring, runs fast and is cheap to maintain, and it fails only when
observable behaviour breaks.

Observable behaviour is what the layer under test promises its client, checked
at that layer. A unit is a layer when an owner document or a public API states
its contract; any other unit is tested through the layer above. Layers include:

- gameplay, for a player: picture and sound, the cadence of steps, no resets
  and only safe video writes, measured through the emulator and the build;
- the SDK, for a game: the documented result of each call;
- the compiler, for a developer: language semantics, diagnostics, the build
  report, sizes and ROM and RAM budgets, the CLI and the language server;
- generated code and the runtime: the CPU, memory and hardware state the
  semantics or the runtime ABI promise, cycles, interrupts, banks and RAM;
- tools: their output, files and exit codes.

A detail is what another implementation that keeps every promise of the layer
could do differently: a label, an internal path, a scratch slot, an exact
cycle count under a bound. A test that such an implementation would fail
checks a detail.

- Add a test, or a case to one, only when observable behaviour changes, a
  reproduced bug needs a guard or an acceptance criterion is not covered.
  Deleting dead code, retiring a path or moving code adds none, unless the new
  code adds a branch no test exercises.
- A test covers a behaviour, not a class. Extend the test that covers a
  behaviour, with the helpers it already uses, before writing a new one.
- No details, except an exact byte sequence that is the contract, a setup
  precondition, architecture and guard tests that read the source on purpose,
  and a property no observation reaches, whose test says why.
- Every branch a change adds to emitted or runtime code (byte or word width,
  wide or narrow path, skipping the work) has a behaviour test, or a case,
  that fails when it breaks.
- A test that depends on a setup (a bank crossing, a scroll reaching an edge,
  a profile) asserts that setup first, with a message saying the test no
  longer exercises it. If a correct change breaks that assertion while the
  setup still exists, restore the setup instead of deleting the test.
- A correct change that keeps every layer's observable behaviour and still
  breaks a test shows a defect in the test: delete it when another test
  covers the behaviour, otherwise make it a case of an observable test; never
  adapt it to the new path. A correct but slower change that breaks a cost
  check follows `benchmarks/README.md` for a frozen benchmark, or raises the
  bound with its reason.
- A class whose tests take minutes is marked `[LongRunning]`: its test cases
  start first and run beside each other (`LongRunningTestFramework`), so
  a theory over targets or entries needs no class per part.
- Tests that compile the same program take one build: the targets' test hosts
  (`ExplicitPortable2DTestHost`, the Master System's `MasterSystemRomCompiler`)
  and, through the CLI, `ManifestBuilds.Build` share it by its inputs
  (`SharedBuilds`). Compile through them, from a directory the tests share when
  they write its assets, without a cache or a class fixture of your own. An
  equal program compiled again is that build, so comparing the two or timing the
  second checks nothing: `RomBuildDeterminismTests` compares builds, and
  `BuildTime` times one of a different text in each run.
- A test that needs code or data in another bank lowers the bank capacity
  through the targets' test-only capacities (`GameBoyBankCrossing`,
  `MasterSystemBankCrossing`, `NesBankCrossing`), never a filler program
  sized to today's code.
- Codegen tests (`GameBoyCodegenRun`, `NesCodegenRun`,
  `MasterSystemCodegenRun`, `CodegenResultCases`) check the values the
  compiled code leaves, and bound its cost from above with headroom or
  against another span, not by today's exact count. Search bytes only through
  `ByteSequences`, and by a symbol, not an absolute address.
- A scenario that several targets run alike is written once in
  `src/RetroSharp.TestSupport/` (`ITargetUnderTest`, the abstract classes of
  `LanguageTests/`); each project keeps only what its hardware shows its own
  way. A test sprite goes through `TestSprite`, other art through `TestPng` or
  `TestAseprite`, repository paths through `TestRepository`, and what a test
  writes to a directory of `TestTemp`, which deletes it; every test project
  links the last two.
- A change to what `tools/agent/batch.py` decides (which issue a lane starts, a
  resume, a backlog pick, a design review, a stop, or session supervision) adds
  its case to `tools/agent/tests/test_batch.py`, which runs `BatchRunner` with
  stubbed subprocesses and asserts the run's calls and result, never a prompt's
  wording.
- Format only the files you touch.

## Mutation checks

Mutation check every new or changed test: break the behaviour it guards,
confirm it fails for the reason it names, and revert. Once tests are final,
write their mutations to `$TMP/mutations.json` (`tools/test/mutate.py --help`
gives the spec format and outcomes); give each mutation of a slow project a
narrowed `filter` so mutants do not run the whole suite. Mutations added after
review or a failed gate go into the same spec.

`issue.py submit` starts `$TMP/mutations.json` (`mut-<v>`) in a detached
checkout beside each review round (`$TMP/mutate.txt`) and blocks `publish`
while `checks`, `gate` or `mutate` remain unfinished or failing. The reviewer waits on
`mut-<v>` and reports what it does not catch in the same round; use `python3
$TMP/issue.py mutate $TMP/mutations.json --only NAME...` for a trial on
uncommitted work.

Settle each uncaught mutation with a test that kills it, by widening its
`filter` when that misses tests that cover its site, or drop it from the spec
with a one-line reason to the reviewer and pull request.

## Generated ROMs

- ROMs and their sidecars are build outputs, never tracked files. Tests compile
  the sample, frozen benchmark copy or synthetic program they check, never a
  game of `games/`.
- `python3 tools/roms/build_all.py [ids] [--target t]` builds the manifest
  games and samples into `out/roms/`.
- `python3 tools/roms/diff_roms.py` compares ROMs at the merge base and working
  tree per bank, code owner, size and frame CPU estimate (ROM differences are
  diagnostic, not a gate; exits 3 when no ROM input changed, while a ROM or
  probe build failure blocks `publish` through `checks`). `issue.py submit`
  runs it once per version via `issue.py checks` (`$TMP/checks/roms.txt`) for
  the reviewer and pull request; do not run it manually while developing.
- To bisect, copy `build_all.py` out of the tree first (older commits lack it).
  It exits 125 (skip) when a commit cannot build or lacks the selected ROMs.

Each ROM lands under `<out>/<games|samples>/<id><extension>` with the build
report, symbols and runtime ABI the target and CLI support, plus an inputs
record. `retrosharp targets` supplies the extensions and sidecars. Older
checkouts can supply their own tables through their copy of `build_all.py`.

Without ids, a public ROM diff uses the merge base's input records to narrow
the working tree build to affected ids. An in-place edit to an unread file
under games or samples can skip the build. Missing records, manifest edits
and other inputs absent from the records trigger a full comparison. The
shared cache holds up to eight base builds by commit, selection and builder.
Delete `${XDG_CACHE_HOME:-$HOME/.cache}/retrosharp/rom-diff` to clear it,
including unfinished builds after a hard kill. Both sides use at most
`--jobs` free cores from the budget shared with mutations and probes.

### Optional private games

With `RETROSHARP_PRIVATE_DIR` unset, all tools use the compiler checkout
alone. To add games from a separate checkout, set the variable to its root.

```bash
export RETROSHARP_PRIVATE_DIR=/path/to/RetroSharp-Private
python3 tools/roms/build_all.py --dry-run
python3 tools/test/suite.py focus --private
python3 tools/perf/frame_budget.py <game> --compare origin/master
```

`build_all.py`, `diff_roms.py` and `frame_budget.py` add that checkout's
`games/manifest.json`. A private id replaces the same public game, leaving
samples and frozen benchmarks unchanged. Each game path is relative to
the private root. Set `libraryPaths` and `pluginProjects` in the manifest
relative to the compiler root so each side of a comparison uses its own
SDK and plugins with the same private sources. Private ROM diffs rebuild
both sides without the shared cache. The checkout-only `--inputs` digest
is unavailable for these comparisons.

Only `suite.py --private` adds a private build. It requires the variable
and builds every declared private target under `<results>/private` before
running the selected tests, even when focus selects no tests. Use `--list`
to show the games without building them. A missing or malformed manifest,
a missing source or a target unsupported by the compiler fails the build.
