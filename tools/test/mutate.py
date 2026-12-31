#!/usr/bin/env python3
"""Run a change's mutation checks from a JSON spec.

  python3 $TMP/issue.py mutate $TMP/mutations.json [--only NAME ...]

Spec entries:
  {"name": "drop-guard", "file": "src/RetroSharp.Core/Folder.cs",
   "old": "if (value < 0)", "new": "if (value < -1)",
   "project": "Core", "filter": "FolderTests"}

`name` is unique ([A-Za-z0-9][A-Za-z0-9._-]*); `file` is relative to the checkout;
`old` occurs once; `project` is a string or list as in `suite.py --project`; `filter`
is optional (set it for slow projects). Runs in detached slot checkouts with uncommitted
changes copied, never editing the working tree, with one unmutated baseline per
(projects, filter) setting the hang limit. Outcomes: KILLED, HUNG, CRASHED (caught),
SURVIVED, BUILD FAILED, SITE NOT FOUND, SITE NOT UNIQUE, NOT RUN. Full runs write
<work>/owed.json for `issue.py submit`. Exit codes: 0 all caught; 1 missed; 2 bad spec.
"""

from __future__ import annotations

import argparse
import contextlib
import importlib.util
import json
import os
import queue
import re
import shutil
import subprocess
import sys
import threading
import time
from collections import Counter
from collections.abc import Callable, Iterator
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from functools import partial
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "agent"))

import issue  # noqa: E402
import suite  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
FIELDS = {"name", "file", "old", "new", "project", "filter"}
# The hang limit of a mutation's tests, from the seconds of their unmutated run.
FACTOR = 10
FLOOR_SECONDS = 30
CEILING_SECONDS = 600
CAUGHT = ("KILLED", "HUNG", "CRASHED")
# The details a mutation's report shows, as many as suite.failure_entries gives for the failing tests; the log holds
# the rest.
SHOWN = suite.FAILURES_SHOWN + 1


class Refused(Exception):
    """A bad spec or a state the tool must not run in; the message says why."""


@dataclass(frozen=True)
class Entry:
    name: str
    file: str
    old: str
    new: str
    projects: tuple[str, ...]
    filter: str | None


@dataclass
class Outcome:
    label: str
    details: list[str]
    # The log of the run, shown for an outcome that was not caught.
    log: Path | None = None


def main(argv: list[str], root: Path = ROOT) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("spec", type=Path, help="JSON list of {name, file, old, new, project, filter}")
    parser.add_argument("--only", action="append", default=[], metavar="NAME", help="run this entry; repeatable")
    parser.add_argument("--out", type=Path, help="work directory for the logs (default: <checkout>/out/mutate)")
    args = parser.parse_args(argv)
    work = (args.out or root / "out" / "mutate").resolve()
    # Only a run that judges every mutation says what it leaves to settle.
    (work / issue.MUTATE_OWED).unlink(missing_ok=True)
    try:
        entries = select(load_spec(args.spec, root), args.only)
        work.mkdir(parents=True, exist_ok=True)
        suite.stop_on_signals()
        # The test hosts of a suite.py that a stop kills are found and killed too.
        suite.adopt_orphans()
        # The judge, suite.py with the issue.py it imports, laid out as in tools/.
        for tool in ("test/suite.py", "agent/issue.py"):
            (work / "runner" / tool).parent.mkdir(parents=True, exist_ok=True)
            (work / "runner" / tool).write_text((root / "tools" / tool).read_text(encoding="utf-8"), encoding="utf-8")
        return run(root, work, work / "runner" / "test" / "suite.py", entries)
    except Refused as error:
        print(error)
        return 2
    except KeyboardInterrupt:
        print("Interrupted.")
        return 1


@dataclass
class Stop:
    """Stop flag and lock so no suite.py starts after a stop kills running ones."""
    lock: threading.Lock = field(default_factory=threading.Lock)
    stopped: bool = False


