#!/usr/bin/env python3
"""Run RetroSharp's tests: the tests of what a change touches, the merge gate, or the whole suite.

  python3 tools/test/suite.py focus --list    # show the selection and why, run nothing
  python3 tools/test/suite.py focus --filter Camera   # the selection: cheap projects whole, the others narrowed
  python3 tools/test/suite.py focus --project GameBoy --filter Camera   # one project, narrowed
  python3 tools/test/suite.py focus --project tools/test   # the Python tests of a tool package
  python3 tools/test/suite.py focus --gate    # what the current change affects: the merge gate
  python3 tools/test/suite.py full --gate     # every project
  python3 tools/test/suite.py reach OLD NEW   # what the paths between two commits select, as JSON; runs nothing

focus selects tests from the checkout's diff with the merge base, including
untracked files. --since further restricts it to changes since a passing tree.
--gate serializes slow runs across checkouts. --filter without --project keeps
cheap projects and Python tests whole and adds relevant guards on slow ones.
See docs/workflow/Validation.md for selection and gate details.

Runs use Release with heap and hang limits. Python tests run beside the .NET
projects. A failure prevents new jobs from starting and stops jobs far from
completion. The run reaps orphaned processes, sparing the C# compiler server.
--private also builds the games in RETROSHARP_PRIVATE_DIR before testing.

Each run prints a line per project when it finishes, with its failing tests, and then the slowest tests and the slowest
test classes of the .NET projects, a class's time being its span in the run, from its first test's start to its last
test's end: xUnit runs the tests of an unmarked class one after another, so that a project ends no sooner than its
longest class, and those of a [LongRunning] class beside each other; the two lists share the lines --slowest gives. A
failing test is shown with the first lines of its message, where an assertion gives its expected and actual values, and
the first frame of its stack trace in the checkout's src/ (for a Python test, the innermost one in the checkout), the
first FULL_FAILURES of a project whole and the next ones by their first line. Full logs and TRX files stay under
out/test-results/, and every run that starts writes there SUMMARY_FILE: the build errors, or each project's status,
seconds, failing tests and the tests unfinished at a hang or crash, the Python tests included, for tools that read the
outcome as data (tools/test/mutate.py). Exit codes: 0 everything passed; 1 a test failed, hung or crashed, or no test
ran; 2 the build failed or the run could not start.
"""

from __future__ import annotations

import argparse
import contextlib
import ctypes
import fcntl
import hashlib
import io
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import tempfile
import time
import xml.etree.ElementTree as ElementTree
from dataclasses import dataclass, field
from datetime import datetime, timedelta
from functools import partial
from pathlib import Path, PurePosixPath
from typing import IO, AbstractSet, Callable, Iterator

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "agent"))

# Shared constants with issue.py (SUITE_SUMMARY, PYTHON_TESTS, LOG_TAIL_LINES).
import issue  # noqa: E402

SOLUTION = "RetroSharp.sln"
CONFIGURATION = "Release"
# The machine's lock, which a gate run of a project that is not cheap takes.
LOCK_FILE = Path("/tmp/retrosharp-tests.lock")
# The directory of the machine's budget of cores that the mutation runs of every checkout share (cores), and the
# environment variable that names another, as tests do.
CORES = Path("/tmp/retrosharp-cores")
CORES_VARIABLE = "RETROSHARP_CORES"
# The seconds of each test project's last whole run that ran tests, by full name, and the lock of its writers.
DURATIONS_FILE = Path("/tmp/retrosharp-test-durations.json")
# Projects under this duration run whole under `focus --filter` without `--project` (others run narrowed), and a
# still-running project within this many seconds of its end runs to completion after another fails.
CHEAP_SECONDS = 60
# The managed heap limit of each test process, in GB.
MEMORY_GB = 6
TRX_NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
GIB = 1 << 30
# How often a run checks whether its projects have ended.
POLL_SECONDS = 0.5
# Memory per test project that runs at once: a target's tests and the compilers they start reach about 3 GB,
# and the rest stays for the build, the system and the sessions.
MEMORY_PER_JOB = 12 * GIB
PR_SET_CHILD_SUBREAPER = 36
COMPILER_SERVER = "VBCSCompiler"

# This script, whose rules decide the selection: a pass under older rules says nothing about newer ones.
SELF = "tools/test/suite.py"

# Repository paths that test projects read at run time, by short project name (adding to projects that own/reference a
# path; [] means no test reads it; longest prefix wins). Tests reading C# source as text must be listed here so
# --since's cutoff still reaches them when build output is unchanged.
RUNTIME_DATA = {
    "src/": ["Architecture"],
    "src/RetroSharp.Sdk.Plugins.Portable2D/": ["Architecture", "Cli"],
    "games/": [],
    "samples/": ["AI.Host", "Architecture", "Cli", "Core", "CrossTarget", "FrameBudget", "FunctionalAcceptance", "GameBoy", "MasterSystem", "MegaDrive", "NES"],
    "validation/": ["Cli", "CrossTarget", "FunctionalAcceptance", "GameBoy", "MasterSystem", "NES", "Sdk.CompilerModel"],
    "validation/generated-code-performance/": ["FrameBudget", "FunctionalAcceptance"],
    "sdk/": ["Architecture", "Cli", "CrossTarget", "FrameBudget", "GameBoy", "LanguageServer", "MasterSystem", "NES"],
    "benchmarks/": ["Cli", "FrameBudget", "GameBoy", "MasterSystem", "NES"],
    "templates/": ["Cli", "CrossTarget", "GameBoy", "MasterSystem", "NES"],
    "docs/": ["Architecture"],
    "docs/history/": [],
    "docs/Portable2D": ["Architecture", "Cli"],
    "tools/": [],
    # The flow's production paths, whose lines the Architecture tests count against FlowCeiling.txt.
    "tools/agent/": ["Architecture"],
    "tools/test/": ["Architecture"],
    "tools/roms/": ["Architecture"],
    "tools/perf/": ["Architecture"],
    "tools/perf/default-script.json": ["Architecture", "FrameBudget"],
    "AGENTS.md": [],
    ".claude/": [],
    "deploy/": [],
    "deploy/ai/kubernetes/service.json": ["AI.Mcp"],
    ".dockerignore": [],
    "CONTRIBUTING.md": [],
    "llms.txt": [],
}

# Target codes in samples/manifest.json and benchmarks/manifest.json to their short test project name. Paths under a
# manifest entry's folder only reach its listed targets (plus CrossTarget when 2+ target projects apply), so target
# tests and cross-sample references must stay within the entry's declared targets; shared/unregistered paths and
# manifest edits fall back to all targets.
MANIFEST_TARGETS = {"gb": "GameBoy", "nes": "NES", "sms": "MasterSystem", "gg": "MasterSystem", "md": "MegaDrive"}
MANIFEST_DATA = {"samples/": ("samples/manifest.json", "samples"), "benchmarks/": ("benchmarks/manifest.json", "benchmarks")}

# The guards of a project: tests of a slow test project that check what a change to the project, or to a file it
# embeds, breaks without touching their own subject, so the filter written for the change never takes them. By short
# source project, then short test project, to --filter terms. When a change to the source selects the test project
# and --filter narrows it, focus runs them with the filter. Each costs seconds; measure one before adding it.
GUARDS = {
    # The guide's documents, which the CLI embeds, name only files the CLI ships.
    "Cli": {"Cli": ["GuideCommandTests"]},
    # A node the frontend builds or rebuilds keeps its span, and the catalog of value positions names it.
    "Parser": {"Cli": ["SpanInheritanceGuardTests", "ValuePositionTests.The_program_writes_every_expression_statement_and_target_the_language_has"]},
    "Language.Frontend": {"Cli": ["SpanInheritanceGuardTests", "ValuePositionTests.The_program_writes_every_expression_statement_and_target_the_language_has"]},
}

# Markdown files in folders that tests read are documentation, not inputs: only sample manifest checks name their
# READMEs. Explicit RUNTIME_DATA entries still apply.
MARKDOWN_DATA = {"samples/": ["Core"], "validation/": []}

# Repository paths that the Python tests of tools/<package>/tests read, by package or module ("*" means every package).
# A change inside tools/<package>/ always selects that package's tests.
PYTHON_DATA = {
    # The check of the tests' waits reads every test of tools/.
    "tools/": ["tools.test.tests.test_waits"],
    "tools/roms/": ["*"],
    "tools/test/": ["agent"],
    "tools/test/waits.py": ["agent", "roms"],
    "benchmarks/": ["perf", "assets"],
    "samples/": ["assets"],
    "validation/": ["assets"],
    "src/": ["test"],
    "deployer.yaml": ["sdk_stage"],
    SOLUTION: ["test"],
}

# Paths that change how every project builds.
EVERYTHING = ("global.json", "NuGet.Config", "Directory.Build.props", "Directory.Build.targets", "src/Directory.Packages.props", SOLUTION)

