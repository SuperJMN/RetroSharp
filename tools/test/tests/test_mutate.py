from __future__ import annotations

import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import py_compile
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest import mock

from tools.test import mutate, waits

ROOT = Path(__file__).resolve().parents[3]

CALC = '''def add(a, b):
    return a + b


def spin():
    return 1


def unused():
    return 0
'''

CALC_TESTS = '''import unittest

from tools.sample.calc import add, spin


class CalcTests(unittest.TestCase):
    def test_add(self):
        self.assertEqual(5, add(2, 3))

    def test_spin(self):
        self.assertEqual(1, spin())
'''

CODE = '''namespace Sample;

public static class Code
{
    public static int Sign(int value)
    {
        if (value < 0)
            return -1;
        return 1;
    }
}
'''

SOLUTION = '''Microsoft Visual Studio Solution File, Format Version 12.00
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Sample.Tests", "src/Sample.Tests/Sample.Tests.csproj", "{11111111-1111-1111-1111-111111111111}"
EndProject
'''

# A dotnet that builds and tests src/Sample.Tests without .NET: its compiler rejects a statement without `;`, a file
# that does not start as the original does, and, as warnings as errors do, unreachable code after `if (false)` unless
# the build turns them off; its tests pass while Sign(-5) is negative, read from the source, and fail as xUnit does,
# with the values and the frame of the test.
FAKE_DOTNET = '''#!/usr/bin/env python3
import os, re, sys, time
from pathlib import Path
code = Path("src/Sample.Tests/Code.cs").read_text()
if sys.argv[1] == "build":
    if "SILENT" in code:
        sys.exit(1)
    if "BROKEN" in code:
        print("src/Sample.Tests/Code.cs(7,9): error CS1002: ; expected")
        sys.exit(1)
    if not code.startswith("namespace Sample;"):
        print("src/Sample.Tests/Code.cs(1,1): error CS0000: the file does not start as the original does")
        sys.exit(1)
    if "if (false)" in code and "-p:TreatWarningsAsErrors=false" not in sys.argv:
        print("src/Sample.Tests/Code.cs(8,13): error CS0162: Unreachable code detected")
        sys.exit(1)
    sys.exit(0)
results = Path(sys.argv[sys.argv.index("--results-directory") + 1])
if "HEAPS" in os.environ:
    with open(os.environ["HEAPS"], "a") as heaps:
        heaps.write(os.environ["DOTNET_GCHeapCount"] + "\\n")
    # A test that sets FREED holds the run here until that file exists.
    while not Path(os.environ.get("FREED", "/")).exists():
        time.sleep(0.05)
outcome = "Passed" if "if (value < 0)" in code else "Failed"
message = "" if outcome == "Passed" else (
    '<Output><ErrorInfo><Message>Assert.Equal() Failure: Strings differ\\nExpected: "negative"\\nActual:   "positive"</Message>'
    f'<StackTrace>   at Sample.Tests.CodeTests.Sign_of_a_negative() in {Path.cwd()}/src/Sample.Tests/CodeTests.cs:line 9</StackTrace>'
    '</ErrorInfo></Output>')
results.mkdir(parents=True, exist_ok=True)
(results / "Sample.Tests.trx").write_text(
    '<?xml version="1.0"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
    f'<UnitTestResult testName="Sample.Tests.CodeTests.Sign_of_a_negative" outcome="{outcome}" duration="00:00:00.1">{message}</UnitTestResult>'
    '</Results></TestRun>')
sys.exit(0 if outcome == "Passed" else 1)
'''


