#!/usr/bin/env python3
"""Report how the current checkout's ROMs differ from those of its merge base.

Compare game and sample ROMs for the working tree and the merge base. Report
changed bytes per bank, size, segment owners, code changes, CPU estimates and
runtime arithmetic loops when supported by both sides' build reports.

A public run exits 3 if no ROM input changed. With no ids it narrows the build
using the merge base's input records when possible. It keeps up to eight base
builds by commit, selection and builder in $XDG_CACHE_HOME/retrosharp/rom-diff
(default ~/.cache/retrosharp/rom-diff). Delete the directory to clear it.

With RETROSHARP_PRIVATE_DIR, both sides also read its current games, overriding
public games of the same id. These runs always rebuild both sides without the
shared cache because the external files can change independently.

It is a diagnostic to run before opening a pull request, not a gate: it exits
0 whatever changed, 3 when it has nothing to build, and another non-zero code only
when a side fails to build. Use
--from-dirs to compare two existing directories of ROMs, such as build_all.py's or tools/agent/probe.py's. Either way
it builds the current checkout's CLI to get the ROM extensions. A raw --from-dirs comparison treats every file with
one of those extensions as a ROM, so use directories free of unrelated files such as Markdown documents.

--inputs builds nothing and prints a digest of what a run on HEAD reads from the checkout: each committed file a ROM
is built from, and the scripts it loads. issue.py takes it as the input of a version's checks, so that a version
whose digest is the last one's takes over that one's run.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import sys
import tempfile
import time
from collections.abc import Callable, Iterable
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "test"))
import build_all  # noqa: E402
import suite  # noqa: E402

BANK_SIZE = 0x4000
NES_HEADER_SIZE = 16
NES_CHR_BANK_SIZE = 0x2000
# The exit of a run whose change touches no file a ROM is built from: issue.py's NOTHING_TO_CHECK.
NOTHING_TO_CHECK = 3
# The project build_all.py builds, and the directories whose files it compiles or that build and compare the ROMs.
CLI = "RetroSharp.Cli"
ROM_SOURCES = ("sdk/", "games/", "samples/", "tools/roms/")


@dataclass
class RomDiff:
    name: str
    status: str
    base_size: int = 0
    head_size: int = 0
    lines: list[str] = field(default_factory=list)


@dataclass(frozen=True)
class Selection:
    """The ROMs a run compares, normalized once: both the build_all.py arguments and the cache key come from it."""
    target: str | None
    ids: tuple[str, ...]

    @staticmethod
    def of(target: str | None, ids: Iterable[str]) -> Selection:
        return Selection(target, tuple(sorted(set(ids))))

    @property
    def arguments(self) -> list[str]:
        return [*self.ids, *(["--target", self.target] if self.target else [])]


CACHE_ENTRIES = 8
# The code owner changes listed per ROM unless --owners says otherwise; tools/agent/probe.py lists as many.
OWNERS_SHOWN = 10


@dataclass(frozen=True)
class CacheEntry:
    """A cached build: where it is (none when the build failed), the build's exit status, and whether it was reused."""
    directory: Path | None
    status: int
    reused: bool


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/master", help="branch or commit to diff against; its merge base with HEAD is built (default: %(default)s)")
    parser.add_argument("--out", type=Path, help="work directory (default: <repo>/out/rom-diff)")
    parser.add_argument("--target", help="compare only this target, one the CLI lists (`retrosharp targets`)")
    parser.add_argument("--jobs", type=int, default=build_all.default_jobs(),
                        help="ROMs compiled in parallel per side, at most: the free cores of the shared budget (default: %(default)s)")
    parser.add_argument("--from-dirs", nargs=2, type=Path, metavar=("BASE", "HEAD"), help="compare two existing directories of ROMs instead of building")
    parser.add_argument("--owners", type=int, default=OWNERS_SHOWN, help="code owner changes listed per ROM (default: %(default)s)")
    parser.add_argument("ids", nargs="*", help="game or sample ids to compare (default: all)")
    parser.add_argument("--inputs", action="store_true", help="build nothing; print a digest of what a run on HEAD reads")
    args = parser.parse_args(argv)
    suite.stop_on_signals()

    repo = build_all.checkout_root().resolve()
    try:
        private = build_all.private_games(repo) if not args.from_dirs else {}
    except build_all.InvalidPrivateGames as error:
        print(error, file=sys.stderr)
        return 2
    if args.inputs:
        if private:
            print("Private games are external inputs. Cannot reuse checkout-only checks.", file=sys.stderr)
            return 2
        print(checkout_inputs(repo, can_change_roms(suite.load_projects(repo), manifest_plugin_projects(repo))))
        return 0

    # The ROMs the run compares, by their paths in a build_all.py output directory; None compares every one.
    compared: set[str] | None = None
    if args.from_dirs:
        base_dir, head_dir = (path.resolve() for path in args.from_dirs)
        targets = build_all.checkout_targets(repo)
        if targets is None:
            return 1
    else:
        work = (args.out or repo / "out" / "rom-diff").resolve()
        merge_base = build_all.merge_base(repo, args.base)
        if merge_base is None:
            return 2
        changed = suite.changed_paths(repo, merge_base)
        projects = suite.load_projects(repo, merge_base)
        inputs = list(filter(can_change_roms(projects, manifest_plugin_projects(repo, private)), changed))
        if not inputs and not private:
            print(f"Nothing to check: the change since the merge base with {args.base} ({len(changed)} path(s)) touches no file "
                  "a ROM is built from, so no ROM can differ and none is built.")
            return NOTHING_TO_CHECK
        targets = build_all.checkout_targets(repo)
        if targets is None:
            return 1
        head_dir = work / "head"
        # A narrowed run must not compare ROMs left by an earlier one.
        shutil.rmtree(head_dir, ignore_errors=True)
        # The builds take their jobs from the budget of cores that the mutation runs, ROM diffs and probes of every
        # checkout share: the free ones, up to --jobs and at least one, so a run beside a mutation run starts once a
        # core frees.
        with suite.cores(args.jobs, lambda: False) as taken:
            jobs = ["--jobs", str(taken)]

            def build_base(out: Path, arguments: list[str]) -> int:
                print(f"Building the merge base with {args.base}.", flush=True)
                with build_all.detached_checkout(repo, merge_base) as checkout:
                    return build_all.main([*arguments, *jobs, "--repo", str(checkout), "--out", str(out)])

            if private:
                directory = work / "base"
                shutil.rmtree(directory, ignore_errors=True)
                base = CacheEntry(directory, build_base(directory, Selection.of(args.target, args.ids).arguments), False)
            else:
                base = base_roms(cache_root(), merge_base, args.target, args.ids, Path(build_all.__file__), build_base)
            if base.status != 0:
                print(f"The merge base did not build (exit {base.status}).", file=sys.stderr)
                return base.status
            if base.reused:
                print(f"Reusing the ROMs of an earlier run for the merge base with {args.base}.", flush=True)
            base_dir = base.directory
            ids = args.ids
            if not ids and not private:
                ids = entries_reading(build_all.select_builds(repo, [], args.target, targets), base_dir, inputs,
                                      edited_content(repo, merge_base, inputs))
                if ids == []:
                    return NOTHING_TO_CHECK
                # The merge base built every ROM: compare those of the ids the records selected, whose manifest entries
                # the change leaves as they were (a changed manifest selects every one).
                if ids:
                    compared = {build.rom(Path()).as_posix()
                                for build in build_all.select_builds(repo, ids, args.target, targets)}
            selection = Selection.of(args.target, ids or ())
            print(f"Building the working tree, {taken} ROM(s) at once.", flush=True)
            status = build_all.main([*selection.arguments, *jobs, "--repo", str(repo), "--out", str(head_dir)])
            if status != 0:
                print(f"The current checkout did not build (exit {status}).", file=sys.stderr)
                return status

        # build_all writes ROMs directly under each kind. Sidecar directories
        # can contain files with ROM extensions, including Markdown prompts.
        if compared is None:
            compared = {f"{kind}/{path.name}" for side in (base_dir, head_dir)
                        for kind in build_all.KINDS for path in (side / kind).glob("*")}

    print()
    print(render(compare(base_dir, head_dir, extensions(targets), args.owners, compared)))
    return 0