@contextlib.contextmanager
def in_checkouts(root: Path, names: list[str], workers: int, stop: Stop) -> Iterator[tuple[dict[str, Path], ThreadPoolExecutor]]:
    """Temporary detached HEAD checkouts synced with uncommitted files and a worker pool; kills strays on error."""
    with issue.detached_checkouts(root, "HEAD", names) as checkouts:
        pool = ThreadPoolExecutor(workers)
        try:
            for checkout in checkouts.values():
                copy_changes(root, checkout)
            yield checkouts, pool
        except BaseException:
            with stop.lock:
                stop.stopped = True
            suite.stop_strays()
            # A suite.py it killed left the temporary directory of its tests.
            for checkout in checkouts.values():
                shutil.rmtree(suite.temporary_directory(results(checkout)), ignore_errors=True)
            raise
        finally:
            pool.shutdown(cancel_futures=True)


def results(checkout: Path) -> Path:
    """The results directory of the suite.py runs in checkout."""
    return checkout.resolve() / "out" / "test-results"


def copy_changes(root: Path, checkout: Path) -> None:
    """Sync uncommitted and untracked files from root into checkout."""
    for entry in suite.git(root, "status", "--porcelain", "-z", "--untracked-files=all", "--no-renames").split("\0"):
        if not entry:
            continue
        source, target = root / entry[3:], checkout / entry[3:]
        if source.is_file():
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, target)
        else:
            target.unlink(missing_ok=True)


def load_spec(path: Path, root: Path) -> list[Entry]:
    try:
        spec = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise Refused(f"Cannot read the spec {path}: {error}")
    if not isinstance(spec, list) or not spec:
        raise Refused("The spec must be a non-empty JSON list of {name, file, old, new, project, filter}.")
    entries: list[Entry] = []
    for item in spec:
        where = f"Spec entry {item.get('name') if isinstance(item, dict) else item!r}"
        if not isinstance(item, dict) or not {"name", "file", "old", "new", "project"} <= item.keys() or not item.keys() <= FIELDS:
            raise Refused(f"{where}: give exactly name, file, old, new, project and optionally filter.")
        projects = item["project"] if isinstance(item["project"], list) else [item["project"]]
        texts = [item["name"], item["file"], item["old"], item["new"], *projects] + ([item["filter"]] if "filter" in item else [])
        if not projects or not all(isinstance(text, str) for text in texts):
            raise Refused(f"{where}: every field is a string, and project a string or a non-empty list of them.")
        if not NAME.fullmatch(item["name"]) or any(entry.name == item["name"] for entry in entries):
            raise Refused(f"{where}: a name is unique and made of letters, digits, '.', '_' and '-', starting with a letter or digit.")
        if not item["old"] or item["old"] == item["new"]:
            raise Refused(f"{where}: old must be non-empty and differ from new.")
        target = (root / item["file"]).resolve()
        if not target.is_relative_to(root.resolve()) or not target.is_file():
            raise Refused(f"{where}: {item['file']} is not a file of the checkout {root}.")
        entries.append(Entry(item["name"], item["file"], item["old"], item["new"], tuple(projects), item.get("filter")))
    return entries


def select(entries: list[Entry], only: list[str]) -> list[Entry]:
    unknown = sorted(set(only) - {entry.name for entry in entries})
    if unknown:
        raise Refused(f"--only names no entry of the spec: {', '.join(unknown)}.")
    return [entry for entry in entries if not only or entry.name in only]