class Checkout:
    """A temporary checkout, committed, with the real suite.py, mutate.py and the issue.py it imports, a Python tool package
    and a C# test project."""

    def __init__(self, directory: Path) -> None:
        self.root = directory / "checkout"
        files = {
            ".gitignore": "out/\n__pycache__/\n",
            "RetroSharp.sln": SOLUTION,
            "src/Sample.Tests/Sample.Tests.csproj": "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>\n",
            "src/Sample.Tests/Code.cs": CODE,
            "tools/sample/calc.py": CALC,
            "tools/sample/tests/test_calc.py": CALC_TESTS,
        }
        for relative, text in files.items():
            (self.root / relative).parent.mkdir(parents=True, exist_ok=True)
            (self.root / relative).write_text(text)
        (self.root / "tools" / "test").mkdir(parents=True)
        (self.root / "tools" / "agent").mkdir(parents=True)
        for tool in ("test/suite.py", "test/mutate.py", "agent/issue.py"):
            shutil.copy(ROOT / "tools" / tool, self.root / "tools" / tool)
        subprocess.run(["git", "init", "-q", str(self.root)], check=True)
        subprocess.run(["git", "-C", str(self.root), "add", "-A"], check=True)
        subprocess.run(["git", "-C", str(self.root), "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-qm", "base"], check=True)
        bin = directory / "bin"
        bin.mkdir()
        (bin / "dotnet").write_text(FAKE_DOTNET)
        (bin / "dotnet").chmod(0o755)
        # A budget of cores of its own, so that its runs never wait for, nor hold, the machine's.
        self.environment = {"PATH": f"{bin}{os.pathsep}{os.environ['PATH']}", mutate.suite.CORES_VARIABLE: str(directory / "cores")}
        self.spec = directory / "mutations.json"

    def write_spec(self, *entries: dict) -> Path:
        self.spec.write_text(json.dumps(list(entries)))
        return self.spec

    def text(self, relative: str) -> str:
        return (self.root / relative).read_text()

    def main(self, *arguments: str) -> tuple[int, str]:
        """Runs mutate.py in this process, against this checkout; its child suite.py runs are real."""
        output = io.StringIO()
        handlers = {number: signal.getsignal(number) for number in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT)}
        try:
            with mock.patch.dict(os.environ, self.environment), contextlib.redirect_stdout(output):
                code = mutate.main([str(self.spec), *arguments], root=self.root)
        finally:
            for number, handler in handlers.items():
                signal.signal(number, handler)
        return code, output.getvalue()

    def start(self, *arguments: str) -> subprocess.Popen:
        """Starts the checkout's mutate.py as a process of its own, in a new process group."""
        return subprocess.Popen(
            [sys.executable, str(self.root / "tools" / "test" / "mutate.py"), str(self.spec), *arguments],
            cwd=self.root, env={**os.environ, **self.environment}, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            start_new_session=True,
        )

    def other_checkouts(self) -> list[Path]:
        """The git worktrees of the checkout besides itself."""
        listed = subprocess.run(["git", "-C", str(self.root), "worktree", "list", "--porcelain"], capture_output=True, text=True, check=True).stdout
        return [Path(line.removeprefix("worktree ")) for line in listed.splitlines() if line.startswith("worktree ")][1:]


# A body for a function of calc.py whose test records its working directory in the directory MEET names, waits for
# another test to do so, and returns `met`: tests that do not run beside each other wait until they are hung.
MEETS = '''    import os, pathlib, time
    meeting = pathlib.Path(os.environ["MEET"])
    (meeting / str(os.getpid())).write_text(os.getcwd())
    while len(list(meeting.iterdir())) < 2:
        time.sleep(0.05)
    return {met}
'''


def entry(name: str, old: str, new: str, file: str = "tools/sample/calc.py", project: str | list[str] = "tools/sample", **extra: str) -> dict:
    return {"name": name, "file": file, "old": old, "new": new, "project": project, **extra}


def lines_of(output: str, name: str) -> list[str]:
    """The report of one mutation: its outcome line and the indented lines under it."""
    lines = output.splitlines()
    start = next(index for index, line in enumerate(lines) if line.split()[-2:-1] == [name] or line.split()[-1:] == [name])
    block = [lines[start]]
    for line in lines[start + 1:]:
        if not line.startswith("    "):
            break
        block.append(line.strip())
    return block