INCLUDE_PATTERN = re.compile(r"<(?:ProjectReference|Compile|Content|None)\b[^>]*?\bInclude=\"([^\"]+)\"", re.IGNORECASE)
EMBEDDED_PATTERN = re.compile(r"<EmbeddedResource\b[^>]*?\bInclude=\"([^\"]+)\"", re.IGNORECASE)
PROJECT_REFERENCE_PATTERN = re.compile(r"<ProjectReference\b[^>]*?\bInclude=\"([^\"]+)\"", re.IGNORECASE)
SOLUTION_PROJECT_PATTERN = re.compile(r'^Project\("[^"]+"\) = "([^"]+)", "([^"]+\.csproj)"', re.MULTILINE)
HANG_MESSAGE = "inactivity time"
FAILED_OUTCOMES = {"Failed", "Error", "Timeout", "Aborted"}
LABELS = {"passed": "PASS", "no tests": "NO TESTS", "empty": "EMPTY", "failed": "FAIL", "hung": "HUNG", "crashed": "CRASHED"}
# The outcome of a run that started, as data, under its results directory.
SUMMARY_FILE = issue.SUITE_SUMMARY
PYTHON_RESULT = issue.PYTHON_TESTS
# The time the Python runner gives one test of tools/, a few times the slowest of them, so that a test that waits
# without bound fails within one Bash call; --hang-minutes lowers it, never raises it.
PYTHON_TEST_SECONDS = 120
# The time the Python runner gives imports and module or class fixtures, which may build the CLI.
PYTHON_FIXTURE_SECONDS = 600
# What a failing test reports: the first lines and characters of its message, and the frame of the checkout's sources
# that threw. The first failures of a project are shown whole and the next ones by their first line, so that a failed
# project's block, the slowest tests and classes and the verdict fit the 40-line tail that issue.py wait prints.
MESSAGE_LINES = 6
MESSAGE_CHARS = 1000
FULL_FAILURES = 2
FAILURES_SHOWN = 9
# The test classes a run lists after its slowest tests, out of the lines --slowest gives both lists, so that the tail
# keeps its length: the longest class and those to compare it with.
SLOWEST_CLASSES = 3
SLOWEST_CLASSES_TITLE = "Slowest test classes, each from its first test's start to its last test's end:"
# A frame of a .NET stack trace with a source file, as the runtime writes it.
FRAME = re.compile(r"\s*at (?P<method>.+?) in (?P<path>.+):line (?P<line>\d+)\s*")
# Runs Python test modules and writes their results as JSON. A timer stays armed for the whole process, so a hang in a
# test, an import or a fixture ends it; each arming first writes the position and its deadline. The runner imports this
# script from the directory it is given, to be, as a run is, the subreaper of what it starts: a test that ends with a
# process it started still running, after a grace for what it just stopped, fails, and stop_strays kills that process.
PYTHON_RUNNER = """
import faulthandler, json, os, sys, time, traceback, unittest
LEFT_GRACE_SECONDS = 1
state, results, test_seconds, gap_seconds, patterns, tools, *modules = sys.argv[1:]
path, loaded = list(sys.path), set(sys.modules)
sys.path.insert(0, tools)
import suite
sys.path[:] = path
# The runner keeps its suite and the issue it imports to itself: a test that imports them bare gets its checkout's.
for name in set(sys.modules) - loaded:
    if (getattr(sys.modules[name], "__file__", None) or "").startswith(os.path.dirname(tools) + os.sep):
        del sys.modules[name]
test_seconds, gap_seconds = float(test_seconds), float(gap_seconds)
checkout = os.getcwd()
failed, failed_tests, seconds = [], set(), []
def note(test, case, message, frame=""):
    failed.append((test.id(), message, frame))
    if isinstance(case, unittest.TestCase):
        failed_tests.add(case.id())
def describe(err):
    # The exception's whole text, and the innermost frame of a file in the checkout.
    text = str(err[1]).strip()
    frames = [frame for frame in traceback.extract_tb(err[2]) if os.path.abspath(frame.filename).startswith(checkout + os.sep)]
    where = f"at {frames[-1].name} in {os.path.relpath(frames[-1].filename, checkout)}:line {frames[-1].lineno}" if frames else ""
    return err[0].__name__ + (": " + text if text else ""), where
def arm(position, seconds):
    with open(state + ".new", "w") as handle:
        json.dump({"position": position, "deadline": time.time() + seconds}, handle)
    os.replace(state + ".new", state)
    faulthandler.dump_traceback_later(seconds, exit=True)
def children():
    return {pid for pid, parent in suite.parents().items() if parent == os.getpid()}
def running(pids):
    # Those of pids, children of the runner, that still run, apart from the compiler server; it reaps those that ended.
    found = set()
    for pid in pids:
        try:
            if not suite.is_compiler_server(pid) and os.waitpid(pid, os.WNOHANG)[0] == 0:
                found.add(pid)
        except ChildProcessError:
            pass
    return found
def command_line(pid):
    try:
        with open(f"/proc/{pid}/cmdline", "rb") as handle:
            return handle.read().replace(b"\\0", b" ").decode(errors="replace").strip()
    except OSError:
        return str(pid)
class Result(unittest.TextTestResult):
    def startTest(self, test):
        arm(test.id(), test_seconds)
        self.started = time.monotonic()
        self.before = children()
        super().startTest(test)
    def stopTest(self, test):
        deadline = time.monotonic() + LEFT_GRACE_SECONDS
        while (left := running(children() - self.before)) and time.monotonic() < deadline:
            time.sleep(0.02)
        if left:
            commands = "; ".join(sorted(command_line(pid) for pid in left))
            suite.stop_strays(left)
            self.addFailure(test, (AssertionError, AssertionError(f"the test ended with processes it started still running, which the runner killed: {commands}"), None))
        super().stopTest(test)
        seconds.append((time.monotonic() - self.started, test.id()))
        arm("after " + test.id(), gap_seconds)
    def addFailure(self, test, err):
        super().addFailure(test, err)
        note(test, test, *describe(err))
    def addError(self, test, err):
        super().addError(test, err)
        note(test, test, *describe(err))
    def addSubTest(self, test, subtest, err):
        super().addSubTest(test, subtest, err)
        if err is not None:
            note(subtest, test, *describe(err))
    def addUnexpectedSuccess(self, test):
        super().addUnexpectedSuccess(test)
        note(test, test, "unexpected success")
suite.adopt_orphans()
arm("before the first test", gap_seconds)
loader = unittest.TestLoader()
if patterns := json.loads(patterns):
    loader.testNamePatterns = [pattern if "*" in pattern else "*" + pattern + "*" for pattern in patterns]
outcome = unittest.TextTestRunner(stream=sys.stderr, resultclass=Result).run(loader.loadTestsFromNames(modules))
faulthandler.cancel_dump_traceback_later()
with open(results, "w") as handle:
    json.dump({"ran": outcome.testsRun, "skipped": len(outcome.skipped), "failed": len(failed_tests), "failures": failed, "seconds": seconds}, handle)
"""


@dataclass
class Project:
    name: str
    path: PurePosixPath
    references: set[str] = field(default_factory=set)
    owned: list[PurePosixPath] = field(default_factory=list)
    # Files embedded as text: a change reaches the project's own tests, not the projects that depend on it.
    embedded: list[PurePosixPath] = field(default_factory=list)

    @property
    def is_test(self) -> bool:
        return self.name.endswith(".Tests")

    @property
    def short_name(self) -> str:
        return self.name.removeprefix("RetroSharp.").removesuffix(".Tests")


@dataclass
class TestFailure:
    name: str
    # The message as bounded_message bounds it, and the frame of the checkout's sources that threw, when there is one.
    message: str
    frame: str = ""


@dataclass
class ProjectResult:
    project: str
    status: str
    seconds: float
    passed: int = 0
    failed: int = 0
    skipped: int = 0
    failures: list[TestFailure] = field(default_factory=list)
    slowest: list[tuple[float, str]] = field(default_factory=list)
    # The seconds of each test class, from its first test's start to its last test's end.
    classes: dict[str, float] = field(default_factory=dict)
    unfinished: list[str] = field(default_factory=list)
    log: Path | None = None

    @property
    def ok(self) -> bool:
        return self.status in ("passed", "no tests")

    @property
    def total(self) -> int:
        return self.passed + self.failed + self.skipped