def manifest_plugin_projects(repo: Path, private: dict[str, dict] | None = None) -> set[str]:
    """Project names of optional SDK plugins declared in games/ and samples/ manifests."""
    return {
        Path(project).stem
        for _, entry in build_all.entries(repo, private or {})
        for project in entry.get("pluginProjects", [])
    }


def can_change_roms(projects: dict[str, suite.Project], plugin_projects: Iterable[str] = ()) -> Callable[[str], bool]:
    """Whether a changed path can change a ROM build_all.py builds: a path of the CLI, an optional SDK plugin project
    referenced by a manifest, or of a project they reference, directly or not; a library, game, sample or ROM script;
    or a path that changes how every project builds."""
    roots = {CLI, *plugin_projects}
    cli = {name: projects[name] for name, referrers in suite.reverse_closure(projects).items() if roots & referrers}
    return lambda path: (path in suite.EVERYTHING
                         or path.startswith(ROM_SOURCES)
                         or bool(suite.owners_of(path, cli)))


def edited_content(repo: Path, merge_base: str, changed: list[str]) -> set[str]:
    """The changed paths that are files of the games and samples, under their kinds' directories but not a manifest,
    and that the checkout edits in place: present both at the merge base and in the working tree."""
    manifests = {build_all.manifest(kind) for kind in build_all.KINDS}
    content = [path for path in changed if path.startswith(tuple(f"{kind}/" for kind in build_all.KINDS))
               and path not in manifests and (repo / path).is_file()]
    if not content:
        return set()
    return set(suite.git(repo, "--literal-pathspecs", "ls-tree", "-r", "-z", "--name-only", merge_base, "--",
                         *content).split("\0")) - {""}


