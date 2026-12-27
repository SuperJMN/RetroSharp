#!/usr/bin/env python3
"""Check a set of probe programs on each target with this checkout's compiler, in one call.

Each path is a program or a directory of programs. A program is a .rcs file or a project manifest
(retrosharp.json or *.retrosharp.json). A directory is walked:
- a directory that holds a project manifest gives one program per manifest, and its .rcs files belong to the project;
- a directory that holds a library manifest (retrosharp-library.json) is a library, skipped with its subtree;
- a directory that holds the repository's root solution (RetroSharp.sln) is a copy of the repository (a clone, a worktree
  or an export with no .git), skipped with its subtree, so a probed directory does not check every sample and test
  program a copy holds;
- any other directory gives each .rcs it holds, and its subdirectories are walked.
Hidden directories, bin, obj and out are skipped.

A .rcs is checked once per selected target. A project is checked on the targets it declares. The CLI first checks
them together with unrestricted libraries, then rechecks selected targets that have additional libraries.

The tool builds the CLI of the checkout it belongs to, in Release, into that checkout's ignored bin/, and runs
`retrosharp check --json` on each program. With --base it also builds the compiler of the merge base of HEAD with
origin/master, once, into a cache shared by every worktree of the machine: $XDG_CACHE_HOME/retrosharp/probe-cli, or
~/.cache/retrosharp/probe-cli, keeping the 8 most recently used. It never uses the CLI on PATH.

Each compiler checks every program with the SDK products of its own checkout that ship outside the CLI: the plugin
projects that checkout's games/manifest.json and samples/manifest.json declare (pluginProjects), which it builds as
build_all.py does and whose staged package's library it passes with --lib-path, which brings the plugin too. So a probe
can import RetroSharp.AI; a probe that imports none of them reports the same as without them.

Each compiler then builds every program-target result its check reports without an error, as build_all.py builds a
ROM: the ROM, its symbols, its runtime ABI on the Game Boy and the NES, and its build report, into <out>/head for the
checkout's compiler and <out>/base for the merge base's, at the program's path as the report prints it followed by the
target's extension, such as <out>/head/probes/b.rcs.nes. --out defaults to the
checkout's ignored out/probe; a run first empties both sides' directories, so give each concurrent run one of its own.
A build that fails after a clean check is an error of that result.

Each program prints by its path from the directory that holds every path given, so a directory given alone prints its
programs from its own name, and two programs never print, or build, alike. It prints, per program, each group of
targets with the same result: ok, or its errors and warnings, each bounded.
With --base each group says whether the merge base's compiler reports the same and builds the same ROM (same) or not
(CHANGED), and shows under a changed one the merge base's result when it differs, and "ROM changed" when the ROM's bytes
do. Paths inside a compiler's own directory, such as its bundled SDK, print as <compiler>, and paths inside a package
as <its plugin project's name>, so both sides compare equal. --changed prints only the programs whose results changed.
The report ends with the directories of the ROMs and, with --base, tools/roms/diff_roms.py's comparison of the two
sides' ROMs: each that changed, appeared or went, with its banks, segment and code owners, CPU estimate and runtime
arithmetic, as diff_roms.py prints those of the games and samples.

`probe.py copy <directory>... <destination> [--ref <ref>]` puts copies of samples or games in a probe directory,
ready to edit and probe. It copies each project directory (one that holds a project manifest or a .rcs file, below no
other that does) to <destination>/<its path in the checkout>, and beside them, at their paths, every file outside the
copied project directories that their builds read (from the compiler's --inputs-out, excluding the compiler's own
bundled SDK and plugin packages), so every relative path resolves in the copy as in the checkout, with no file
rewritten and no other project's manifest or sources copied. With --ref it builds and copies the paths as they are at
the merge base of HEAD with that ref, using the cached merge-base compiler that --base shares. It prints the copies'
manifests, or the copied directory when it holds .rcs programs only. A path that is no project directory of the
checkout, a destination inside the checkout, a project whose build writes no inputs record, and a path the copy would
overwrite are usage errors (exit 2), and nothing is copied; exit 1 when the compiler does not build. Because the first
argument names the command, a program or directory named copy is probed as ./copy.

`probe.py --inputs` checks nothing and prints a digest of the scripts the probe loads from the checkout; the compiler
it builds is the CLI, whose files tools/roms/diff_roms.py --inputs digests. issue.py takes both as the input of a
version's checks, which leaves out the probe programs: one written since the last checks run was probed by who wrote
it.

It is a diagnostic, not a gate: it exits 0 whatever the programs report, 1 when a compiler does not build, 2 on a
usage error or a missing path, and 3 when the paths hold no program, which a caller probing a directory only when
it holds programs (issue.py checks) takes as nothing to do. SIGTERM and SIGHUP stop it as Ctrl-C does, and a later signal
does not cut the cleanup short, so it removes the merge base's temporary checkout.
"""

