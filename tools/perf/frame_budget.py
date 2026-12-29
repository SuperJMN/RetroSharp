#!/usr/bin/env python3
"""Measure the CPU and vertical-blank margin of RetroSharp games, per game step.

Build selected games with the working tree and play a fixed input script on
each target's test machine. RETROSHARP_PRIVATE_DIR adds its games, replacing
public games of the same id. Both sides of --compare use the same private
source and each compiler's own SDK and plugins.

Reports give mean and worst work, frame margin, overruns and fewest steps per
60 frames. Display-off steps (scene loads) are reported separately. Cycles are
GB T-cycles, NES CPU cycles or SMS/GG T-states. Input advances per game step.

--profile charges every instruction of the profiled steps to the function or
runtime routine that owns its code (the owners the compiler recorded in the
build report), so the cycles per owner add up to the measured work. It lists
the owners per step over the profiled steps, and those of the heaviest step
alone; with --compare, the owners whose cycles changed most on the mean, each
side's heaviest step's owners, and the owners that changed most on the working
tree's heaviest step against the base's same step.

--compare REF uses the merge base with REF. Each side measures its ROM
with its own frame budget tool, which understands that build's marks.
The working tree compares the resulting reports. If a public game's inputs
changed or the base compiler rejects it, the base uses its own game and says
so. The comparison checks the pixels shown after each step, including warm-up,
wherever a build keeps its tiles. The working tree's tool draws both sides'
pictures, playing the base's ROM once more for them.
It reports the first difference and late steps. If pictures differ, use the
"same play" figures to compare work only on steps showing the same picture.
Each side without numbers reports why.

--benchmarks measures the frozen copies of benchmarks/manifest.json instead of
the games (ids name benchmarks; all of them by default), each with its own
input script unless --script names one. A frozen copy is the same source on both
sides of --compare: when the base compiler does not compile it, that side is
not measured. --write-baseline stores the mean and heaviest work each selected
benchmark and target measure with the benchmark's own script in its
baseline.json, which the benchmark tests of RetroSharp.FrameBudget.Tests hold
every change to; it refuses --script and --compare. With each benchmark's own
script, a benchmark's table shows its baseline and marks what the benchmark tests
would not let pass: work over the baseline's tolerance and a margin under the
minimum or an overrun or, for a benchmark whose manifest entry gives the steps
it must take in 60 displayed frames (minimumStepsIn60Frames), fewer than those.

Each run also reports its resets after power-on and its unsafe video writes:
VRAM, PPU or OAM writes while the picture is drawn on Game Boy and NES (except,
on the NES, a scroll write an IRQ handler makes there: a split), and
VRAM, CRAM or VDP register writes on an active line with the display on on
Master System and Game Gear.

The default script (tools/perf/default-script.json) knows no game: it holds
directions and presses A and B periodically. The script is also played with an
idle pad. Unless the picture the player sees differs from the idle pad's from
the first measured step on, the measured steps are not all gameplay the input
drives: the script never reached it, or reached it only during the measurement.
The game's numbers are then withheld and the exit status is 1: write a script
for that game and pass it with --script, or raise its warmupSteps.

A script for a game that names RetroSharp.AI may hold a host, a list of calls that
plays beside the pad as RetroSharp.Timeline does: the host serves the game on every
step, connecting once its mailbox is live, and makes each call (a host tool, named as
the MCP server and Timeline name it, with its arguments) on its step, so the steps
measure the connected game, its companion doing what the calls ask
(samples/emberwick-ai/budget-script.json). A sample that names SDK libraries and
plugins is built, on each side, with that side's checkout of them.

The work directory keeps only its head/ and base/ subdirectories, with each
side's ROM and report, and plan.json, what the tool compared, between runs;
anything else in it is left alone.

Exit status: 0 measured, 1 a game could not be measured or the input did not
drive every measured step, 2 a build failed or --compare names no commit.
"""

from __future__ import annotations

import argparse
import contextlib
import dataclasses
import json
import os
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterator

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roms"))
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "test"))
import build_all  # noqa: E402
import suite  # noqa: E402