def entries_reading(builds: list[build_all.RomBuild], base_dir: Path, changed: list[str],
                    edited: set[str]) -> list[str] | None:
    """The ids of the games and samples of `builds` whose ROMs in base_dir, the merge base's, were built from a changed
    path, by the record build_all.py writes beside each ROM, which may be none; None, for every one, when a changed path
    is in no record, unless it is one of `edited`, the files of games and samples edited in place, which a build that
    did not read them reads only when a file it read changes, or when a ROM has no record of the version this reads.
    Prints which it selects and why."""
    records = {build: build_all.inputs_read(build.inputs(base_dir)) for build in builds}
    reads: dict[str, set[str]] = {}
    for build, inputs in records.items():
        reads.setdefault(build.id, set()).update(inputs or ())
    unread = [path for path in changed if path not in edited and not any(path in files for files in reads.values())]
    if unread:
        print(f"Comparing every ROM: no record of the files the merge base's ROMs were built from names {unread[0]}, "
              "as none names a file of the CLI, of the default SDK, a manifest or a file the change adds or deletes, "
              "so any ROM may differ.")
        return None
    if None in records.values():
        print(f"Comparing every ROM: the merge base's ROMs carry no record, of version {build_all.INPUTS_VERSION}, of the files "
              "they were built from.")
        return None
    ids = sorted(id for id, files in reads.items() if files.intersection(changed))
    if not ids:
        print("Nothing to check: no ROM of the merge base was built from a file the change touches, and each one a ROM "
              "could be built from is a file of a game or sample the change edits in place, so no ROM can differ and "
              "the working tree is not built.")
        return ids
    print(f"Comparing only {', '.join(ids)}: of the merge base's ROMs, only theirs were built from a file the change "
          "touches, so no other ROM can differ.")
    return ids


def checkout_inputs(repo: Path, reads: Callable[[str], bool]) -> str:
    """A digest of the files a run reads from the checkout at HEAD: the committed ones `reads` selects, and the scripts
    this process loaded from it, by their blob ids, so that adding, deleting or editing one moves it."""
    scripts = {Path(module.__file__).resolve().relative_to(repo).as_posix() for module in list(sys.modules.values())
               if getattr(module, "__file__", None) and Path(module.__file__).resolve().is_relative_to(repo)}
    entries = suite.git(repo, "ls-tree", "-r", "-z", "HEAD").split("\0")
    read = [entry for entry in entries if entry and ((path := entry.partition("\t")[2]) in scripts or reads(path))]
    return hashlib.sha256("\0".join(read).encode()).hexdigest()


def cache_root(name: str = "rom-diff") -> Path:
    # The XDG spec says a relative XDG_CACHE_HOME is invalid and ignored; an empty one is not absolute either.
    base = Path(os.environ.get("XDG_CACHE_HOME", ""))
    return (base if base.is_absolute() else Path.home() / ".cache") / "retrosharp" / name


def cache_key(fields: dict, builder: Path) -> str:
    """The key of a cached build: what it was built from, and the bytes of the script that builds it."""
    return hashlib.sha256(json.dumps({**fields, "builder": hashlib.sha256(builder.read_bytes()).hexdigest()},
                                     sort_keys=True).encode()).hexdigest()