from __future__ import annotations

import argparse
import dataclasses
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roms"))
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "test"))
import build_all  # noqa: E402
import diff_roms  # noqa: E402
import suite  # noqa: E402

SKIPPED_DIRECTORIES = {"bin", "obj", "out"}
LIBRARY_MANIFEST = "retrosharp-library.json"
TIMEOUT_SECONDS = 300
MESSAGE_LIMIT = 160
DIAGNOSTICS_SHOWN = 6
SEVERITIES = {1: "error", 2: "warning"}
WHOLE_PROGRAM = "all"
# The exit code when the paths hold no program.
NO_PROGRAM = 3
# The sidecars every probe build writes beside its ROM: those every CLI a merge base of origin/master builds can write.
BUILD_OUTPUTS = frozenset({"--runtime-abi-out", "--symbols-out", "--build-report-out"})
# The file of the merge base's cached compiler that holds the targets its CLI lists.
TARGETS_FILE = "targets.json"
# Each compiler's directory of ROMs under --out: the checkout's, then the merge base's.
SIDES = ("head", "base")


@dataclass(frozen=True)
class Package:
    """A plugin package a plugin project of the checkout staged: its library, given to the CLI with --lib-path, brings
    its plugin, and its paths both sides print as <name>, the plugin project's name."""
    name: str
    directory: Path


@dataclass(frozen=True)
class Compiler:
    """A CLI to run: its command, its directory, whose paths both sides print as <compiler>, the plugin packages of
    its checkout, the SDK products that ship outside the CLI, which it checks every program with, and the targets it
    lists, by id."""
    command: list[str]
    directory: Path
    packages: tuple[Package, ...] = ()
    targets: dict[str, build_all.Target] = field(default_factory=dict)


@dataclass
class Program:
    path: Path
    label: str
    project: bool


class NoPrograms(ValueError):
    """A path is missing, or the paths select no program."""


class NoProgramSelected(NoPrograms):
    """The paths exist but hold no program: a caller that probes a directory when it holds programs skips it."""


class CopyError(ValueError):
    """A copy that cannot be made as asked; nothing is copied."""


class CompilerError(RuntimeError):
    """The compiler needed to inspect or check programs did not build."""


@dataclass
class Selection:
    programs: list[Program] = field(default_factory=list)
    project_sources: int = 0


def main(argv: list[str]) -> int:
    if argv[:1] == ["copy"]:
        return copy_main(argv[1:])
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("paths", nargs="*", type=Path, help="probe programs or directories of them")
    parser.add_argument("--target", help="comma-separated targets (default: every target the checkout's CLI lists)")
    parser.add_argument("--base", action="store_true", help="also check with the merge base's compiler and compare")
    parser.add_argument("--ref", default="origin/master", help="the branch whose merge base --base builds (default: %(default)s)")
    parser.add_argument("--changed", action="store_true", help="print only the results that differ from the base")
    parser.add_argument("--out", type=Path, help="where each compiler's ROMs go, in head/ and base/ (default: <checkout>/out/probe)")
    parser.add_argument("--jobs", type=int, default=default_jobs(), help="checks run in parallel, at most: the free cores of the shared budget (default: %(default)s)")
    parser.add_argument("--inputs", action="store_true", help="check nothing; print a digest of the scripts the probe loads")
    args = parser.parse_args(argv)
    suite.stop_on_signals()
    repo = repo_root()
    if args.inputs:
        if args.paths:
            parser.error("--inputs takes no path: it digests the probe's scripts alone")
        print(diff_roms.checkout_inputs(repo, lambda path: False))
        return 0
    if not args.paths:
        parser.error("give probe programs or directories of them")

    if args.changed and not args.base:
        parser.error("--changed needs --base")
    try:
        selection = select(args.paths)
    except NoPrograms as error:
        print(error, file=sys.stderr)
        return NO_PROGRAM if isinstance(error, NoProgramSelected) else 2

    head = head_compiler(repo)
    if head is None:
        return 1
    names = (list(head.targets) if args.target is None
             else list(dict.fromkeys(target.strip() for target in args.target.split(",") if target.strip())))
    unknown = [name for name in names if name not in head.targets]
    if unknown or not names:
        parser.error(f"unknown target(s): {', '.join(unknown) or '(none)'}; the targets are {', '.join(head.targets)}")
    targets = {name: head.targets[name] for name in names}
    base = None
    if args.base:
        commit = build_all.merge_base(repo, args.ref)
        if commit is None:
            return 2
        base = merge_base_compiler(repo, commit)
        if base is None:
            return 1

    out = (args.out or repo / "out" / "probe").resolve()
    print(report(selection, targets, head, base, args.changed, args.jobs, out), end="")
    return 0