DEFAULT_SCRIPT = Path(__file__).resolve().parent / "default-script.json"
BENCHMARKS = "benchmarks"
BENCHMARK_MANIFEST = Path(BENCHMARKS) / "manifest.json"
TOOL_PROJECT = "src/RetroSharp.FrameBudget/RetroSharp.FrameBudget.csproj"
# Whose game source a side is, as the tool's compare command names it: the working tree's, or the base's own because
# the working tree's does not compile with the base compiler or because the working tree changes the game.
WORKING_TREE = "workingTree"
BASE_OWN = "baseOwn"
BASE_CHANGED = "baseChanged"


@dataclass
class Side:
    """One build of one game for one target: where its ROM is, and what measuring it gave."""

    rom: Path | None = None
    build_report: Path | None = None
    runtime_abi: Path | None = None
    # The record of the files the build read, by repository path, when the compiler wrote one.
    inputs: Path | None = None
    source: str = WORKING_TREE
    # The report the tool printed for the ROM, beside it.
    report: Path | None = None
    error: str | None = None


@dataclass
class Measurement:
    game: str
    target: str
    head: Side = field(default_factory=Side)
    base: Side | None = None
    script: Path = DEFAULT_SCRIPT


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("ids", nargs="*", help="games (or samples) to measure (default: every game in games/manifest.json)")
    parser.add_argument("--benchmarks", action="store_true",
                        help="measure the frozen copies of benchmarks/manifest.json, each with its own script; ids name benchmarks")
    parser.add_argument("--write-baseline", action="store_true",
                        help="with --benchmarks and each benchmark's own script: store the measured mean and heaviest work in its baseline.json")
    parser.add_argument("--target", action="append",
                        help="measure only this target, one the CLI lists; repeat for several (default: every target a game declares)")
    parser.add_argument("--compare", metavar="REF", help="also measure the merge base of HEAD with REF, e.g. origin/master")
    parser.add_argument("--profile", action="store_true", help="add the cycles of each code owner")
    parser.add_argument("--profile-steps", type=int, help="profile only the first N measured steps (default: all)")
    parser.add_argument("--labels", type=int, default=15, help="owners listed per game in the table (default: %(default)s)")
    parser.add_argument("--script", type=Path,
                        help=f"input script (default: {DEFAULT_SCRIPT}, or each benchmark's own with --benchmarks)")
    parser.add_argument("--no-input-check", action="store_true", help="skip the idle-pad run that checks the input has an effect")
    parser.add_argument("--json", action="store_true", help="print the measurements as JSON instead of tables")
    parser.add_argument("--out", type=Path, help="work directory (default: <repo>/out/frame-budget)")
    parser.add_argument("--jobs", type=int, default=build_all.default_jobs(), help="ROMs built and measured in parallel")
    args = parser.parse_args(argv)

    repo = build_all.checkout_root().resolve()
    work = (args.out or repo / "out" / "frame-budget").resolve()
    if args.write_baseline and (not args.benchmarks or args.compare or args.script):
        # A baseline comes from the benchmark's own script, measured with the working tree alone.
        print("--write-baseline needs --benchmarks, with neither --compare nor --script.", file=sys.stderr)
        return 2
    merge_base = None
    if args.compare:
        merge_base = build_all.merge_base(repo, args.compare)
        if merge_base is None:
            return 2

    # Build progress, ours and that of the dotnet builds, goes to stderr: stdout carries only the result.
    with stdout_to_stderr():
        head_cli = build_all.build_cli(repo)
        targets = None if head_cli is None else build_all.list_targets(repo, head_cli)
    if targets is None:
        return 2
    try:
        builds = (select_benchmarks(repo, args.ids, args.target, targets) if args.benchmarks
                  else select(repo, args.ids, args.target, targets))
    except (build_all.UnknownIds, build_all.InvalidPrivateGames) as error:
        print(error, file=sys.stderr)
        return 2
    if not builds:
        print("No game declares the selected targets.", file=sys.stderr)
        return 2

    prepare_work(work)
    measurements = [Measurement(build.id, build.target.id, script=script_for(repo, build, args.script)) for build in builds]
    with stdout_to_stderr():
        tool = build_and_measure(repo, head_cli, work, builds, measurements, merge_base, args)
    if tool is None:
        return 2

    plan = work / "plan.json"
    plan.write_text(json.dumps(plan_of(repo, measurements, args.compare, args.script, args.benchmarks), indent=2),
                    encoding="utf-8")
    options = ["--labels", str(args.labels), *(["--json"] if args.json else []),
               *(["--write-baseline"] if args.write_baseline else [])]
    sys.stdout.flush()
    return status_of(measurements, subprocess.run([*tool, "compare", str(plan), *options]).returncode)