def argument_parser() -> argparse.ArgumentParser:
    """The command line of the script."""
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("mode", choices=["full", "focus"], help="full: every test project; focus: the projects the change affects")
    parser.add_argument("--base", default="origin/master", help="focus: branch or commit whose merge base the change is diffed against; the shared local master is often behind (default: %(default)s)")
    parser.add_argument("--since", metavar="TREE", help="focus: tree that passed the gate, with any master; only what the change selects both since it, with C# files that build to the same output there cut off, and since the merge base runs; issue.py's merge gate passes it")
    parser.add_argument("--list", action="store_true", help="print the selected projects and why, then stop")
    parser.add_argument("--project", action="append", default=[], metavar="NAME", help="run this test project instead of the selection, by name or short name (GameBoy), or the Python tests of a tool package, tools/<package> (tools/test); repeatable")
    parser.add_argument("--filter", help="dotnet test --filter expression for the projects --project names, or without --project for the selected projects that are not cheap, the others running whole; and for a tools/<package> given to --project, the same | alternatives, each a substring or glob of a test's name")
    strictness = parser.add_mutually_exclusive_group()
    strictness.add_argument("--gate", action="store_true", help="the merge gate, which issue.py runs for each version and at publish: when a project is not cheap, take turns on the machine with such gates of other checkouts")
    strictness.add_argument("--warnings-not-errors", action="store_true", help="build with compiler warnings that do not fail the build, as mutate.py does for its mutants (unreachable code after `if (false)`); the checkout's projects stay built that way until their files change")
    parser.add_argument("--no-build", action="store_true", help="reuse the existing Release build")
    parser.add_argument("--no-python", action="store_true", help="skip the Python tests of tools/")
    parser.add_argument("--private", action="store_true", help="also build all games in RETROSHARP_PRIVATE_DIR")
    parser.add_argument("--jobs", type=int, default=default_jobs(), help="test projects that run at once, never more than --cores, beside the Python tests (default: one per 12 GB of memory, here %(default)s)")
    parser.add_argument("--cores", type=int, default=len(os.sched_getaffinity(0)), help="the machine's cores this run has, which its test projects at once share evenly, as test threads and garbage-collector heaps; mutate.py passes the cores it took for the run (default: every core, here %(default)s)")
    parser.add_argument("--hang-minutes", type=float, default=10, help="time one test of a .NET project may run before it counts as hung; for a Python test of tools/ it only lowers PYTHON_TEST_SECONDS (default: %(default)s)")
    parser.add_argument("--memory-gb", type=float, default=MEMORY_GB, help="managed heap limit of each test process, so a runaway test fails with OutOfMemoryException instead of exhausting the machine (default: %(default)s)")
    parser.add_argument("--slowest", type=int, default=10, help="slowest tests and test classes to list, both lists together (default: %(default)s)")
    parser.add_argument("--out", type=Path, help="results directory (default: <checkout>/out/test-results)")
    return parser


def reach(argv: list[str]) -> int:
    """`reach OLD NEW`: prints, as JSON, what focus selects for the paths that differ between two commits or trees, by
    the checkout's rules, with the project files of the checkout and of both: its test projects and its Python test
    modules. It builds nothing, so it leaves out the cutoff of --since and selects at
    least what a gate since OLD would run; issue.py reads it to tell whether a gate's pass on OLD covers NEW."""
    parser = argparse.ArgumentParser(prog="suite.py reach", description=reach.__doc__, allow_abbrev=False)
    parser.add_argument("old")
    parser.add_argument("new")
    args = parser.parse_args(argv)
    root = checkout_root()
    changed = [path for path in git(root, "diff", "--name-only", "--no-renames", args.old, args.new).splitlines() if path]
    selection = sorted(select_tests(changed, load_projects(root, args.old, args.new), load_manifests(root, args.old, args.new)))
    print(json.dumps({"projects": selection, "python": select_python_tests(changed, python_test_modules(root))}))
    return 0


def main(argv: list[str]) -> int:
    if argv[:1] == ["reach"]:
        return reach(argv[1:])
    parser = argument_parser()
    args = parser.parse_args(argv)
    if args.memory_gb <= 0:
        parser.error("--memory-gb must be positive")
    if args.jobs <= 0:
        parser.error("--jobs must be positive")
    if args.cores <= 0:
        parser.error("--cores must be positive")
    if args.filter is not None and not args.filter.strip():
        print("--filter must not be empty: give the expression that selects the tests to run.")
        return 2

    try:
        root = checkout_root()
        focus = args.mode == "focus" and not args.project
        since = usable_tree(root, args.since) if focus and args.since else None
        # What the change is diffed against: the merge base with --base, and the tree since when there is one.
        base = git(root, "merge-base", "HEAD", args.base).strip() if focus else None
        references = [reference for reference in (base, since) if reference]
        projects = load_projects(root, *references)
        manifests = load_manifests(root, *references)
        test_projects = sorted(name for name, project in projects.items() if project.is_test)
        discovered_python = python_test_modules(root)
        guards: dict[str, list[str]] = {}
        if not focus:
            selection = {name: ["full suite"] for name in test_projects}
            python_modules = discovered_python
        else:
            changed = changed_paths(root, base)
            print(f"{len(changed)} changed path(s) since the merge base with {args.base}.")
            selection = select_tests(changed, projects, manifests)
            guards = guards_of(changed, projects)
            python_modules = select_python_tests(changed, discovered_python)
            if since:
                # A job runs only when its inputs differ both from the tree that passed and from master, which passed
                # its own gates: when both diffs select it. The cutoff builds only paths both hold, not master's own.
                changed_since = changed_paths(root, since)
                print(f"{len(changed_since)} changed path(s) since the tree {since}, which passed the gate.")
                cut_off = cut_off_paths(root, since, sorted(set(changed_since) & set(changed)), projects)
                selection = {name: reasons for name, reasons in select_tests(changed_since, projects, manifests, cut_off).items() if name in selection}
                guards = guards_of(changed_since, projects, cut_off)
                python_modules = [module for module in select_python_tests(changed_since, discovered_python) if module in python_modules]
    except subprocess.CalledProcessError as error:
        print(f"Could not start: `{' '.join(error.cmd)}` failed: {(error.stderr or '').strip()}")
        return 2
    except KeyboardInterrupt:
        print("Interrupted.")
        return 1
    if args.project:
        packages = {name.rstrip("/").split("/", 1)[1] for name in args.project if name.startswith("tools/") and name.rstrip("/") != "tools"}
        if any(name.startswith("tools/") and name.rstrip("/") == "tools" for name in args.project):
            print("Name the tool package: tools/<package>, for example tools/test.")
            return 2
        try:
            selection = {resolve_project(name, test_projects): ["--project"] for name in args.project if not name.startswith("tools/")}
        except ValueError as error:
            print(error)
            return 2
        python_modules = [module for module in discovered_python if module.split(".")[1] in packages]
        if packages and not python_modules:
            print(f"No Python tests in {', '.join('tools/' + p for p in sorted(packages))}.")
            return 2
    if args.no_python:
        python_modules = []
    durations = recorded_durations()
    slow = [name for name in sorted(selection) if not is_cheap(name, durations)]
    # The projects --filter narrows: those --project names, or else those of the selection that are not cheap.
    args.narrowed = set()
    args.guards = {}
    if args.filter:
        args.narrowed = {*selection, PYTHON_RESULT} if args.project else set(slow)
        args.guards = {name: terms for name, terms in guards.items() if name in args.narrowed and name in selection}

    if args.list or args.mode == "focus":
        print_selection(selection, python_modules)
        for name, terms in sorted(args.guards.items()):
            print(f"  --filter also runs the guards of the change in {name}: {', '.join(terms)}")
    if args.private:
        sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roms"))
        import build_all
        try:
            print("Private games: " + ", ".join(build_all.private_games(root, required=True)))
        except build_all.InvalidPrivateGames as error:
            print(error)
            return 2
    if args.list:
        return 0
    if not selection and not python_modules and not args.private:
        print("Nothing to test.")
        return 0

    out = (args.out or root / "out" / "test-results").resolve()
    out.mkdir(parents=True, exist_ok=True)
    # A terminated run must stop its test hosts before it releases the lock.
    stop_on_signals()
    return execute(root, projects, sorted(selection), python_modules, out, args)


def alternatives(expression: str) -> list[str]:
    """The top-level alternatives of a dotnet test --filter expression, the parts its outermost `|` joins, trimmed."""
    parts, depth, start = [], 0, 0
    for position, char in enumerate(expression):
        depth += (char == "(") - (char == ")")
        if char == "|" and depth == 0:
            parts.append(expression[start:position].strip())
            start = position + 1
    return parts + [expression[start:].strip()]


def execute(
    root: Path,
    projects: dict[str, Project],
    selection: list[str],
    python_modules: list[str],
    out: Path,
    args: argparse.Namespace,
    lock_file: Path = LOCK_FILE,
) -> int:
    """Runs the selection under the locks, and kills whatever its commands leave behind, then deletes the temporary
    directory of its tests, before it releases them."""
    adopt_orphans()
    try:
        heavy = args.gate and not all(is_cheap(name) for name in selection)
        with test_locks(out, machine=heavy, lock_file=lock_file):
            temporary = Path(tempfile.mkdtemp(prefix=temporary_prefix(out)))
            try:
                return run(root, projects, selection, python_modules, out, args, temporary)
            finally:
                stop_strays()
                # Its own, and those that killed runs of this checkout left.
                delete_temporary_directories(out)
    except OSError as error:
        print(f"Could not start: {error}")
        return 2
    except KeyboardInterrupt:
        print("Interrupted.")
        return 1


def temporary_prefix(out: Path) -> str:
    """What the names of the temporary directories of the runs that write their results to `out` start with. Each run has
    a new one, which the processes of its tests share. The name is short, because the path of a socket a test's process
    opens in it holds 107 characters."""
    return f"retrosharp-run-{hashlib.sha256(str(out).encode()).hexdigest()[:8]}-"


def delete_temporary_directories(out: Path) -> None:
    """Deletes the temporary directories of the runs of `out`, whose lock the caller holds or whose runs have ended, and
    says which it could not delete."""
    for directory in sorted(Path(tempfile.gettempdir()).glob(temporary_prefix(out) + "*")):
        errors: list[BaseException] = []
        shutil.rmtree(directory, onexc=lambda _function, _path, error: errors.append(error))
        if errors:
            print(f"Could not delete the temporary directory {directory}: {errors[0]}", flush=True)