def repo_root() -> Path:
    return Path(__file__).resolve().parents[2]


def default_jobs() -> int:
    return max(2, build_all.default_jobs())


def run_parallel(jobs: int, work: Callable, items: list) -> list:
    """Runs `work` over `items` in parallel using the free cores of the shared budget, up to `jobs` and at least one."""
    with suite.cores(jobs, lambda: False) as taken, ThreadPoolExecutor(max_workers=taken) as pool:
        return list(pool.map(work, items))


def copy_main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(prog="probe.py copy", description="Copy project directories, with every file outside "
                                     "them that their builds read, into a probe directory at their paths in the checkout.")
    parser.add_argument("directories", nargs="+", type=Path, help="project directories of this checkout")
    parser.add_argument("destination", type=Path, help="the probe directory, outside the checkout")
    parser.add_argument("--ref", help="copy them as they are at the merge base of HEAD with this ref, as --base does")
    args = parser.parse_args(argv)
    suite.stop_on_signals()
    repo = repo_root()
    commit = None
    if args.ref is not None:
        commit = build_all.merge_base(repo, args.ref)
        if commit is None:
            return 2
    get_compiler = (lambda: head_compiler(repo)) if commit is None else (lambda: merge_base_compiler(repo, commit))
    try:
        printed = copy(repo, args.directories, args.destination, get_compiler, commit)
    except CopyError as error:
        print(error, file=sys.stderr)
        return 2
    except CompilerError:
        return 1
    print("".join(f"{path}\n" for path in printed), end="")
    return 0


def copy(repo: Path, directories: list[Path], destination: Path, get_compiler: Callable[[], Compiler | None],
         commit: str | None = None) -> list[Path]:
    """Copies the project directories of the checkout at `repo`, as they are in it or at `commit`, and every file
    outside them that their builds read, to their paths under `destination`; returns the copies' manifests, or a copied
    directory when it has none."""
    repo, destination = repo.resolve(), destination.resolve()
    if destination.is_relative_to(repo):
        raise CopyError(f"The destination {destination} is inside the checkout; give one outside it, such as in the issue's directory.")
    outside = [str(directory) for directory in directories if not directory.resolve().is_relative_to(repo)]
    if outside:
        raise CopyError(f"Not a project directory of the checkout {repo}: {', '.join(outside)}")
    projects = list(dict.fromkeys(directory.resolve().relative_to(repo).as_posix() for directory in directories))
    with tempfile.TemporaryDirectory(prefix="retrosharp-copy-") as temporary:
        scratch = Path(temporary).resolve()
        source = repo
        if commit is not None:
            source = scratch / "tree"
            source.mkdir()
            suite.extract_tree(repo, commit, source)
        others = [project for project in projects if not is_project_directory(source, Path(project))]
        if others:
            at = "" if commit is None else f" at {commit}"
            raise CopyError(f"Not a project directory of the checkout{at} (one that holds a project manifest or a .rcs "
                            f"file, below no other that does and in no library): {', '.join(others)}")
        existing_projects = [str(destination / project) for project in projects if (destination / project).exists()]
        if existing_projects:
            raise CopyError(f"The destination already holds {', '.join(existing_projects)}; give a destination of its own to each copy.")
        built = get_compiler()
        if built is None:
            raise CompilerError()
        selection = select([source / project for project in projects])
        inputs = build_inputs(source, selection.programs, built, scratch)
        existing = [str(destination / path) for path in inputs if (destination / path).exists()]
        if existing:
            raise CopyError(f"The destination already holds {', '.join(existing)}; give a destination of its own to each copy.")
        for project in projects:
            shutil.copytree(source / project, destination / project, ignore=shutil.ignore_patterns(*SKIPPED_DIRECTORIES))
        for relative in inputs:
            target = destination / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source / relative, target)
    return [manifest for project in projects for manifest in manifests(destination / project)]