class MutateTests(unittest.TestCase):
    def setUp(self) -> None:
        self.directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.checkout = Checkout(self.directory)

    def test_each_mutation_is_reported_with_what_caught_it_and_every_file_is_restored(self) -> None:
        self.checkout.write_spec(
            entry("subtract", "a + b", "a - b"),
            entry("unused-one", "return 0", "return 1"),
            entry("missing", "a * b", "a / b"),
            entry("ambiguous", "return", "yield"),
            entry("crash", "return a + b", "import os; os._exit(3)"),
            entry("sign-off", "if (value < 0)", "if (value < -9)", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"),
            entry("sign-unreachable", "if (value < 0)", "if (false)", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"),
            entry("broken", "return -1;", "return -1 BROKEN", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"),
            entry("silent", "return 1;", "return 1; // SILENT", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"),
            # The run is judged by the suite.py the tool started with, not by a mutant of it.
            entry("runner", "    write_summary(out, results)\n", "    write_summary(out, [])\n", file="tools/test/suite.py"),
        )

        code, output = self.checkout.main()

        self.assertEqual(1, code, output)
        self.assertEqual(["KILLED", "tools.sample.tests.test_calc.CalcTests.test_add: AssertionError: 5 != -1"], [lines_of(output, "subtract")[0].split()[0], lines_of(output, "subtract")[1]])
        self.assertEqual("SURVIVED", lines_of(output, "unused-one")[0].split()[0])
        self.assertEqual(["SITE NOT FOUND", "old occurs 0 times in tools/sample/calc.py"], [lines_of(output, "missing")[0][:14], lines_of(output, "missing")[1]])
        self.assertTrue(lines_of(output, "ambiguous")[0].startswith("SITE NOT UNIQUE "), output)
        self.assertEqual(["CRASHED", "crashed: tools.sample.tests.test_calc.CalcTests.test_add"], [lines_of(output, "crash")[0].split()[0], lines_of(output, "crash")[1]])
        self.assertEqual(
            ["KILLED", "Sample.Tests.CodeTests.Sign_of_a_negative: Assert.Equal() Failure: Strings differ", 'Expected: "negative"', 'Actual:   "positive"',
             "at Sample.Tests.CodeTests.Sign_of_a_negative in src/Sample.Tests/CodeTests.cs:line 9"],
            [lines_of(output, "sign-off")[0].split()[0], *lines_of(output, "sign-off")[1:]])
        self.assertEqual("KILLED", lines_of(output, "sign-unreachable")[0].split()[0], "a mutant with unreachable code did not build")
        self.assertEqual(["BUILD FAILED", "src/Sample.Tests/Code.cs(7,9): error CS1002: ; expected"], [lines_of(output, "broken")[0][:12], lines_of(output, "broken")[1]])
        self.assertEqual("SURVIVED", lines_of(output, "runner")[0].split()[0])
        self.assertEqual("BUILD FAILED", lines_of(output, "silent")[0][:12])
        self.assertIn("the build failed without an error line", lines_of(output, "silent")[1])
        self.assertIn("4 of 10 caught. Not caught: unused-one, missing, ambiguous, broken, silent, runner.", output)
        self.assertEqual({"SURVIVED": 2, "SITE NOT FOUND": 1, "SITE NOT UNIQUE": 1, "BUILD FAILED": 2},
                         json.loads((self.checkout.root / "out" / "mutate" / "owed.json").read_text()))
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))
        self.assertEqual(CODE, self.checkout.text("src/Sample.Tests/Code.cs"))

    def test_the_test_projects_of_a_run_collect_on_the_cores_the_run_took_from_the_budget(self) -> None:
        heaps = self.directory / "heaps"
        self.checkout.environment["HEAPS"] = str(heaps)
        self.checkout.write_spec(
            entry("sign-off", "if (value < 0)", "if (value < -9)", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"),
            entry("sign-far", "if (value < 0)", "if (value < -8)", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"))

        # Two runs at once, each with half the machine: not every core each, as a run by hand has.
        with mock.patch.object(mutate.suite, "default_jobs", return_value=2):
            code, output = self.checkout.main()

        self.assertEqual(0, code, output)
        half = format(max(1, len(os.sched_getaffinity(0)) // 2), "x")
        self.assertEqual([half] * 3, heaps.read_text().split(), "the unmutated run or a mutant's did not collect on its run's share of the cores")

    def test_mutations_run_at_once_each_in_a_checkout_of_its_own_and_report_in_the_specs_order(self) -> None:
        meeting = self.directory / "meeting"
        meeting.mkdir()
        self.checkout.environment["MEET"] = str(meeting)
        # Each mutant's test is caught only when the other one's runs beside it.
        self.checkout.write_spec(entry("add-meets", "    return a + b\n", MEETS.format(met="a - b")),
                                 entry("spin-meets", "    return 1\n", MEETS.format(met="2")))

        with mock.patch.object(mutate.suite, "default_jobs", return_value=2):
            code, output = self.checkout.main()

        self.assertEqual(0, code, output)
        self.assertEqual([["KILLED", "add-meets"], ["KILLED", "spin-meets"]], [line.split()[:2] for line in output.splitlines() if line.startswith("KILLED")])
        places = sorted(Path(path.read_text()) for path in meeting.iterdir())
        self.assertEqual(2, len(set(places)), places)
        self.assertNotIn(self.checkout.root, places)
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))
        self.assertEqual([], self.checkout.other_checkouts())

    def test_a_run_starts_with_the_free_cores_of_the_budget_and_the_next_takes_its_share_once_they_free(self) -> None:
        every = len(os.sched_getaffinity(0))
        heaps, freed = self.directory / "heaps", self.directory / "freed"
        self.checkout.environment.update({"HEAPS": str(heaps), "FREED": str(freed)})
        self.checkout.write_spec(entry("sign-off", "if (value < 0)", "if (value < -9)", file="src/Sample.Tests/Code.cs", project="Sample", filter="CodeTests"))
        taken, done = threading.Event(), threading.Event()
        # The other taker's budget is the checkout's, named in the environment, which only this thread sets: a thread
        # that restored the environment as the checkout's run read it would point that run at the machine's budget.
        self.enterContext(mock.patch.dict(os.environ, self.checkout.environment))

        def hold_all_but_one() -> None:
            # Another taker holds all but one core until the unmutated run has started with the free one.
            with mutate.suite.cores(every - 1, lambda: False):
                taken.set()
                waits.until(lambda: heaps.exists() or done.is_set())
            freed.touch()

        thread = threading.Thread(target=hold_all_but_one)
        thread.start()
        self.addCleanup(thread.join)
        self.addCleanup(done.set)
        waits.until(taken.is_set, thread, "the other taker taking all but one core")

        # The only slot runs every job, so its share is every core.
        with mock.patch.object(mutate.suite, "default_jobs", return_value=1):
            code, output = self.checkout.main()

        self.assertEqual(0, code, output)
        self.assertNotIn("Waiting for", output)
        self.assertEqual(["1", format(every, "x")], heaps.read_text().split(),
                         "the unmutated run did not start on the free core, or the mutant's did not take its share once they freed")

    def test_a_slot_runs_each_mutation_on_the_original_file(self) -> None:
        self.checkout.write_spec(entry("subtract", "a + b", "a - b"), entry("unused-one", "return 0", "return 1"))

        with mock.patch.object(mutate.suite, "default_jobs", return_value=1):
            code, output = self.checkout.main()

        self.assertEqual(1, code, output)
        self.assertEqual(["KILLED", "SURVIVED"], [lines_of(output, name)[0].split()[0] for name in ("subtract", "unused-one")])

    def test_a_mutation_runs_on_the_checkouts_uncommitted_files(self) -> None:
        (self.checkout.root / "tools" / "sample" / "calc.py").write_text(CALC.replace("a + b", "b + a"))
        self.checkout.write_spec(entry("subtract", "b + a", "b - a"))

        code, output = self.checkout.main()

        self.assertEqual(0, code, output)
        self.assertEqual("KILLED", lines_of(output, "subtract")[0].split()[0])

    def test_a_write_leaves_no_bytecode_of_the_text_before_it(self) -> None:
        # A slot writes a mutant and its original back, each of the other's size, within one second when the run is fast:
        # Python's cache of the module, which records only the second and the size, would hold the text before.
        calc = self.checkout.root / "tools" / "sample" / "calc.py"
        py_compile.compile(str(calc))

        mutate.write(calc, CALC.replace("a + b", "a - b"))

        self.assertFalse(Path(importlib.util.cache_from_source(str(calc))).exists())

    def test_only_runs_the_named_entries(self) -> None:
        self.checkout.write_spec(entry("subtract", "a + b", "a - b"), entry("unused-one", "return 0", "return 1"))

        code, output = self.checkout.main("--only", "subtract")

        self.assertEqual(0, code, output)
        self.assertIn("1 of 1 caught.", output)
        self.assertNotIn("unused-one", output)
        self.assertEqual((2, "--only names no entry of the spec: nope.\n"), self.checkout.main("--only", "nope"))

    def test_out_holds_the_logs_the_report_names(self) -> None:
        self.checkout.write_spec(entry("unused-one", "return 0", "return 1"))
        out = self.directory / "reports" / "mutate"

        code, output = self.checkout.main("--out", str(out))

        self.assertEqual(1, code, output)
        log = Path(lines_of(output, "unused-one")[1].removeprefix("log: "))
        self.assertEqual(out / "unused-one.log", log)
        self.assertIn("test_calc", log.read_text())
        self.assertFalse((self.checkout.root / "out" / "mutate").exists())

    def test_a_bad_spec_is_refused_before_anything_runs(self) -> None:
        for bad in (
            [entry("x", "a + b", "a - b", file="../outside.py")],
            [entry("x y", "a + b", "a - b")],
            [entry("x", "a + b", "a - b"), entry("x", "return 0", "return 1")],
            [entry("x", "a + b", "a - b", fitler="Calc")],
        ):
            with self.subTest(bad=bad):
                self.checkout.write_spec(*bad)

                code, output = self.checkout.main()

                self.assertEqual(2, code, output)
                self.assertFalse((self.checkout.root / "out" / "mutate").exists(), "a run started")
                self.assertEqual([], self.checkout.other_checkouts())

    def test_a_group_whose_unmutated_run_fails_or_runs_no_test_runs_no_mutation(self) -> None:
        self.checkout.write_spec(
            entry("no-test", "a + b", "a - b", filter="nothing_matches"),
            entry("unknown-project", "if (value < 0)", "if (value < -9)", file="src/Sample.Tests/Code.cs", project="UnknownProject"),
        )

        code, output = self.checkout.main()

        self.assertEqual(1, code, output)
        self.assertEqual("NOT RUN", lines_of(output, "no-test")[0][:7])
        self.assertIn("the unmutated run of tools/sample --filter nothing_matches did not pass: NOT RUN", lines_of(output, "no-test")[1])
        self.assertIn("suite.py did not start the tests:", lines_of(output, "unknown-project"))
        self.assertTrue(any("Unknown test project 'UnknownProject'" in line for line in lines_of(output, "unknown-project")), output)
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))

    def test_a_mutant_that_loops_is_hung_at_the_limit_from_its_unmutated_run(self) -> None:
        self.checkout.write_spec(entry("loop", "    return 1\n", "    while True: pass\n"))

        # A limit not given to the mutant's run leaves the loop to suite.py's own limits, which this test's runner,
        # started first, overruns first: it names this test.
        with mock.patch.object(mutate, "FLOOR_SECONDS", 1):
            code, output = self.checkout.main()

        self.assertEqual(0, code, output)
        self.assertEqual(["HUNG", "hung: tools.sample.tests.test_calc.CalcTests.test_spin"], [lines_of(output, "loop")[0].split()[0], lines_of(output, "loop")[1]])
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))

    def start_hung_mutation(self) -> subprocess.Popen:
        """Starts mutate.py on a mutant that loops, and returns once the mutant is in place in a checkout of the run and its
        tests run there."""
        self.checkout.write_spec(entry("loop", "    return 1\n", "    while True: pass\n"))
        process = self.checkout.start()
        self.addCleanup(self.end_group, process)
        waits.until(lambda: any(self.position(slot / "out" / "test-results" / "python-tools.state.json") == "tools.sample.tests.test_calc.CalcTests.test_spin"
                                and (slot / "tools" / "sample" / "calc.py").read_text() != CALC for slot in self.checkout.other_checkouts()),
                    process, "the mutant's tests")
        return process

    def position(self, state: Path) -> str | None:
        with contextlib.suppress(OSError, ValueError):
            return json.loads(state.read_text())["position"]
        return None

    def end_group(self, process: subprocess.Popen) -> None:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(process.pid, signal.SIGKILL)
        process.wait()
        process.stdout.close()

    def group_ended(self, process: subprocess.Popen) -> bool:
        try:
            os.killpg(process.pid, 0)
        except ProcessLookupError:
            return True
        return False

    def test_sigterm_stops_the_run_and_leaves_no_process_or_directory_and_the_checkout_never_held_the_mutant(self) -> None:
        temporary = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.checkout.environment["TMPDIR"] = str(temporary)
        process = self.start_hung_mutation()
        self.assertNotEqual([], list(temporary.glob("retrosharp-run-*")), "the run stopped below has no temporary directory to leave")
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))

        process.send_signal(signal.SIGTERM)
        output, _ = process.communicate()

        self.assertEqual(1, process.returncode, output)
        self.assertEqual(CALC, self.checkout.text("tools/sample/calc.py"))
        # A process of the run that outlives it, the mutant's loop, leaves this wait to the runner's limit.
        waits.until(lambda: self.group_ended(process), what="the end of every process of the run")
        self.assertEqual([], self.checkout.other_checkouts())
        self.assertEqual([], list(temporary.iterdir()))

    def test_sigterm_stops_a_run_that_waits_for_the_cores_other_runs_hold(self) -> None:
        self.checkout.write_spec(entry("subtract", "a + b", "a - b"))
        taken, done = threading.Event(), threading.Event()

        def hold() -> None:
            with mutate.suite.cores(len(os.sched_getaffinity(0)), lambda: False):
                taken.set()
                done.wait()

        with mock.patch.dict(os.environ, self.checkout.environment):
            thread = threading.Thread(target=hold)
            thread.start()
            self.addCleanup(thread.join)
            self.addCleanup(done.set)
            waits.until(taken.is_set, thread, "the other run taking every core")
        process = self.checkout.start()
        self.addCleanup(process.kill)
        self.assertIn("Waiting for", next(line for line in process.stdout if "Waiting for" in line))

        process.send_signal(signal.SIGTERM)
        output, _ = process.communicate()

        self.assertEqual(1, process.returncode, output)
        self.assertEqual([], self.checkout.other_checkouts())

