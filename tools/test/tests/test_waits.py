from __future__ import annotations

import ast
from pathlib import Path
import subprocess
import sys
import textwrap
import unittest
import warnings

from tools.test import waits

ROOT = Path(__file__).resolve().parents[3]
CLOCKS = {"monotonic", "perf_counter"}


def bounds(source: str, first_line: int = 1) -> list[tuple[int, str]]:
    """The wall-clock bounds that a test source, and each program it embeds as a multi-line string, put on a wait, as
    (line, form)."""
    tree = ast.parse(source)
    found = [(first_line + node.lineno - 1, form) for node, form in bounded(tree)]
    for node in ast.walk(tree):
        if isinstance(node, ast.Constant) and isinstance(node.value, str) and "\n" in node.value:
            with warnings.catch_warnings():
                warnings.simplefilter("ignore")
                try:
                    found += bounds(textwrap.dedent(node.value), first_line + node.lineno - 1)
                except SyntaxError:
                    pass
    return sorted(found)


def bounded(tree: ast.AST) -> list[tuple[ast.AST, str]]:
    found = []
    calls = [node for node in ast.walk(tree) if isinstance(node, ast.Call)]
    # within() shows that something does not happen only under assertFalse; anywhere else it bounds a positive wait.
    negative = {id(call.args[0]) for call in calls if called(call) == "assertFalse" and call.args}
    for node in ast.walk(tree):
        if isinstance(node, ast.Call):
            name = called(node)
            if any(keyword.arg == "timeout" for keyword in node.keywords) or (name == "communicate" and len(node.args) > 1):
                found.append((node, "a timeout"))
            # Every wait() of the standard library that takes an argument takes a timeout; join() of a string takes text.
            if (name == "wait" and node.args) or (name == "join" and any(isinstance(argument, ast.Constant) and type(argument.value) in (int, float)
                                                                         for argument in node.args)):
                found.append((node, f"a bound given to {name}()"))
            if name.startswith("assert") and any(clock(inner) for argument in node.args for inner in ast.walk(argument)):
                found.append((node, "an elapsed time asserted"))
            if name == "within" and id(node) not in negative:
                found.append((node, "a positive wait with a bound"))
        if ((isinstance(node, ast.BinOp) and isinstance(node.op, ast.Add) and (clock(node.left) or clock(node.right)))
                or (isinstance(node, ast.Compare) and any(clock(side) for side in [node.left, *node.comparators]))):
            found.append((node, "a deadline"))
        if (isinstance(node, ast.For) and isinstance(node.iter, ast.Call) and getattr(node.iter.func, "id", "") == "range"
                and any(isinstance(inner, ast.Call) and isinstance(inner.func, ast.Attribute) and inner.func.attr in ("sleep", "wait")
                        for statement in node.body for inner in ast.walk(statement))):
            found.append((node, "a counted poll"))
    return found


def called(call: ast.Call) -> str:
    return call.func.attr if isinstance(call.func, ast.Attribute) else getattr(call.func, "id", "")


def clock(node: ast.AST) -> bool:
    return isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute) and node.func.attr in CLOCKS


class WaitTests(unittest.TestCase):
    """A test of tools/ waits for what must happen with no bound of its own: the runner's hang limit is the one bound."""

    def test_no_test_of_tools_bounds_by_wall_clock_a_wait_for_what_must_happen(self) -> None:
        # This file, which tests waits.py itself, is the one that may use within() outside assertFalse.
        found = [f"{path.relative_to(ROOT)}:{line}: {form}" for path in sorted(ROOT.glob("tools/*/tests/*.py"))
                 if path != Path(__file__).resolve() for line, form in bounds(path.read_text(encoding="utf-8"))]

        self.assertEqual([], found, "Wait for what must happen with tools/test/waits.py until(), or a blocking call with "
                                    "no timeout; only a wait that shows something does not happen takes a bound, with "
                                    "assertFalse(waits.within(...)).")

    def test_each_form_of_a_bound_is_found_and_a_negative_wait_through_within_is_not(self) -> None:
        forms = {
            "a timeout": [["output, _ = process.communicate(timeout=30)"], ["output, _ = process.communicate(None, 30)"]],
            "a bound given to wait()": [["self.assertTrue(taken.wait(10))"], ["taken.wait(TIMEOUT)"]],
            "a bound given to join()": [["thread.join(5)"]],
            "a deadline": [["deadline = time.monotonic() + 60"], ["while time.monotonic() < deadline:", "    pass"]],
            "an elapsed time asserted": [["self.assertLess(time.monotonic() - started, 60)"]],
            "a positive wait with a bound": [["self.assertTrue(waits.within(60, done.is_set))"],
                                             ["if not waits.within(30, done.is_set):", "    self.fail()"]],
            "a counted poll": [["for _ in range(600):", "    time.sleep(0.05)"]],
        }
        program = ["PROGRAM = '''", "deadline = time.monotonic() + 60", "'''"]

        self.assertEqual({form: [[(1, form)]] * len(sources) for form, sources in forms.items()},
                         {form: [bounds("\n".join(lines)) for lines in sources] for form, sources in forms.items()})
        self.assertEqual([(2, "a deadline")], bounds("\n".join(program)))
        self.assertEqual([], bounds("self.assertFalse(waits.within(0.5, few.is_set))\nnames = ', '.join(parts)\ndone.wait()"))

    def test_within_says_whether_the_condition_came_before_its_bound(self) -> None:
        self.assertTrue(waits.within(60, iter([False, True]).__next__))
        self.assertFalse(waits.within(0.1, lambda: False))

    def test_until_returns_the_condition_and_fails_at_once_once_what_brings_it_about_ended_without_it(self) -> None:
        process = subprocess.Popen([sys.executable, "-c", "pass"])
        process.wait()

        # The condition holds on the look after the end: it came just before.
        self.assertEqual(1, waits.until(iter([0, 1]).__next__, process))
        with self.assertRaisesRegex(AssertionError, "the note never came"):
            waits.until(lambda: False, process, "the note")


if __name__ == "__main__":
    unittest.main()