def read_inputs(compiler: Compiler, source: Path, program: Program, target: build_all.Target, scratch: Path,
                index: int) -> tuple[list[str] | None, str | None]:
    """Runs `compiler` on `program` for `target` in `source` with --inputs-out via build_all.compile_rom; returns
    (inputs, None) on success or (None, failure) when the build failed or wrote no valid inputs record."""
    build = build_all.RomBuild("inputs", f"{index}-{program.path.stem}", target, program.path,
                               library_paths=package_libraries(compiler, target.id))
    failure = build_all.compile_rom(source, compiler.command, scratch, build, {"--inputs-out"},
                                    timeout_seconds=TIMEOUT_SECONDS, announce=False)
    if failure is not None:
        return None, failure
    inputs = build_all.inputs_read(build.inputs(scratch))
    if inputs is None:
        return None, f"FAILED {build.kind}/{build.name}:\nwrote no inputs record"
    return inputs, None


def build_inputs(source: Path, programs: list[Program], compiler: Compiler, scratch: Path) -> list[str]:
    """The sorted checkout-relative paths that building `programs` in `source` reads across the compiler's targets,
    excluding the compiler's own directory, its plugin packages, and paths outside `source`."""
    runs = [(index, program, target)
            for index, (program, target) in enumerate((program, target) for program in programs
                                                      for target in compiler.targets.values())]
    (scratch / "inputs").mkdir(parents=True, exist_ok=True)
    outcomes = run_parallel(default_jobs(), lambda run: read_inputs(compiler, source, run[1], run[2], scratch, run[0]), runs)

    by_program: dict[Path, list[tuple[list[str] | None, str | None]]] = {}
    for (_, program, _), outcome in zip(runs, outcomes):
        by_program.setdefault(program.path, []).append(outcome)

    recorded: list[str] = []
    for program in programs:
        entries = by_program[program.path]
        succeeded = [inputs for inputs, _ in entries if inputs is not None]
        if not succeeded:
            relative_program = program.path.relative_to(source).as_posix()
            failures = "\n".join(failure.strip() for _, failure in entries if failure)
            raise CopyError(f"Could not build {relative_program} to discover its inputs; "
                            f"pass --ref <ref> to copy from a commit where it builds.\n{failures}")
        for inputs in succeeded:
            recorded.extend(inputs)

    excluded = [compiler.directory.resolve(), *(package.directory.resolve() for package in compiler.packages)]
    paths: set[str] = set()
    for entry in recorded:
        resolved = (source / Path(entry)).resolve()
        if not resolved.is_relative_to(source) or any(resolved.is_relative_to(root) for root in excluded):
            continue
        paths.add(resolved.relative_to(source).as_posix())
    return sorted(paths)


def is_project_directory(root: Path, relative: Path) -> bool:
    """Whether the directory holds programs, as probe.py selects them, and its path from `root` has no hidden part, no
    directory that holds programs above it and no library, which probe.py skips with its subtree, in it or above it."""
    above = [root / parent for parent in relative.parents if parent != Path(".")]
    return (holds_programs(root / relative) and not any(part.startswith(".") for part in relative.parts)
            and not any(holds_programs(directory) for directory in above)
            and not any(is_library(directory) for directory in [root / relative, *above]))


def holds_programs(directory: Path) -> bool:
    return directory.is_dir() and any(path.is_file() and (path.suffix == ".rcs" or is_project(path)) for path in directory.iterdir())


def is_library(directory: Path) -> bool:
    return directory.is_dir() and any(path.name.lower() == LIBRARY_MANIFEST for path in directory.iterdir() if path.is_file())


def manifests(directory: Path) -> list[Path]:
    return sorted(path for path in directory.iterdir() if path.is_file() and is_project(path)) or [directory]


def head_compiler(repo: Path) -> Compiler | None:
    print("Building this checkout's compiler.", file=sys.stderr, flush=True)
    return compiler_of(repo, build_all.build_cli(repo), lambda targets: packages(repo, targets))


def merge_base_compiler(repo: Path, commit: str) -> Compiler | None:
    base = base_compiler(diff_roms.cache_root("probe-cli"), commit, Path(build_all.__file__),
                         lambda out: build_base(repo, commit, out))
    if base is None:
        print("The merge base's compiler does not build.", file=sys.stderr)
    return base


def package_libraries(compiler: Compiler, target: str | None) -> tuple[Path, ...]:
    libraries = []
    for package in compiler.packages:
        library = package.directory / "retrosharp"
        manifest = json.loads((library / LIBRARY_MANIFEST).read_text(encoding="utf-8-sig"))
        declared = {key.lower(): value for key, value in manifest.items()}.get("targets")
        supported = [name for name in declared or [] if name and name.strip()]
        if not supported or target in supported:
            libraries.append(library)
    return tuple(libraries)