def stop_on_signals() -> None:
    """Ends the run with KeyboardInterrupt on SIGTERM, SIGHUP and SIGINT, so that a stopped tool (suite.py, mutate.py,
    diff_roms.py, probe.py) stops its children and cleans up; a later signal does not cut that cleanup short. A tool's
    main calls it: importing the module does not."""
    for number in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
        signal.signal(number, interrupt)


def interrupt(*_: object) -> None:
    # A second signal must not cut short the cleanup that the first one starts.
    for number in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
        signal.signal(number, signal.SIG_IGN)
    raise KeyboardInterrupt


def recorded_durations() -> dict[str, float]:
    """The seconds of each project's last whole run; empty when the record is missing or cannot be read."""
    try:
        record = json.loads(DURATIONS_FILE.read_text(encoding="utf-8"))
        return {str(name): float(seconds) for name, seconds in record.items()}
    except (OSError, ValueError, TypeError, AttributeError):
        return {}


def is_cheap(name: str, durations: dict[str, float] | None = None) -> bool:
    """Whether a test project's last whole run took under CHEAP_SECONDS. The name is resolved against the record's own
    names, so no solution is read; a project without a record is not cheap."""
    durations = recorded_durations() if durations is None else durations
    try:
        return durations[resolve_project(name, sorted(durations))] < CHEAP_SECONDS
    except ValueError:
        return False