def base_roms(root: Path, commit: str, target: str | None, ids: Iterable[str], builder: Path,
              build: Callable[[Path, list[str]], int]) -> CacheEntry:
    """The merge base's ROMs for a selection: the cached ones when an earlier run published them, else built by `build`.

    `build(out, arguments)` builds the selection into `out` with the build_all.py `arguments` and returns its exit
    status.
    """
    selection = Selection.of(target, ids)
    key = cache_key({"commit": commit, "target": selection.target, "ids": selection.ids}, builder)
    return cached(root, key, lambda out: build(out, selection.arguments))


def cached(root: Path, key: str, build: Callable[[Path], int]) -> CacheEntry:
    """The entry `key` of the cache `root`: the one an earlier run published, else built by `build(out)`.

    Only a successful build is published, by an atomic rename of its temporary directory to the key, and a published
    entry is never modified. Using an entry marks it as the most recent, and each publication deletes the entries of
    the root beyond the CACHE_ENTRIES most recently used, so the cache does not grow without bound.
    """
    entry = root / key
    if entry.is_dir():
        return reuse(entry)

    root.mkdir(parents=True, exist_ok=True)
    temporary = Path(tempfile.mkdtemp(prefix="building-", dir=root))
    try:
        status = build(temporary)
        if status != 0:
            return CacheEntry(None, status, False)
        try:
            temporary.rename(entry)
        except OSError:
            # Another run published the same key first: its build is the same, use it.
            if not entry.is_dir():
                raise
            return reuse(entry)
        touch(entry)
        prune(root)
        return CacheEntry(entry, 0, False)
    finally:
        shutil.rmtree(temporary, ignore_errors=True)


def reuse(entry: Path) -> CacheEntry:
    touch(entry)
    return CacheEntry(entry, 0, True)


def touch(entry: Path) -> None:
    now = time.time_ns()
    os.utime(entry, ns=(now, now))


def prune(root: Path) -> None:
    entries = sorted((path for path in root.iterdir() if path.is_dir() and not path.name.startswith("building-")),
                     key=lambda path: path.stat().st_mtime_ns, reverse=True)
    for stale in entries[CACHE_ENTRIES:]:
        shutil.rmtree(stale, ignore_errors=True)


def extensions(targets: dict[str, build_all.Target]) -> set[str]:
    """The extensions of the ROMs of `targets`, by which compare finds them."""
    return {target.rom_extension for target in targets.values()}


def compare(base_dir: Path, head_dir: Path, rom_extensions: set[str], owner_limit: int,
            roms: set[str] | None = None) -> list[RomDiff]:
    """The differences between the ROMs of two directories of ROMs, those with one of `rom_extensions` (rom_names):
    those of `roms`, by their paths in such a directory, or every one."""
    base_roms = rom_names(base_dir, rom_extensions, roms)
    head_roms = rom_names(head_dir, rom_extensions, roms)
    diffs = []
    for name in sorted(base_roms | head_roms):
        if name not in head_roms:
            diffs.append(RomDiff(name, "removed", base_size=(base_dir / name).stat().st_size))
            continue
        if name not in base_roms:
            diffs.append(RomDiff(name, "added", head_size=(head_dir / name).stat().st_size))
            continue

        base_rom = (base_dir / name).read_bytes()
        head_rom = (head_dir / name).read_bytes()
        diff = RomDiff(name, "unchanged" if base_rom == head_rom else "changed", len(base_rom), len(head_rom))
        base_report = load_report(base_dir / name)
        head_report = load_report(head_dir / name)
        if diff.status == "changed":
            diff.lines.extend(bank_lines(name, base_rom, head_rom))
            if base_report and head_report:
                diff.lines.extend(owner_lines(base_report, head_report))
                diff.lines.extend(code_owner_lines(base_report, head_report, owner_limit))
        if base_report and head_report:
            diff.lines.extend(cpu_lines(base_report, head_report))
            diff.lines.extend(arithmetic_lines(base_report, head_report))
        diffs.append(diff)
    return diffs


def rom_names(directory: Path, rom_extensions: set[str], roms: set[str] | None = None) -> set[str]:
    """The ROMs of a directory, the files with one of `rom_extensions` at any depth, by their paths in it: those of
    `roms`, or every one. build_all.py puts them in <kind>/, and tools/agent/probe.py at its programs' paths."""
    paths = directory.rglob("*") if roms is None else (directory / name for name in roms)
    return {path.relative_to(directory).as_posix() for path in paths if path.suffix in rom_extensions and path.is_file()}


