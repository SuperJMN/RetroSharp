"""How the tests of tools/ wait.

A test that waits for something that must happen (a process exits, a file appears, a lock is taken, an answer arrives)
waits with no bound of its own: the runner's hang limit, PYTHON_TEST_SECONDS in suite.py, is the one bound, and it
names the test that overruns it. A deadline of the test's own is a guess at how long a correct run takes, which the
load of other sessions' runs overruns (#3594). A blocking call with no timeout (communicate(), wait(), join(), a
blocking readline()) already waits that way; `until` waits for a condition that only polling shows.

Only a wait that shows something does not happen takes a bound, a short one, with `within`. tools/test/tests/
test_waits.py keeps every other bound out of the tests.
"""

from __future__ import annotations

import subprocess
import threading
import time
from typing import Callable, TypeVar

POLL_SECONDS = 0.02
# The seconds a stand-in lives that the code under test must stop: past the runner's limit on a test, so that code that
# waits for it instead hangs the test, which the runner names.
UNTIL_STOPPED = 3600

T = TypeVar("T")
# What brings a condition about: a process, a thread, or a function that says whether it has ended.
Awaited = subprocess.Popen | threading.Thread | Callable[[], bool]


def until(condition: Callable[[], T], awaited: Awaited | None = None, what: str = "the condition") -> T:
    """Waits, with no deadline, until condition() returns a true value, and returns it. Once `awaited` has ended without
    it, the wait fails at once, naming `what`."""
    while not (value := condition()):
        if awaited is not None and ended(awaited):
            if value := condition():
                return value
            raise AssertionError(f"{what} never came: what brings it about ended first")
        time.sleep(POLL_SECONDS)
    return value


def within(seconds: float, condition: Callable[[], object]) -> bool:
    """Whether condition() holds within `seconds`: only for a test that shows something does not happen, which needs a
    bound; a short one shows it. A wait for something that must happen is `until`."""
    deadline = time.monotonic() + seconds
    while not condition():
        if time.monotonic() >= deadline:
            return False
        time.sleep(POLL_SECONDS)
    return True


def ended(awaited: Awaited) -> bool:
    if isinstance(awaited, subprocess.Popen):
        return awaited.poll() is not None
    if isinstance(awaited, threading.Thread):
        return not awaited.is_alive()
    return awaited()