def record_duration(project: str, seconds: float) -> None:
    """Records the seconds of a project's whole run. Whole runs of two checkouts can end at once, so writers take turns
    on a lock and replace the record atomically."""
    with open(DURATIONS_FILE.with_suffix(".lock"), "a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        record = recorded_durations()
        record[project] = seconds
        written = DURATIONS_FILE.with_name(f"{DURATIONS_FILE.name}.{os.getpid()}")
        written.write_text(json.dumps(record, indent=1, sort_keys=True), encoding="utf-8")
        os.replace(written, DURATIONS_FILE)


def resolve_project(name: str, test_projects: list[str]) -> str:
    for project in test_projects:
        short = project.removeprefix("RetroSharp.")
        if name.lower() in (project.lower(), short.lower(), short.removesuffix(".Tests").lower()):
            return project
    raise ValueError(f"Unknown test project {name!r}. Test projects: {', '.join(test_projects)}; or tools/<package> for the Python tests of a tool package")


def run(
    root: Path,
    projects: dict[str, Project],
    selection: list[str],
    python_modules: list[str],
    out: Path,
    args: argparse.Namespace,
    temporary: Path,
) -> int:
    started = time.monotonic()
    durations = recorded_durations()
    selection = sorted(selection, key=lambda name: start_order(name, durations))
    (out / SUMMARY_FILE).unlink(missing_ok=True)
    if args.private:
        import build_all
        options = ["--repo", str(root), "--out", str(out / "private"), "--jobs", str(min(args.cores, build_all.default_jobs()))]
        if build_all.main(options, private_only=True):
            write_summary(out, [], ["Private games failed to build."])
            return 2
        if not selection and not python_modules:
            write_summary(out, [])
            return 0
    if not args.no_build and selection:
        errors = build(root, [projects[name] for name in selection], args.mode == "full" and not args.project, out, args.warnings_not_errors)
        if errors is not None:
            write_summary(out, [], errors)
            return 2
    at_once, share = shares(args.cores, args.jobs, len(selection))
    starts = [(name, partial(start_project, root, projects[name], out, args, share, temporary)) for name in selection]
    if python_modules:
        pattern = args.filter if PYTHON_RESULT in args.narrowed else None
        starts.insert(0, (PYTHON_RESULT, partial(start_python_tests, root, python_modules, out, temporary, pattern, args.hang_minutes)))
    if selection:
        python = ", and the Python tests beside them" if python_modules else ""
        print(f"Running {len(selection)} test project(s), {at_once} at a time on {share} core(s) each{python}.", flush=True)
    results, not_run = run_jobs(starts, at_once)
    write_summary(out, results)
    return print_summary(results, time.monotonic() - started, args.slowest, args.narrowed, not_run, args.filter, args.guards)


def shares(cores: int, jobs: int, projects: int) -> tuple[int, int]:
    """How many test projects run at once, and the cores each has for its test threads and its collector: never more
    projects than cores, so that the threads of them all fit the run's cores. The Python tests, one at a time beside
    them, are outside the count."""
    at_once = max(1, min(cores, jobs, projects))
    return at_once, cores // at_once


def write_summary(out: Path, results: list[ProjectResult], build_errors: list[str] | None = None) -> None:
    """Writes the outcome of the run as data: the build errors, or what each project and the Python tests did."""
    summary = {
        "build_errors": build_errors or [],
        "projects": [
            {
                "project": result.project, "status": result.status, "seconds": result.seconds,
                "passed": result.passed, "failed": result.failed, "skipped": result.skipped,
                "failures": [{"name": failure.name, "message": failure.message, "frame": failure.frame} for failure in result.failures],
                "unfinished": result.unfinished,
            }
            for result in results
        ],
    }
    (out / SUMMARY_FILE).write_text(json.dumps(summary, indent=1), encoding="utf-8")


def start_order(name: str, durations: dict[str, float]) -> tuple[int, float, str]:
    """Where a project starts: the cheap ones first, shortest first, so that a cheap failure stops the run within
    seconds; then the others longest first, so that the longest one ends as early as it can; those without a record
    last."""
    if name not in durations:
        return 2, 0.0, name
    if is_cheap(name, durations):
        return 0, durations[name], name
    return 1, -durations[name], name


def run_jobs(starts: list[tuple[str, Callable[[], Running]]], at_once: int) -> tuple[list[ProjectResult], list[str]]:
    """Starts the jobs in order, at_once test projects at a time and the Python tests beside them, and reports each one
    when it ends. At the first job that fails it starts no other, and kills those still running that their last whole
    run does not put within CHEAP_SECONDS of their end; the others run to their end. It returns the results and the
    jobs it did not run to their end."""
    pending = list(starts)
    running: list[Running] = []
    results: list[ProjectResult] = []
    not_run: list[str] | None = None
    # The job each process started by a job's run belongs to, seen while its run still led to it. A process
    # orphaned between two polls has no owner and ends with the run instead; a hung test host's lasts longer.
    owners: dict[int, str] = {}
    try:
        while pending or running:
            for job in [job for job in running if job.process.poll() is not None]:
                running.remove(job)
                # What a hung test host's tests started, say, must not run on beside the jobs still running.
                stop_strays({pid for pid, owner in owners.items() if owner == job.name})
                result = job.finish()
                results.append(result)
                print(format_result(result), flush=True)
                if job.whole and result.status in ("passed", "failed") and result.total > 0:
                    try:
                        record_duration(result.project, result.seconds)
                    except OSError as error:
                        print(f"    Could not record its duration: {error}", flush=True)
            if not_run is None and not all(result.ok for result in results):
                durations = recorded_durations()
                stopped = [job for job in running if not ends_soon(job, durations)]
                for job in stopped:
                    running.remove(job)
                    stop_job(job, owners)
                not_run = [job.name for job in stopped] + [name for name, _ in pending]
                pending = []
            # The Python tests take no place: they start no test host, and their run holds about 2 GB at its peak.
            while pending and sum(job.name != PYTHON_RESULT for job in running) < at_once:
                running.append(pending.pop(0)[1]())
            if running:
                table = parents()
                # Forget processes that ended, so that a reused process id does not inherit their job.
                owners = {pid: owner for pid, owner in owners.items() if pid in table}
                for job in running:
                    owners.update(dict.fromkeys(descendants(job.process.pid, table), job.name))
                time.sleep(POLL_SECONDS)
    finally:
        # An interruption or an error stops the jobs still running.
        for job in running:
            stop_job(job, owners)
    return results, not_run or []


def ends_soon(job: Running, durations: dict[str, float]) -> bool:
    """Whether the last whole run of a running job puts it within CHEAP_SECONDS of its end."""
    recorded = durations.get(job.name)
    return recorded is not None and recorded - (time.monotonic() - job.started) <= CHEAP_SECONDS


def stop_job(job: Running, owners: dict[int, str]) -> None:
    """Kills a running job and the processes its run started."""
    stop(job.process)
    job.output.close()
    stop_strays({pid for pid, owner in owners.items() if owner == job.name})


def default_jobs(meminfo: Path = Path("/proc/meminfo")) -> int:
    """One test project at a time per MEMORY_PER_JOB of the machine's memory, and at least one."""
    try:
        return max(1, meminfo_total(meminfo.read_text()) // MEMORY_PER_JOB)
    except (OSError, ValueError):
        return 1


def meminfo_total(meminfo: str) -> int:
    match = re.search(r"^MemTotal:\s+(\d+) kB$", meminfo, re.MULTILINE)
    if not match:
        raise ValueError("/proc/meminfo has no MemTotal")
    return int(match.group(1)) * 1024


def checkout_root() -> Path:
    result = subprocess.run(["git", "rev-parse", "--show-toplevel"], check=True, capture_output=True, text=True)
    return Path(result.stdout.strip())


def load_projects(root: Path, *references: str) -> dict[str, Project]:
    """Reads every project of the solution with its references and the paths it owns. Given the trees or commits the
    change is diffed against, each project also owns what it owned there, so that a path the change deletes or
    unlinks still selects the projects that built it."""
    projects = read_projects(lambda path: (root / path).read_text(encoding="utf-8-sig"))
    for reference in references:
        for name, before in read_projects(lambda path: git(root, "show", f"{reference}:{path}")).items():
            if name in projects:
                projects[name].owned.extend(before.owned)
    return projects


def read_projects(read: Callable[[str], str]) -> dict[str, Project]:
    """The projects of the solution, from the solution and project files that `read` returns by repository path."""
    solution = read(SOLUTION)
    projects: dict[str, Project] = {}
    for name, relative in SOLUTION_PROJECT_PATTERN.findall(solution):
        path = PurePosixPath(relative.replace("\\", "/"))
        projects[name] = Project(name, path)

    by_path = {project.path: name for name, project in projects.items()}
    for project in projects.values():
        text = read(str(project.path))
        directory = project.path.parent
        project.owned.append(directory)
        for include in PROJECT_REFERENCE_PATTERN.findall(text):
            referenced = normalize(directory / include.replace("\\", "/"))
            if referenced in by_path:
                project.references.add(by_path[referenced])
            else:
                # A referenced project outside the solution builds as part of this one.
                project.owned.append(referenced.parent)
        for include in INCLUDE_PATTERN.findall(text):
            linked = normalize(directory / literal_prefix(include.replace("\\", "/")))
            if linked.parts and linked.parts[0] != ".." and not is_within(linked, directory):
                project.owned.append(linked)
        for include in EMBEDDED_PATTERN.findall(text):
            embedded = normalize(directory / literal_prefix(include.replace("\\", "/")))
            if embedded.parts and embedded.parts[0] != ".." and not is_within(embedded, directory):
                project.embedded.append(embedded)
    return projects


def literal_prefix(include: str) -> str:
    """The part of an MSBuild include before its first wildcard or property."""
    cut = len(include)
    for marker in ("*", "?", "$("):
        index = include.find(marker)
        if index >= 0:
            cut = min(cut, index)
    prefix = include[:cut]
    return prefix if cut == len(include) else prefix.rsplit("/", 1)[0]


def normalize(path: PurePosixPath) -> PurePosixPath:
    parts: list[str] = []
    for part in path.parts:
        if part == "..":
            if parts and parts[-1] != "..":
                parts.pop()
            else:
                parts.append(part)
        elif part not in (".", ""):
            parts.append(part)
    return PurePosixPath(*parts)


def is_within(path: PurePosixPath, directory: PurePosixPath) -> bool:
    return path == directory or directory in path.parents


def usable_tree(root: Path, since: str) -> str | None:
    """The tree `since` names, or None, saying why, when focus must diff against the merge base alone."""
    try:
        tree = git(root, "rev-parse", "--verify", "--quiet", f"{since}^{{tree}}").strip()
    except subprocess.CalledProcessError:
        print(f"--since {since}: not a tree of this repository; diffing against the merge base alone.")
        return None
    if git(root, "diff", "--name-only", tree, "--", SELF).strip():
        print(f"--since {since}: {SELF}, which holds the selection rules, changed since; diffing against the merge base alone.")
        return None
    return tree


def changed_paths(root: Path, reference: str) -> list[str]:
    """The paths the checkout changes since the tree or commit `reference`, uncommitted and untracked files included."""
    changed = set(git(root, "diff", "--name-only", "--no-renames", reference).splitlines())
    changed.update(git(root, "ls-files", "--others", "--exclude-standard").splitlines())
    return sorted(path for path in changed if path)


def git(root: Path, *arguments: str) -> str:
    return subprocess.run(["git", *arguments], cwd=root, check=True, capture_output=True, text=True).stdout


def longest_prefix(path: str, table: dict[str, object]) -> str | None:
    return max((prefix for prefix in table if path == prefix or path.startswith(prefix)), key=len, default=None)


def load_manifests(root: Path, *references: str) -> dict[str, dict[str, set[str] | None]]:
    """Per-entry target projects from samples/ and benchmarks/ manifests, unioned across references; None means all targets."""
    readers: list[Callable[[str], str]] = [lambda path: (root / path).read_text(encoding="utf-8-sig")]
    readers.extend(lambda path, ref=ref: git(root, "show", f"{ref}:{path}") for ref in references)
    result: dict[str, dict[str, set[str] | None]] = {}
    for prefix, (manifest_path, key) in MANIFEST_DATA.items():
        entries: dict[str, set[str] | None] = {}
        for read in readers:
            try:
                items = json.loads(read(manifest_path)).get(key, ())
            except (OSError, subprocess.CalledProcessError, ValueError):
                continue
            for entry in items:
                parent = str(PurePosixPath(entry["path"]).parent) + "/"
                if not parent.startswith(prefix) or parent == prefix:
                    continue
                targets = entry.get("targets") or ()
                if not targets or any(t not in MANIFEST_TARGETS for t in targets) or (parent in entries and entries[parent] is None):
                    entries[parent] = None
                else:
                    entries.setdefault(parent, set()).update(MANIFEST_TARGETS[t] for t in targets if t in MANIFEST_TARGETS)
        result[prefix] = entries
    return result


def runtime_projects(path: str, prefix: str, manifests: dict[str, dict[str, set[str] | None]]) -> list[str]:
    """The short test project names of RUNTIME_DATA[prefix] that can observe path."""
    names = RUNTIME_DATA[prefix]
    entries = manifests.get(prefix, {}) if prefix in MANIFEST_DATA else {}
    entry = longest_prefix(path, entries)
    if entry is None or entries[entry] is None:
        return names
    targets, all_targets = entries[entry], set(MANIFEST_TARGETS.values())
    return [short for short in names if (short in targets if short in all_targets else short != "CrossTarget" or len(targets) >= 2)]


def owners_of(path: str, projects: dict[str, Project]) -> list[str]:
    """The projects that build the path: their directory, a link or an out-of-solution reference holds it."""
    posix = PurePosixPath(path)
    return [name for name, project in projects.items() if any(is_within(posix, owned) for owned in project.owned)]


def cut_off_paths(root: Path, since: str, changed: list[str], projects: dict[str, Project]) -> set[str]:
    """same_output, as this script's subreaper: what its builds leave behind ends with them, and an interruption
    removes their directory."""
    stop_on_signals()
    adopt_orphans()
    try:
        cut_off = same_output(root, since, changed, projects)
    finally:
        stop_strays()
    if cut_off:
        print(f"{len(cut_off)} C# path(s) build to the same output as at {since}; they select only the tests that read them.")
    return cut_off


def same_output(root: Path, since: str, changed: list[str], projects: dict[str, Project]) -> set[str]:
    """The given changed C# paths whose every owner project builds to the same output directory at the tree `since` and
    with those paths copied over it. Both builds run in one temporary directory: the tree's files, then the changed paths copied over
    them with a new time, so that the second, incremental build compiles them."""
    owners = {path: owners_of(path, projects) for path in changed if path.endswith(".cs")}
    built = sorted({name for names in owners.values() for name in names})
    if not built:
        return set()
    with tempfile.TemporaryDirectory(prefix="retrosharp-cutoff-") as temporary:
        directory = Path(temporary)
        extract_tree(root, since, directory)
        before = {name: output_of(directory, projects[name]) for name in built}
        for path in changed:
            source, target = root / path, directory / path
            if source.is_file():
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
            else:
                target.unlink(missing_ok=True)
        same = {name for name in built if before[name] is not None and before[name] == output_of(directory, projects[name])}
    return {path for path, names in owners.items() if names and all(name in same for name in names)}


def extract_tree(root: Path, ref: str, directory: Path, paths: list[str] | tuple[str, ...] = ()) -> None:
    """Writes into `directory` the files of the tree `ref` of the repository at `root`: all of them, or those under
    `paths`, each of which the tree must hold."""
    archive = subprocess.run(["git", "archive", ref, "--", *paths], cwd=root, check=True, capture_output=True).stdout
    with tarfile.open(fileobj=io.BytesIO(archive)) as tree:
        tree.extractall(directory, filter="data")


def output_of(directory: Path, project: Project) -> dict[str, str] | None:
    """The digest of each file the project's Release build writes to its output directory, without a PDB, whose id
    changes with every shifted line; None when it does not build."""
    result = subprocess.run(
        ["dotnet", "build", str(project.path), "-c", CONFIGURATION, "-p:DebugType=none", "--nologo", "-v:q",
         "-t:Build", "-getProperty:TargetDir"],
        cwd=directory, capture_output=True, text=True, env=dotnet_environment(),
    )
    lines = result.stdout.strip().splitlines()
    if result.returncode != 0 or not lines or not Path(lines[-1]).is_dir():
        return None
    target = Path(lines[-1])
    return {str(file.relative_to(target)): hashlib.sha256(file.read_bytes()).hexdigest() for file in sorted(target.rglob("*")) if file.is_file()}


def select_tests(changed: list[str], projects: dict[str, Project], manifests: dict[str, dict[str, set[str] | None]], cut_off: AbstractSet[str] = frozenset()) -> dict[str, list[str]]:
    """Maps changed paths to the test projects that can observe them, with the reason for each. A path in
    `cut_off` builds to the same output, so it does not select its owners' dependents as their change."""
    tests = sorted(name for name, project in projects.items() if project.is_test)
    by_short_name = {projects[name].short_name: name for name in tests}
    dependents = reverse_closure(projects)
    selection: dict[str, list[str]] = {}

    def add(names: list[str] | set[str], reason: str) -> None:
        for name in sorted(names):
            reasons = selection.setdefault(name, [])
            if reason not in reasons:
                reasons.append(reason)

    for path in changed:
        if path in EVERYTHING:
            add(tests, f"{path} changes every build")
            continue
        owners, embedders = sources_of(path, projects)
        for owner in [] if path in cut_off else owners:
            add({name for name in dependents[owner] if projects[name].is_test}, f"{owner} changed")
        for name in embedders:
            add([own_tests(name, projects)], f"{name} embeds {path}")
        data = longest_prefix(path, RUNTIME_DATA)
        markdown = longest_prefix(path, MARKDOWN_DATA) if path.endswith(".md") and path not in RUNTIME_DATA else None
        if markdown is not None:
            add([by_short_name[short] for short in MARKDOWN_DATA[markdown] if short in by_short_name], f"tests check READMEs in {markdown}")
        elif data is not None:
            add([by_short_name[short] for short in runtime_projects(path, data, manifests) if short in by_short_name], f"tests read {data}")
        if not owners and (data is None or path.startswith("src/")):
            add(tests, f"no map for {path}")
    return selection


def sources_of(path: str, projects: dict[str, Project]) -> tuple[list[str], list[str]]:
    """The projects through which a changed path selects test projects: those that build it, which select their
    dependents unless the cutoff drops the path, and those that embed it and have tests, which select their own."""
    posix = PurePosixPath(path)
    embedders = [name for name, project in projects.items()
                 if own_tests(name, projects) in projects and any(is_within(posix, embedded) for embedded in project.embedded)]
    return owners_of(path, projects), embedders


def own_tests(name: str, projects: dict[str, Project]) -> str:
    return name if projects[name].is_test else f"{name}.Tests"


def guards_of(changed: list[str], projects: dict[str, Project], cut_off: AbstractSet[str] = frozenset()) -> dict[str, list[str]]:
    """The GUARDS a change reaches, by test project: those of each project, not a test project, through which it
    selects test projects. Each guard's test project depends on its source, so the change that reaches a guard selects
    its project. A test project shares its short name with the project it tests, whose guards a change to its own
    tests does not reach."""
    by_short_name = {project.short_name: name for name, project in projects.items() if project.is_test}
    guards: dict[str, list[str]] = {}
    for path in changed:
        if path in EVERYTHING:
            continue
        owners, embedders = sources_of(path, projects)
        for source in sorted({*([] if path in cut_off else owners), *embedders} - {name for name in projects if projects[name].is_test}):
            for short, terms in GUARDS.get(projects[source].short_name, {}).items():
                listed = guards.setdefault(by_short_name[short], [])
                listed.extend(term for term in terms if term not in listed)
    return guards


def reverse_closure(projects: dict[str, Project]) -> dict[str, set[str]]:
    """For each project, itself and every project that references it, directly or not."""
    referrers: dict[str, set[str]] = {name: set() for name in projects}
    for name, project in projects.items():
        for reference in project.references:
            referrers[reference].add(name)
    closure: dict[str, set[str]] = {}
    for name in projects:
        seen = {name}
        pending = [name]
        while pending:
            for referrer in referrers[pending.pop()]:
                if referrer not in seen:
                    seen.add(referrer)
                    pending.append(referrer)
        closure[name] = seen
    return closure


def python_test_modules(root: Path) -> list[str]:
    return sorted(
        ".".join(path.relative_to(root).with_suffix("").parts) for path in root.glob("tools/*/tests/test_*.py")
    )


def select_python_tests(changed: list[str], modules: list[str]) -> list[str]:
    """The Python test modules of the tool packages that a change can affect, and the modules PYTHON_DATA names."""
    selected = {"tools.assets.tests.test_check"} if changed else set()  # Media may be added anywhere.
    for path in changed:
        if path in EVERYTHING:
            return modules
        if path.endswith(".csproj"):
            selected.add("sdk_stage")
        parts = path.split("/")
        if parts[0] == "tools" and len(parts) > 2:
            selected.add(parts[1])
        data = longest_prefix(path, PYTHON_DATA)
        if data is not None:
            selected.update(PYTHON_DATA[data])
    if "*" in selected:
        return modules
    return [module for module in modules if module.split(".")[1] in selected or module in selected]


def print_selection(selection: dict[str, list[str]], python_modules: list[str]) -> None:
    if not selection and not python_modules:
        print("No test project observes these changes.")
        return
    durations = recorded_durations()
    for name in sorted(selection):
        reasons = selection[name]
        shown = "; ".join(reasons[:3]) + (f"; +{len(reasons) - 3} more" if len(reasons) > 3 else "")
        last = f"{format_seconds(durations[name])}{', cheap' if is_cheap(name, durations) else ''}" if name in durations else "no record"
        print(f"  {name} ({last}): {shown}")
    if python_modules:
        print(f"  Python tests of tools/: {', '.join(python_modules)}")


@contextlib.contextmanager
def test_locks(out: Path, machine: bool, lock_file: Path = LOCK_FILE) -> Iterator[None]:
    """Two runs of one checkout take turns, because they would overwrite each other's build and results. Runs with
    `machine`, gate runs of a project that is not cheap, also take turns on the machine; the others take no machine
    lock, so a quick check never waits behind another session's gate. The locks end with their files, even when the
    run is killed."""
    with contextlib.ExitStack() as locks:
        take(locks.enter_context(open(out / ".lock", "a")), "the other test run of this checkout")
        if machine:
            take(locks.enter_context(open(lock_file, "a")), "the gate run of another checkout")
        yield


def take(handle: IO[str], holders: str) -> None:
    """Takes the lock, saying it waits for `holders` when it has to."""
    try:
        fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        print(f"Waiting for {holders} to finish...", flush=True)
        fcntl.flock(handle, fcntl.LOCK_EX)


@contextlib.contextmanager
def cores(count: int, give_up: Callable[[], bool]) -> Iterator[int]:
    """Takes up to `count` cores, at least one, from the machine's budget that the mutation runs, ROM diffs and probes
    of every checkout share, for the process a run starts, gives them back at the end, and yields how many it holds:
    once one is free, it takes every free core up to `count` and starts, instead of waiting for them all. The budget is
    a lock file per core in CORES, so the cores its takers hold never exceed it; the kernel frees a core when its holder
    ends, killed or not. Takers wait in turn on the budget's `turn` file, and the one that holds it collects the next
    core that frees, so a waiting taker is not passed over by a later one. Waiting stops once give_up() holds, such as
    when the runs are being stopped: it then holds no core, and the caller starts nothing. Gates do not take from it:
    the cores the target load leaves above the budget are theirs."""
    directory = Path(os.environ.get(CORES_VARIABLE, CORES))
    directory.mkdir(parents=True, exist_ok=True)
    budget = len(os.sched_getaffinity(0))
    wanted = min(count, budget)
    held: list[IO[str]] = []
    try:
        with open(directory / "turn", "a") as turn:
            said = False
            while not give_up() and (not locked(turn) or collected(directory, budget, wanted, held) < min(1, wanted)):
                if not said:
                    print("Waiting for a core that other runs hold...", flush=True)
                    said = True
                time.sleep(POLL_SECONDS)
        if give_up():
            release(held)
        yield len(held)
    finally:
        release(held)


def locked(handle: IO[str]) -> bool:
    """Whether this open file description holds, or now takes, the file's lock without waiting."""
    try:
        fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return True
    except BlockingIOError:
        return False


def collected(directory: Path, budget: int, wanted: int, held: list[IO[str]]) -> int:
    """Adds free cores of the budget to `held` until it holds `wanted`, and returns how many it holds. A core `held`
    holds already reads as taken."""
    for number in range(budget):
        if len(held) == wanted:
            break
        handle = open(directory / str(number), "a")
        if locked(handle):
            held.append(handle)
        else:
            handle.close()
    return len(held)


def release(held: list[IO[str]]) -> None:
    """Gives back the cores `held` holds, closing their files."""
    while held:
        held.pop().close()


def adopt_orphans() -> None:
    """Makes this script the subreaper of the processes it starts: a process whose parent ends, such as the test
    host of a `dotnet test` that exits on SIGTERM without stopping it, becomes a child of this script instead of
    init, so stop_strays can still find it."""
    try:
        ctypes.CDLL(None, use_errno=True).prctl(PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0)
    except (OSError, AttributeError):
        pass


def parents(proc: Path = Path("/proc")) -> dict[int, int]:
    """The parent of every process."""
    table: dict[int, int] = {}
    for entry in os.scandir(proc):
        if not entry.name.isdigit():
            continue
        try:
            stat = (proc / entry.name / "stat").read_bytes()
        except OSError:
            continue
        # The parent is the second field after the command name, which may hold spaces and parentheses.
        table[int(entry.name)] = int(stat[stat.rfind(b")") + 2:].split()[1])
    return table


def descendants(pid: int, table: dict[int, int]) -> list[int]:
    children: dict[int, list[int]] = {}
    for child, parent in table.items():
        children.setdefault(parent, []).append(child)
    found: list[int] = []
    pending = [pid]
    while pending:
        for child in children.get(pending.pop(), []):
            found.append(child)
            pending.append(child)
    return found


def stop(process: subprocess.Popen) -> None:
    """Kills a command that is still running and waits for it; stop_strays then finds the processes it started."""
    if process.poll() is None:
        process.kill()
    process.wait()


def stop_strays(only: set[int] | None = None) -> None:
    """Kills what ended commands left behind, apart from the compiler server: all of it, or the processes in `only`.
    As their subreaper, this script is the parent of those processes besides the commands still running, which
    have not ended; killing one makes its own children this script's, so the search repeats until none is left."""
    for _ in range(100):
        table = parents()
        strays = [
            pid for pid, parent in table.items()
            if parent == os.getpid() and not is_compiler_server(pid) and (only is None or pid in only)
        ]
        if not strays:
            return
        kill([tree for stray in strays for tree in (stray, *descendants(stray, table))])
        for stray in strays:
            try:
                os.waitpid(stray, 0)
            except ChildProcessError:
                pass


def is_compiler_server(pid: int) -> bool:
    """Whether a process is the C# compiler server, which later builds reuse and which exits when idle. One that listens
    in another temporary directory than this process's, such as that of a run's tests, is of no use to them."""
    try:
        if Path(f"/proc/{pid}/comm").read_text().strip() != COMPILER_SERVER:
            return False
        environment = Path(f"/proc/{pid}/environ").read_bytes().split(b"\0")
        listens = next((value for name, _, value in (entry.partition(b"=") for entry in environment) if name == b"TMPDIR"), None)
        return listens == os.environb.get(b"TMPDIR")
    except OSError:
        return False


def kill(pids: list[int]) -> None:
    for pid in pids:
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass


def build(root: Path, selected: list[Project], whole_solution: bool, out: Path, warnings_not_errors: bool = False) -> list[str] | None:
    """Builds the selection; returns None when it built, or its distinct error lines. With warnings_not_errors a compiler
    warning does not fail the build: the SDK does not recompile for that property alone, so the checkout's projects stay
    built that way until their files change."""
    log = out / "build.log"
    if whole_solution:
        target = SOLUTION
    else:
        target = str(out / "focus.slnf")
        Path(target).write_text(
            json.dumps({"solution": {"path": str(root / SOLUTION), "projects": [str(project.path) for project in selected]}}),
            encoding="utf-8",
        )
    print(f"Building {'the solution' if whole_solution else f'{len(selected)} test project(s)'} in {CONFIGURATION}...", flush=True)
    started = time.monotonic()
    with open(log, "w", encoding="utf-8") as handle:
        process = subprocess.Popen(
            ["dotnet", "build", target, "-c", CONFIGURATION, "--nologo", "-v:q", "-clp:ErrorsOnly", *(["-p:TreatWarningsAsErrors=false"] if warnings_not_errors else [])],
            cwd=root, stdout=handle, stderr=subprocess.STDOUT, env=dotnet_environment(),
        )
        try:
            process.wait()
        finally:
            stop(process)
    seconds = time.monotonic() - started
    if process.returncode != 0:
        print(f"Build failed after {format_seconds(seconds)}. Errors:")
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        errors = list(dict.fromkeys(line.strip() for line in lines if ": error " in line)) or [f"the build failed without an error line; see {log}"]
        for line in errors[:20]:
            print(f"  {line}")
        print(f"Full log: {log}")
        return errors
    print(f"Built in {format_seconds(seconds)}.", flush=True)
    return None


def dotnet_environment() -> dict[str, str]:
    """dotnet messages in English, so that logs read the same on every machine, and builds, those of dotnet and those
    of what it starts (a test), without reusable MSBuild nodes: those nodes, shared by every build on the
    machine, have hung builds for an hour."""
    return {**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en", "VSLANG": "1033", "MSBUILDDISABLENODEREUSE": "1"}


def test_environment(memory_gb: float, share: int, temporary: Path) -> dict[str, str]:
    """The environment of a test project: a test that allocates without end fails with an OutOfMemoryException that
    names it, instead of exhausting the machine's memory. The server collector collects on `share` cores, as many as
    the threads the project's tests allocate on: the default collector, which stops them all and collects on one, left
    them 20 to 40 % of a core each. Without the share, each project's collector would take every core and bind its
    threads to them, so that the collections of one project stop the tests of the others (#3771). What it creates in the
    temporary directory goes to `temporary`."""
    return {
        **dotnet_environment(),
        "DOTNET_GCHeapHardLimit": hex(int(memory_gb * GIB)),
        "DOTNET_gcServer": "1",
        "DOTNET_GCHeapCount": format(share, "x"),
        "DOTNET_GCNoAffinitize": "1",
        "TMPDIR": str(temporary),
    }


@dataclass
class Running:
    """A job of the run in progress: a test project, or the Python tests of tools/."""

    name: str
    process: subprocess.Popen
    output: IO[str]
    started: float
    # Reads the job's result once its process has ended.
    read: Callable[[Running], ProjectResult]
    # Whether the job is a project's whole run, whose seconds the record keeps.
    whole: bool

    def finish(self) -> ProjectResult:
        self.output.close()
        return self.read(self)


def test_command(project: Project, results: Path, args: argparse.Namespace, share: int) -> list[str]:
    """The command of a test project, whose tests xUnit runs on `share` threads."""
    command = [
        "dotnet", "test", str(project.path), "-c", CONFIGURATION, "--no-build", "--nologo",
        "--logger", f"trx;LogFileName={project.name}.trx", "--results-directory", str(results),
        "--blame-hang", "--blame-hang-timeout", f"{int(args.hang_minutes * 60)}s", "--blame-hang-dump-type", "none",
    ]
    if project.name in args.narrowed:
        guards = args.guards.get(project.name, [])
        command += ["--filter", "|".join([f"({args.filter})", *guards]) if guards else args.filter]
    # What follows `--` are run settings: xUnit's own default is a thread per core of the machine in every project.
    return [*command, "--", f"xUnit.MaxParallelThreads={share}"]


def start_project(root: Path, project: Project, out: Path, args: argparse.Namespace, share: int, temporary: Path) -> Running:
    results = out / project.name
    if results.exists():
        for stale in results.rglob("*"):
            if stale.is_file():
                stale.unlink()
    results.mkdir(parents=True, exist_ok=True)
    output = open(results / "test.log", "w", encoding="utf-8")
    try:
        process = subprocess.Popen(
            test_command(project, results, args, share), cwd=root, stdout=output, stderr=subprocess.STDOUT, env=test_environment(args.memory_gb, share, temporary)
        )
    except BaseException:
        output.close()
        raise
    narrowed = project.name in args.narrowed
    return Running(project.name, process, output, time.monotonic(), lambda job: read_project(job, results, narrowed, root), whole=not narrowed)


def read_project(job: Running, results: Path, narrowed: bool, root: Path) -> ProjectResult:
    log = results / "test.log"
    result = ProjectResult(job.name, "passed", time.monotonic() - job.started, log=log)
    read_trx(results, result, root)
    result.unfinished = unfinished_tests(results)
    if result.unfinished:
        output = log.read_text(encoding="utf-8", errors="replace")
        result.status = "hung" if HANG_MESSAGE in output else "crashed"
    elif job.process.returncode != 0 or result.failed:
        result.status = "failed"
    elif result.total == 0:
        result.status = "no tests" if narrowed else "empty"
    return result


def read_trx(results: Path, result: ProjectResult, root: Path) -> None:
    spans: dict[str, tuple[datetime, datetime]] = {}
    for trx in results.rglob("*.trx"):
        try:
            tree = ElementTree.parse(trx)
        except ElementTree.ParseError:
            continue
        classes = {
            definition.get("id"): method.get("className", "")
            for definition in tree.getroot().iterfind(".//t:UnitTest", TRX_NAMESPACE)
            if (method := definition.find("t:TestMethod", TRX_NAMESPACE)) is not None
        }
        for test in tree.getroot().iterfind(".//t:UnitTestResult", TRX_NAMESPACE):
            outcome = test.get("outcome", "")
            name = test.get("testName", "?")
            if outcome == "Passed":
                result.passed += 1
            elif outcome in FAILED_OUTCOMES:
                result.failed += 1
                message = test.findtext(".//t:ErrorInfo/t:Message", default="", namespaces=TRX_NAMESPACE)
                stack = test.findtext(".//t:ErrorInfo/t:StackTrace", default="", namespaces=TRX_NAMESPACE)
                result.failures.append(TestFailure(name, bounded_message(message) or outcome, source_frame(stack, root)))
            else:
                result.skipped += 1
            seconds = parse_duration(test.get("duration", ""))
            result.slowest.append((seconds, name))
            # A result's endTime is when the test ended; its startTime, when the result was written.
            if (owner := classes.get(test.get("testId"))) and (ended := test.get("endTime")):
                end = datetime.fromisoformat(ended)
                start = end - timedelta(seconds=seconds)
                first, last = spans.get(owner, (start, end))
                spans[owner] = (min(first, start), max(last, end))
    result.classes = {owner: (last - first).total_seconds() for owner, (first, last) in spans.items()}


def unfinished_tests(results: Path) -> list[str]:
    """The tests that had not completed when the blame collector saw the test host hang or crash."""
    unfinished: list[str] = []
    for sequence in results.rglob("Sequence_*.xml"):
        try:
            tree = ElementTree.parse(sequence)
        except ElementTree.ParseError:
            continue
        unfinished += [test.get("Name", "?") for test in tree.getroot().iter("Test") if test.get("Completed") == "False"]
    return unfinished


def parse_duration(text: str) -> float:
    match = re.fullmatch(r"(\d+):(\d+):(\d+(?:\.\d+)?)", text)
    if not match:
        return 0.0
    hours, minutes, seconds = match.groups()
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds)


def bounded_message(text: str) -> str:
    """The first MESSAGE_LINES non-blank lines of a failure's message and at most MESSAGE_CHARS of their characters,
    with a last line that says how many characters it drops."""
    lines = [line.rstrip() for line in text.strip().splitlines() if line.strip()]
    kept: list[str] = []
    room = MESSAGE_CHARS
    for line in lines[:MESSAGE_LINES]:
        if room <= 0:
            break
        kept.append(line[:room])
        room -= len(kept[-1])
    dropped = sum(map(len, lines)) - sum(map(len, kept))
    return "\n".join(kept + ([f"... {dropped} more characters"] if dropped else []))


def source_frame(stack: str, root: Path) -> str:
    """The first frame of a .NET stack trace whose file is under the checkout's src/, without the method's arguments and
    with the file relative to the checkout; empty when there is none. xUnit writes an outer exception's frames before an
    inner one's, so for a wrapped exception it is where the wrapper was thrown."""
    checkout = root.resolve()
    for line in stack.splitlines():
        frame = FRAME.fullmatch(line)
        path = Path(frame["path"]).resolve() if frame else None
        if path and path.is_relative_to(checkout / "src"):
            return f"at {frame['method'].split('(')[0]} in {path.relative_to(checkout).as_posix()}:line {frame['line']}"
    return ""


def failure_entries(failures: list[TestFailure]) -> list[str]:
    """Each failure as one entry: its name and its message's first line, then, for the first FULL_FAILURES, the
    message's other lines and the frame; FAILURES_SHOWN entries at most, then how many more."""
    entries = []
    for index, failure in enumerate(failures[:FAILURES_SHOWN]):
        first, *rest = failure.message.splitlines() or [""]
        details = [*rest, *([failure.frame] if failure.frame else [])] if index < FULL_FAILURES else []
        entries.append("\n".join([f"{failure.name}: {first}", *details]))
    return entries + ([f"... and {len(failures) - FAILURES_SHOWN} more"] if len(failures) > FAILURES_SHOWN else [])


def indented(entry: str, prefix: str) -> list[str]:
    """An entry's lines under prefix, the lines after its first one further in."""
    first, *rest = entry.splitlines()
    return [prefix + first, *(prefix + "    " + line for line in rest)]


def start_python_tests(root: Path, modules: list[str], out: Path, temporary: Path, pattern: str | None = None, hang_minutes: float = 10) -> Running:
    """Starts the Python test modules through PYTHON_RUNNER, each top-level alternative of pattern selecting the tests it
    names, in the environment of this script, apart from the temporary directory, which is that of the run's tests: their
    fixtures build the CLI, which a test process's heap limit does not suit. Their run's seconds do not join DURATIONS_FILE, since the
    modules a run selects change with the change."""
    log, state, written = out / "python-tools.log", out / "python-tools.state.json", out / "python-tools.json"
    for stale in (state, written):
        stale.unlink(missing_ok=True)
    test_seconds = min(hang_minutes * 60, PYTHON_TEST_SECONDS)
    command = [sys.executable, "-c", PYTHON_RUNNER, str(state), str(written), str(test_seconds), str(PYTHON_FIXTURE_SECONDS), json.dumps(alternatives(pattern) if pattern else []), str(Path(__file__).resolve().parent), *modules]
    output = open(log, "w", encoding="utf-8")
    try:
        env = {**os.environ, "TMPDIR": str(temporary)}
        env.pop("RETROSHARP_PRIVATE_DIR", None)
        process = subprocess.Popen(command, cwd=root, stdout=output, stderr=subprocess.STDOUT, env=env)
    except BaseException:
        output.close()
        raise
    return Running(PYTHON_RESULT, process, output, time.monotonic(), lambda job: read_python_tests(job, log, state, written, pattern), whole=False)


def read_python_tests(job: Running, log: Path, state: Path, written: Path, pattern: str | None) -> ProjectResult:
    """Reads what PYTHON_RUNNER wrote: its results, or, when it ended without them, where it was and whether its timer
    had run out."""
    ended = time.time()
    result = ProjectResult(PYTHON_RESULT, "passed", time.monotonic() - job.started, log=log)
    try:
        outcome = json.loads(written.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        position = json.loads(state.read_text(encoding="utf-8")) if state.exists() else {"position": "before the first test", "deadline": float("inf")}
        result.status = "hung" if ended >= position["deadline"] else "crashed"
        result.unfinished = [position["position"]]
        return result
    result.failures = [TestFailure(name, bounded_message(message), frame) for name, message, frame in outcome["failures"]]
    # A failing subtest or a fixture's error is an entry of its own; failed counts the tests among them.
    result.failed = outcome["failed"]
    result.skipped = outcome["skipped"]
    result.slowest = [(seconds, name) for seconds, name in outcome["seconds"]]
    result.passed = outcome["ran"] - result.failed - result.skipped
    if result.failures:
        result.status = "failed"
    elif outcome["ran"] == 0:
        result.status = "no tests" if pattern else "empty"
    return result


def format_result(result: ProjectResult) -> str:
    counts = f"{result.passed} passed, {result.failed} failed, {result.skipped} skipped"
    lines = [f"{LABELS[result.status]:<10} {result.project}  {counts}  {format_seconds(result.seconds)}"]
    if result.status == "hung":
        lines += [f"    hung: {name}" for name in result.unfinished]
    if result.status == "crashed":
        lines += [f"    running when the test process crashed: {name}" for name in result.unfinished]
    for entry in failure_entries(result.failures):
        lines += indented(entry, "    ")
    if result.status == "empty":
        lines.append("    The project ran no test; its test discovery may be broken.")
    if result.status != "passed":
        lines.append(f"    log: {result.log}")
    return "\n".join(lines)


def print_summary(
    results: list[ProjectResult], seconds: float, slowest: int, narrowed: AbstractSet[str] = frozenset(), not_run: list[str] | None = None,
    filter: str | None = None, guards: dict[str, list[str]] | None = None,
) -> int:
    """Prints the end of a run and returns its exit code. A run whose filter narrows projects fails when it ran no test
    of them, though the projects it ran whole passed; the guards it added to the filter count for none."""
    classes = sorted(((span, name) for result in results for name, span in result.classes.items()), reverse=True)[:min(slowest, SLOWEST_CLASSES)]
    tests = sorted((test for result in results for test in result.slowest), reverse=True)[:slowest - len(classes)]
    if tests:
        print("Slowest tests:")
        for duration, name in tests:
            print(f"  {format_seconds(duration):>7}  {name}")
    if classes:
        print(SLOWEST_CLASSES_TITLE)
        for duration, name in classes:
            print(f"  {format_seconds(duration):>7}  {name}")
    if not_run:
        print(f"Not run after the first failure: {', '.join(not_run)}")
    broken = [result.project for result in results if not result.ok]
    if broken:
        print(f"FAILED in {format_seconds(seconds)}: {', '.join(broken)}")
        return 1
    counted = [result for result in results if not narrowed or result.project in narrowed]
    if sum(filtered_tests(result, filter or "", (guards or {}).get(result.project, [])) for result in counted) == 0:
        print("FAILED: no test ran" + (f" in {', '.join(result.project for result in counted)}. Check the --filter expression." if narrowed else "."))
        return 1
    print(f"PASSED: {sum(result.total for result in results)} tests in {len(results)} project(s), {format_seconds(seconds)}")
    return 0


def filtered_tests(result: ProjectResult, filter: str, guards: list[str]) -> int:
    """The tests of a run's project that its filter may have taken: every one but those a guard term takes, unless a
    value of the filter, the text after its last `~` or `=`, also names them."""
    if not guards:
        return result.total
    values = [re.split(r"[~=]", alternative)[-1].strip("()! ").lower() for alternative in alternatives(filter)]
    return sum(
        1 for _, name in result.slowest
        if not any(term.lower() in name.lower() for term in guards) or any(value and value in name.lower() for value in values)
    )


def format_seconds(seconds: float) -> str:
    seconds = int(round(seconds))
    return f"{seconds // 60}m{seconds % 60:02d}s" if seconds >= 60 else f"{seconds}s"


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