def run(root: Path, work: Path, runner: Path, entries: list[Entry]) -> int:
    """Run baselines then mutations across slot checkouts, reporting outcomes in spec order."""
    outcomes: dict[str, Outcome] = {}
    runnable: list[Entry] = []
    for entry in entries:
        count = read(root / entry.file).count(entry.old)
        if count == 1:
            runnable.append(entry)
        else:
            outcomes[entry.name] = Outcome("SITE NOT FOUND" if count == 0 else "SITE NOT UNIQUE", [f"old occurs {count} times in {entry.file}"])
            report(entry.name, outcomes[entry.name], None)
    if runnable:
        slots = min(len(runnable), suite.default_jobs())
        jobs = max(1, suite.default_jobs() // slots)
        print(f"{len(runnable)} mutation(s), {slots} at once, each in a checkout of its own whose suite.py runs {jobs} job(s) at once.", flush=True)
        stop = Stop()
        free: queue.SimpleQueue[Path] = queue.SimpleQueue()
        with in_checkouts(root, [f"slot-{number}" for number in range(1, slots + 1)], slots, stop) as (checkouts, pool):
            for checkout in checkouts.values():
                free.put(checkout)

            def in_a_slot(task: Callable[[Path], object]):
                # A worker always finds a slot free: there are as many of each.
                checkout = free.get()
                try:
                    return task(checkout)
                finally:
                    free.put(checkout)

            # Every group's unmutated run is submitted before any mutation, so each one has started, in a slot, before a
            # mutation's worker waits for it, holding none.
            limits = {}
            for number, group in enumerate(dict.fromkeys((entry.projects, entry.filter) for entry in runnable), 1):
                print(f"Unmutated run of {describe(group)}...", flush=True)
                limits[group] = pool.submit(in_a_slot, partial(hang_limit, work / f"baseline-{number}.log", runner, group, jobs, stop))

            def judged(entry: Entry) -> tuple[Outcome, float | None]:
                limit = limits[(entry.projects, entry.filter)].result()
                if isinstance(limit, Outcome):
                    return limit, None
                started = time.monotonic()
                return in_a_slot(partial(mutate, work=work, runner=runner, entry=entry, limit=limit, jobs=jobs, stop=stop)), time.monotonic() - started

            judging = [(entry, pool.submit(judged, entry)) for entry in runnable]
            for entry, outcome in judging:
                outcomes[entry.name], seconds = outcome.result()
                report(entry.name, outcomes[entry.name], seconds)
    missed = [entry.name for entry in entries if outcomes[entry.name].label not in CAUGHT]
    caught = len(outcomes) - len(missed)
    print(f"{caught} of {len(outcomes)} caught." + (f" Not caught: {', '.join(missed)}." if missed else ""))
    write_owed(work, Counter(outcomes[name].label for name in missed))
    return 1 if missed else 0


def write_owed(work: Path, owed: dict[str, int]) -> None:
    """Record uncaught mutation counts in <work>/owed.json for issue.py submit."""
    issue.record(work / issue.MUTATE_OWED, {label: count for label, count in owed.items() if count})


def hang_limit(log: Path, runner: Path, group: tuple[tuple[str, ...], str | None], jobs: int, stop: Stop, checkout: Path) -> float | Outcome:
    """Compute a group's hang limit from its unmutated baseline run, or NOT RUN if it fails."""
    summary = run_suite(checkout, runner, group, None, jobs, log, stop)
    baseline = judge(summary, log)
    if baseline.label != "SURVIVED":
        return Outcome("NOT RUN", [f"the unmutated run of {describe(group)} did not pass: {baseline.label}", *baseline.details], log)
    seconds = max(project["seconds"] for project in summary["projects"])
    return min(CEILING_SECONDS, max(FLOOR_SECONDS, FACTOR * seconds))


def mutate(checkout: Path, work: Path, runner: Path, entry: Entry, limit: float, jobs: int, stop: Stop) -> Outcome:
    """Applies the entry's mutation in the checkout, runs its tests there and writes the file's text back."""
    path = checkout / entry.file
    original = read(path)
    write(path, original.replace(entry.old, entry.new, 1))
    log = work / f"{entry.name}.log"
    try:
        summary = run_suite(checkout, runner, (entry.projects, entry.filter), limit, jobs, log, stop)
    finally:
        write(path, original)
    outcome = judge(summary, log)
    outcome.log = log
    return outcome


def run_suite(
    checkout: Path, runner: Path, group: tuple[tuple[str, ...], str | None], limit: float | None, jobs: int, log: Path, stop: Stop
) -> dict | None:
    """Run the copied suite.py on group in checkout and return its JSON summary, or None."""
    summary = results(checkout) / suite.SUMMARY_FILE
    summary.unlink(missing_ok=True)
    projects, filter = group
    # The run takes the free cores of the budget, up to the share of the machine's that its jobs are of those suite.py
    # runs at once, and tells suite.py how many it got, which its test projects share.
    share = max(1, len(os.sched_getaffinity(0)) * jobs // suite.default_jobs())
    command = [sys.executable, str(runner), "focus", *[word for project in projects for word in ("--project", project)],
               "--jobs", str(jobs), "--warnings-not-errors"]
    command += ["--filter", filter] if filter else []
    command += ["--hang-minutes", str(limit / 60)] if limit else []
    with open(log, "w", encoding="utf-8") as handle, suite.cores(share, lambda: stop.stopped) as taken:
        with stop.lock:
            if stop.stopped:
                return None
            process = subprocess.Popen([*command, "--cores", str(taken)], cwd=checkout, stdout=handle, stderr=subprocess.STDOUT)
        process.wait()
    try:
        return json.loads(summary.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def judge(summary: dict | None, log: Path) -> Outcome:
    """The outcome of a run from its summary: every status suite.py gives a project maps to one."""
    if summary is None:
        lines = [line.strip() for line in log.read_text(encoding="utf-8", errors="replace").splitlines() if line.strip()]
        return Outcome("NOT RUN", ["suite.py did not start the tests:", *lines[-10:]])
    if summary["build_errors"]:
        return Outcome("BUILD FAILED", summary["build_errors"][:1])
    projects = summary["projects"]
    statuses = {project["status"] for project in projects}
    failures = suite.failure_entries([suite.TestFailure(**failure) for project in projects for failure in project["failures"]])
    running = [f"{project['status']}: {name}" for project in projects for name in project["unfinished"]]
    if "failed" in statuses:
        return Outcome("KILLED", failures + running)
    if "hung" in statuses:
        return Outcome("HUNG", running)
    if "crashed" in statuses:
        return Outcome("CRASHED", running)
    if "empty" in statuses or sum(project["passed"] + project["failed"] + project["skipped"] for project in projects) == 0:
        return Outcome("NOT RUN", ["the run ran no test"])
    return Outcome("SURVIVED", [])


def drop_bytecode(path: Path) -> None:
    """Removes a Python module's cached bytecode, which a write within the same second at the same size leaves valid."""
    if path.suffix == ".py":
        Path(importlib.util.cache_from_source(str(path))).unlink(missing_ok=True)


def read(path: Path) -> str:
    with open(path, encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with open(path, "w", encoding="utf-8", newline="") as handle:
        handle.write(text)
    drop_bytecode(path)


def describe(group: tuple[tuple[str, ...], str | None]) -> str:
    projects, filter = group
    return ", ".join(projects) + (f" --filter {filter}" if filter else "")


def report(name: str, outcome: Outcome, seconds: float | None) -> None:
    print("\n".join(outcome_lines(name, outcome, seconds)), flush=True)


def outcome_lines(name: str, outcome: Outcome, seconds: float | None) -> list[str]:
    """The lines that report an outcome: its label and name, then its details, and its log when it was not caught."""
    timing = f"  {suite.format_seconds(seconds)}" if seconds is not None else ""
    shown = outcome.details if len(outcome.details) <= SHOWN + 1 else [*outcome.details[:SHOWN], f"... and {len(outcome.details) - SHOWN} more"]
    return [f"{outcome.label:<16}{name}{timing}"] + [line for entry in shown + ([f"log: {outcome.log}"] if outcome.log and outcome.label not in CAUGHT else [])
                                                     for line in suite.indented(entry, "    ")]


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