def load_report(rom: Path) -> dict | None:
    path = rom.with_name(rom.name + ".build-report.json")
    if not path.exists():
        return None
    return json.loads(path.read_text(encoding="utf-8"))


def banks(name: str, rom: bytes) -> list[tuple[str, bytes]]:
    if name.endswith(".nes") and len(rom) >= NES_HEADER_SIZE:
        prg_size = rom[4] * BANK_SIZE
        prg = rom[NES_HEADER_SIZE:NES_HEADER_SIZE + prg_size]
        chr_ = rom[NES_HEADER_SIZE + prg_size:]
        return (
            [(f"PRG {index}", prg[offset:offset + BANK_SIZE]) for index, offset in enumerate(range(0, len(prg), BANK_SIZE))]
            + [(f"CHR {index}", chr_[offset:offset + NES_CHR_BANK_SIZE]) for index, offset in enumerate(range(0, len(chr_), NES_CHR_BANK_SIZE))]
        )
    return [(f"bank {index}", rom[offset:offset + BANK_SIZE]) for index, offset in enumerate(range(0, len(rom), BANK_SIZE))]


def bank_lines(name: str, base_rom: bytes, head_rom: bytes) -> list[str]:
    base_banks = dict(banks(name, base_rom))
    lines = []
    for bank, head_bytes in banks(name, head_rom):
        base_bytes = base_banks.get(bank, b"")
        changed = sum(1 for a, b in zip(base_bytes, head_bytes) if a != b) + abs(len(base_bytes) - len(head_bytes))
        if changed:
            lines.append(f"{bank}: {changed} byte(s) differ")
    return lines


def owner_lines(base_report: dict, head_report: dict) -> list[str]:
    def by_owner(report: dict) -> dict[str, int]:
        totals: dict[str, int] = {}
        for segment in report.get("segments", []):
            totals[segment["owner"]] = totals.get(segment["owner"], 0) + segment["length"]
        return totals

    base, head = by_owner(base_report), by_owner(head_report)
    lines = []
    for owner in sorted(base.keys() | head.keys()):
        before, after = base.get(owner, 0), head.get(owner, 0)
        if before != after:
            lines.append(f"segment {owner}: {before} -> {after} bytes ({after - before:+d})")
    return lines


# The first build report version whose codeOwners say which function or runtime routine each run of code bytes
# belongs to, as the compiler recorded it while emitting (BuildReportProjection.cs).
CODE_OWNERS_VERSION = 3

Run = tuple[int | None, int, int]


def code_owners(report: dict) -> dict[str, list[Run]] | None:
    """Each owner's runs of code (bank, address, length) in the report's order; None for a report without code owners."""
    if report.get("version", 0) < CODE_OWNERS_VERSION:
        return None
    owners: dict[str, list[Run]] = {}
    for run in report["codeOwners"]:
        owners.setdefault(run["owner"], []).append((run.get("bank"), run["address"], run["length"]))
    return owners


def code_owner_lines(base_report: dict, head_report: dict, limit: int) -> list[str]:
    base, head = code_owners(base_report), code_owners(head_report)
    if base is None or head is None:
        sides = " and ".join(side for side, owners in (("base", base), ("head", head)) if owners is None)
        reports = "reports predate" if base is None and head is None else "report predates"
        return [f"code owners: none to compare: the {sides} build {reports} version {CODE_OWNERS_VERSION}"]

    changes = []
    for owner in base.keys() | head.keys():
        if owner not in head:
            changes.append((size(base[owner]), f"code {owner}: removed ({size(base[owner])} bytes)"))
        elif owner not in base:
            changes.append((size(head[owner]), f"code {owner}: added ({size(head[owner])} bytes)"))
        elif size(base[owner]) != size(head[owner]):
            before, after = size(base[owner]), size(head[owner])
            runs = "" if len(base[owner]) == len(head[owner]) else f", {len(base[owner])} -> {len(head[owner])} runs"
            changes.append((abs(after - before), f"code {owner}: {before} -> {after} bytes ({after - before:+d}){runs}"))
        elif lengths(base[owner]) == lengths(head[owner]) and base[owner] != head[owner]:
            changes.append((0, f"code {owner}: moved {places(base[owner])} -> {places(head[owner])}"))
        elif base[owner] != head[owner]:
            # The same bytes split otherwise among the runs: each run's length says where they went.
            changes.append((0, f"code {owner}: runs {places(base[owner], True)} -> {places(head[owner], True)}"))
    changes.sort(key=lambda change: (-change[0], change[1]))
    lines = [line for _, line in changes[:limit]]
    if len(changes) > limit:
        lines.append(f"... {len(changes) - limit} more code owner change(s)")
    return lines