def compiler_of(checkout: Path, cli: list[str] | None,
                built_packages: Callable[[dict[str, build_all.Target]], tuple[Package, ...] | None]) -> Compiler | None:
    """The CLI of `checkout`, with the targets it lists and the packages `built_packages` builds for them, once it
    built; None when it does not build, lists no targets, or a package does not build."""
    if cli is None:
        return None
    targets = build_all.list_targets(checkout, cli)
    if targets is None:
        return None
    built = built_packages(targets)
    return None if built is None else Compiler(cli, Path(cli[-1]).parent, built, targets)


def packages(checkout: Path, targets: dict[str, build_all.Target]) -> tuple[Package, ...] | None:
    """Builds the plugin projects the checkout's game and sample manifests declare, as build_all.py does for their ROMs,
    and returns their staged packages; None, with the reason on stderr, when one does not build."""
    manifests = build_all.build_plugins(checkout, build_all.select_builds(checkout, [], None, targets))
    if manifests is None:
        return None
    return tuple(Package(project.stem, manifest.parent) for project, manifest in sorted(manifests.items()))


def build_base(repo: Path, commit: str, out: Path) -> int:
    print("Building the merge base's compiler.", file=sys.stderr, flush=True)
    with build_all.detached_checkout(repo, commit) as checkout:
        compiler = compiler_of(checkout, build_all.build_cli(checkout), lambda targets: packages(checkout, targets))
        if compiler is None:
            return 1
        shutil.copytree(compiler.directory, out / "cli")
        store_targets(out, compiler.targets)
        for package in compiler.packages:
            shutil.copytree(package.directory, out / "packages" / package.name)
        return 0


def store_targets(out: Path, targets: dict[str, build_all.Target]) -> None:
    """Writes `targets` into the cache entry `out` of the merge base's compiler, where base_compiler reads them."""
    (out / TARGETS_FILE).write_text(json.dumps([dataclasses.astuple(target) for target in targets.values()]))


def base_compiler(root: Path, commit: str, builder: Path, build: Callable[[Path], int]) -> Compiler | None:
    """The merge base's compiler: built once per commit by `build(out)`, which puts the CLI's output in out/cli, the
    targets it lists in out/targets.json and each plugin package in out/packages/<name>.

    The key also holds this script's bytes, since it decides that layout."""
    layout = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
    entry = diff_roms.cached(root, diff_roms.cache_key({"commit": commit, "kind": "cli", "layout": layout}, builder), build)
    if entry.directory is None:
        return None
    directory = entry.directory / "cli"
    staged = entry.directory / "packages"
    built = tuple(Package(package.name, package) for package in sorted(staged.iterdir())) if staged.is_dir() else ()
    targets = {row[0]: build_all.Target(*row) for row in json.loads((entry.directory / TARGETS_FILE).read_text())}
    return Compiler(["dotnet", str(directory / "RetroSharp.Cli.dll")], directory, built, targets)


def report(selection: Selection, targets: dict[str, build_all.Target], head: Compiler, base: Compiler | None,
           changed_only: bool, jobs: int, out: Path) -> str:
    """Checks every selected program with each compiler on `targets`, builds each result without an error into the
    compiler's directory under `out`, named by `targets` on both sides, and renders what they report and, with the base,
    how their ROMs differ."""
    compilers = [head] if base is None else [head, base]
    runs = [(program, target, side)
            for program in selection.programs
            for target in ([None] if program.project else targets)
            for side in range(len(compilers))]
    # The checks take their workers from the budget of cores that the mutation runs, ROM diffs and probes of every
    # checkout share: the free ones, up to `jobs` and at least one.
    outcomes = run_parallel(jobs, lambda run: check(compilers[run[2]], run[0], run[1], targets), runs)

    results: dict[Path, dict[str, list]] = {}
    for (program, target, side), outcome in zip(runs, outcomes):
        for result_target, result in outcome.items():
            if program.project and result_target not in targets and result_target != WHOLE_PROGRAM:
                continue
            key = target or result_target
            results.setdefault(program.path, {}).setdefault(key, [None] * len(compilers))[side] = result

    directories = [out / side for side in SIDES[:len(compilers)]]
    for directory in directories:
        shutil.rmtree(directory, ignore_errors=True)
    # A result of the whole program, which failed before any target compiled, names no target to build.
    builds = [(program, target, side)
              for program in selection.programs
              for target, sides in results.get(program.path, {}).items() if target != WHOLE_PROGRAM
              for side, result in enumerate(sides) if builds_rom(result)]
    failures = run_parallel(jobs, lambda run: build(compilers[run[2]], run[0], targets[run[1]], directories[run[2]]),
                            builds)
    for (program, target, side), failure in zip(builds, failures):
        if failure is not None:
            results[program.path][target][side] = {**results[program.path][target][side], "build": failure}

    diffs = None if base is None else diff_roms.compare(directories[1], directories[0], diff_roms.extensions(targets),
                                                        diff_roms.OWNERS_SHOWN,
                                                        {rom_name(p, targets[t]) for p, t, _ in builds})
    changed_roms = {diff.name for diff in diffs or [] if diff.status == "changed"}
    roms: dict[Path, set[str]] = {}
    for program, target, _ in builds:
        if rom_name(program, targets[target]) in changed_roms:
            roms.setdefault(program.path, set()).add(target)
    return render(selection, results, roms, base is not None, changed_only) + locations(directories, diffs)