@contextlib.contextmanager
def stdout_to_stderr() -> Iterator[None]:
    sys.stdout.flush()
    saved = os.dup(1)
    os.dup2(2, 1)
    try:
        with contextlib.redirect_stdout(sys.stderr):
            yield
    finally:
        sys.stdout.flush()
        os.dup2(saved, 1)
        os.close(saved)


def build_and_measure(repo: Path, head_cli: list[str], work: Path, builds: list[build_all.RomBuild],
                      measurements: list[Measurement], merge_base: str | None, args: argparse.Namespace) -> list[str] | None:
    """Keep the base checkout alive until its meter has read its compiler's marks."""
    def meter(checkout: Path) -> list[str] | None:
        return build_all.build_assembly(checkout, TOOL_PROJECT, "RetroSharp.FrameBudget", "The frame budget tool")

    plugins = build_all.build_plugins(repo, builds)
    if plugins is None or (tool := meter(repo)) is None:
        return None
    with contextlib.ExitStack() as stack, ThreadPoolExecutor(max_workers=max(1, args.jobs)) as pool:
        heads = pool.map(lambda build: compile_side(repo, head_cli, work / "head", build, None, plugins), builds)
        for measurement, head in zip(measurements, heads):
            measurement.head = head
        sides = [(tool, m, m.head) for m in measurements]
        if merge_base is not None:
            print("Building the merge base.", file=sys.stderr, flush=True)
            checkout = stack.enter_context(build_all.detached_checkout(repo, merge_base))
            cli = build_all.build_cli(checkout)
            base_builds = [in_checkout(build, checkout, repo) for build in builds]
            base_plugins = build_all.build_plugins(checkout, base_builds) if cli is not None else None
            base_tool = meter(checkout) if base_plugins is not None else None
            if base_tool is None:
                for m in measurements:
                    m.base = Side(error="the base compiler, SDK plugins or frame budget tool did not build")
            else:
                changed = set(suite.changed_paths(repo, merge_base))
                bases = pool.map(lambda build, m: compile_base_side(
                    checkout, cli, work / "base", build, repo, base_plugins, m.head.inputs, changed), base_builds, measurements)
                for m, base in zip(measurements, bases):
                    m.base = base
                    sides.append((base_tool, m, base))

        def run(item: tuple[list[str], Measurement, Side]) -> None:
            command, m, side = item
            measure(command, m.target, side, tool_options(m.script, args.profile, args.profile_steps, args.no_input_check))
            if side is m.base:
                redraw(tool, m)

        list(pool.map(run, sides))
    return tool


def prepare_work(work: Path) -> None:
    """Empties the tool's own outputs in the work directory, and nothing else a user keeps there."""
    for side in ("head", "base"):
        shutil.rmtree(work / side, ignore_errors=True)


def select(repo: Path, ids: list[str], chosen: list[str] | None,
           targets: dict[str, build_all.Target]) -> list[build_all.RomBuild]:
    """The ROMs to measure: the named games and samples, or every game, for the `chosen` of the CLI's `targets`."""
    builds = build_all.select_builds(repo, ids, None, targets, build_all.private_games(repo))
    return [build for build in builds if (ids or build.kind == "games") and (not chosen or build.target.id in chosen)]


def load_benchmarks(repo: Path) -> dict:
    """benchmarks/manifest.json: the frozen copies, their scripts and baselines, and the thresholds."""
    with (repo / BENCHMARK_MANIFEST).open(encoding="utf-8") as stream:
        return json.load(stream)


def select_benchmarks(repo: Path, ids: list[str], chosen: list[str] | None,
                      targets: dict[str, build_all.Target]) -> list[build_all.RomBuild]:
    """The frozen copies to measure: the named ones, or all of them, for the `chosen` of the CLI's `targets`."""
    entries = load_benchmarks(repo)[BENCHMARKS]
    known = {entry["id"] for entry in entries}
    unknown = sorted(set(ids) - known)
    if unknown:
        raise build_all.UnknownIds(f"Unknown benchmark(s): {', '.join(unknown)}\nKnown benchmarks: {', '.join(sorted(known))}")
    return [
        build_all.RomBuild(BENCHMARKS, entry["id"], targets[target], repo / entry["path"])
        for entry in entries
        if not ids or entry["id"] in ids
        for target in entry["targets"]
        if target in targets and (not chosen or target in chosen)
    ]