def size(runs: list[Run]) -> int:
    return sum(length for _, _, length in runs)


def lengths(runs: list[Run]) -> list[int]:
    return [length for _, _, length in runs]


def places(runs: list[Run], with_lengths: bool = False) -> str:
    return ", ".join(location(bank, address) + (f" ({length} bytes)" if with_lengths else "") for bank, address, length in runs)


def location(bank: int | None, address: int) -> str:
    return f"${address:04X}" if bank is None else f"{bank}:${address:04X}"


def cpu_lines(base_report: dict, head_report: dict) -> list[str]:
    base, head = base_report.get("cpuWork"), head_report.get("cpuWork")
    if not base or not head:
        return []

    lines = []
    if (base["knownLower"], base.get("knownUpper"), base["status"]) != (head["knownLower"], head.get("knownUpper"), head["status"]):
        lines.append(
            f"frame CPU ({head['unit']}): {cpu_range(base)} {base['status']} -> {cpu_range(head)} {head['status']}"
            f" of {head['frameWindow']}")
    base_contributors = {contributor["id"]: contributor for contributor in base.get("contributors", [])}
    head_contributors = {contributor["id"]: contributor for contributor in head.get("contributors", [])}
    for contributor in sorted(base_contributors.keys() | head_contributors.keys()):
        before, after = base_contributors.get(contributor), head_contributors.get(contributor)
        before_range = contributor_range(before)
        after_range = contributor_range(after)
        if before_range != after_range:
            lines.append(f"  {contributor}: {before_range} -> {after_range}")
    return lines


def arithmetic_lines(base_report: dict, head_report: dict) -> list[str]:
    base, head = base_report.get("runtimeArithmetic"), head_report.get("runtimeArithmetic")
    if not base or not head:
        return []

    def by_function(arithmetic: dict) -> dict[str, tuple[int, int]]:
        return {function["function"]: (function["count"], function["worstCaseTotal"]) for function in arithmetic.get("functions", [])}

    before, after = by_function(base), by_function(head)
    lines = []
    for function in sorted(before.keys() | after.keys()):
        if before.get(function) != after.get(function):
            lines.append(
                f"runtime arithmetic {function} ({head['unit']}): {arithmetic_summary(before.get(function))}"
                f" -> {arithmetic_summary(after.get(function))}")
    return lines


def arithmetic_summary(entry: tuple[int, int] | None) -> str:
    if entry is None:
        return "none"
    count, total = entry
    return f"{count} {'loop' if count == 1 else 'loops'}, worst case {total}"


def cpu_range(work: dict) -> str:
    upper = work.get("knownUpper")
    return f"{work['knownLower']}..{'?' if upper is None else upper}"


def contributor_range(contributor: dict | None) -> str:
    if contributor is None:
        return "absent"
    upper = contributor.get("totalUpper")
    return f"{contributor['totalLower']}..{'?' if upper is None else upper}"


def render(diffs: list[RomDiff]) -> str:
    counts: dict[str, int] = {}
    for diff in diffs:
        counts[diff.status] = counts.get(diff.status, 0) + 1
    summary = ", ".join(f"{count} {status}" for status, count in sorted(counts.items()))
    lines = [f"ROM diff: {summary or 'no ROMs'}"]
    for diff in diffs:
        if diff.status == "unchanged" and not diff.lines:
            continue
        if diff.status == "added":
            lines.append(f"\n{diff.name}: added ({diff.head_size} bytes)")
        elif diff.status == "removed":
            lines.append(f"\n{diff.name}: removed ({diff.base_size} bytes)")
        else:
            size = f"{diff.head_size} bytes" if diff.base_size == diff.head_size else f"{diff.base_size} -> {diff.head_size} bytes"
            lines.append(f"\n{diff.name}: {diff.status} ({size})")
        lines.extend(f"  {line}" for line in diff.lines)
    return "\n".join(lines)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