def builds_rom(result: dict | None) -> bool:
    """Whether a program-target result is one a build makes a ROM of: checked, with no error."""
    return (result is not None and "timeout" not in result and "crash" not in result and not result["error"]
            and not result["errors"]
            and all(severity(diagnostic) == "warning" for diagnostic in [*result["diagnostics"], *result["targetDiagnostics"]]))


def severity(diagnostic: dict) -> str:
    return SEVERITIES.get(diagnostic.get("severity"), "error")


def rom_name(program: Program, target: build_all.Target) -> str:
    """The path of the program's ROM for `target` in a side's directory: its label, unique and relative, followed by
    the target's extension, so that it names the program as the report does."""
    return program.label + target.rom_extension


def build(compiler: Compiler, program: Program, target: build_all.Target, directory: Path) -> str | None:
    """Builds the program's ROM for `target`, with its sidecars, into `directory`, as `check` runs it; None when it
    built, else the first line of what the CLI said, with paths as `check` prints them."""
    name = Path(rom_name(program, target))
    rom = build_all.RomBuild(name.parent.as_posix(), name.name.removesuffix(target.rom_extension), target,
                             program.path, library_paths=package_libraries(compiler, target.id))
    rom.rom(directory).parent.mkdir(parents=True, exist_ok=True)
    failure = build_all.compile_rom(program.path.parent, compiler.command, directory, rom, set(BUILD_OUTPUTS),
                                    timeout_seconds=TIMEOUT_SECONDS, announce=False)
    if failure is None:
        return None
    said = [line.strip() for line in failure.splitlines()[1:] if line.strip()]
    return anonymous(said[0] if said else "the build failed with no output", path_prefixes(compiler, program))


def locations(directories: list[Path], diffs: list[diff_roms.RomDiff] | None) -> str:
    """Where the ROMs are and, with the base, how the two sides' ROMs differ, as diff_roms.py prints it."""
    where = f"ROMs, symbols and build reports: {directories[0]}"
    if diffs is None:
        return f"{where}.\n"
    return f"{where}; the merge base's: {directories[1]}.\n\n{diff_roms.render(diffs)}\n"


def select(paths: list[Path]) -> Selection:
    """The programs the paths name or hold; NoPrograms when a path is missing or none is selected."""
    missing = [str(path) for path in paths if not path.exists()]
    if missing:
        raise NoPrograms(f"No such file or directory: {', '.join(missing)}")
    others = [str(path) for path in paths if path.is_file() and path.suffix != ".rcs" and not is_project(path)]
    if others:
        raise NoPrograms(f"Not a .rcs file or a project manifest: {', '.join(others)}")
    # Each program's label is its path from the directory that holds every path given, so labels are unique; with one
    # directory given, they start with its name. Both are absolute paths that follow no link, so a program a link names
    # is labelled by the link.
    base = Path(os.path.commonpath([os.path.dirname(os.path.abspath(path)) for path in paths]))
    selection = Selection()
    for path in paths:
        if path.is_file():
            selection.programs.append(Program(path.resolve(), label(base, path), is_project(path)))
        else:
            walk(base, path, selection)
    unique = {program.path: program for program in selection.programs}
    selection.programs = sorted(unique.values(), key=lambda program: program.label)
    if not selection.programs:
        raise NoProgramSelected("No probe program selected: give .rcs files, project manifests or directories that hold them.")
    return selection


def is_repository_copy(directory: Path) -> bool:
    """Whether the directory is a copy of the repository, which walk skips: it holds the root solution, as every clone,
    worktree and export does."""
    return (directory / suite.SOLUTION).is_file()