def script_for(repo: Path, build: build_all.RomBuild, script: Path | None) -> Path:
    """The script a build is played with: the one asked for, the benchmark's own, or the default."""
    if script is not None:
        return script.resolve()
    if build.kind == BENCHMARKS:
        entry = next(entry for entry in load_benchmarks(repo)[BENCHMARKS] if entry["id"] == build.id)
        return repo / entry["script"]
    return DEFAULT_SCRIPT


def compile_side(
    repo: Path,
    cli: list[str],
    out: Path,
    build: build_all.RomBuild,
    source: str | None,
    plugins: dict[Path, Path],
) -> Side:
    """Compiles one ROM with the compiler of `repo` and the SDK plugins built from it, `plugins` (each staged package
    manifest by its project); `source` names whose game source it is."""
    build.rom(out).parent.mkdir(parents=True, exist_ok=True)
    failure = build_all.compile_rom(repo, cli, out, build, build_all.supported_options(repo), plugin_manifests=plugins)
    side = Side(source=source or WORKING_TREE)
    if failure is not None:
        side.error = failure
        return side
    side.rom = build.rom(out)
    side.build_report = build.build_report(out) if build.build_report(out).exists() else None
    side.runtime_abi = build.runtime_abi(out) if build.runtime_abi(out).exists() else None
    side.inputs = build.inputs(out) if build.inputs(out).exists() else None
    return side


def compile_base_side(
    checkout: Path, cli: list[str], out: Path, build: build_all.RomBuild, repo: Path, plugins: dict[Path, Path],
    head_inputs: Path | None, changed: set[str],
) -> Side:
    """The base side of one ROM; `head_inputs` is the record of the files the working tree's build of it read, and
    `changed` the paths the working tree changes since the base."""
    # A frozen copy is the same source on both sides: the base's own copy would not be a comparison.
    own = own_build(checkout, build, repo) if build.kind != BENCHMARKS else None
    if own is not None and changes_game(head_inputs, changed):
        # The working tree's game is not the base's: measure the base's own, so the difference is the whole change.
        side = compile_side(checkout, cli, out, own, BASE_CHANGED, plugins)
        if side.error is not None:
            side.error = f"the base's own {build.id} does not compile with the base compiler.\n{side.error}"
        return side
    side = compile_side(checkout, cli, out, build, WORKING_TREE, plugins)
    if side.error is None:
        return side
    if build.kind == BENCHMARKS:
        side.rom = None
        side.error = f"the benchmark {build.id} does not compile with the base compiler.\n{side.error}"
        return side
    # The base compiler and its SDK do not accept today's game: measure the game as the base had it.
    if own is None:
        side.error = f"{build.id} does not compile with the base compiler and the base has no such game.\n{side.error}"
        return side
    fallback = compile_side(checkout, cli, out, own, BASE_OWN, plugins)
    if fallback.error is not None:
        fallback.error = f"{build.id} compiles neither from the working tree nor from the base.\n{fallback.error}"
    return fallback


def own_build(checkout: Path, build: build_all.RomBuild, repo: Path) -> build_all.RomBuild | None:
    """The base's own game, when the base has it: the build `in_checkout` gave, with the checkout's game source."""
    if not build.source.is_relative_to(repo):
        return None
    source = checkout / build.source.relative_to(repo)
    if not source.exists():
        return None
    return dataclasses.replace(build, source=source)


def changes_game(head_inputs: Path | None, changed: set[str]) -> bool:
    """Whether the working tree changes the game: whether a file of the games and samples that its build read, by the
    record at `head_inputs`, is one of the `changed` paths. The SDK, its libraries and plugins are not the game's, and
    the base side builds with its own; without a record, the game is taken as unchanged."""
    read = build_all.inputs_read(head_inputs) if head_inputs else None
    games = tuple(f"{kind}/" for kind in build_all.KINDS)
    return any(path in changed for path in read or () if path.startswith(games))


def in_checkout(build: build_all.RomBuild, checkout: Path, repo: Path) -> build_all.RomBuild:
    """The build with the packages it names beside the game source, its libraries and its SDK plugin projects, as the
    checkout has them, in place of the working tree's: they are SDK code the base compiler builds the game with, as it
    builds it with its own default SDK. The game source stays the working tree's."""
    return dataclasses.replace(
        build,
        library_paths=tuple(checkout / path.relative_to(repo) for path in build.library_paths),
        plugin_projects=tuple(checkout / path.relative_to(repo) for path in build.plugin_projects),
    )


def tool_options(script: Path, profile: bool, profile_steps: int | None, no_input_check: bool) -> list[str]:
    options = ["--script", str(script)]
    if profile or profile_steps:
        options.append("--profile")
    if profile_steps:
        options.extend(["--profile-steps", str(profile_steps)])
    if no_input_check:
        options.append("--no-input-check")
    return options


def play(tool: list[str], target: str, side: Side, options: list[str]) -> subprocess.CompletedProcess[str]:
    """Runs the frame budget tool on the side's ROM, with the sidecars its build wrote."""
    command = [*tool, "--target", target, "--rom", str(side.rom), *options]
    if side.build_report:
        command.extend(["--build-report", str(side.build_report)])
    if side.runtime_abi:
        command.extend(["--runtime-abi", str(side.runtime_abi)])
    return subprocess.run(command, capture_output=True, text=True)


def failure_of(result: subprocess.CompletedProcess[str]) -> str:
    return (result.stderr or result.stdout).strip() or f"the tool exited with {result.returncode}"


def measure(tool: list[str], target: str, side: Side, options: list[str]) -> None:
    if side.rom is None:
        return
    result = play(tool, target, side, options)
    if result.returncode == 0:
        side.report = side.rom.with_name(side.rom.name + ".frame-budget.json")
        side.report.write_text(result.stdout, encoding="utf-8")
    else:
        side.error = failure_of(result)


def redraw(tool: list[str], measurement: Measurement) -> None:
    """Gives the base's report the pictures the working tree's `tool` draws of the base's ROM: the base's own tool may
    draw them another way, and only one way compares. Everything else in the report stays as the base's tool, which
    understands its build's marks, measured it. A ROM the working tree's tool cannot play keeps its own pictures."""
    base = measurement.base
    if base.report is None:
        return
    result = play(tool, measurement.target, base, tool_options(measurement.script, False, None, True))
    if result.returncode != 0:
        print(f"{measurement.game} {measurement.target}: the working tree's tool cannot play the base's ROM, so the base's "
              f"pictures are those its own tool draws: {failure_of(result)}", file=sys.stderr, flush=True)
        return
    drawn = json.loads(result.stdout)
    report = json.loads(base.report.read_text(encoding="utf-8"))
    report["warmupPictures"] = drawn["warmupPictures"]
    for step, seen in zip(report["steps"], drawn["steps"], strict=True):
        step["picture"] = seen["picture"]
    base.report.write_text(json.dumps(report, indent=2), encoding="utf-8")


def status_of(measurements: list[Measurement], compared: int) -> int:
    """The run's exit status from the compare command's, `compared`: 2 when a side did not build or the command
    failed, else the command's 0 or 1."""
    built = all(side.rom is not None for measurement in measurements for side in (measurement.head, measurement.base) if side)
    return compared if built and compared in (0, 1) else 2


def plan_of(repo: Path, measurements: list[Measurement], compare: str | None, script: Path | None,
            benchmarks: bool) -> dict:
    """What the tool's compare command reads: each measurement's sides, by the reports the tool wrote, whose game source
    each is and why it has none; `script` None with `benchmarks`: each benchmark plays its own script and is held to its
    limits."""
    def side(side: Side | None) -> dict | None:
        if side is None:
            return None
        return {"source": side.source, "error": side.error, "report": str(side.report) if side.report else None}

    return {
        "repository": str(repo),
        "compare": compare,
        "script": str((script or DEFAULT_SCRIPT).resolve()) if script or not benchmarks else None,
        "benchmarks": benchmarks,
        "measurements": [{"game": measurement.game, "target": measurement.target, "script": str(measurement.script),
                          "head": side(measurement.head), "base": side(measurement.base)}
                         for measurement in measurements],
    }


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