def enters(path: Path) -> bool:
    """Whether walk goes into this entry of a directory it walks: a directory neither hidden nor build output."""
    return path.is_dir() and not path.name.startswith(".") and path.name not in SKIPPED_DIRECTORIES


def walk(base: Path, directory: Path, selection: Selection) -> None:
    files = sorted(path for path in directory.iterdir() if path.is_file())
    if is_library(directory) or is_repository_copy(directory):
        return
    projects = [path for path in files if is_project(path)]
    if projects:
        selection.programs.extend(Program(path.resolve(), label(base, path), True) for path in projects)
        selection.project_sources += sum(1 for _ in directory.rglob("*.rcs"))
        return
    selection.programs.extend(Program(path.resolve(), label(base, path), False) for path in files if path.suffix == ".rcs")
    for child in sorted(path for path in directory.iterdir() if enters(path)):
        walk(base, child, selection)


def label(base: Path, path: Path) -> str:
    """The program's path from `base`, the directory that holds every path given, through any link it is reached by."""
    return Path(os.path.abspath(path)).relative_to(base).as_posix()


def is_project(path: Path) -> bool:
    name = path.name.lower()
    return name == "retrosharp.json" or name.endswith(".retrosharp.json")


def check(compiler: Compiler, program: Program, target: str | None, selected: dict[str, build_all.Target]) -> dict[str, dict]:
    paths = package_libraries(compiler, target)
    results = run_check(compiler, program, target, paths)
    # Let the CLI read the project (including comments, singular target and invalid manifests).
    if target is None:
        for name in results:
            if name in selected and (extra := package_libraries(compiler, name)) != paths:
                results[name] = run_check(compiler, program, name, extra)[name]
    return results


def run_check(compiler: Compiler, program: Program, target: str | None, paths: tuple[Path, ...]) -> dict[str, dict]:
    """What `compiler` reports for `program`, per target (WHOLE_PROGRAM when it failed before any target compiled)."""
    libraries = [argument for library in paths for argument in ("--lib-path", str(library))]
    command = [*compiler.command, "check", "--json", *(["--target", target] if target else []), *libraries, str(program.path)]
    try:
        result = subprocess.run(command, cwd=program.path.parent, capture_output=True, text=True, timeout=TIMEOUT_SECONDS)
    except subprocess.TimeoutExpired:
        return {target or WHOLE_PROGRAM: {"timeout": TIMEOUT_SECONDS}}
    try:
        report = json.loads(result.stdout)
    except json.JSONDecodeError:
        first = next((line.strip() for line in result.stderr.splitlines() if line.strip()), "no output")
        return {target or WHOLE_PROGRAM: {"crash": result.returncode, "line": first}}

    report = anonymous(report, path_prefixes(compiler, program))
    before = {"error": report.get("error"), "diagnostics": report.get("diagnostics", [])}
    if not report.get("targets"):
        return {target or WHOLE_PROGRAM: {**before, "errors": [], "targetDiagnostics": []}}
    return {entry["target"]: {**before, "errors": entry.get("errors", []), "targetDiagnostics": entry.get("diagnostics", [])}
            for entry in report["targets"]}


def path_prefixes(compiler: Compiler, program: Program) -> dict[str, str]:
    """What `anonymous` replaces each directory's paths with: <compiler> for the compiler's, <name> for a package's, and
    nothing for the program's."""
    return {f"{compiler.directory}/": "<compiler>/",
            **{f"{package.directory}/": f"<{package.name}>/" for package in compiler.packages},
            f"{program.path.parent}/": ""}


def anonymous(value, prefixes: dict[str, str]):
    """`value` with each path under the compiler's directory starting at <compiler>, each under a package's at <name>,
    and each under the program's directory relative to it, wherever a string holds one, so that both compilers' reports
    compare equal and print short."""
    if isinstance(value, str):
        for prefix, replacement in prefixes.items():
            value = value.replace(prefix, replacement)
        return value
    if isinstance(value, list):
        return [anonymous(item, prefixes) for item in value]
    if isinstance(value, dict):
        return {key: anonymous(item, prefixes) for key, item in value.items()}
    return value


def render(selection: Selection, results: dict[Path, dict[str, list]], changed_roms: dict[Path, set[str]], compared: bool,
           changed_only: bool) -> str:
    lines: list[str] = []
    pairs = changes = 0
    empty: list[str] = []
    for program in selection.programs:
        by_target = results.get(program.path, {})
        if not by_target:
            empty.append(program.label)
            continue
        # Each group of targets shares its sides' results and whether its ROM changed.
        groups: dict[str, list[str]] = {}
        for target, sides in by_target.items():
            key = {"sides": sides, "rom": target in changed_roms.get(program.path, set())}
            groups.setdefault(json.dumps(key, sort_keys=True), []).append(target)
        pairs += len(by_target)
        program_changes = sum(len(targets) for key, targets in groups.items() if changed(json.loads(key)))
        changes += program_changes
        if changed_only and not program_changes:
            continue
        shown = [(json.loads(key), targets) for key, targets in groups.items()
                 if not changed_only or changed(json.loads(key))]
        lines.append(program.label)
        width = max(len(" ".join(targets)) for _, targets in shown)
        mark_width = len("CHANGED") if any(changed(group) for group, _ in shown) else len("same")
        for group, targets in shown:
            sides = group["sides"]
            names = " ".join(targets).ljust(width)
            if not compared:
                lines.extend(outcome_lines(f"  {names}  ", sides[0]))
                continue
            mark = "CHANGED" if changed(group) else "same"
            lines.extend(outcome_lines(f"  {names}  {mark.ljust(mark_width)}  ", sides[0]))
            if differs(sides):
                lines.extend(outcome_lines(f"  {' ' * width}  {'base'.ljust(mark_width)}  ", sides[1]))
            if group["rom"]:
                lines.append(f"  {' ' * width}  {'ROM'.ljust(mark_width)}  changed")
    count = len(selection.programs) - len(empty)
    lines.append(f"{count} program{'s' if count != 1 else ''}, {pairs} program-target result{'s' if pairs != 1 else ''}.")
    if compared:
        lines.append(f"{changes} of {pairs} program-target results differ from the merge base.")
    if selection.project_sources:
        one = selection.project_sources == 1
        lines.append(f"{selection.project_sources} .rcs file{'' if one else 's'} under project directories "
                     f"{'is' if one else 'are'} not checked on {'its' if one else 'their'} own.")
    if empty:
        lines.append(f"Projects with none of the selected targets: {', '.join(empty)}.")
    return "\n".join(lines) + "\n"


def differs(sides: list) -> bool:
    return len(sides) > 1 and sides[0] != sides[1]


def changed(group: dict) -> bool:
    """Whether a group's targets differ from the merge base: by what the compilers report, or by their ROMs' bytes."""
    return differs(group["sides"]) or group["rom"]


def outcome_lines(prefix: str, outcome: dict | None) -> list[str]:
    if outcome is None:
        return [f"{prefix}not checked"]
    if "timeout" in outcome:
        return [f"{prefix}timed out after {outcome['timeout']} s"]
    if "crash" in outcome:
        return [f"{prefix}crashed (exit {outcome['crash']}): {bounded(outcome['line'])}"]
    items = [("error", f"error {bounded(outcome['error'])}")] if outcome["error"] else []
    items += [("error", f"error {bounded(line)}") for message in outcome["errors"] for line in message.splitlines()[:1]]
    items += [(severity(diagnostic), diagnostic_line(diagnostic))
              for diagnostic in [*outcome["diagnostics"], *outcome["targetDiagnostics"]]]
    items += [("error", f"error {bounded(outcome['build'])}")] if "build" in outcome else []
    if not items:
        return [f"{prefix}ok"]
    errors = sum(1 for severity, _ in items if severity == "error")
    warnings = len(items) - errors
    counts = [f"{n} {name}{'s' if n != 1 else ''}" for n, name in ((errors, "error"), (warnings, "warning")) if n]
    shown = [f"    {text}" for _, text in items[:DIAGNOSTICS_SHOWN]]
    if len(items) > DIAGNOSTICS_SHOWN:
        shown.append(f"    … and {len(items) - DIAGNOSTICS_SHOWN} more")
    return [f"{prefix}{', '.join(counts)}", *shown]


def diagnostic_line(diagnostic: dict) -> str:
    severity = SEVERITIES.get(diagnostic.get("severity"), str(diagnostic.get("severity")))
    place = diagnostic.get("path") or ""
    start = (diagnostic.get("range") or {}).get("start")
    if start:
        place = f"{place}:{start['line'] + 1}:{start['column'] + 1}"
    return " ".join(part for part in (severity, diagnostic.get("code") or "", place, bounded(diagnostic.get("message", ""))) if part)


def bounded(text: str) -> str:
    text = " ".join(text.split())
    return text if len(text) <= MESSAGE_LIMIT else text[:MESSAGE_LIMIT - 1] + "…"


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
