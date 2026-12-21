from __future__ import annotations

import contextlib
import fcntl
import io
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
import uuid
from datetime import datetime, timezone
from collections.abc import Callable
from pathlib import Path
import unittest
from unittest import mock

from tools.agent import issue
from tools.test import waits
from tools.test.tests.test_mutate import CALC, Checkout, entry


def run_hook(command: str, hook_input: dict | None = None) -> tuple[int, str, str]:
    """Runs an issue.py hook as Claude Code does, with the hook input on stdin; returns its exit code, stdout and stderr."""
    with (mock.patch("sys.stdin", io.StringIO(json.dumps(hook_input or {}))),
          mock.patch("sys.stdout", new_callable=io.StringIO) as stdout,
          mock.patch("sys.stderr", new_callable=io.StringIO) as stderr):
        code = issue.main([command])
    return code, stdout.getvalue(), stderr.getvalue()


# A test project's log as dotnet test writes it while the gate runs, with a test that failed.
FAILED_TEST_LOG = """\
Test run for /c/src/P.Tests/bin/Release/net10.0/P.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.
[xUnit.net 00:00:00.08]     P.Tests.TileKindTests.A_walk_meets_its_kinds [FAIL]
  Failed P.Tests.TileKindTests.A_walk_meets_its_kinds [12 ms]
  Error Message:
   Assert.Equal() Failure: Values differ
Expected: 1
Actual:   2
  Stack Trace:
     at P.Tests.TileKindTests.A_walk_meets_its_kinds() in /c/src/P.Tests/TileKindTests.cs:line 6
"""


def running_gate_command(directory: Path, log: str, release: Path) -> str:
    """A shell command that runs as publish's merge gate in the issue whose directory it is given: it records itself as
    run_gate does, writes the log of a test project as suite.py does, and runs until the release file exists, when it
    removes its record as run_gate's end does."""
    source = directory / "fake-test.log"
    source.write_text(log)
    results = directory / "gate-results" / "P.Tests"
    record = directory / "gate-started.json"
    return (f"""printf '{{"pid": %s, "job": "%s"}}' $$ "$(basename "${{RETROSHARP_JOB:-gate}}")" > {record}; """
            f"""mkdir -p {results}; cp {source} {results / "test.log"}; while [ ! -f {release} ]; do sleep 0.02; done; rm -f {record}; """)


def wait_for_jobs_at_cleanup(test: unittest.TestCase, directory: Path) -> None:
    """Has the test, at its cleanup, wait until every job started in the issue's directory has ended, so that none outlives
    it; the cleanups added after this one, which release the jobs a test holds, run before it."""
    def jobs_ended() -> None:
        for job in sorted((directory / "jobs").glob("*/lock")):
            waits.until(lambda: not issue.holds_lock(job.parent), what=f"the end of the job {job.parent.name}")
    test.addCleanup(jobs_ended)


def cloned_repository(test: unittest.TestCase, base: Path, files: dict[str, str]) -> Path:
    """The main checkout base/repo: a clone of the bare origin base/origin.git on master, whose one commit, pushed, holds
    the files. git commits as t for the rest of the test, as a session's shell does."""
    test.enterContext(mock.patch.dict(os.environ, {f"GIT_{who}_{what}": value for who in ("AUTHOR", "COMMITTER")
                                                   for what, value in (("NAME", "t"), ("EMAIL", "t@t"))}))
    root = base / "repo"
    subprocess.run(["git", "init", "-q", "--bare", str(base / "origin.git")], check=True)
    subprocess.run(["git", "clone", "-q", str(base / "origin.git"), str(root)], check=True, capture_output=True)
    issue.git(root, "checkout", "-q", "-b", "master")
    for name, text in files.items():
        (root / name).parent.mkdir(parents=True, exist_ok=True)
        (root / name).write_text(text)
    issue.git(root, "add", "--all")
    issue.git(root, "commit", "-q", "-m", "base")
    issue.git(root, "push", "-q", "origin", "master")
    return root


def run_in(claude: bool) -> contextlib.AbstractContextManager:
    """The environment of a Claude Code session's shell, which sets CLAUDECODE=1, or of the other agent's, which does not."""
    environment = {name: value for name, value in os.environ.items() if name != "CLAUDECODE"}
    return mock.patch.dict(os.environ, {**environment, **({"CLAUDECODE": "1"} if claude else {})}, clear=True)


# What Sandbox's repository holds where RetroSharp's own tools are (the ROM diff, the probes, the test suite, the
# mutation run), SANDBOX_BASE being the sandbox's directory: a program that appends its run to runs.jsonl there (its
# kind: gate for suite.py focus --gate, suite for another run of suite.py, reach for suite.py reach, otherwise its
# script's name; where it ran, on which commit, with which arguments), then takes the next step the test gave its kind
# in steps.json. A step writes its files under the run's --out, prints its stdout instead of where the run was, on which
# commit and with which arguments, waits, when it holds, until the sandbox's release file exists, and exits with its
# code; with no step it only prints and passes. Stopped with SIGTERM, it ends after a pause, as a tool stops its
# children, and records whether its checkout was still there then.
SANDBOX_TOOL = r"""import fcntl, json, os, signal, subprocess, sys, time
from pathlib import Path
base, arguments, where = Path(SANDBOX_BASE), sys.argv[1:], os.getcwd()
kind = "reach" if arguments[:1] == ["reach"] else "gate" if "--gate" in arguments else Path(sys.argv[0]).stem

def recorded(entry):
    with open(base / "runs.jsonl", "a") as runs:
        runs.write(json.dumps(entry) + "\n")

def stopped(*_):
    time.sleep(0.3)
    recorded({"stopped": kind, "checkout": os.path.isdir(where)})
    sys.exit(143)

signal.signal(signal.SIGTERM, stopped)
head = subprocess.run(["git", "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip()
recorded({"tool": kind, "where": where, "commit": head, "arguments": arguments})
with open(base / "steps.lock", "a") as lock:
    fcntl.flock(lock, fcntl.LOCK_EX)
    steps = json.loads((base / "steps.json").read_text()) if (base / "steps.json").exists() else {}
    step = (steps.get(kind) or [{}]).pop(0)
    (base / "steps.json").write_text(json.dumps(steps))
for name, text in step.get("files", {}).items():
    written = Path(arguments[arguments.index("--out") + 1]) / name
    written.parent.mkdir(parents=True, exist_ok=True)
    written.write_text(text)
print(step.get("stdout", " ".join([where, head, *arguments])), flush=True)
# A stand-in the code under test must stop lives past the runner's limit on a test (waits.UNTIL_STOPPED), and no longer.
signal.alarm(UNTIL_STOPPED)
while step.get("hold") and not (base / "release").exists():
    time.sleep(0.02)
sys.exit(step.get("code", 0))
"""

SANDBOX_MERGE_TRIES = 3

# Sandbox's machine: it runs the copy of issue.py in the issue's directory, as a session's `python3 $TMP/issue.py` does,
# with the machine-wide paths under the test's directory, where no other session's claim, publish or gate holds them,
# with short polls and pauses, SANDBOX_MERGE_TRIES tries of a merge, without systemd's slice and, as a script leaves it,
# with no bytecode cache beside the copy; the jobs that copy starts run through it too.
MACHINE = """import importlib.util, sys
from pathlib import Path
base = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("issue", base / "retrosharp-1570-rehearsal" / "issue.py")
issue = sys.modules["issue"] = importlib.util.module_from_spec(spec)
spec.loader.exec_module(issue)
issue.ISSUE_DIRECTORIES = base
issue.CLAIM_LOCK, issue.PUBLISH_LOCK = (base / name for name in ("claim.lock", "publish.lock"))
issue.POLL_SECONDS = issue.MERGE_PAUSE_SECONDS = issue.CLOSE_PAUSE_SECONDS = 0.02
issue.MERGE_TRIES = SANDBOX_MERGE_TRIES
issue.capped_slice = lambda: None
issue.__file__ = __file__
sys.exit(issue.main(sys.argv[1:]))
"""

# Sandbox's GitHub, as the gh program: the repository o/r, whose issues, comments, sub-issues, dependencies and pull
# requests it keeps in github.json, with every call it got, and whose branches are the bare origin's. Like gh, it fails
# in a directory that is no checkout unless GH_REPO names the repository; its merge squashes the pushed branch onto
# the requested base on origin, at the commit it is told to match, and closes the issues the pull request's body closes. faults gives,
# for each of the next pr merge and pr view calls, the error it fails with (a merge that GitHub completes and still
# fails is "merged") or the fields a view answers instead; listed, the fields an issue has in GitHub's lists only, as
# they can lag behind the issue.
GITHUB = r'''import json, os, re, subprocess, sys
from pathlib import Path
base, arguments = Path(__file__).resolve().parents[1], sys.argv[1:]
if os.environ.get("GH_REPO") != "o/r" and ("GH_REPO" in os.environ or subprocess.run(["git", "rev-parse", "--git-dir"], capture_output=True).returncode):
    sys.exit("unable to expand placeholder in path: failed to run git: fatal: not a git repository")
state = json.loads((base / "github.json").read_text())
issues, comments, pulls = state["issues"], state["comments"], state["pulls"]
state["calls"].append(arguments)

def option(name):
    return arguments[arguments.index(name) + 1]

def origin(*git):
    return subprocess.run(["git", "--git-dir", str(base / "origin.git"), *git], check=True, capture_output=True, text=True).stdout.strip()

def comment(number, body):
    identifier = 1 + sum(map(len, comments.values()))
    comments.setdefault(number, []).append({"id": identifier, "body": body, "user": {"login": "o"}, "created_at": "2026-12-11T10:00:00Z",
                                            "updated_at": "2026-12-11T10:00:00Z", "html_url": f"https://github.com/o/r/issues/{number}#issuecomment-{identifier}"})
    return comments[number][-1]

def lines(entries):
    return "\n".join(map(json.dumps, entries))

def answer():
    if arguments[:2] == ["repo", "view"]:
        return "o/r"
    if arguments[0] == "issue":
        entry = issues[arguments[2]]
        if arguments[1] == "edit":
            entry["labels"] = [label for label in entry["labels"] if label["name"] != arguments[4]] + [{"name": arguments[4]}] * (arguments[3] == "--add-label")
        if arguments[1] in ("comment", "close"):
            comment(arguments[2], arguments[-1])
            entry["state"] = "closed" if arguments[1] == "close" else entry["state"]
        return json.dumps({"state": entry["state"].upper(), "labels": entry["labels"]})
    if arguments[0] == "pr":
        if arguments[1] == "list":
            if arguments[arguments.index("--state") + 1] == "open" and state.get("change_after_gate") and (base / "runs.jsonl").exists():
                subprocess.run(["git", "commit", "-q", "--allow-empty", "-m", "unvalidated"], check=True)
            return json.dumps([pull for pull in pulls if (pull["head"], pull["state"]) == (option("--head"), option("--state").upper())
                               and ("--base" not in arguments or pull["baseRefName"] == option("--base"))])
        if arguments[1] == "create":
            pulls.append({"number": 7001 + len(pulls), "head": option("--head"), "baseRefName": option("--base"), "state": "OPEN", "title": option("--title"), "body": option("--body")})
            return f"https://github.com/o/r/pull/{pulls[-1]['number']}"
        pull = next(pull for pull in pulls if str(pull["number"]) == arguments[2])
        if pull["state"] == "OPEN":
            pull["headRefOid"] = origin("rev-parse", f"refs/heads/{pull['head']}")
        base_ref = "refs/heads/" + pull["baseRefName"]
        if arguments[1] == "view" and option("--json").startswith("baseRefName,baseRefOid"):
            return json.dumps({**pull, "baseRefOid": origin("rev-parse", base_ref),
                               **(state["faults"].get("before_merge") or [{}]).pop(0)})
        fault = (state["faults"].get(arguments[1]) or [{}]).pop(0)
        if arguments[1] == "merge":
            if pull["headRefOid"] != option("--match-head-commit"):
                sys.exit("GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)")
            if fault.pop("merged", "error" not in fault):
                origin("update-ref", base_ref, origin("commit-tree", pull["headRefOid"] + "^{tree}", "-p", base_ref, "-m", pull["title"]))
                pull["state"] = "MERGED"
                for closed in re.findall(r"Closes #(\d+)", pull["body"]):
                    issues[closed]["state"] = "closed"
        if "error" in fault:
            sys.exit(fault["error"])
        return json.dumps({**pull, "mergeStateStatus": "CLEAN", **fault})
    endpoint = next(argument for argument in arguments if argument.startswith(("repos/", "https://")))
    number, *rest = endpoint.removeprefix("https://api.github.com/").partition("?")[0].split("/")[4:] + [""]
    method, rest = option("-X") if "-X" in arguments else "GET", "/".join(filter(None, rest))
    body = next((argument.removeprefix("body=") for argument in arguments if argument.startswith("body=")), None)
    if number == "":
        return lines(issues.values())
    if number == "comments":
        edited = next(entry for entries in comments.values() for entry in entries if str(entry["id"]) == rest)
        edited["body"] = body
        return json.dumps(edited)
    if rest == "comments":
        return json.dumps(comment(number, body)) if method == "POST" else lines(comments.get(number, []))
    if method == "GET":
        return json.dumps(issues[number]) if rest == "" else lines({**issues[other], **state["listed"].get(other, {})} for other in state.get(rest, {}).get(number, []))
    return ""

try:
    output = answer()
finally:
    (base / "github.json").write_text(json.dumps(state))
print(output)
'''


class Sandbox:
    """A machine for issue.py to run on for real: a bare origin and its clone, the main checkout, whose master holds
    the issue.py under test and SANDBOX_TOOL where the repository's tools are; GitHub (GITHUB), first on the PATH of each
    command, with roadmap #1354, its sub-issues #1570 and #1571 (claimed, with its branch on origin and its design) and
    #1572 outside it, which #1570 blocks; and MACHINE, which each command runs through, in its own process. A test
    releases the tools that hold (steps); its cleanup releases them too."""

    def __init__(self, test: unittest.TestCase) -> None:
        self.test = test
        self.base = base = Path(test.enterContext(tempfile.TemporaryDirectory())).resolve()
        tool = SANDBOX_TOOL.replace("SANDBOX_BASE", repr(str(base))).replace("UNTIL_STOPPED", str(waits.UNTIL_STOPPED))
        tools = dict.fromkeys(("tools/roms/diff_roms.py", "tools/agent/probe.py", "tools/test/suite.py", "tools/test/mutate.py"), tool)
        self.root = cloned_repository(test, base, {"tools/agent/issue.py": Path(issue.__file__).read_text(), "src/A.cs": "class A {}\n", **tools})
        issue.git(self.root, "push", "-q", "origin", "master:agent/1571-font")
        self.worktree = self.root / ".claude" / "worktrees" / "1570-rehearsal"
        self.directory = base / "retrosharp-1570-rehearsal"
        (base / "machine.py").write_text(MACHINE.replace("SANDBOX_MERGE_TRIES", str(SANDBOX_MERGE_TRIES)))
        (base / "bin").mkdir()
        (base / "bin" / "gh").write_text(f"#!{sys.executable} -I\n{GITHUB}")
        (base / "bin" / "gh").chmod(0o755)
        issues = {str(number): {"number": number, "id": number * 10, "title": f"T{number}", "state": "open",
                                "url": f"https://api.github.com/repos/o/r/issues/{number}",
                                "html_url": f"https://github.com/o/r/issues/{number}", "labels": [{"name": label} for label in labels],
                                "issue_dependencies_summary": {"blocked_by": 0}, "sub_issues_summary": {"total": total, "completed": 0}}
                  for number, labels, total in ((1354, ["roadmap"], 2), (1570, ["priority:medium"], 0),
                                                (1571, ["priority:medium", "agent:claimed"], 0), (1572, ["priority:low"], 0))}
        for number in ("1570", "1571"):
            issues[number]["parent_issue_url"] = issues["1354"]["url"]
        design = {"id": 1, "body": "<!-- design -->\nThe font.", "html_url": "https://github.com/o/r/issues/1571#issuecomment-1"}
        (base / "github.json").write_text(json.dumps({"issues": issues, "comments": {"1571": [design]}, "pulls": [], "calls": [], "faults": {},
                                                      "listed": {}, "sub_issues": {"1354": ["1570", "1571"]}, "dependencies/blocking": {"1570": ["1572"]}}))
        wait_for_jobs_at_cleanup(test, self.directory)
        test.addCleanup(self.release)

    @property
    def github(self) -> dict:
        return json.loads((self.base / "github.json").read_text())

    def file(self, name: str, text: str) -> Path:
        (self.base / name).write_text(text)
        return self.base / name

    def run(self, where: Path, *command: str) -> tuple[int, str]:
        """Runs an issue.py command in `where`, as a session's shell there does; returns its exit code and what it printed."""
        return self.ended(self.process(where, *command))

    def process(self, where: Path, *command: str) -> subprocess.Popen:
        """The process of an issue.py command run in `where`, in a process group of its own."""
        environment = {name: value for name, value in os.environ.items() if name not in ("GH_REPO", issue.JOB_VARIABLE)}
        environment |= {"PATH": f"{self.base / 'bin'}{os.pathsep}{environment['PATH']}", "CLAUDE_CODE_SESSION_ID": ""}
        return subprocess.Popen([sys.executable, str(self.base / "machine.py"), *command], cwd=where, env=environment,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, start_new_session=True)

    def start(self, where: Path, *command: str) -> subprocess.Popen:
        """Starts an issue.py command, which the test's cleanup ends, with the tools it started, if it still runs."""
        process = self.process(where, *command)

        def end() -> None:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGKILL)
            process.communicate()

        self.test.addCleanup(end)
        return process

    @staticmethod
    def ended(process: subprocess.Popen) -> tuple[int, str]:
        """A started command's exit code and what it printed, once it ends."""
        stdout, stderr = process.communicate()
        return process.returncode, stdout + stderr

    def steps(self, **steps: list[dict]) -> None:
        """What the tools do on their next runs, by kind (SANDBOX_TOOL)."""
        (self.base / "steps.json").write_text(json.dumps(steps))

    def runs(self, kind: str | None = None) -> list[dict]:
        """The tools' runs so far, in order, of that kind; without a kind, their stops too."""
        path = self.base / "runs.jsonl"
        entries = [json.loads(line) for line in path.read_text().splitlines()] if path.exists() else []
        return [entry for entry in entries if kind is None or entry.get("tool") == kind]

    def release(self) -> None:
        """Lets each tool that holds end."""
        (self.base / "release").touch()

    def commit(self, text: str) -> str:
        """Commits this text of src/A.cs in the worktree; returns the commit."""
        (self.worktree / "src" / "A.cs").write_text(text)
        issue.git(self.worktree, "commit", "-q", "-am", "A change")
        return issue.git(self.worktree, "rev-parse", "HEAD")

    def move_master(self, name: str = "b.txt", text: str = "master moved\n") -> str:
        """Pushes to origin's master, from the main checkout, a commit that writes the file; returns it."""
        (self.root / name).write_text(text)
        issue.git(self.root, "add", name)
        issue.git(self.root, "commit", "-q", "-m", "master moved")
        issue.git(self.root, "push", "-q", "origin", "master")
        return issue.git(self.root, "rev-parse", "HEAD")

    def pushed(self) -> bool:
        """Whether the issue's branch reached origin."""
        return bool(issue.git(self.base / "origin.git", "branch", "--list", "agent/1570-*"))

    def ran(self, where: Path, *command: str, code: int = 0) -> str:
        """What a command printed, which ended with this code."""
        ended, output = self.run(where, *command)
        self.test.assertEqual(code, ended, f"{' '.join(command)}\n{output}")
        return output

    def claim(self, slug: str = "rehearsal", code: int = 0, *options: str) -> str:
        """A session's first steps, from the main checkout: master's issue.py put in the issue's directory, where earlier
        work on the issue left a stale record, and the claim of #1570 run with it; returns what the claim printed."""
        self.directory.mkdir()
        (self.directory / "issue.py").write_text(issue.git(self.root, "show", "origin/master:tools/agent/issue.py") + "\n")
        (self.directory / "submit.json").write_text("{}")
        return self.ran(self.root, "claim", "1570", slug, *options, code=code)

    def change(self, change: Callable[[dict], object]) -> None:
        """Changes what GitHub holds."""
        github = self.github
        change(github)
        (self.base / "github.json").write_text(json.dumps(github))

    def gh(self, *arguments: str) -> str:
        """What GitHub does and answers on a gh call made in the main checkout."""
        return subprocess.run([str(self.base / "bin" / "gh"), *arguments], cwd=self.root, check=True, capture_output=True, text=True).stdout.strip()


class ClaimTests(unittest.TestCase):
    """claim of #1570 on a Sandbox, whose roadmap #1354 already holds the claimed #1571."""

    def claim(self, change: Callable[[dict], object] = lambda github: None, slug: str = "rehearsal", code: int = 0) -> tuple[Sandbox, str]:
        """Claims #1570 on a new Sandbox whose GitHub `change` changed first, with the exit code expected; returns the
        sandbox and what the claim printed."""
        sandbox = Sandbox(self)
        sandbox.change(change)
        return sandbox, sandbox.claim(slug, code)

    @staticmethod
    def also_claimed(state: str = "open") -> Callable[[dict], None]:
        """Makes #1572 a second claimed sub-issue of #1354, in this state."""
        def change(github: dict) -> None:
            github["issues"]["1572"].update(state=state, labels=[{"name": "agent:claimed"}])
            github["sub_issues"]["1354"].append("1572")
        return change

    @staticmethod
    def writes(sandbox: Sandbox) -> list[list[str]]:
        return [call[:4] for call in sandbox.github["calls"] if call[:2] in (["issue", "edit"], ["issue", "comment"])]

    def test_a_slug_is_lowercase_words_joined_by_hyphens(self) -> None:
        self.assertTrue(issue.SLUG.fullmatch("bank-crossing"))
        for slug in ("Bank", "bank_crossing", "-bank", "bank-", "bank crossing", ""):
            self.assertIsNone(issue.SLUG.fullmatch(slug), slug)

    def test_a_bad_slug_is_refused_before_anything_runs(self) -> None:
        sandbox, _ = self.claim(slug="Bank Crossing", code=2)
        self.assertEqual(([], False), (sandbox.github["calls"], sandbox.worktree.parent.exists()))

    def test_a_closed_issue_is_refused(self) -> None:
        sandbox, output = self.claim(lambda github: github["issues"]["1570"].update(state="closed"), code=2)
        self.assertIn("#1570 is closed", output)
        self.assertEqual([], self.writes(sandbox))

    def test_a_failed_worktree_creation_releases_the_claim(self) -> None:
        sandbox = Sandbox(self)
        # git refuses to make a worktree in a directory that holds something.
        (sandbox.worktree / "left").mkdir(parents=True)

        sandbox.claim(code=1)

        self.assertEqual([["issue", "edit", "1570", "--add-label"], ["issue", "edit", "1570", "--remove-label"]], self.writes(sandbox))

    def test_a_roadmap_with_two_claimed_sub_issues_refuses_a_third_claim_before_writing_anything(self) -> None:
        sandbox, output = self.claim(self.also_claimed(), code=3)
        self.assertIn("#1354", output)
        self.assertIn("#1571, #1572", output)
        # The stale record that earlier work left in the issue's directory stays too.
        self.assertEqual(([], False, "{}"), (self.writes(sandbox), sandbox.worktree.exists(), (sandbox.directory / "submit.json").read_text()))

    def test_the_claim_goes_ahead_under_the_cap_of_open_claimed_sub_issues_of_a_roadmap(self) -> None:
        cases = {
            "one open claimed sub-issue and a closed one": self.also_claimed("closed"),
            "a parent that is not a roadmap": lambda github: (self.also_claimed()(github), github["issues"]["1354"].update(labels=[])),
        }
        for case, change in cases.items():
            with self.subTest(case):
                sandbox, _ = self.claim(change)
                self.assertIn("agent:claimed", issue.label_names(sandbox.github["issues"]["1570"]))

    def test_a_claim_prints_only_the_claim_even_with_other_claimed_sub_issues(self) -> None:
        _, printed = self.claim()
        self.assertEqual(["Claimed", "Worktree:", "Branch:", "Directory:"], [line.split(" ")[0] for line in printed.splitlines()])


class ProductionLinesTests(unittest.TestCase):
    def test_production_lines_count_sources_outside_test_projects_against_the_merge_base(self) -> None:
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        def run(*arguments: str) -> str:
            return issue.git(root, "-c", "user.name=t", "-c", "user.email=t@t", *arguments)
        def write(path: str, text: str | bytes) -> None:
            (root / path).parent.mkdir(parents=True, exist_ok=True)
            (root / path).write_bytes(text if isinstance(text, bytes) else text.encode())
        run("init", "-q")
        write("src/A/B.cs", "".join(f"line {number}\n" for number in range(20)))
        write("src/A.Tests/T.cs", "t\n")
        run("add", "."); run("commit", "-q", "-m", "base")
        run("update-ref", "refs/remotes/origin/master", "HEAD")
        run("checkout", "-q", "-b", "work")
        run("mv", "src/A/B.cs", "src/A/C.cs")
        write("src/A/C.cs", "".join(f"line {number}\n" for number in range(20)) + "added\n")
        write("src/A.Tests/T.cs", "t\n" * 50)
        run("add", "."); run("commit", "-q", "-m", "work")
        write("src/New.cs", "a\nb\nc\n")
        write("sdk/K/img.png", b"\x89PNG\xff\xfe\x00")
        self.assertEqual("Production lines: +24 \u221220 (net +4), src/ and sdk/ without tests.", issue.production_lines(root))


# An earlier run of the issue whose directory and lock it is given (checks, a mutation run): it holds that place as such a run
# does and reports, in a file named after the lock, when a SIGTERM stops it, as one stops such a run.
EARLIER_RUN = """
import signal, sys, time
from pathlib import Path
from tools.agent import issue
directory, name = Path(sys.argv[1]), sys.argv[2]
try:
    with issue.interruptible(), issue.sole(directory, name, "run"):
        try:
            print("running", flush=True)
            signal.pause()
        except KeyboardInterrupt:
            # A stopped run ends its tools and removes its checkouts while it still holds its place.
            time.sleep(0.5)
            (directory / f"{name}-ended").touch()
            raise
except KeyboardInterrupt:
    pass
"""


def start_earlier_run(test: unittest.TestCase, directory: Path, lock: str) -> subprocess.Popen:
    """A real earlier run that holds the issue's lock `lock` until it is stopped."""
    earlier = subprocess.Popen(
        [sys.executable, "-c", EARLIER_RUN, str(directory), lock],
        cwd=Path(issue.__file__).parents[2], stdout=subprocess.PIPE, text=True)
    test.addCleanup(earlier.stdout.close)
    test.addCleanup(earlier.wait)
    test.addCleanup(earlier.kill)
    test.assertEqual("running\n", earlier.stdout.readline())
    return earlier


def summary(*projects: tuple[str, str, list[str], list[str]]) -> dict:
    """A suite.py summary.json: each project's name, status, failing tests and unfinished tests."""
    return {"build_errors": [], "projects": [{"project": name, "status": status, "unfinished": unfinished,
                                              "failures": [{"name": test, "message": "m", "frame": ""} for test in failures]}
                                             for name, status, failures, unfinished in projects]}


class ArgumentTests(unittest.TestCase):
    """What publish and mutate read from their arguments and the branch, before they reach git or GitHub."""

    def test_mutate_without_a_spec_runs_nothing(self) -> None:
        for arguments in (["mutate"], ["mutate", "--only", "one"]):
            with self.subTest(arguments), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                issue.main(arguments)

    def test_meets_takes_an_issues_number(self) -> None:
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()) as error:
            issue.main(["publish", "--title", "Title", "--body-file", "body.md", "--meets", "one", "note.md"])
        self.assertIn("--meets takes an issue's number", error.getvalue())

    def test_meets_is_refused_on_a_branch_without_an_issue(self) -> None:
        with self.assertRaisesRegex(issue.Refused, "names no issue"):
            issue.met_notes(Path("/nowhere"), None, [(1300, Path("/nowhere/note.md"))], False)

    def test_the_issue_comes_from_the_branch_name(self) -> None:
        self.assertEqual(1298, issue.issue_of("agent/1298-bank-crossing"))
        self.assertIsNone(issue.issue_of("agent/suite-origin-base"))

    def test_a_body_that_does_not_close_the_issue_gets_a_closing_reference(self) -> None:
        self.assertEqual("Closes #1298.\n\nPart of #1302.", issue.with_closing_reference("Part of #1302.", 1298))

    def test_a_body_that_already_closes_the_issue_is_kept(self) -> None:
        for body in ("Closes #1298. Part of #1302.", "fixes #1298", "Resolved #1298 here"):
            self.assertEqual(body, issue.with_closing_reference(body, 1298))

    def test_closing_another_issue_does_not_count(self) -> None:
        self.assertTrue(issue.with_closing_reference("Closes #12980.", 1298).startswith("Closes #1298.\n"))

    def test_a_branch_without_an_issue_keeps_its_body(self) -> None:
        self.assertEqual("Part of #1302.", issue.with_closing_reference("Part of #1302.", None))


class IntegrationBaseTests(unittest.TestCase):
    def setUp(self) -> None:
        self.s = Sandbox(self)
        self.target = "integration/compiler-architecture"
        self.root = self.s.root
        self.master = issue.git(self.root, "rev-parse", "master")
        issue.git(self.root, "switch", "-q", "-c", self.target)
        (self.root / "integration.txt").write_text("only on integration")
        (self.root / "tools/agent/issue.py").write_text("raise SystemExit('old publisher')\n")
        issue.git(self.root, "add", "integration.txt", "tools/agent/issue.py")
        issue.git(self.root, "commit", "-qm", "integration")
        issue.git(self.root, "push", "-q", "origin", self.target)
        issue.git(self.root, "switch", "-q", "master")
        self.body = self.s.file("body.md", "Part of the integration work.")
        self.publish = ("publish", "--title", "Test", "--body-file", str(self.body))

    def roadmap(self) -> None:
        def link(state):
            parent = state["issues"]["179"] = state["issues"].pop("1354")
            parent.update(number=179, url="https://api.github.com/repos/o/r/issues/179")
            state["issues"]["1570"]["parent_issue_url"] = parent["url"]
            state["sub_issues"]["179"] = state["sub_issues"].pop("1354")
        self.s.change(link)

    def test_roadmap_claim_gate_publication_and_cleanup_stay_on_the_integration_branch(self) -> None:
        self.roadmap()
        self.s.claim()
        self.assertEqual("only on integration", (self.s.worktree / "integration.txt").read_text())
        self.s.commit("class Change {}")
        self.s.ran(self.s.worktree, "checks")
        self.assertIn("supervised merge", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertEqual("OPEN", self.s.github["pulls"][0]["state"])
        self.assertFalse([c for c in self.s.github["calls"] if c[:2] == ["pr", "merge"]])
        self.s.gh("pr", "merge", "7001", "--match-head-commit", issue.git(self.s.worktree, "rev-parse", "HEAD"))
        self.s.ran(self.s.worktree, *self.publish)
        self.s.ran(self.root, "cleanup", "1570")
        [pull] = self.s.github["pulls"]
        self.assertEqual((self.target, "MERGED"), (pull["baseRefName"], pull["state"]))
        for kind in ("gate", "diff_roms", "probe"):
            self.assertIn("origin/" + self.target, self.s.runs(kind)[0]["arguments"])
        self.assertEqual("class Change {}", issue.git(self.root, "show", "origin/" + self.target + ":src/A.cs"))
        self.assertEqual(self.master, issue.git(self.root, "rev-parse", "origin/master"))

    def test_an_explicit_master_cannot_redirect_a_roadmap_claim(self) -> None:
        self.roadmap()
        self.assertIn(self.target, self.s.claim("rehearsal", 2, "--base", "master"))
        self.assertEqual([], ClaimTests.writes(self.s))

    def test_joining_the_roadmap_after_claim_blocks_publication_to_master(self) -> None:
        self.s.claim()
        self.s.commit("class Change {}")
        self.roadmap()
        self.assertIn("now requires " + self.target, self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse(self.s.pushed())
        self.assertFalse(self.s.github["pulls"])

    def test_edits_to_the_record_cannot_redirect_a_claim(self) -> None:
        self.s.claim("rehearsal", 0, "--base", self.target)
        self.s.commit("class Change {}")
        (self.s.directory / issue.BASE_FILE).write_text("master")
        self.assertIn("changed since claim", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse(self.s.pushed())

    def test_an_existing_pr_to_another_base_stops_before_pushing(self) -> None:
        self.s.claim("rehearsal", 0, "--base", self.target)
        self.s.commit("class Change {}")
        self.s.gh("pr", "create", "--base", "master", "--head", "agent/1570-rehearsal", "--title", "Wrong", "--body", "No")
        self.assertIn("expected " + self.target, self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse(issue.git(self.root, "ls-remote", "--heads", "origin", "agent/1570-rehearsal"))
        self.assertEqual("Wrong", self.s.github["pulls"][0]["title"])

    def test_a_commit_during_the_final_pr_lookup_is_not_pushed(self) -> None:
        self.roadmap()
        self.s.claim()
        self.s.commit("class Change {}")
        self.s.change(lambda gh: gh.update(change_after_gate=True))
        self.assertIn("changed after the gate", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse(self.s.pushed())
        self.assertFalse(self.s.github["pulls"])

    def test_a_retarget_or_base_move_after_creation_prevents_the_merge(self) -> None:
        self.roadmap()
        self.s.claim()
        self.s.commit("class Change {}")
        self.s.change(lambda gh: gh.update(faults={"before_merge": [{"baseRefName": "master"}, {"baseRefOid": self.master}]}))
        self.assertIn("expected " + self.target, self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertIn("moved after the gate", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse([c for c in self.s.github["calls"] if c[:2] == ["pr", "merge"]])

    def test_integration_advancing_during_validation_requires_a_second_gate(self) -> None:
        self.roadmap()
        self.s.claim()
        self.s.commit("class Change {}")
        self.s.steps(gate=[{"hold": True}])
        publish = self.s.start(self.s.worktree, *self.publish)
        waits.until(lambda: self.s.runs("gate"), publish, "the start of the merge gate")
        issue.git(self.root, "switch", "-q", self.target)
        (self.root / "integration.txt").write_text("next change")
        issue.git(self.root, "commit", "-qam", "advance integration")
        issue.git(self.root, "push", "-q", "origin", self.target)
        self.s.release()
        code, output = self.s.ended(publish)
        self.assertEqual(2, code, output)
        self.assertIn("supervised merge", output)
        self.assertEqual(2, len(self.s.runs("gate")))
        self.assertNotIn("--since", self.s.runs("gate")[1]["arguments"])
        self.assertEqual("next change", (self.s.worktree / "integration.txt").read_text())
        self.assertEqual(self.master, issue.git(self.root, "rev-parse", "origin/master"))

    def test_reclaiming_kept_work_remembers_the_selected_base(self) -> None:
        self.s.claim("rehearsal", 0, "--base", self.target)
        self.s.commit("class Change {}")
        (self.s.directory / issue.BASE_FILE).unlink()
        self.s.ran(self.root, "cleanup", "1570", "--release")
        self.s.ran(self.root, "claim", "1570", "rehearsal", "--base", "master", code=2)
        self.s.ran(self.root, "claim", "1570", "rehearsal")
        self.assertIn("supervised merge", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertEqual(self.target, self.s.github["pulls"][0]["baseRefName"])

    def test_an_unknown_destination_refuses_the_claim_before_labeling(self) -> None:
        self.s.claim("rehearsal", 1, "--base", "integration/unknown")
        self.assertEqual([], ClaimTests.writes(self.s))

    def test_lost_base_record_never_falls_back_to_master(self) -> None:
        self.roadmap()
        self.s.claim()
        self.s.commit("class Change {}")
        (self.s.directory / issue.BASE_FILE).unlink()
        self.assertIn("No recorded base", self.s.ran(self.s.worktree, *self.publish, code=2))
        self.assertFalse(self.s.github["pulls"])


class PublishTests(unittest.TestCase):
    """publish of #1570 on a Sandbox, after its claim and one commit: its merge gate is the sandbox's suite.py, and
    GitHub squash-merges the pull request unless a test gives it faults."""

    BLOCKED = {"error": "GraphQL: Pull request is not mergeable"}

    def setUp(self) -> None:
        self.sandbox = Sandbox(self)
        self.sandbox.claim()
        self.first = self.sandbox.commit("class A {}\nclass B {}\n")
        self.body = self.sandbox.file("body.md", "Part of #1354.")

    def arguments(self, meets: tuple[tuple[int, str], ...]) -> list[str]:
        """publish's command; `meets` gives, per issue passed with --meets, the text of its note file."""
        notes = [word for number, text in meets for word in ("--meets", str(number), str(self.sandbox.file(f"met-{number}.md", text)))]
        return ["publish", "--title", "Title", "--body-file", str(self.body), *notes]

    def publish(self, *meets: tuple[int, str]) -> tuple[int, str]:
        """Publishes from the worktree; returns the exit code and what it printed."""
        return self.sandbox.run(self.sandbox.worktree, *self.arguments(meets))

    def start_publish(self) -> subprocess.Popen:
        return self.sandbox.start(self.sandbox.worktree, *self.arguments(()))

    def faults(self, **faults: list[dict]) -> None:
        """What GitHub does on the next pr merge and pr view calls (GITHUB)."""
        self.sandbox.change(lambda github: github.update(faults=faults))

    def unmerged_publish(self) -> None:
        """A publish whose gate passes and whose pull request GitHub then reports blocked, so the branch stays unmerged."""
        self.faults(merge=[self.BLOCKED], view=[{"mergeStateStatus": "BLOCKED"}])
        code, output = self.publish()
        self.assertEqual(1, code, output)
        self.assertIn("cannot merge", output)

    def gate_started(self, publish: subprocess.Popen) -> None:
        waits.until(lambda: self.sandbox.runs("gate"), publish, "the start of the merge gate")

    def gates(self) -> list[tuple[str, ...]]:
        """The merge gates that ran, in order: the commit each one tested and suite.py's arguments before --out."""
        return self.before_out("gate")

    def master_runs(self) -> list[tuple[str, ...]]:
        """The runs of a failed gate's tests, with the commit each one ran on and suite.py's arguments before --out."""
        return self.before_out("suite")

    def before_out(self, kind: str) -> list[tuple[str, ...]]:
        return [(run["commit"], *run["arguments"][:run["arguments"].index("--out")]) for run in self.sandbox.runs(kind)]

    def head(self) -> str:
        return issue.git(self.sandbox.worktree, "rev-parse", "HEAD")

    def tree(self, commit: str) -> str:
        return issue.git(self.sandbox.worktree, "rev-parse", f"{commit}^{{tree}}")

    def merges(self) -> int:
        return len([call for call in self.sandbox.github["calls"] if call[:2] == ["pr", "merge"]])

    def merged_at(self) -> str:
        [pull] = self.sandbox.github["pulls"]
        self.assertEqual("MERGED", pull["state"])
        return pull["headRefOid"]

    def blocks(self, *numbers: int, claimed: tuple[int, ...] = (), closed: tuple[int, ...] = (), listed_open: tuple[int, ...] = ()) -> None:
        """#1570 blocks these issues, open unless `closed`, held by another session when `claimed`; GitHub's lists give
        those `listed_open` as open whatever their state."""
        def change(github: dict) -> None:
            for number in numbers:
                github["issues"][str(number)] = {
                    **github["issues"]["1572"], "number": number, "title": f"T{number}", "state": "closed" if number in closed else "open",
                    "url": f"https://api.github.com/repos/o/r/issues/{number}", "html_url": f"https://github.com/o/r/issues/{number}",
                    "labels": [{"name": "priority:low"}] + [{"name": "agent:claimed"}] * (number in claimed)}
            github["dependencies/blocking"]["1570"] = [str(number) for number in numbers]
            github["listed"] = {str(number): {"state": "open"} for number in listed_open}
        self.sandbox.change(change)

    def notes(self) -> dict[str, list[str]]:
        """The comments of each issue but #1570, which holds its claim's, and #1571, which holds its design."""
        return {number: [entry["body"] for entry in entries] for number, entries in self.sandbox.github["comments"].items() if number not in ("1570", "1571")}

    def test_meets_refuses_before_the_gate_an_issue_it_cannot_close(self) -> None:
        self.blocks(1572, 1573, 1574, claimed=(1573,), closed=(1574,))
        cases = {"an issue #1570 does not block": (((1571, "Held."),), "does not block #1571"),
                 "an issue another session holds": (((1573, "Held."),), "holds #1573"),
                 "a closed issue": (((1574, "Held."),), "#1574 is closed"),
                 "a blank note": (((1572, " \n"),), "is blank"),
                 "the second of two": (((1572, "Held."), (1571, "Held.")), "does not block #1571")}
        for case, (meets, reason) in cases.items():
            with self.subTest(case):
                code, output = self.publish(*meets)
                self.assertEqual(2, code, output)
                self.assertIn(reason, output)
        self.assertEqual(([], False, {}), (self.sandbox.runs(), self.sandbox.pushed(), self.notes()))

    def test_a_publish_again_on_a_merged_branch_runs_no_gate_and_leaves_the_notes_it_had_not_left_and_none_twice(self) -> None:
        self.blocks(1572, 1573)
        self.assertEqual(0, self.publish((1572, "Held by A."))[0])

        for _ in range(2):
            code, output = self.publish((1572, "Held by A."), (1573, "Held by B."))
            self.assertEqual(0, code, output)
            self.assertIn("already merged this branch", output)

        # The pull request closed #1572 as it merged; #1573, not in its body, publish closes.
        self.assertEqual({"1572": ["From #1570:\n\nHeld by A."], "1573": ["From #1570:\n\nHeld by B.", "Closed by #7001."]}, self.notes())
        self.assertEqual(["closed"] * 3, [self.sandbox.github["issues"][number]["state"] for number in ("1570", "1572", "1573")])
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master")], self.gates())

    def test_a_met_issue_that_another_session_claims_while_the_gate_runs_keeps_that_claim(self) -> None:
        self.blocks(1572)
        self.sandbox.steps(gate=[{"hold": True}])
        publish = self.sandbox.start(self.sandbox.worktree, *self.arguments(((1572, "Held."),)))
        self.gate_started(publish)
        self.sandbox.change(lambda github: github["issues"]["1572"]["labels"].append({"name": "agent:claimed"}))
        self.sandbox.release()

        code, output = self.sandbox.ended(publish)

        self.assertEqual(0, code, output)
        self.assertEqual((["priority:medium"], ["priority:low", "agent:claimed"]),
                         tuple(issue.label_names(self.sandbox.github["issues"][number]) for number in ("1570", "1572")))

    def test_publish_names_the_open_issues_the_merged_one_was_blocking_that_it_was_not_told_it_meets(self) -> None:
        # GitHub's list still gives #1572 as open after the merge closed it.
        self.blocks(1572, 1573, 1574, closed=(1574,), listed_open=(1572,))

        code, output = self.publish((1572, "Held."))

        self.assertEqual(0, code, output)
        self.assertIn("#1573 T1573", output)
        self.assertIn("--meets", output)
        self.assertNotIn("T1572", output)
        self.assertNotIn("T1574", output)

    def test_a_second_publish_waits_while_another_holds_the_lock(self) -> None:
        with open(self.sandbox.base / "publish.lock", "a+") as held:
            fcntl.flock(held, fcntl.LOCK_EX)
            second = self.start_publish()
            self.assertIn("Another publish runs on this machine", second.stdout.readline())
            self.assertFalse(waits.within(0.5, lambda: second.poll() is not None or self.sandbox.runs()), "The second publish ran while the lock was held.")
        self.assertEqual(0, self.sandbox.ended(second)[0])
        self.assertTrue(self.sandbox.pushed())

    def test_refusals_of_publish_checks_and_mutate_come_before_anything_runs(self) -> None:
        sandbox, worktree = self.sandbox, self.sandbox.worktree
        spec = sandbox.directory / "mutations.json"
        spec.write_text("[1]")
        self.assertIn("from an agent branch", sandbox.ran(sandbox.root, *self.arguments(()), code=2))
        self.assertIn("from an agent branch", sandbox.ran(sandbox.root, "mutate", str(spec), code=2))
        self.assertIn("There is no spec", sandbox.ran(worktree, "mutate", str(sandbox.directory / "none.json"), code=2))
        # Each runs on HEAD, which would not see an edited file nor a new one.
        (worktree / "src" / "A.cs").write_text("class A { }\n")
        (worktree / "src" / "New.cs").write_text("class New {}\n")
        for command in (self.arguments(()), ["checks"], ["mutate", str(spec)]):
            with self.subTest(command[0]):
                output = sandbox.ran(worktree, *command, code=2)
                self.assertIn("\n  src/A.cs\n  src/New.cs\n", output)
        self.assertEqual(([], False), (sandbox.runs(), sandbox.pushed()))

    def test_publish_after_the_versions_gate_passed_on_its_code_and_master_runs_no_gate_again(self) -> None:
        moved = self.sandbox.move_master()

        output = self.sandbox.ran(self.sandbox.worktree, "gate")

        # The version's gate tests HEAD merged with master, as publish would, and leaves the worktree as it was.
        [(tested, *arguments)] = self.gates()
        self.assertEqual((["focus", "--gate", "--base", "origin/master"], [self.first, moved], self.first),
                         (arguments, issue.git(self.sandbox.worktree, "rev-parse", f"{tested}^1", f"{tested}^2").split(), self.head()), output)
        self.assertEqual(0, self.publish()[0])
        self.assertEqual(1, len(self.gates()))
        self.assertEqual(self.tree(tested), self.tree(self.merged_at()))

    def test_a_versions_gate_that_fails_exits_with_its_code_and_leaves_no_pass_for_publish(self) -> None:
        self.sandbox.steps(gate=[{"code": 1}])

        code, output = self.sandbox.run(self.sandbox.worktree, "gate")

        self.assertEqual(1, code, output)
        self.assertIn("The merge gate failed", output)
        self.assertEqual(0, self.publish()[0])
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master")] * 2, self.gates())

    def test_nothing_is_pushed_when_the_gate_fails(self) -> None:
        self.sandbox.steps(gate=[{"code": 1}])
        self.assertEqual(1, self.publish()[0])
        self.assertEqual((False, []), (self.sandbox.pushed(), self.sandbox.github["pulls"]))

    def test_master_moving_during_the_gate_is_merged_and_gated_again_since_the_tree_that_passed(self) -> None:
        self.sandbox.steps(gate=[{"hold": True}])
        publish = self.start_publish()
        self.gate_started(publish)
        moved = self.sandbox.move_master()
        self.sandbox.release()

        code, output = self.sandbox.ended(publish)

        self.assertEqual(0, code, output)
        merge = self.head()
        self.assertEqual([self.first, moved], issue.git(self.sandbox.worktree, "rev-parse", "HEAD^1", "HEAD^2").split())
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master"), (merge, "focus", "--gate", "--base", "origin/master", "--since", self.tree(self.first))], self.gates())
        self.assertEqual(merge, self.merged_at())

    def test_a_commit_during_the_gate_stops_the_publication(self) -> None:
        self.sandbox.steps(gate=[{"hold": True}])
        publish = self.start_publish()
        self.gate_started(publish)
        self.sandbox.commit("class A {}\nclass C {}\n")
        self.sandbox.release()

        code, output = self.sandbox.ended(publish)

        self.assertEqual(2, code, output)
        self.assertIn("The branch changed while the gate ran", output)
        self.assertFalse(self.sandbox.pushed())

    def test_a_merge_of_master_with_conflicts_is_refused_before_any_gate(self) -> None:
        self.sandbox.move_master("src/A.cs", "class C {}\n")

        code, output = self.publish()

        self.assertEqual(4, code, output)
        self.assertIn("\n  src/A.cs\n", output)
        self.assertEqual(([], False), (self.gates(), self.sandbox.pushed()))

    def test_a_stopped_gate_ends_suite_before_it_removes_the_checkout(self) -> None:
        self.sandbox.steps(gate=[{"hold": True}])
        publish = self.start_publish()
        self.gate_started(publish)

        publish.send_signal(signal.SIGTERM)
        self.sandbox.ended(publish)

        self.assertEqual([{"stopped": "gate", "checkout": True}], [run for run in self.sandbox.runs() if "stopped" in run])
        self.assertFalse(Path(self.sandbox.runs("gate")[0]["where"]).exists())

    def test_a_failed_status_read_after_merge_does_not_repeat_the_merge(self) -> None:
        self.faults(view=[{"error": "HTTP 502: Bad Gateway"}])
        self.assertEqual(0, self.publish()[0])
        self.assertEqual((1, self.first), (self.merges(), self.merged_at()))

    def test_a_merge_that_github_completed_before_failing_counts(self) -> None:
        self.faults(merge=[{"error": "GraphQL: Pull request is already merged", "merged": True}])
        self.assertEqual(0, self.publish()[0])
        self.assertEqual((1, self.first), (self.merges(), self.merged_at()))

    def test_a_merge_github_left_in_progress_is_tried_again_until_it_merges(self) -> None:
        self.faults(merge=[{"error": "HTTP 502: Bad Gateway"}, {"error": "GraphQL: Merge already in progress (mergePullRequest)"}],
                    view=[{"error": "HTTP 502: Bad Gateway"}])

        code, output = self.publish()

        self.assertEqual(0, code, output)
        self.assertEqual((3, self.first), (self.merges(), self.merged_at()))
        self.assertEqual(["priority:medium"], issue.label_names(self.sandbox.github["issues"]["1570"]))

    def test_a_pull_request_that_cannot_merge_stops_the_publication_at_once(self) -> None:
        views = [{"mergeStateStatus": status} for status in ("BEHIND", "BLOCKED", "DIRTY", "DRAFT")] + [{"headRefOid": "0" * 40}, {"state": "CLOSED"}]
        for view in views:
            with self.subTest(view=view):
                merges = self.merges()
                self.faults(merge=[self.BLOCKED], view=[view])
                code, output = self.publish()
                self.assertEqual(1, code, output)
                self.assertIn("cannot merge", output)
                self.assertEqual(merges + 1, self.merges())

    def test_a_merge_that_does_not_happen_in_time_says_to_publish_again(self) -> None:
        self.faults(merge=[{"error": "GraphQL: Merge already in progress (mergePullRequest)"}] * SANDBOX_MERGE_TRIES)

        code, output = self.publish()

        self.assertEqual(1, code, output)
        self.assertIn("publish again later", output)
        self.assertEqual(SANDBOX_MERGE_TRIES, self.merges())

    def test_a_publish_again_after_a_gate_that_passed_gates_again_only_since_master_moved_and_since_the_tree_that_passed(self) -> None:
        self.unmerged_publish()
        self.unmerged_publish()
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master")], self.gates())

        self.sandbox.move_master()
        self.assertEqual(0, self.publish()[0])

        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master"), (self.head(), "focus", "--gate", "--base", "origin/master", "--since", self.tree(self.first))], self.gates())

    def test_a_commit_that_reaches_no_test_after_a_passing_gate_publishes_without_a_new_gate(self) -> None:
        self.unmerged_publish()
        second = self.sandbox.commit("class A {}\nclass B {}\n// a comment\n")
        self.sandbox.steps(reach=[{"stdout": json.dumps({"projects": [], "python": []})}])

        code, output = self.publish()

        self.assertEqual(0, code, output)
        self.assertIn("its pass covers", output)
        self.assertEqual([["reach", self.tree(self.first), second]], [run["arguments"] for run in self.sandbox.runs("reach")])
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master")], self.gates())
        self.assertEqual(second, self.merged_at())

    def test_a_commit_that_reaches_a_test_or_a_tool_test_after_a_passing_gate_runs_the_gate_since_the_tree_that_passed(self) -> None:
        self.unmerged_publish()
        second = self.sandbox.commit("class A {}\nclass B {}\nclass C {}\n")
        self.sandbox.steps(reach=[{"stdout": json.dumps({"projects": ["RetroSharp.Architecture.Tests"], "python": []})}])
        self.unmerged_publish()
        third = self.sandbox.commit("class A {}\nclass B {}\nclass D {}\n")
        self.sandbox.steps(reach=[{"stdout": json.dumps({"projects": [], "python": ["tools.agent.tests.test_issue"]})}])

        self.assertEqual(0, self.publish()[0])

        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master"), (second, "focus", "--gate", "--base", "origin/master", "--since", self.tree(self.first)),
                          (third, "focus", "--gate", "--base", "origin/master", "--since", self.tree(second))], self.gates())

    def test_a_pass_does_not_cover_code_a_gate_failed_on_since(self) -> None:
        self.unmerged_publish()
        second = self.sandbox.commit("class A {}\nclass B {}\nclass C {}\n")
        self.sandbox.steps(gate=[{"code": 1}])
        self.assertEqual(1, self.publish()[0])
        # What changed since the pass reaches no test, yet the gate failed on this very code: a flaky test, say.
        self.sandbox.steps(reach=[{"stdout": json.dumps({"projects": [], "python": []})}])

        self.assertEqual(0, self.publish()[0])

        self.assertEqual([(second, "focus", "--gate", "--base", "origin/master", "--since", self.tree(self.first))] * 2, self.gates()[1:])

    def test_a_gate_whose_build_failed_runs_nothing_on_master_and_leaves_no_pass_for_the_next_publish(self) -> None:
        self.sandbox.steps(gate=[{"code": 2, "files": {"summary.json": json.dumps({"build_errors": ["a.cs(1,1): error CS1002"], "projects": []})}}])

        self.assertEqual(1, self.publish()[0])
        self.assertEqual(0, self.publish()[0])

        self.assertEqual([], self.master_runs())
        self.assertEqual([(self.first, "focus", "--gate", "--base", "origin/master")] * 2, self.gates())

    def test_a_failed_gates_results_are_kept_past_the_gates_that_follow_until_another_failure_replaces_them(self) -> None:
        kept = self.sandbox.directory / "gate-failed-results" / "summary.txt"
        self.sandbox.steps(gate=[{"code": 1, "files": {"summary.txt": "run 1"}}, {"code": 1, "files": {"summary.txt": "run 2"}},
                                 {"files": {"summary.txt": "run 3"}}])
        seen = []
        for code in (1, 1, 0):
            self.assertEqual(code, self.publish()[0])
            seen.append(kept.read_text())

        self.assertEqual(["run 1", "run 2", "run 2"], seen)
        self.assertEqual("run 3", (self.sandbox.directory / "gate-results" / "summary.txt").read_text())

    def test_a_test_that_fails_while_publishs_gate_runs_is_told_then(self) -> None:
        sandbox = self.sandbox
        sandbox.steps(gate=[{"code": 1, "hold": True, "files": {"P.Tests/test.log": FAILED_TEST_LOG}}])
        sandbox.ran(sandbox.worktree, "start", "publish", "--", sys.executable, str(sandbox.base / "machine.py"), *self.arguments(()))

        told = sandbox.ran(sandbox.worktree, "wait", "publish", code=1)

        self.assertIn("publish: P.Tests.TileKindTests.A_walk_meets_its_kinds failed; the gate still runs", told)
        sandbox.release()
        self.assertIn("publish exited with 1", sandbox.ran(sandbox.worktree, "wait", "publish", code=1))

    def test_a_failed_gates_tests_that_fail_on_master_too_are_said_so_and_no_gate_runs_again_on_that_code_and_master(self) -> None:
        budget = 'RetroSharp.NES.Tests.CompileCostBudgetTests+Nes.Stays_within_budget(game: "emberwick")'
        failed = {"files": {"summary.json": json.dumps(summary(("RetroSharp.NES.Tests", "failed", [budget], [])))}}
        self.sandbox.steps(gate=[{"code": 1, **failed}], suite=[failed])
        master = issue.git(self.sandbox.root, "rev-parse", "origin/master")

        code, output = self.publish()

        self.assertEqual(1, code)
        self.assertEqual([(master, "focus", "--project", "RetroSharp.NES.Tests", "--filter",
                           "RetroSharp.NES.Tests.CompileCostBudgetTests+Nes.Stays_within_budget")], self.master_runs())
        self.assertIn(f"{budget} fails on the base too", output.splitlines()[-2])
        code, output = self.publish()
        self.assertEqual((1, 1), (code, len(self.gates())), output)
        self.assertIn(f"{budget} fails on the base too", output)
        self.assertFalse(self.sandbox.pushed())

        # New code on that master runs the gate, which fails as before; so does the same code with a newer master.
        second = self.sandbox.commit("class A {}\nclass B {}\nclass C {}\n")
        self.sandbox.steps(gate=[{"code": 1}])
        self.assertEqual(1, self.publish()[0])
        self.sandbox.move_master()
        self.assertEqual(0, self.publish()[0])
        self.assertEqual([(commit, "focus", "--gate", "--base", "origin/master") for commit in (self.first, second, self.head())], self.gates())

    def test_a_failed_gates_tests_that_pass_on_master_are_said_so_and_publish_runs_the_gate_again(self) -> None:
        own = "tools.agent.tests.test_issue.PublishTests.test_x (case=1)"
        hung = "RetroSharp.Core.Tests.LoweringTests.Hangs"
        gate = summary(("RetroSharp.Core.Tests", "hung", [], [hung]), ("Python tests of tools/", "failed", [own], []), ("RetroSharp.NES.Tests", "passed", [], []))
        on_master = summary(("RetroSharp.Core.Tests", "hung", [], [hung]), ("Python tests of tools/", "passed", [], []))
        self.sandbox.steps(gate=[{"code": 1, "files": {"summary.json": json.dumps(gate)}}], suite=[{"files": {"summary.json": json.dumps(on_master)}}])

        code, output = self.publish()

        self.assertEqual(1, code)
        self.assertEqual([(issue.git(self.sandbox.root, "rev-parse", "origin/master"), "focus", "--project", "RetroSharp.Core.Tests", "--project", "tools/agent",
                           "--filter", f"{hung}|tools.agent.tests.test_issue.PublishTests.test_x")], self.master_runs())
        # The project that passed in the gate is none of its failing tests.
        self.assertTrue(output.splitlines()[-2].endswith(f"Its failing tests on the base: {hung} fails on the base too; {own} passes on the base."),
                        output)
        self.assertEqual(0, self.publish()[0])
        self.assertEqual(2, len(self.gates()))

    def test_a_failed_gates_test_whose_project_did_not_run_to_its_end_on_master_is_said_so(self) -> None:
        test = "RetroSharp.NES.Tests.CompileCostBudgetTests.Budget"
        new = "RetroSharp.Core.Tests.LoweringTests.New"
        # A Python run that hung between tests names its position, not a test; a module that does not import names none
        # of tools/; an empty project names no test.
        position = "after tools.agent.tests.test_issue.PublishTests.test_x"
        broken = "unittest.loader._FailedTest.test_broken"
        gate = summary(("RetroSharp.NES.Tests", "failed", [test], []), ("RetroSharp.Core.Tests", "failed", [new], []),
                       ("Python tests of tools/", "hung", [broken], [position]), ("RetroSharp.GameBoy.Tests", "empty", [], []))
        on_master = ({"build_errors": ["a.cs(1,1): error CS1002"], "projects": []},
                     summary(("RetroSharp.NES.Tests", "hung", [], []), ("RetroSharp.Core.Tests", "no tests", [], []), ("Python tests of tools/", "passed", [], [])))
        self.sandbox.steps(gate=[{"code": 1, "files": {"summary.json": json.dumps(gate)}}] * 2,
                           suite=[{"files": {"summary.json": json.dumps(run)}} for run in on_master])
        said = [f"{name} did not run on the base" for name in (test, new, broken, position, "RetroSharp.GameBoy.Tests as a whole (empty)")]

        for _ in on_master:
            code, output = self.publish()

            self.assertEqual(1, code)
            self.assertIn("; ".join(said) + ".", output.splitlines()[-2])
        self.assertEqual([("focus", "--project", "RetroSharp.NES.Tests", "--project", "RetroSharp.Core.Tests", "--filter", f"{test}|{new}")] * 2,
                         [run[1:] for run in self.master_runs()])
        self.assertEqual(0, self.publish()[0])


# A run of the issue whose directory it is given: its gate turn ends, it prints "ended", and its process lives on.
ENDED_TURN = """
import signal, sys
from pathlib import Path
from tools.agent import issue
with issue.sole(Path(sys.argv[1]), issue.CHECKS_LOCK, "checks"):
    pass
print("ended", flush=True)
signal.pause()
"""


class TurnTests(unittest.TestCase):
    def test_a_later_turn_that_finds_the_free_lock_taken_for_an_instant_stops_no_process_of_a_turn_that_ended(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        ended = subprocess.Popen([sys.executable, "-c", ENDED_TURN, str(directory)],
                                cwd=Path(issue.__file__).parents[2], stdout=subprocess.PIPE, text=True)
        self.addCleanup(ended.stdout.close)
        self.addCleanup(ended.wait)
        self.addCleanup(ended.kill)
        self.assertEqual("ended\n", ended.stdout.readline())
        later = threading.Thread(target=lambda: issue.sole(directory, issue.CHECKS_LOCK, "checks").__enter__())

        with open(directory / issue.CHECKS_LOCK, "a+") as look:
            self.assertTrue(issue.took(look))
            with contextlib.redirect_stdout(io.StringIO()):
                later.start()
                # The test holds the lock for an instant while the later turn looks.
                time.sleep(0.3)
        later.join()

        self.assertFalse(waits.within(0.5, lambda: ended.poll() is not None), "the later turn stopped a process of the turn that ended")


class ChecksTests(unittest.TestCase):
    """checks and the version's mutation run of #1570 on a Sandbox, after its claim and one commit."""

    def setUp(self) -> None:
        self.sandbox = Sandbox(self)
        self.sandbox.claim()
        self.sandbox.commit("class A {}\nclass B {}\n")
        self.results = self.sandbox.directory / "checks"

    def test_with_no_probe_program_only_the_rom_diff_counts_and_earlier_reports_go(self) -> None:
        self.results.mkdir()
        (self.results / "mutate.txt").write_text("an earlier version's mutations")
        self.sandbox.steps(probe=[{"code": issue.NOTHING_TO_CHECK}])

        output = self.sandbox.ran(self.sandbox.worktree, "checks")

        self.assertEqual(["probe.txt", "roms.txt"], sorted(path.name for path in self.results.iterdir()))
        self.assertIn("probe: nothing to check", output)

    def test_a_tool_that_fails_fails_the_checks_and_the_other_still_reports(self) -> None:
        for tool, code in (("diff_roms", 1), ("probe", 2)):
            with self.subTest(tool=tool, code=code):
                self.sandbox.steps(**{tool: [{"code": code}]})

                output = self.sandbox.ran(self.sandbox.worktree, "checks", code=1)

                self.assertIn(f"exit {code}", output)
                self.assertEqual(2, len(list(self.results.iterdir())))

    def test_a_stopped_run_ends_every_tool_before_it_removes_the_checkouts(self) -> None:
        self.sandbox.steps(diff_roms=[{"hold": True}], probe=[{"hold": True}])
        checks = self.sandbox.start(self.sandbox.worktree, "checks")
        waits.until(lambda: len(self.sandbox.runs()) == 2, checks, "the start of both tools")

        checks.send_signal(signal.SIGTERM)
        self.sandbox.ended(checks)

        self.assertEqual([{"stopped": tool, "checkout": True} for tool in ("diff_roms", "probe")],
                         sorted((run for run in self.sandbox.runs() if "stopped" in run), key=lambda run: run["stopped"]))
        self.assertEqual([False, False], [Path(run["where"]).exists() for run in self.sandbox.runs() if "tool" in run])

    def held_run(self, tool: str, *command: str) -> subprocess.Popen:
        """Starts the command from the worktree with its tool held, once that tool's run has started."""
        self.sandbox.steps(**{tool: [{"hold": True}]})
        run = self.sandbox.start(self.sandbox.worktree, *command)
        waits.until(lambda: self.sandbox.runs(tool), run, f"the start of {tool}")
        return run

    def test_a_run_stops_the_earlier_checks_of_its_issue_before_its_tools_start(self) -> None:
        start_earlier_run(self, self.sandbox.directory, issue.CHECKS_LOCK)

        checks = self.held_run("diff_roms", "checks")

        self.assertTrue((self.sandbox.directory / f"{issue.CHECKS_LOCK}-ended").exists())
        self.sandbox.release()
        self.assertEqual(0, self.sandbox.ended(checks)[0])

    def test_a_gate_run_stops_the_earlier_gate_of_its_issue_before_its_gate_starts(self) -> None:
        start_earlier_run(self, self.sandbox.directory, issue.GATE_LOCK)

        gate = self.held_run("gate", "gate")

        self.assertTrue((self.sandbox.directory / f"{issue.GATE_LOCK}-ended").exists())
        self.sandbox.release()
        self.assertEqual(0, self.sandbox.ended(gate)[0])

    def test_a_mutate_run_stops_the_earlier_one_into_its_directory_and_starts_clean(self) -> None:
        directory = self.sandbox.directory
        (directory / "mutations.json").write_text("[1]")
        start_earlier_run(self, directory, issue.MUTATE_LOCK)
        (directory / "mutate").mkdir()
        (directory / "mutate" / "subtract.log").write_text("an earlier run's log")

        run = self.held_run("mutate", "mutate", str(directory / "mutations.json"))

        self.assertEqual((True, False), ((directory / f"{issue.MUTATE_LOCK}-ended").exists(), (directory / "mutate" / "subtract.log").exists()))
        self.sandbox.release()
        self.assertEqual(0, self.sandbox.ended(run)[0])


class MutateTests(unittest.TestCase):
    def test_a_mutation_run_tests_head_in_a_checkout_of_its_own_and_never_writes_the_worktree(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        worktree = Checkout(directory)
        self.enterContext(mock.patch.dict(os.environ, worktree.environment))
        calc = worktree.root / "tools" / "sample" / "calc.py"
        edited = calc.stat().st_mtime_ns
        spec = worktree.write_spec(entry("subtract", "a + b", "a - b"))
        subprocess.run(["git", "-C", str(worktree.root), "checkout", "-q", "-b", "agent/1298-bank-crossing"], check=True)
        self.enterContext(mock.patch.object(issue, "ISSUE_DIRECTORIES", directory))
        out = directory / "retrosharp-1298-bank-crossing"

        with contextlib.redirect_stdout(io.StringIO()) as output:
            code = issue.mutate(worktree.root, spec, [])

        self.assertEqual(0, code, output.getvalue())
        report = (out / "mutate.txt").read_text()
        self.assertIn("1 of 1 caught.", report)
        self.assertIn(["KILLED", "subtract"], [line.split()[:2] for line in report.splitlines()], report)
        self.assertEqual("", git_status(worktree.root))
        self.assertEqual(CALC, calc.read_text())
        # mutate.py restores a file by writing its text back, so only the time of the last write would show a mutant
        # written into the worktree and restored during the run.
        self.assertEqual(edited, calc.stat().st_mtime_ns)

    def test_a_trial_of_named_mutations_runs_the_worktrees_uncommitted_test_beside_the_versions_run_and_never_writes_it(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        worktree = Checkout(directory)
        self.enterContext(mock.patch.dict(os.environ, worktree.environment))
        # The entry it does not name has no site, so a run of it would report it, and fail, at once.
        spec = worktree.write_spec(entry("unused-one", "return 0", "return 1"), entry("not-named", "no such line", "a"))
        subprocess.run(["git", "-C", str(worktree.root), "checkout", "-q", "-b", "agent/1298-bank-crossing"], check=True)
        self.enterContext(mock.patch.object(issue, "ISSUE_DIRECTORIES", directory))
        out = directory / "retrosharp-1298-bank-crossing"
        # What the version's run has written so far, and submit reads.
        (out / "mutate").mkdir(parents=True)
        (out / "mutate.txt").write_text("the version's report")
        (out / "mutate" / "subtract.log").write_text("the version's log")
        # Only this test, not committed, catches the mutation.
        (worktree.root / "tools/sample/tests/test_unused.py").write_text(
            "import unittest\n\nfrom tools.sample.calc import unused\n\n\nclass UnusedTests(unittest.TestCase):\n"
            "    def test_unused(self):\n        self.assertEqual(0, unused())\n")
        before = files_of(worktree.root)
        versions_run = start_earlier_run(self, out, issue.MUTATE_LOCK)

        with contextlib.redirect_stdout(io.StringIO()) as output:
            code = issue.mutate(worktree.root, spec, ["unused-one"])

        self.assertEqual(0, code, output.getvalue())
        report = (out / "mutate-try.txt").read_text()
        self.assertIn(["KILLED", "unused-one"], [line.split()[:2] for line in report.splitlines()], report)
        self.assertNotIn("not-named", report)
        self.assertEqual(before, files_of(worktree.root))
        self.assertIsNone(versions_run.poll())
        self.assertEqual("the version's report", (out / "mutate.txt").read_text())
        self.assertEqual(["subtract.log"], [path.name for path in (out / "mutate").iterdir()])


def files_of(root: Path) -> dict[str, tuple[bytes, int]]:
    """The bytes and the time of the last write of each file of the checkout, tracked or untracked, that git does not ignore."""
    listed = subprocess.run(["git", "-C", str(root), "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
                            capture_output=True, text=True, check=True).stdout
    return {name: ((root / name).read_bytes(), (root / name).stat().st_mtime_ns) for name in listed.split("\0") if name}


def git_status(root: Path) -> str:
    return subprocess.run(["git", "-C", str(root), "status", "--porcelain"], capture_output=True, text=True, check=True).stdout


class CleanupTests(unittest.TestCase):
    def test_an_issue_number_names_its_only_branch_whose_worktree_cleanup_does_not_run_inside(self) -> None:
        worktree = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(contextlib.chdir(worktree))
        listed = {"worktree": f"worktree /repo\nHEAD 1\nbranch refs/heads/master\n\nworktree /repo/scratch\nHEAD 3\ndetached\n\nworktree {worktree}\nHEAD 2\nbranch refs/heads/agent/1298-bank-crossing\n",
                  "branch": "master\nagent/1298-bank-crossing\norigin/agent/1298-bank-crossing\nagent/12980-other\nagent/1299-a\norigin/agent/1299-b"}
        refusals = {"1298": f"from outside {worktree}", "agent/1298-bank-crossing": f"from outside {worktree}",
                    "1299": "found ['agent/1299-a', 'agent/1299-b']", "1300": "found none"}
        for target, refusal in refusals.items():
            with self.subTest(target=target), mock.patch.object(issue, "git", side_effect=lambda directory, *arguments: listed[arguments[0]]), \
                    self.assertRaises(issue.Refused) as refused:
                issue.cleanup(Path("/repo"), target)
            self.assertIn(refusal, str(refused.exception))

    def test_a_branch_that_is_not_an_agent_branch_is_refused(self) -> None:
        with mock.patch.object(issue, "git") as git, self.assertRaises(issue.Refused):
            issue.cleanup(Path("/repo"), "master")
        git.assert_not_called()

    def merged(self) -> Sandbox:
        """A Sandbox whose #1570 is claimed and has one commit, pushed, which GitHub merged."""
        sandbox = Sandbox(self)
        sandbox.claim()
        issue.git(sandbox.worktree, "commit", "-q", "--allow-empty", "-m", "The change")
        issue.git(sandbox.worktree, "push", "-q", "origin", "HEAD")
        sandbox.gh("pr", "create", "--base", "master", "--head", "agent/1570-rehearsal", "--title", "The change", "--body", "Closes #1570.")
        sandbox.gh("pr", "merge", "7001", "--match-head-commit", issue.git(sandbox.worktree, "rev-parse", "HEAD"))
        return sandbox

    def test_a_branch_contained_in_the_merged_pull_request_is_removed(self) -> None:
        sandbox = self.merged()
        # The local branch is behind the head that GitHub merged.
        issue.git(sandbox.worktree, "reset", "-q", "--hard", "HEAD~1")
        # The session runs it from another worktree: cleanup works on the main checkout, whose master it moves.
        other = sandbox.root / ".claude" / "worktrees" / "other"
        issue.git(sandbox.root, "worktree", "add", "-q", "--detach", str(other))

        sandbox.ran(other, "cleanup", "1570")

        self.assertEqual((False, False, ""), (sandbox.worktree.exists(), sandbox.directory.exists(), issue.git(sandbox.root, "branch", "--all", "--list", "*1570*")))
        self.assertEqual(issue.git(sandbox.root, "rev-parse", "origin/master"), issue.git(sandbox.root, "rev-parse", "master"))

    def test_commits_added_after_the_merge_keep_the_branch(self) -> None:
        sandbox = self.merged()
        issue.git(sandbox.worktree, "commit", "-q", "--allow-empty", "-m", "After the merge")

        output = sandbox.ran(sandbox.root, "cleanup", "1570", code=2)

        self.assertIn("No merged pull request contains every tip of agent/1570-rehearsal", output)
        self.assertEqual((True, True), (sandbox.worktree.exists(), sandbox.directory.exists()))


class FastForwardTests(unittest.TestCase):
    """fast_forward_main in a real main checkout that holds an untracked file, with origin's master one commit ahead of
    its own, as the merge that cleanup has just fetched leaves it."""

    def make_checkout(self) -> None:
        self.root = cloned_repository(self, Path(self.enterContext(tempfile.TemporaryDirectory())).resolve(), {"AGENTS.md": "The rules.\n"})
        (self.root / "AGENTS.md").write_text("The merged rules.\n")
        self.git("commit", "-q", "-am", "The merge")
        self.git("push", "-q", "origin", "master")
        self.git("reset", "-q", "--hard", "HEAD~1")
        (self.root / "notes.txt").write_text("Untracked.\n")

    def git(self, *arguments: str) -> str:
        return issue.git(self.root, *arguments)

    def fast_forward(self) -> tuple[bool, str, str]:
        """Whether the checkout is at origin's master afterwards, and what it printed to stdout and to stderr."""
        with contextlib.redirect_stdout(io.StringIO()) as stdout, contextlib.redirect_stderr(io.StringIO()) as stderr:
            issue.fast_forward_main(self.root)
        return self.git("rev-parse", "HEAD") == self.git("rev-parse", "origin/master"), stdout.getvalue(), stderr.getvalue()

    def test_a_clean_master_is_fast_forwarded_past_an_untracked_file(self) -> None:
        self.make_checkout()

        self.assertEqual((True, "Fast-forwarded the main checkout's master to origin/master.\n", ""), self.fast_forward())

    def test_an_up_to_date_master_is_left_alone_without_a_warning(self) -> None:
        self.make_checkout()
        self.fast_forward()
        (self.root / "AGENTS.md").write_text("An edit.\n")

        self.assertEqual((True, "The main checkout's master is already up to date with origin/master.\n", ""), self.fast_forward())

    def test_a_main_checkout_that_cannot_move_safely_is_left_as_it_was_with_a_warning(self) -> None:
        cases = {
            "another branch": (lambda: self.git("checkout", "-q", "-b", "agent/1300-other"), "on agent/1300-other"),
            "a detached head": (lambda: self.git("checkout", "-q", "--detach"), "detached HEAD"),
            "dirty tracked files": (lambda: (self.root / "AGENTS.md").write_text("An edit.\n"), "uncommitted changes"),
            "a master that diverged": (lambda: self.git("commit", "-q", "--allow-empty", "-m", "Local"), "`git merge --ff-only --quiet origin/master` failed"),
        } | {marker: (lambda marker=marker: (self.root / ".git" / marker).touch(), marker) for marker in issue.OPERATION_MARKERS}
        for case, (arrange, reason) in cases.items():
            with self.subTest(case):
                self.make_checkout()
                arrange()

                moved, _, stderr = self.fast_forward()

                self.assertFalse(moved)
                self.assertIn(f"left the main checkout {self.root} as it was", stderr)
                self.assertIn(reason, stderr)

    def test_the_warning_gives_the_reason_git_printed_before_aborting(self) -> None:
        clash = "error: The following untracked working tree files would be overwritten by merge:"
        lost_index = "fatal: unable to write new index file"
        cases = {
            "an error line": (f"warning: refname 'origin/master' is ambiguous.\n{clash}\n\tnotes.txt\nAborting\n", clash),
            "a fatal line": (f"warning: refname 'origin/master' is ambiguous.\n{lost_index}\nAborting\n", lost_index),
            "no error line": ("warning: refname 'origin/master' is ambiguous.\nAborting\n\n", "Aborting"),
            "no output": ("", "exit 1"),
        }
        for case, (output, reason) in cases.items():
            with self.subTest(case):
                self.assertEqual(reason, issue.failure_reason(subprocess.CalledProcessError(1, ["git", "merge", "--ff-only"], stderr=output)))


class ReleaseTests(unittest.TestCase):
    """cleanup --release, run by the session that holds #1570 and lets it go unmerged, on a real clone of a bare origin
    with the issue's worktree on agent/1570-x, made from origin/master as claim makes it; no pull request is merged."""

    def make_repository(self) -> None:
        base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        # claim copies master's issue.py into the issue's directory.
        self.root = cloned_repository(self, base, {"tools/agent/issue.py": "# master's issue.py\n"})
        self.worktree = self.root / ".claude" / "worktrees" / "1570-x"
        self.run_git(self.root, "worktree", "add", "-q", "--no-track", "-b", "agent/1570-x", str(self.worktree), "origin/master")
        self.issue_directory = base / "retrosharp-1570-x"
        self.issue_directory.mkdir()
        (self.issue_directory / issue.BASE_FILE).write_text("master")
        self.label_edits: list[tuple[str, ...]] = []
        # The issue's state on GitHub, and each close of it with whether its worktree still stood then.
        self.state = "OPEN"
        self.closes: list[tuple[tuple[str, ...], bool]] = []
        self.labels = ["agent:claimed"]
        # The issue's comment bodies, oldest first, its open blockers, and the working directories of the sessions' processes.
        self.comments: list[str] = []
        self.blockers = 0
        self.sessions: list[Path] = []

    @staticmethod
    def run_git(directory: Path, *arguments: str) -> str:
        return issue.git(directory, "-c", "user.name=t", "-c", "user.email=t@t", *arguments)

    def gh(self, directory: Path, *arguments: str) -> str:
        """GitHub's #1570 for cleanup, pick and claim: its state, labels, comments and open blockers, kept across calls."""
        if arguments[:2] == ("issue", "edit"):
            self.label_edits.append(arguments)
            self.labels = [label for label in self.labels if label != arguments[-1]] + ([arguments[-1]] if arguments[3] == "--add-label" else [])
        if arguments[:2] == ("issue", "comment"):
            self.comments.append(arguments[-1])
        if arguments[:2] == ("issue", "close"):
            self.closes.append((arguments, self.worktree.exists()))
        entry = {"number": 1570, "title": "T", "state": self.state.lower(), "labels": [{"name": label} for label in self.labels],
                 "issue_dependencies_summary": {"blocked_by": self.blockers}, "sub_issues_summary": {"total": 0, "completed": 0}}
        if arguments[:2] == ("issue", "view"):
            return json.dumps({**entry, "state": self.state})
        if arguments == ("api", "repos/{owner}/{repo}/issues/1570"):
            return json.dumps(entry)
        if arguments[-1] == "repos/{owner}/{repo}/issues?state=open&per_page=100":
            return json.dumps(entry) if self.state == "OPEN" else ""
        if arguments[-1] == "repos/{owner}/{repo}/issues/1570/comments":
            return "\n".join(json.dumps({"body": body}) for body in self.comments)
        if arguments[:2] == ("repo", "view"):
            return "o/r"
        return "[]"

    def issue_py(self, *command: str) -> tuple[int, str]:
        """issue.py's command run from the main checkout on this repository and GitHub; its exit code and output."""
        output = io.StringIO()
        sessions = dict(enumerate(self.sessions))
        with (mock.patch.object(issue, "gh", side_effect=self.gh), mock.patch.object(issue, "ISSUE_DIRECTORIES", self.issue_directory.parent),
              mock.patch.object(issue, "CLAIM_LOCK", self.issue_directory.parent / "claim.lock"),
              mock.patch.object(issue, "session_processes", return_value=sessions),
              mock.patch.object(issue.Path, "cwd", return_value=self.root), contextlib.redirect_stdout(output), contextlib.redirect_stderr(output)):
            code = issue.main(list(command))
        return code, output.getvalue()

    def cleanup(self, *options: str) -> tuple[int, str]:
        return self.issue_py("cleanup", "1570", *options)

    def pick(self) -> dict:
        code, output = self.issue_py("pick")
        self.assertEqual(0, code, output)
        return json.loads(output)

    def claim(self) -> tuple[int, str]:
        """A claim of #1570 under another slug than its kept branch's."""
        return self.issue_py("claim", "1570", "other-slug")

    def commit(self, directory: Path, message: str, files: dict[str, str] | None = None) -> str:
        for name, text in (files or {}).items():
            (directory / name).write_text(text)
            self.run_git(directory, "add", name)
        self.run_git(directory, "commit", "-q", "--allow-empty", "-m", message)
        return self.run_git(directory, "rev-parse", "HEAD")

    def move_master(self, files: dict[str, str] | None = None) -> str:
        """A commit merged into origin/master since the claim."""
        commit = self.commit(self.root, "newer master", files)
        self.run_git(self.root, "push", "-q", "origin", "master")
        return commit

    def release_with_work(self, files: dict[str, str] | None = None) -> str:
        """The holder commits work, then releases the claim; the kept commit."""
        self.make_repository()
        kept = self.commit(self.worktree, "kept work", files)
        code, output = self.cleanup("--release")
        self.assertEqual((0, True, []), (code, self.kept(), self.labels), output)
        return kept

    def assert_taken_up(self, kept: str) -> str:
        """claim hands back the kept worktree and branch, with the kept commit, labelled and with a marked claim comment;
        what it printed."""
        code, output = self.claim()
        self.assertEqual(0, code, output)
        self.assertIn(f"Worktree: {self.worktree}\nBranch:   agent/1570-x\n", output)
        self.assertEqual("agent/1570-x", self.run_git(self.worktree, "branch", "--show-current"))
        self.assertTrue(issue.is_ancestor(self.root, kept, self.run_git(self.worktree, "rev-parse", "HEAD")))
        self.assertEqual(["agent:claimed"], self.labels)
        self.assertTrue(issue.is_marked(self.comments[-1], issue.CLAIM_MARKER), self.comments[-1])
        self.assertIn("agent/1570-x", self.comments[-1])
        return output

    def kept(self) -> bool:
        branches = self.run_git(self.root, "branch", "--list", "agent/1570-x")
        return self.worktree.exists() and bool(branches) and self.issue_directory.exists()

    def test_releasing_a_worktree_that_holds_no_work_removes_it_its_branch_and_directory_and_the_claim(self) -> None:
        self.make_repository()
        code, _ = self.cleanup()
        self.assertEqual((2, True, []), (code, self.kept(), self.label_edits), "Plain cleanup keeps its merged pull request guard.")
        code, _ = self.cleanup("--release")
        self.assertEqual(0, code)
        self.assertFalse(self.worktree.exists())
        self.assertEqual("", self.run_git(self.root, "branch", "--list", "agent/1570-x"))
        self.assertFalse(self.issue_directory.exists())
        self.assertEqual([("issue", "edit", "1570", "--remove-label", "agent:claimed")], self.label_edits)

    def test_releasing_a_worktree_that_holds_work_keeps_it_and_says_so_but_releases_the_claim(self) -> None:
        work = {
            "a commit": lambda: self.run_git(self.worktree, "commit", "-q", "--allow-empty", "-m", "test"),
            "an untracked file": lambda: (self.worktree / "Repro.cs").write_text("test\n"),
        }
        for case, make in work.items():
            with self.subTest(case):
                self.make_repository()
                make()
                code, output = self.cleanup("--release")
                self.assertEqual((0, True), (code, self.kept()))
                self.assertIn(f"Kept {self.worktree}", output)
                self.assertEqual([("issue", "edit", "1570", "--remove-label", "agent:claimed")], self.label_edits)
                [release] = self.comments
                self.assertTrue(issue.is_marked(release, issue.RELEASE_MARKER), release)
                self.assertIn("agent/1570-x", release)

    def test_a_claim_released_with_its_work_kept_is_picked_and_taken_up_once_nothing_blocks_it(self) -> None:
        """#4388: a holder blocked on another issue releases the claim and keeps its work; once the blocker merges,
        pick lists the issue and claim hands back the same worktree and branch, brought up to date with origin/master."""
        self.make_repository()
        self.blockers = 1
        kept = self.commit(self.worktree, "kept work")
        self.assertEqual(0, self.cleanup("--release")[0])
        picked = self.pick()
        self.assertEqual(([], {"blocked": 1}), (picked["candidates"], picked["left_out"]))
        self.blockers = 0
        master = self.move_master()
        self.assertEqual([1570], [candidate["number"] for candidate in self.pick()["candidates"]])
        output = self.assert_taken_up(kept)
        self.assertTrue(issue.is_ancestor(self.root, master, self.run_git(self.worktree, "rev-parse", "HEAD")))
        self.assertIn("kept work", output)

    def test_work_without_a_release_since_its_last_claim_or_with_a_session_in_it_is_still_another_sessions_claim(self) -> None:
        cases = {
            "labelled": lambda: self.labels.append("agent:claimed"),
            "claimed after the release": lambda: self.comments.append(f"{issue.CLAIM_MARKER}\nClaimed: branch `agent/1570-x`."),
            "never released": lambda: self.comments.clear(),
            "a session in its worktree": lambda: self.sessions.append(self.worktree / "src"),
            "a second branch of its number": lambda: self.run_git(self.root, "branch", "agent/1570-y", "master"),
        }
        for case, make in cases.items():
            with self.subTest(case):
                kept = self.release_with_work()
                make()
                picked = self.pick()
                self.assertEqual(([], {"claimed": 1}), (picked["candidates"], picked["left_out"]))
                code, output = self.claim()
                self.assertEqual(3, code, output)
                self.assertEqual(kept, self.run_git(self.worktree, "rev-parse", "HEAD"))

    def test_a_kept_branch_without_its_worktree_or_only_on_origin_is_taken_up_in_its_worktree(self) -> None:
        def only_on_origin() -> None:
            self.run_git(self.worktree, "push", "-q", "origin", "agent/1570-x")
            self.run_git(self.root, "worktree", "remove", str(self.worktree))
            self.run_git(self.root, "branch", "-D", "agent/1570-x")

        cases = {"without its worktree": lambda: self.run_git(self.root, "worktree", "remove", str(self.worktree)),
                 "only on origin": only_on_origin}
        for case, make in cases.items():
            with self.subTest(case):
                kept = self.release_with_work()
                make()
                self.assertEqual([1570], [candidate["number"] for candidate in self.pick()["candidates"]])
                self.assert_taken_up(kept)

    def test_taking_up_kept_work_says_how_to_merge_master_into_uncommitted_changes_or_a_conflict_and_merges_nothing(self) -> None:
        cases = {
            "uncommitted changes": ({}, lambda: (self.worktree / "Draft.cs").write_text("draft\n"), "uncommitted changes"),
            "a conflict": ({"a.txt": "kept\n"}, lambda: self.move_master({"a.txt": "master\n"}), "conflicts"),
        }
        for case, (files, make, said) in cases.items():
            with self.subTest(case):
                kept = self.release_with_work(files)
                self.move_master({"b.txt": "master\n"})
                make()
                output = self.assert_taken_up(kept)
                self.assertIn(said, output)
                self.assertIn("merge origin/master", output)
                self.assertEqual(kept, self.run_git(self.worktree, "rev-parse", "HEAD"))
                self.assertFalse((self.root / ".git" / "worktrees" / "1570-x" / "MERGE_HEAD").exists())

    def met(self, text: str = "Master already meets it: ResultTests.ByValue passes.\n") -> str:
        """The comment file of --met, in the issue's directory, which cleanup removes."""
        (self.issue_directory / "met.md").write_text(text, encoding="utf-8")
        return str(self.issue_directory / "met.md")

    def test_releasing_an_issue_master_already_meets_closes_it_with_the_comment_before_it_removes_its_work(self) -> None:
        self.make_repository()
        code, _ = self.cleanup("--release", "--met", self.met())
        self.assertEqual(0, code)
        close = ("issue", "close", "1570", "--reason", "completed", "--comment", "Master already meets it: ResultTests.ByValue passes.")
        self.assertEqual([(close, True)], self.closes)
        self.assertEqual((False, False), (self.worktree.exists(), self.issue_directory.exists()))
        self.assertEqual([("issue", "edit", "1570", "--remove-label", "agent:claimed")], self.label_edits)

    def test_an_issue_master_already_meets_released_with_its_work_kept_is_closed_with_no_release_comment(self) -> None:
        self.make_repository()
        (self.worktree / "Repro.cs").write_text("test\n")
        code, _ = self.cleanup("--release", "--met", self.met())
        self.assertEqual((0, True, 1, []), (code, self.kept(), len(self.closes), self.comments))

    def test_an_issue_already_closed_is_released_without_another_comment(self) -> None:
        self.make_repository()
        self.state = "CLOSED"
        code, output = self.cleanup("--release", "--met", self.met())
        self.assertEqual((0, []), (code, self.closes))
        self.assertIn("#1570 is already closed", output)
        self.assertFalse(self.worktree.exists())

    def test_met_refuses_a_branch_that_names_no_issue_before_it_reaches_github(self) -> None:
        self.make_repository()
        with mock.patch.object(issue, "gh") as gh, self.assertRaisesRegex(issue.Refused, "names none"):
            issue.close_met(self.root, issue.issue_of("agent/suite-origin-base"), Path(self.met()))
        gh.assert_not_called()

    def test_an_issue_labelled_gemini_belongs_to_the_other_agent_and_no_cleanup_touches_it(self) -> None:
        """#3869: in a Claude session, the other agent's worktree, uncommitted work, branch, directory and labels stay,
        released or not; the other agent itself releases its issue."""
        for options in ([], ["--release"], ["--release", "--met"]):
            with self.subTest(options=options):
                self.make_repository()
                self.labels = ["agent:claimed", "gemini"]
                (self.worktree / "Repro.cs").write_text("the other agent's work\n")
                with run_in(claude=True):
                    code, output = self.cleanup(*options, *([self.met()] if "--met" in options else []))
                self.assertEqual((3, True, [], []), (code, self.kept(), self.closes, self.label_edits))
                self.assertIn("#1570 is labelled gemini: it belongs to the other agent", output)
        self.make_repository()
        self.labels = ["agent:claimed", "gemini"]
        with run_in(claude=False):
            code, _ = self.cleanup("--release")
        self.assertEqual((0, False), (code, self.worktree.exists()))
        self.assertEqual([("issue", "edit", "1570", "--remove-label", "agent:claimed")], self.label_edits)

    def test_met_refuses_a_blank_comment_and_a_cleanup_that_does_not_release_and_changes_nothing(self) -> None:
        self.make_repository()
        cases = {"a blank comment": (" \n", ["--release"]), "no --release": ("Master already meets it.", [])}
        for case, (comment, options) in cases.items():
            with self.subTest(case):
                code, _ = self.cleanup(*options, "--met", self.met(comment))
                self.assertEqual((2, True, [], []), (code, self.kept(), self.closes, self.label_edits))


class RoadmapTests(unittest.TestCase):
    PARENT = "https://api.github.com/repos/o/r/issues/{}"
    IDS = {1570: 987654, 1544: 123456}

    def fake_gh(self, parents: dict[int, int | None], calls: list[tuple[str, ...]]):
        """gh for issues #1570 and #1544, each with the parent `parents` gives; it records the calls."""

        def gh(directory: Path, *arguments: str) -> str:
            calls.append(arguments)
            for number, parent in parents.items():
                if arguments == ("api", f"repos/{{owner}}/{{repo}}/issues/{number}"):
                    return json.dumps({"id": self.IDS[number], "parent_issue_url": parent and self.PARENT.format(parent)})
                if parent and arguments == ("api", self.PARENT.format(parent)):
                    return json.dumps({"number": parent})
            return ""

        return gh

    def roadmap_add(self, parents: dict[int, int | None]) -> list[tuple[str, ...]]:
        """Adds #1570 to roadmap #1354 after #1544; returns the gh calls."""
        calls: list[tuple[str, ...]] = []
        with mock.patch.object(issue, "gh", side_effect=self.fake_gh(parents, calls)), mock.patch("sys.stdout", new_callable=io.StringIO):
            self.assertEqual(0, issue.roadmap_add(Path("/repo"), 1354, 1570, 1544))
        return calls

    def test_a_new_issue_becomes_a_sub_issue_placed_right_after_the_given_one(self) -> None:
        calls = self.roadmap_add({1570: None, 1544: 1354})
        self.assertEqual(
            [
                ("api", "-X", "POST", "repos/{owner}/{repo}/issues/1354/sub_issues", "-F", "sub_issue_id=987654"),
                ("api", "-X", "PATCH", "repos/{owner}/{repo}/issues/1354/sub_issues/priority", "-F", "sub_issue_id=987654", "-F", "after_id=123456"),
            ],
            [call for call in calls if "-X" in call],
        )

    def test_a_sub_issue_of_the_roadmap_is_only_moved(self) -> None:
        calls = self.roadmap_add({1570: 1354, 1544: 1354})
        self.assertEqual(
            [("api", "-X", "PATCH", "repos/{owner}/{repo}/issues/1354/sub_issues/priority", "-F", "sub_issue_id=987654", "-F", "after_id=123456")],
            [call for call in calls if "-X" in call],
        )

    def test_roadmap_add_refuses_before_writing_anything(self) -> None:
        cases = {
            "--after is not a sub-issue of the roadmap": ({1570: None, 1544: None}, 1570),
            "--after has another parent": ({1570: None, 1544: 1486}, 1570),
            "the issue has another parent": ({1570: 1486, 1544: 1354}, 1570),
            "the issue is --after": ({1544: 1354}, 1544),
        }
        for case, (parents, number) in cases.items():
            with self.subTest(case):
                calls: list[tuple[str, ...]] = []
                with mock.patch.object(issue, "gh", side_effect=self.fake_gh(parents, calls)), self.assertRaises(issue.Refused):
                    issue.roadmap_add(Path("/repo"), 1354, number, 1544)
                self.assertIn(("api", "repos/{owner}/{repo}/issues/1544"), calls, "--after was not read, so the test no longer reaches the refusal.")
                self.assertFalse(any("-X" in call for call in calls), "GitHub was written before the refusal.")


class BlockAndNoteTests(unittest.TestCase):
    """#1570 waits for #1544. An argument "NOTE" names a file that holds `note`."""

    NOTE = "#1570 needs the plain call case."
    DEPENDENCY = ("api", "-X", "POST", "repos/{owner}/{repo}/issues/1570/dependencies/blocked_by", "-F", "issue_id=111111")
    NOTE_ON_1544 = ("api", "-X", "POST", "repos/{owner}/{repo}/issues/1544/comments", "-f", f"body=From #1570:\n\n{NOTE}")

    def run_issue(self, *arguments: str, registered: tuple[int, ...] = (), state: str = "open", pull_request: bool = False,
                  note: str = NOTE) -> tuple[int, list[tuple[str, ...]]]:
        """Runs issue.py while GitHub lists #1570's blockers as `registered` and holds #1544 in `state`; returns the exit code and the writes."""
        calls: list[tuple[str, ...]] = []
        issues = {1544: {"id": 111111, "number": 1544, "state": state, **({"pull_request": {}} if pull_request else {})},
                  1570: {"id": 222222, "number": 1570, "state": "open"}}

        def gh(directory: Path, *arguments: str) -> str:
            calls.append(arguments)
            if arguments[-1] == "repos/{owner}/{repo}/issues/1570/dependencies/blocked_by":
                return "\n".join(json.dumps({"number": number}) for number in registered)
            if "POST" in arguments and arguments[3].endswith("/comments"):
                return json.dumps({"html_url": "https://github.com/o/r/issues/1544#issuecomment-1"})
            read = next((number for number in issues if arguments == ("api", f"repos/{{owner}}/{{repo}}/issues/{number}")), None)
            return json.dumps(issues[read]) if read else ""

        note_file = Path(self.enterContext(tempfile.TemporaryDirectory())) / "note.md"
        note_file.write_text(note, encoding="utf-8")
        output = io.StringIO()
        with mock.patch.object(issue, "gh", side_effect=gh), contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            code = issue.main([str(note_file) if argument == "NOTE" else argument for argument in arguments])
        return code, [call for call in calls if "-X" in call]

    def test_block_posts_the_blockers_id_as_a_dependency_of_the_issue(self) -> None:
        self.assertEqual((0, [self.DEPENDENCY]), self.run_issue("block", "1570", "--by", "1544", registered=(1065, 1562)))

    def test_block_writes_nothing_when_the_blocker_is_already_registered(self) -> None:
        # The blocker is not the first listed one: the check reads past the first line.
        self.assertEqual((0, []), self.run_issue("block", "1570", "--by", "1544", registered=(1065, 1544, 1562)))

    def test_note_posts_one_comment_from_the_source_on_the_issue_and_writes_nothing_else(self) -> None:
        self.assertEqual((0, [self.NOTE_ON_1544]), self.run_issue("note", "1544", "--from", "1570", "--body-file", "NOTE"))

    def test_note_refuses_a_closed_issue_a_pull_request_a_blank_note_and_the_source_itself(self) -> None:
        for name, case in {"closed": {"state": "closed"}, "pull request": {"pull_request": True}, "blank": {"note": " \n"}}.items():
            with self.subTest(name):
                self.assertEqual((2, []), self.run_issue("note", "1544", "--from", "1570", "--body-file", "NOTE", **case))
        with self.subTest("itself"):
            self.assertEqual((2, []), self.run_issue("note", "1570", "--from", "1570", "--body-file", "NOTE"))

    def test_block_with_a_note_records_the_dependency_and_leaves_the_note_on_the_blocker(self) -> None:
        self.assertEqual((0, [self.DEPENDENCY, self.NOTE_ON_1544]), self.run_issue("block", "1570", "--by", "1544", "--note-file", "NOTE"))

    def test_block_with_a_note_posts_it_when_the_dependency_is_already_registered(self) -> None:
        self.assertEqual((0, [self.NOTE_ON_1544]), self.run_issue("block", "1570", "--by", "1544", "--note-file", "NOTE", registered=(1544,)))

    def test_block_with_a_note_the_blocker_cannot_take_writes_neither(self) -> None:
        for name, case in {"closed": {"state": "closed"}, "blank": {"note": ""}}.items():
            with self.subTest(name):
                self.assertEqual((2, []), self.run_issue("block", "1570", "--by", "1544", "--note-file", "NOTE", **case))


class FakeComments:
    """GitHub's comments on issue #2862, labelled `labels`: it answers gh api reads and applies its POST, PATCH and DELETE."""

    def __init__(self, labels: tuple[str, ...] = ("roadmap",), body: str = "The roadmap's goal.", parent: int | None = None) -> None:
        self.labels = labels
        self.body = body
        self.parent = parent
        self.comments: list[dict] = []
        self.calls = 0

    def add(self, body: str, updated: str, author: str = "SuperJMN") -> dict:
        number = 100 + len(self.comments)
        comment = {"id": number, "body": body, "created_at": updated, "updated_at": updated, "user": {"login": author},
                   "html_url": f"https://github.com/o/r/issues/2862#issuecomment-{number}"}
        self.comments.append(comment)
        return comment

    def bodies(self) -> list[str]:
        return [comment["body"] for comment in self.comments]

    def gh(self, directory: Path, *arguments: str) -> str:
        self.calls += 1
        method = arguments[arguments.index("-X") + 1] if "-X" in arguments else "GET"
        path = next(argument for argument in arguments if argument.startswith("repos/"))
        body = next((argument.removeprefix("body=") for argument in arguments if argument.startswith("body=")), None)
        if path == "repos/{owner}/{repo}/issues/2862":
            parent_url = None if self.parent is None else f"repos/o/r/issues/{self.parent}"
            return json.dumps({"number": 2862, "title": "Tools first", "state": "open", "body": self.body, "parent_issue_url": parent_url,
                               "html_url": "https://github.com/o/r/issues/2862", "labels": [{"name": name} for name in self.labels]})
        if path == f"repos/o/r/issues/{self.parent}":
            return json.dumps({"number": self.parent, "title": "Plugins", "url": path, "labels": [{"name": "roadmap"}]})
        if path == "repos/{owner}/{repo}/issues/2862/comments" and method == "GET":
            return "\n".join(json.dumps(comment) for comment in self.comments)
        if path == "repos/{owner}/{repo}/issues/2862/comments" and method == "POST":
            return json.dumps(self.add(body, "2026-11-06T12:00:00Z"))
        comment = next(comment for comment in self.comments if path == f"repos/{{owner}}/{{repo}}/issues/comments/{comment['id']}")
        if method == "PATCH":
            comment.update(body=body, updated_at="2026-11-06T12:00:00Z")
            return json.dumps(comment)
        self.comments.remove(comment)
        return ""

    def run(self, body_file: Path | None = None) -> tuple[int, str]:
        """Runs `issue.py roadmap-state 2862`, with --body-file when given; returns the exit code and what it printed."""
        return self.main("roadmap-state", "2862", *(["--body-file", str(body_file)] if body_file else []))

    def main(self, *arguments: str) -> tuple[int, str]:
        """Runs issue.py with the arguments against these comments; returns the exit code and what it printed."""
        output = io.StringIO()
        with (mock.patch.object(issue, "gh", side_effect=self.gh),
              contextlib.redirect_stdout(output), contextlib.redirect_stderr(output)):
            code = issue.main(list(arguments))
        return code, output.getvalue()


class RoadmapStateTests(unittest.TestCase):
    STATE = "<!-- roadmap-state -->\n## State\n\nNext: #2863."

    def body_file(self, text: str) -> Path:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (directory / "state.md").write_text(text, encoding="utf-8")
        return directory / "state.md"

    def test_the_read_prints_the_state_comment_its_size_and_only_the_comments_updated_since_it(self) -> None:
        github = FakeComments()
        github.add("An old retrospective.", "2026-11-05T09:00:00Z")
        state = github.add(self.STATE, "2026-11-06T08:00:00Z")
        github.add("The owner decides X.", "2026-11-06T08:00:00Z", author="maintainer")

        code, output = github.run()

        self.assertEqual(0, code)
        self.assertIn(state["html_url"], output)
        self.assertIn(self.STATE, output)
        self.assertIn(f"{len(self.STATE.encode())} bytes of 3,000", output)
        self.assertIn("The owner decides X.", output)
        self.assertIn("maintainer", output)
        self.assertNotIn("An old retrospective.", output)

    def test_a_web_edited_state_comment_with_crlf_line_endings_is_still_the_state_comment(self) -> None:
        github = FakeComments()
        github.add("<!-- roadmap-state -->\r\n## State\r\n", "2026-11-06T08:00:00Z")

        github.run(self.body_file("## State\n\nNew."))

        self.assertEqual(["<!-- roadmap-state -->\n## State\n\nNew."], github.bodies())

    def test_without_a_state_comment_the_read_prints_every_comment(self) -> None:
        github = FakeComments()
        github.add("First comment.", "2026-11-05T09:00:00Z")
        github.add("Second comment.", "2026-11-06T09:00:00Z")

        code, output = github.run()

        self.assertEqual(0, code)
        self.assertIn("no state comment", output)
        self.assertIn("First comment.", output)
        self.assertIn("Second comment.", output)

    def test_a_write_creates_the_state_comment_when_there_is_none(self) -> None:
        github = FakeComments()
        github.add("A comment that is not the state.", "2026-11-05T09:00:00Z")

        code, _ = github.run(self.body_file("## State\n\nNext: #2863."))

        self.assertEqual(0, code)
        self.assertEqual(["A comment that is not the state.", self.STATE], github.bodies())

    def test_a_write_puts_the_body_in_the_oldest_state_comment_and_deletes_the_others(self) -> None:
        github = FakeComments()
        github.add("<!-- roadmap-state -->\nOld state.", "2026-11-04T09:00:00Z")
        github.add("A retrospective that quotes <!-- roadmap-state --> in passing.", "2026-11-05T09:00:00Z")
        github.add("<!-- roadmap-state -->\nA second state.", "2026-11-06T09:00:00Z")

        code, _ = github.run(self.body_file(self.STATE))

        self.assertEqual(0, code)
        self.assertEqual([self.STATE, "A retrospective that quotes <!-- roadmap-state --> in passing."], github.bodies())

    def test_a_body_file_whose_marker_line_ends_in_crlf_is_stored_with_the_marker_once(self) -> None:
        github = FakeComments()

        github.run(self.body_file("<!-- roadmap-state -->\r\n## State\n\nNext: #2863."))

        self.assertEqual([self.STATE], github.bodies())

    def test_a_body_over_the_cap_is_refused_with_its_size_before_github_is_called(self) -> None:
        github = FakeComments()

        code, output = github.run(self.body_file("x" * 3000))

        self.assertEqual(2, code)
        self.assertIn("3,023 bytes", output)
        self.assertEqual(0, github.calls)

    def test_an_issue_that_is_not_a_roadmap_is_refused(self) -> None:
        github = FakeComments(labels=("enhancement",))
        github.add(self.STATE, "2026-11-06T08:00:00Z")

        code, output = github.run(self.body_file("## State"))

        self.assertEqual(2, code)
        self.assertIn("roadmap", output)
        self.assertEqual([self.STATE], github.bodies())


class DesignTests(unittest.TestCase):
    def body_file(self, text: str) -> Path:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (directory / "design.md").write_text(text, encoding="utf-8")
        return directory / "design.md"

    def test_the_first_call_adds_the_design_comment_and_a_later_call_edits_that_comment(self) -> None:
        github = FakeComments(labels=("enhancement",))
        github.add("A retrospective that quotes <!-- design --> in passing.", "2026-11-05T09:00:00Z")

        first, _ = github.main("design", "2862", "--body-file", str(self.body_file("## Design\n\nFirst.")))
        second, output = github.main("design", "2862", "--body-file", str(self.body_file("## Design\n\nAfter review.")))

        self.assertEqual((0, 0), (first, second))
        self.assertEqual(["A retrospective that quotes <!-- design --> in passing.", "<!-- design -->\n## Design\n\nAfter review."],
                         github.bodies())
        self.assertIn(github.comments[1]["html_url"], output)

    def test_a_blank_body_file_is_refused_before_github_is_called(self) -> None:
        github = FakeComments(labels=("enhancement",))

        code, output = github.main("design", "2862", "--body-file", str(self.body_file("<!-- design -->\n \n")))

        self.assertEqual(2, code)
        self.assertIn("blank", output)
        self.assertEqual(0, github.calls)


class ReadTests(unittest.TestCase):
    @staticmethod
    def read(github: FakeComments, *arguments: str) -> tuple[int, str]:
        """Runs `issue.py read 2862` with the arguments; returns the exit code and what it printed."""
        output = io.StringIO()
        with mock.patch.object(issue, "gh", side_effect=github.gh), contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            code = issue.main(["read", "2862", *arguments])
        return code, output.getvalue()

    @staticmethod
    def long_comment(first_line: str, size: int) -> str:
        return f"{first_line}\n{'x' * size}"

    def test_a_short_thread_prints_the_header_the_body_and_every_comment(self) -> None:
        github = FakeComments(labels=("enhancement", "priority:high"), body="Problem and change.", parent=2614)
        github.add("A retrospective.", "2026-11-05T09:00:00Z")
        github.add("The design.", "2026-11-06T09:00:00Z", author="maintainer")

        code, output = self.read(github)

        self.assertEqual(0, code)
        for text in ("#2862 Tools first (open;", "https://github.com/o/r/issues/2862\n", "enhancement, priority:high", "#2614 Plugins", "Problem and change.",
                     "1/2, SuperJMN", "A retrospective.", "2/2, maintainer", "The design."):
            self.assertIn(text, output)

    def test_an_issue_without_comments_prints_its_body_and_says_it_has_none(self) -> None:
        github = FakeComments(labels=("bug",), body="Steps to reproduce.")

        code, output = self.read(github)

        self.assertEqual(0, code)
        self.assertIn("Steps to reproduce.", output)
        self.assertIn("no comments", output)

    def test_a_long_thread_prints_under_the_cap_the_newest_comments_that_fit_whole_and_the_older_ones_by_their_first_line(self) -> None:
        # The three newest whole come to about 23.5 KB: they fit READ_CAP alone, but not with the twenty older comments' lines.
        github = FakeComments(labels=("enhancement",), body="Problem and change.")
        for number in range(1, 21):
            github.add(self.long_comment(f"Old comment {number}.", 100), "2026-11-01T09:00:00Z")
        github.add(self.long_comment("Third newest, too large to fit.", 7_000), "2026-11-02T09:00:00Z")
        github.add(self.long_comment("Second newest.", 8_000), "2026-11-03T09:00:00Z")
        github.add(self.long_comment("Newest.", 8_000), "2026-11-04T09:00:00Z")

        code, output = self.read(github)

        self.assertEqual(0, code)
        self.assertIn("Problem and change.", output)
        self.assertIn(github.comments[22]["body"], output)
        self.assertIn(github.comments[21]["body"], output)
        self.assertIn("Third newest, too large to fit.", output)
        self.assertNotIn(github.comments[20]["body"], output)
        self.assertIn("Old comment 20.", output)
        self.assertNotIn(github.comments[19]["body"], output)
        self.assertIn(f"read 2862 --comments {' '.join(map(str, range(1, 22)))}`", output)
        self.assertLessEqual(len(output.encode()), issue.READ_CAP)

    def test_comments_prints_only_the_comments_it_names_without_the_body_and_under_the_cap(self) -> None:
        github = FakeComments(labels=("enhancement",), body="Problem and change.")
        github.add(self.long_comment("Oldest.", 15_000), "2026-11-01T09:00:00Z")
        github.add(self.long_comment("Second.", 15_000), "2026-11-02T09:00:00Z")
        github.add("Newest.", "2026-11-04T09:00:00Z")

        code, output = self.read(github, "--comments", "1", "2")

        self.assertEqual(0, code)
        self.assertIn("#2862 Tools first", output)
        self.assertNotIn("Problem and change.", output)
        self.assertNotIn("Newest.", output)
        self.assertIn(github.comments[1]["body"], output)
        self.assertNotIn(github.comments[0]["body"], output)
        self.assertIn("read 2862 --comments 1`", output)
        self.assertLessEqual(len(output.encode()), issue.READ_CAP)

    def test_the_newest_comment_named_is_printed_whole_even_over_the_cap(self) -> None:
        github = FakeComments(labels=("enhancement",))
        github.add(self.long_comment("Huge.", 30_000), "2026-11-01T09:00:00Z")
        github.add("Newest.", "2026-11-04T09:00:00Z")

        code, output = self.read(github, "--comments", "1")

        self.assertEqual(0, code)
        self.assertIn(github.comments[0]["body"], output)

    def test_a_comment_number_out_of_range_is_refused(self) -> None:
        github = FakeComments(labels=("enhancement",))
        github.add("Only comment.", "2026-11-04T09:00:00Z")

        code, output = self.read(github, "--comments", "2")

        self.assertEqual(2, code)
        self.assertIn("1 comment", output)


class CarryTests(unittest.TestCase):
    """#4471: `carry` gives the merges of earlier batch runs that no design review read, read from the runs' records,
    and records its take so that no later take gives them again."""

    HOUR = 3600

    def setUp(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.root = directory / "repo.main"
        (self.root / ".git").mkdir(parents=True)
        self.records = 0

    def record(self, ended: float, merged: list[int], designs: list[tuple[list[int], str]] = (), token: str | None = None,
               result: bool = True) -> Path:
        """A run's record, written when it ended, and its path: its merges (issue n, pull request n + 1000, on Fable when
        even), the issues and verdict of each of its design reviews, and the token of the take it carried."""
        self.records += 1
        records_dir = self.root / ".git" / issue.BATCH_RESULTS
        records_dir.mkdir(parents=True, exist_ok=True)
        results = [{"issue": n, "status": "merged", "pr": n + 1000, **({"fable": True} if n % 2 == 0 else {})} for n in merged]
        body = {"results": [*results, {"issue": 998, "status": "died", "session": "s998"}, {"issue": 999, "status": "owner", "pr": 0}],
                "designs": [{"issues": issues, "verdict": verdict} for issues, verdict in designs],
                **({"carry": {"token": token, "issues": []}} if token else {})}
        stamp = datetime.fromtimestamp(ended, timezone.utc).isoformat().replace("+00:00", "Z")
        path = records_dir / f"run_{self.records}.json"
        path.write_text(json.dumps({"timestamp": stamp, "result": body if result else None}))
        return path

    def take(self) -> tuple[str, list[dict]]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(0, issue.carry(self.root))
        printed = json.loads(out.getvalue())
        self.assertEqual({"token", "merges"}, set(printed))
        return printed["token"], printed["merges"]

    def test_a_take_gives_the_merges_runs_left_unread_since_the_first_take_once(self) -> None:
        now = time.time()
        self.record(now - 10 * self.HOUR, [1])
        self.assertEqual([], self.take()[1], "a run that ended before any take carried is read")
        # Runs that left 1, 2 and 2 merges unread: of the third, a review read 8, and another failed, which read none.
        self.record(now + 1, [11])
        self.record(now + 2, [12, 13])
        self.record(now + 3, [14, 8, 15], [([8], "continue"), ([15], "failed")])
        # A record without a result dict (e.g. incomplete) is skipped.
        self.record(now + 6, [23], result=False)

        _, merges = self.take()

        self.assertEqual([{"issue": 11, "pr": 1011, "fable": False}, {"issue": 12, "pr": 1012, "fable": True},
                          {"issue": 13, "pr": 1013, "fable": False}, {"issue": 14, "pr": 1014, "fable": True},
                          {"issue": 15, "pr": 1015, "fable": False}], merges)
        self.assertEqual([], self.take()[1], "a merge an open take holds is given again")

    def test_a_take_settled_by_its_runs_record_or_older_than_its_limit_frees_what_that_run_did_not_read(self) -> None:
        now = time.time()
        self.take()
        self.record(now + 1, [1, 2, 3])
        token, merges = self.take()
        self.assertEqual([1, 2, 3], [m["issue"] for m in merges])
        # The run that took them reviewed 1 with its own 4, and it ended.
        self.record(now + 2, [4, 5], [([1, 4], "continue")], token=token)

        _, merges = self.take()
        self.assertEqual([2, 3, 5], [m["issue"] for m in merges])
        # A take whose run never ended, as a killed run's: it holds its merges until its limit.
        self.record(now + 3, [6])
        ledger = self.root / ".git" / issue.CARRY_LEDGER
        old = {"token": "killed", "at": now - (issue.TAKE_HOURS + 1) * self.HOUR, "issues": [6]}
        recent = {"token": "running", "at": now - self.HOUR, "issues": [7]}
        self.record(now + 4, [7])
        with open(ledger, "a", encoding="utf-8") as file:
            file.write(json.dumps(old) + "\n" + json.dumps(recent) + "\n")

        _, merges = self.take()
        self.assertEqual([6], [m["issue"] for m in merges])


class ScriptTests(unittest.TestCase):
    """issue.py run as a script from the issue's directory, which also holds the session's own scripts."""

    def test_a_script_beside_it_named_like_a_module_it_imports_is_not_loaded(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        shutil.copy(Path(issue.__file__), directory / "issue.py")
        (directory / "json.py").write_text("raise SystemExit(57)\n", encoding="utf-8")

        result = subprocess.run([sys.executable, str(directory / "issue.py"), "--help"], capture_output=True, text=True)

        self.assertEqual(0, result.returncode, result.stderr)

    def test_a_commands_help_prints_its_account_and_the_tools_help_prints_none(self) -> None:
        def help_of(*command: str) -> str:
            output = io.StringIO()
            with contextlib.redirect_stdout(output), self.assertRaises(SystemExit):
                issue.main([*command, "--help"])
            return output.getvalue()

        whole = help_of()

        for command, account in issue.ACCOUNTS.items():
            with self.subTest(command):
                self.assertIn(account, help_of(command))
                self.assertNotIn(account, whole)



class JobTests(unittest.TestCase):
    """start and wait, run for real in the issue directory of agent/1298-bank-crossing under a temporary root."""

    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.branch = "agent/1298-bank-crossing"
        self.enterContext(mock.patch.object(issue, "ISSUE_DIRECTORIES", self.root))
        self.enterContext(mock.patch.object(issue, "POLL_SECONDS", 0.02))
        self.enterContext(mock.patch.object(issue, "git", side_effect=lambda directory, *arguments: self.branch))
        # Jobs run for real in a slice of this test's own under the jobs' slice, capped low enough for a test to reach; a
        # slice is machine-wide, so one shared by concurrent runs would take the cap another run sets.
        jobs_slice = f"retrosharp-tests-{self.root.name}.slice"
        self.enterContext(mock.patch.object(issue, "JOBS_SLICE", jobs_slice))
        for action in ("stop", "revert"):
            self.addCleanup(subprocess.run, ["systemctl", "--user", action, jobs_slice], capture_output=True)
        self.enterContext(mock.patch.object(issue, "jobs_memory_cap", return_value=256 * 1024 * 1024))
        # The issue's directory, which claim makes.
        self.directory = self.root / "retrosharp-1298-bank-crossing"
        self.directory.mkdir()
        wait_for_jobs_at_cleanup(self, self.directory)

    def run_issue(self, *argv: str) -> tuple[int, str, str]:
        with mock.patch("sys.stdout", new_callable=io.StringIO) as stdout, mock.patch("sys.stderr", new_callable=io.StringIO) as stderr:
            code = issue.main(list(argv))
        return code, stdout.getvalue(), stderr.getvalue()

    def test_wait_gives_a_started_jobs_output_and_returns_its_exit_code(self) -> None:
        started, _, _ = self.run_issue("start", "build", "--", "sh", "-c", "echo built; exit 3")
        code, output, _ = self.run_issue("wait", "build")
        self.assertEqual((0, 3), (started, code))
        self.assertIn("built", output)
        self.assertIn("build exited with 3", output)

    def test_a_command_that_cannot_be_found_ends_with_127(self) -> None:
        self.run_issue("start", "missing", "--", "no-such-program-2814")
        code, output, _ = self.run_issue("wait", "missing")
        self.assertEqual(127, code)
        self.assertIn("no-such-program-2814", output)

    def test_a_command_killed_by_a_signal_ends_with_128_and_the_signal(self) -> None:
        self.run_issue("start", "signalled", "--", "sh", "-c", "kill -9 $$")
        self.assertEqual(137, self.run_issue("wait", "signalled")[0])

    def test_a_killed_job_is_reported_dead_at_once_even_when_it_left_a_process_running(self) -> None:
        # The process left behind runs until the test ends it: a wait that waited for it would hang this test.
        left = self.root / "left"
        self.run_issue("start", "killed", "--", "sh", "-c", f"sleep {waits.UNTIL_STOPPED} & echo $! > {left}; kill -9 $PPID")

        def end_left() -> None:
            with contextlib.suppress(OSError, ValueError):
                os.kill(int(left.read_text()), signal.SIGKILL)

        self.addCleanup(end_left)
        code, _, error = self.run_issue("wait", "killed")
        self.assertEqual(1, code)
        self.assertIn("died", error)

    def test_a_job_whose_process_runs_out_of_memory_is_killed_alone_and_ends_with_137_saying_so(self) -> None:
        # Like a test runner, the command reports its killed child as an ordinary failure.
        self.run_issue("start", "runaway", "--", "sh", "-c", f"{sys.executable} -c 'bytearray(1 << 30)' || exit 1")
        code, output, _ = self.run_issue("wait", "runaway")
        self.assertEqual(137, code)
        self.assertIn("killed 1 of this job's processes for memory", output)

    def test_a_job_runs_without_a_memory_cap_where_systemd_cannot_give_it_one(self) -> None:
        with mock.patch.object(issue, "capped_slice", return_value=None):
            started, output, _ = self.run_issue("start", "uncapped", "--", "sh", "-c", "exit 3")
        self.assertIn("no memory cap", output)
        self.assertEqual((0, 3), (started, self.run_issue("wait", "uncapped")[0]))

    def test_wait_exits_124_at_its_limit_and_can_be_run_again(self) -> None:
        self.run_issue("start", "slow", "--", "sleep", "0.5")
        first, _, _ = self.run_issue("wait", "slow", "--seconds", "0.1")
        second, _, _ = self.run_issue("wait", "slow")
        self.assertEqual((124, 0), (first, second))

    def test_wait_says_a_test_that_failed_while_the_issues_gate_runs_once_before_the_job_ends(self) -> None:
        release = self.root / "release"
        self.addCleanup(release.touch)
        self.run_issue("start", "publish", "--", "sh", "-c", running_gate_command(self.directory, FAILED_TEST_LOG, release) + "exit 1")

        code, output, _ = self.run_issue("wait", "publish", "--seconds", str(waits.UNTIL_STOPPED))

        self.assertEqual(1, code, output)
        self.assertIsNone(issue.exit_code(self.directory / "jobs" / "publish"))
        self.assertIn("publish: P.Tests.TileKindTests.A_walk_meets_its_kinds failed; the gate still runs", output)
        self.assertIn("wait again", output)
        release.touch()
        code, output, _ = self.run_issue("wait", "publish")
        self.assertEqual(1, code, output)
        self.assertIn("publish exited with 1", output)
        self.assertNotIn("the gate still runs", output)

    def test_wait_on_a_job_beside_the_gate_leaves_the_gates_failed_test_to_be_told_to_the_author(self) -> None:
        release = self.root / "release"
        self.addCleanup(release.touch)
        self.run_issue("start", "publish", "--", "sh", "-c", running_gate_command(self.directory, FAILED_TEST_LOG, release) + "exit 1")
        self.run_issue("start", "checks-1", "--", "sh", "-c", f"while [ ! -f {release} ]; do sleep 0.02; done")
        log = self.directory / "gate-results" / "P.Tests" / "test.log"
        waits.until(log.exists, lambda: issue.exit_code(self.directory / "jobs" / "publish") is not None, "the gate's log")

        code, output, _ = self.run_issue("wait", "checks-1", "--seconds", "0.5")

        self.assertEqual(124, code, output)
        self.assertNotIn("A_walk_meets_its_kinds", output)
        with contextlib.redirect_stdout(io.StringIO()) as told:
            self.assertTrue(issue.tell_gate_failures(self.directory, "publish"))
        self.assertIn("publish: P.Tests.TileKindTests.A_walk_meets_its_kinds failed", told.getvalue())

    def test_a_gate_record_whose_process_started_after_it_is_no_running_gate(self) -> None:
        # The process id of a killed gate, reused by a process that started after the gate's record.
        later = subprocess.Popen(["sleep", str(waits.UNTIL_STOPPED)])
        self.addCleanup(later.wait)
        self.addCleanup(later.kill)
        record = self.directory / "gate-started.json"
        record.write_text(json.dumps({"pid": later.pid, "job": "publish"}))
        an_hour_ago = time.time() - 3600
        os.utime(record, (an_hour_ago, an_hour_ago))
        log = self.directory / "gate-results" / "P.Tests" / "test.log"
        log.parent.mkdir(parents=True)
        log.write_text(FAILED_TEST_LOG)

        with contextlib.redirect_stdout(io.StringIO()):
            self.assertFalse(issue.tell_gate_failures(self.directory, "publish"))

    def test_wait_on_a_job_that_was_never_started_fails_at_once(self) -> None:
        self.run_issue("start", "gate", "--", "true")
        code, _, error = self.run_issue("wait", "publish", "--seconds", "2")
        self.assertEqual(2, code)
        self.assertIn("gate", error)

    def test_start_refuses_a_used_name_a_bad_name_a_command_without_a_separator_and_a_branch_of_no_issue(self) -> None:
        self.run_issue("start", "gate", "--", "true")
        self.assertEqual(2, self.run_issue("start", "gate", "--", "true")[0])
        self.assertEqual(2, self.run_issue("start", "other", "true")[0])
        self.assertEqual(2, self.run_issue("start", "other", "true", "--", "true")[0])
        # Only start takes a command after --: wait refuses one.
        with self.assertRaises(SystemExit):
            self.run_issue("wait", "gate", "--", "true")
        self.assertEqual(2, self.run_issue("start", "two words", "--", "true")[0])
        self.branch = "master"
        self.assertEqual(2, self.run_issue("start", "third", "--", "true")[0])


class SubmitTests(unittest.TestCase):
    """submit, run in a real repository on agent/1298-bank-crossing, each kind of job a stub script the test sets."""

    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(mock.patch.object(issue, "ISSUE_DIRECTORIES", self.root))
        self.enterContext(mock.patch.object(issue, "POLL_SECONDS", 0.02))
        self.enterContext(mock.patch.object(issue, "capped_slice", return_value=None))
        self.enterContext(mock.patch.dict(os.environ, {f"GIT_{role}_{field}": value for role in ("AUTHOR", "COMMITTER")
                                                       for field, value in (("NAME", "t"), ("EMAIL", "t@t"))}))
        self.worktree = self.root / "wt"
        self.worktree.mkdir()
        self.enterContext(contextlib.chdir(self.worktree))
        self.git("init", "-q")
        self.edit("a.txt", "base\n")
        self.git("add", "a.txt")
        self.git("commit", "-q", "-m", "base")
        self.git("update-ref", "refs/remotes/origin/master", "HEAD")
        self.git("checkout", "-q", "-b", "agent/1298-bank-crossing")
        self.with_origin()
        self.directory = self.root / "retrosharp-1298-bank-crossing"
        self.directory.mkdir()
        (self.directory / issue.BASE_FILE).write_text("master")
        # The issue's spec: a version with one has a mutation run, mut-<v>.
        (self.directory / "mutations.json").write_text("[]")
        wait_for_jobs_at_cleanup(self, self.directory)
        self.addCleanup(lambda: [self.release(kind) for kind in ("mut", "checks", "gate")])
        self.codes = {"mut": 0, "checks": 0, "gate": 0}
        self.held: set[str] = set()
        self.commands = self.enterContext(mock.patch.object(issue, "job_command", side_effect=self.job_command))

    def job_command(self, kind: str, base: Path) -> list[str]:
        release = self.directory / f"release-{kind}"
        wait = f"while [ ! -f {release} ]; do sleep 0.02; done; " if kind in self.held else ""
        out = base / "mutate"
        written = (f"echo 'SURVIVED mut at a.txt:1' > {base / 'mutate.txt'}; mkdir -p {out}; "
                   + (f"""echo '{{"SURVIVED": 1}}' > {out / "owed.json"}; """ if self.codes[kind] == 1 else f"rm -f {out / 'owed.json'}; ")
                   if kind == "mut" and self.codes[kind] else "")
        return ["sh", "-c", f"{wait}{written}echo {kind} ran; exit {self.codes[kind]}"]

    def release(self, kind: str) -> None:
        (self.directory / f"release-{kind}").touch()

    def git(self, *arguments: str) -> str:
        return issue.git(self.worktree, *arguments)

    def edit(self, name: str, text: str) -> None:
        (self.worktree / name).parent.mkdir(parents=True, exist_ok=True)
        (self.worktree / name).write_text(text)

    def submit(self, *argv: str) -> tuple[int, str]:
        with mock.patch("sys.stdout", new_callable=io.StringIO) as stdout, mock.patch("sys.stderr", new_callable=io.StringIO) as stderr:
            code = issue.main(["submit", *argv])
        return code, stdout.getvalue() + stderr.getvalue()

    def jobs(self) -> list[str]:
        jobs = self.directory / "jobs"
        return sorted(entry.name for entry in jobs.iterdir()) if jobs.is_dir() else []

    def ended(self, *names: str) -> None:
        for name in names:
            job = self.directory / "jobs" / name
            waits.until(lambda: issue.exit_code(job) is not None and not issue.holds_lock(job),
                        lambda: not issue.holds_lock(job), f"the exit code of {name}")

    def publish(self) -> int:
        """publish of the worktree's branch as GitHub has already merged it: past what it checks on the version, it only
        finishes the issue."""
        body = self.root / "body.md"
        body.write_text("Part of #2276.")
        head = self.git("rev-parse", "HEAD")
        merged = {("pr", "list"): '[{"number": 7, "headRefOid": "%s"}]' % head, ("issue", "view"): '{"state": "CLOSED", "labels": []}',
                  ("api", "--paginate"): "", ("api", "repos/{owner}/{repo}/issues/1298"): "{}"}
        with mock.patch.object(issue, "gh", side_effect=lambda directory, *arguments: merged[arguments[:2]]), \
                mock.patch.object(issue.time, "sleep"), contextlib.redirect_stdout(io.StringIO()):
            return issue.publish_locked(self.worktree, "Title", body)

    def with_origin(self) -> None:
        origin = self.root / "origin.git"
        issue.git(self.root, "init", "-q", "--bare", str(origin))
        self.git("remote", "add", "origin", str(origin))
        self.git("push", "-q", "origin", "refs/remotes/origin/master:refs/heads/master")

    def publish_gated(self, *codes: int) -> int:
        gates = list(codes)
        answers = {("api", "repos/{owner}/{repo}/issues/1298"): {}, ("pr", "list"): [], ("pr", "create"): "https://github.com/o/r/pull/7", ("pr", "merge"): "",
                   ("pr", "view"): {"state": "OPEN", "mergeStateStatus": "BLOCKED", "headRefOid": "",
                                    "baseRefName": "master", "baseRefOid": self.git("rev-parse", "origin/master")}}

        def gh(directory: Path, *arguments: str) -> str:
            answer = answers[arguments[:2]]
            return answer if isinstance(answer, str) else json.dumps(answer)

        body = self.root / "body.md"
        body.write_text("Part of #2276.")
        with mock.patch.object(issue, "gh", side_effect=gh), mock.patch.object(issue, "run_in_checkouts", side_effect=lambda *_: [gates.pop(0)]), \
                contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            try:
                return issue.publish_locked(self.worktree, "Title", body)
            except issue.Refused as refusal:
                return refusal.code

    def move_master(self, name: str = "b.txt", text: str = "master moved\n") -> None:
        branch = self.git("branch", "--show-current")
        self.git("checkout", "-q", "--detach", "origin/master")
        self.edit(name, text)
        self.git("add", name)
        self.git("commit", "-q", "-m", "master moved")
        self.git("push", "-q", "origin", "HEAD:master")
        self.git("checkout", "-q", branch)

    def merge_master(self, name: str, text: str) -> None:
        subprocess.run(["git", "merge", "-q", "--no-commit", "origin/master"], cwd=self.worktree, capture_output=True)
        self.edit(name, text)

    def with_checks_tools(self) -> None:
        for script, text in (("tools/roms/diff_roms.py", "import pathlib, sys\nassert sys.argv[1:] == ['--inputs']\n"
                                                         "print((pathlib.Path(__file__).parents[2] / 'rom.txt').read_text())\n"),
                             ("tools/agent/probe.py", "import sys\nassert sys.argv[1:] == ['--inputs']\nprint('the probe')\n")):
            (self.worktree / script).parent.mkdir(parents=True, exist_ok=True)
            self.edit(script, text)
        self.edit("rom.txt", "rom\n")
        self.git("add", "--all")
        self.git("commit", "-q", "-m", "The checks' tools")

    def test_a_commit_starts_its_jobs_and_prints_handoff_immediately_without_polling(self) -> None:
        self.held.update(("mut", "checks", "gate"))
        self.edit("a.txt", "first\n")

        code, output = self.submit("-m", "First version")

        self.assertEqual(0, code, output)
        self.assertEqual("First version", self.git("log", "-1", "--format=%s"))
        self.assertEqual(["checks-1", "gate-1", "mut-1"], self.jobs())
        match = re.search(r"Reviewer session id: ([0-9a-f-]+)\.", output)
        self.assertIsNotNone(match, output)
        self.assertEqual(4, uuid.UUID(match.group(1)).version)
        for detail in (str(self.worktree), str(self.directory), "#1298", "Checks job to wait for: checks-1", "Gate job to wait for: gate-1", "mut-1"):
            self.assertIn(detail, output)

    def test_submit_reuses_one_reviewer_session_id_and_lists_changed_files_on_later_versions(self) -> None:
        self.edit("a.txt", "first\n")
        code, round1 = self.submit("-m", "First version")
        self.assertEqual(0, code, round1)
        session_id = re.search(r"Reviewer session id: ([0-9a-f-]+)\.", round1).group(1)

        self.edit("b.txt", "fix\n")
        code, round2 = self.submit("-m", "Fix finding")

        self.assertEqual(0, code, round2)
        self.assertIn(f"Reviewer session id: {session_id}.", round2)
        self.assertIn("Files changed since version 1", round2)
        self.assertIn("- b.txt", round2)
        self.assertNotIn("- a.txt", round2)

    def test_a_version_with_no_spec_starts_no_mutation_run_and_publish_waits_for_checks(self) -> None:
        (self.directory / "mutations.json").unlink()
        self.held.add("checks")
        self.edit("a.txt", "first\n")

        code, output = self.submit("-m", "First version")

        self.assertEqual((0, ["checks-1", "gate-1"]), (code, self.jobs()), output)
        self.assertRaises(issue.Refused, self.publish)
        self.release("checks")
        self.ended("checks-1", "gate-1")
        self.assertEqual(0, self.publish())

    def test_publish_refuses_running_or_failed_checks_and_mutate_jobs(self) -> None:
        self.held.update(("checks", "mut", "gate"))
        self.codes["checks"] = 1
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")

        self.assertRaises(issue.Refused, self.publish)
        self.release("checks")
        self.release("mut")
        self.release("gate")
        self.ended("checks-1", "mut-1", "gate-1")
        with self.assertRaisesRegex(issue.Refused, "checks-1 exited with 1"):
            self.publish()

        self.held.clear()
        self.codes = {"checks": 0, "mut": 1, "gate": 0}
        self.edit("a.txt", "second\n")
        self.submit("-m", "Fix checks")
        self.ended("checks-2", "mut-2", "gate-2")
        with self.assertRaisesRegex(issue.Refused, "mut-2 exited with 1"):
            self.publish()

        self.codes = {"checks": 0, "mut": 0, "gate": 1}
        self.held.add("gate")
        (self.directory / "release-gate").unlink()
        self.edit("a.txt", "third\n")
        self.submit("-m", "Kill mutant")
        self.ended("checks-3", "mut-3")
        with self.assertRaisesRegex(issue.Refused, "gate-3 is still running"):
            self.publish()
        self.release("gate")
        self.ended("gate-3")
        with self.assertRaisesRegex(issue.Refused, "gate-3 exited with 1"):
            self.publish()

        self.codes["gate"] = 0
        self.edit("a.txt", "fourth\n")
        self.submit("-m", "Fix the gate")
        self.ended("checks-4", "mut-4", "gate-4")
        self.assertEqual(0, self.publish())

    def test_a_died_or_oom_killed_job_on_unchanged_head_is_restarted_by_submit(self) -> None:
        # Case 1: checks-1 died without writing an exit file (lock released); mut-1 passed and is taken over.
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("checks-1", "mut-1", "gate-1")
        (self.directory / "jobs" / "checks-1" / "exit").unlink()
        with self.assertRaisesRegex(issue.Refused, "run submit, which starts it again"):
            self.publish()

        code, output = self.submit()
        self.assertEqual((0, ["checks-1", "checks-2", "gate-1", "mut-1"]), (code, self.jobs()), output)
        self.ended("checks-2")
        self.assertEqual(0, self.publish())

        # Case 2: checks-2 killed by OOM (exit 137); submit restarts checks-3 while keeping mut-1.
        (self.directory / "jobs" / "checks-2" / "exit").write_text("137\n")
        with self.assertRaisesRegex(issue.Refused, "run submit, which starts it again"):
            self.publish()

        code, output = self.submit()
        self.assertEqual((0, ["checks-1", "checks-2", "checks-3", "gate-1", "mut-1"]), (code, self.jobs()), output)
        self.ended("checks-3")
        self.assertEqual(0, self.publish())

    def test_submit_on_unchanged_head_reports_job_status_and_uncaught_mutations_without_polling(self) -> None:
        self.held.add("mut")
        self.codes["mut"] = 1
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("checks-1", "gate-1")

        code, output = self.submit()
        self.assertEqual((0, ["checks-1", "gate-1", "mut-1"]), (code, self.jobs()), output)
        self.assertIn("HEAD unchanged", output)
        self.assertIn("checks-1 exited with 0", output)
        self.assertIn("mut-1 is still running", output)

        self.release("mut")
        self.ended("mut-1")
        code, output = self.submit()
        self.assertEqual(1, code, output)
        self.assertIn("mut-1 exited with 1", output)
        self.assertIn("mut-1 leaves 1 mutation to settle: 1 SURVIVED.", output)
        self.assertIn(str(self.directory / "mutate.txt"), output)

        # Exit 2 with no owed.json reports that mutate did not judge every mutation.
        self.held.clear()
        self.codes["mut"] = 2
        self.edit("a.txt", "second\n")
        self.submit("-m", "Second")
        self.ended("checks-2", "mut-2", "gate-2")
        code, output = self.submit()
        self.assertEqual(1, code, output)
        self.assertIn("mut-2 exited with 2 before judging every mutation", output)

        # Clean run reports ready to publish.
        self.codes["mut"] = 0
        self.edit("a.txt", "third\n")
        self.submit("-m", "Third")
        self.ended("checks-3", "mut-3", "gate-3")
        code, output = self.submit()
        self.assertEqual(0, code, output)
        self.assertIn("Ready to publish", output)

    def test_a_spec_edited_on_the_same_commit_reruns_only_the_mutation_run_and_blocks_publish_until_submitted(self) -> None:
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("mut-1", "checks-1", "gate-1")
        (self.directory / "mutations.json").write_text("[ ]")
        self.assertRaises(issue.Refused, self.publish)

        code, output = self.submit()

        self.assertEqual((0, ["checks-1", "gate-1", "mut-1", "mut-2"]), (code, self.jobs()), output)
        self.assertIn("Gate job to wait for: gate-1, version 1's, taken over", output)
        self.ended("mut-2")
        self.assertEqual(0, self.publish())

    def test_a_commit_since_last_submit_is_refused_by_publish_but_a_merge_of_master_is_allowed(self) -> None:
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("mut-1", "checks-1", "gate-1")
        self.move_master()
        self.git("merge", "-q", "--no-edit", "origin/master")
        self.assertEqual(0, self.publish())

        self.edit("a.txt", "unsubmitted fix\n")
        self.git("commit", "-q", "-am", "A fix")
        self.assertRaises(issue.Refused, self.publish)

    def test_a_gate_that_fails_at_publish_is_owed_until_fixed_and_the_next_submit_notes_it(self) -> None:
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("mut-1", "checks-1", "gate-1")
        self.move_master()
        self.assertEqual(1, self.publish_gated(1))

        code, output = self.submit()
        self.assertEqual(1, code, output)
        self.assertIn("merge gate failed", output)

        # on_master verdicts are included while owed.
        (self.directory / "gate-failed.json").write_text(json.dumps({
            "commit": self.git("rev-parse", "HEAD"), "on_base": {"NesTests.Budget": "fails on the base too"}}))
        code, output = self.submit()
        self.assertEqual(1, code, output)
        self.assertIn("NesTests.Budget fails on the base too", output)

        self.edit("a.txt", "fix gate\n")
        code, output = self.submit("-m", "Fix the gate")
        self.assertEqual(0, code, output)
        self.assertIn(str(self.directory / "gate-failed-results"), output)

        self.edit("a.txt", "another change\n")
        code, output = self.submit("-m", "Next")
        self.assertEqual(0, code, output)
        self.assertNotIn("gate-failed-results", output)

    def test_a_gate_that_failed_and_then_passed_at_publish_is_owed_no_more(self) -> None:
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("mut-1", "checks-1", "gate-1")
        self.publish_gated(1)
        self.assertEqual(1, self.publish_gated(0))

        code, output = self.submit()

        self.assertEqual(0, code, output)
        self.assertIn("Ready to publish", output)

    def test_a_branch_that_conflicts_with_master_opens_no_version_and_names_the_paths(self) -> None:
        self.move_master("a.txt", "a sibling's change\n")
        self.edit("a.txt", "first\n")

        code, output = self.submit("-m", "First version")

        self.assertEqual((4, []), (code, self.jobs()), output)
        self.assertIn("\n  a.txt\n", output)
        self.assertIn("merge origin/master and commit the merge with submit -m", output)
        self.merge_master("a.txt", "first, merged\n")

        code, output = self.submit("-m", "Merge origin/master")

        self.assertEqual((0, ["checks-1", "gate-1", "mut-1"]), (code, self.jobs()), output)

    def test_a_version_that_changes_nothing_checks_read_takes_over_checks_unless_it_failed(self) -> None:
        self.with_checks_tools()
        self.edit("a.txt", "first\n")
        self.submit("-m", "First version")
        self.ended("mut-1", "checks-1")

        # Unchanged ROM input reuses checks-1.
        self.edit("a.txt", "second\n")
        code, output = self.submit("-m", "Second version")
        self.assertEqual((0, ["checks-1", "gate-1", "gate-2", "mut-1", "mut-2"]), (code, self.jobs()), output)
        self.assertIn("Checks job to wait for: checks-1, version 1's, taken over", output)

        # Changed ROM input starts checks-3.
        self.codes["checks"] = 1
        self.edit("rom.txt", "compiler fix\n")
        code, output = self.submit("-m", "Compiler fix")
        self.assertEqual((0, ["checks-1", "checks-3", "gate-1", "gate-2", "gate-3", "mut-1", "mut-2", "mut-3"]), (code, self.jobs()), output)
        self.ended("checks-3")

        # Failed checks-3 is NOT taken over even when ROM input does not change.
        self.codes["checks"] = 0
        self.edit("a.txt", "third\n")
        code, output = self.submit("-m", "Retry")
        self.assertEqual((0, ["checks-1", "checks-3", "checks-4", "gate-1", "gate-2", "gate-3", "gate-4", "mut-1", "mut-2", "mut-3", "mut-4"]), (code, self.jobs()), output)

    def test_submit_with_message_on_clean_tree_is_refused(self) -> None:
        code, output = self.submit("-m", "Nothing")
        self.assertEqual(2, code, output)
        self.assertIn("nothing to commit", output)


class SubmitJobTests(unittest.TestCase):
    def test_each_kind_of_a_versions_job_runs_its_issue_py_command(self) -> None:
        base = Path("/tmp/retrosharp-1298-bank-crossing")
        commands = {kind: issue.job_command(kind, base) for kind in ("mut", "checks", "gate")}
        self.assertEqual({"mut": ["mutate", str(base / "mutations.json")], "checks": ["checks"], "gate": ["gate"]},
                         {kind: command[2:] for kind, command in commands.items()})
        self.assertEqual({(sys.executable, str(Path(issue.__file__).resolve()))}, {tuple(command[:2]) for command in commands.values()})


class EnterCheckTests(unittest.TestCase):
    """enter-check, EnterWorktree's PreToolUse hook, on a repository with a worktree where claim puts one."""

    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.worktree = self.root / ".claude" / "worktrees" / "1298-bank-crossing"
        def run(*arguments: str) -> str:
            return issue.git(self.root, "-c", "user.name=t", "-c", "user.email=t@t", *arguments)
        run("init", "-q")
        run("commit", "-q", "--allow-empty", "-m", "base")
        run("worktree", "add", "-q", "-b", "agent/1298-bank-crossing", str(self.worktree))

    def enter(self, cwd: Path) -> tuple[int, str, str]:
        return run_hook("enter-check", {"hook_event_name": "PreToolUse", "tool_name": "EnterWorktree", "cwd": str(cwd),
                                        "tool_input": {"path": str(self.worktree)}})

    def test_entering_the_worktree_the_shell_is_in_is_denied_with_the_way_out(self) -> None:
        code, output, reason = self.enter(self.worktree)
        self.assertEqual((2, ""), (code, output))
        self.assertIn(f"already in {self.worktree}", reason)
        self.assertIn(f"`cd {self.root}`", reason)

    def test_entering_the_worktree_from_the_main_checkout_goes_on(self) -> None:
        self.assertEqual((0, "", ""), self.enter(self.root))


class SessionTests(unittest.TestCase):
    """contain, as the SessionStart hook runs it, on a stand-in for the session's process, in a slice of
    this test's own under the jobs' slice."""

    def setUp(self) -> None:
        self.slice = f"retrosharp-tests-{Path(self.enterContext(tempfile.TemporaryDirectory())).name}.slice"
        self.enterContext(mock.patch.object(issue, "JOBS_SLICE", self.slice))
        for action in ("stop", "revert"):
            self.addCleanup(subprocess.run, ["systemctl", "--user", action, self.slice], capture_output=True)
        self.enterContext(mock.patch.object(issue, "jobs_memory_cap", return_value=256 * 1024 * 1024))
        self.session = subprocess.Popen(["sleep", str(waits.UNTIL_STOPPED)])
        self.addCleanup(self.session.wait)
        self.addCleanup(self.session.kill)
        self.enterContext(mock.patch.dict(issue.os.environ, {"CLAUDE_PID": str(self.session.pid)}))

    def cgroup(self) -> str:
        return Path(f"/proc/{self.session.pid}/cgroup").read_text()

    def test_contain_moves_the_session_into_a_scope_of_its_own_in_the_slice_and_leaves_it_there(self) -> None:
        self.assertEqual((0, "", ""), run_hook("contain"))
        contained = self.cgroup()
        self.assertIn(f"/{self.slice}/retrosharp-session-{self.session.pid}-", contained)
        self.assertIn(self.session.pid, issue.session_processes())
        self.assertEqual((0, "", ""), run_hook("contain"))
        self.assertEqual(contained, self.cgroup())

    def test_a_session_that_systemd_cannot_contain_hears_so(self) -> None:
        with mock.patch.object(issue, "capped_slice", return_value=None):
            code, output, _ = run_hook("contain")
        self.assertEqual(0, code)
        self.assertIn("no memory cap", output)


class PickTests(unittest.TestCase):
    """#3799, #3831, #4081: `pick` prints a scope's free issues in Claiming.md's order and the busy files of open issues' worktrees outside `--running`."""

    def setUp(self) -> None:
        self.issues: dict[int, dict] = {}
        # A roadmap's sub-issues, in the roadmap's order.
        self.roadmaps: dict[int, list[int]] = {}
        # An open issue's worktree: the files it changes against master and its untracked files.
        self.worktrees: dict[int, tuple[list[str], list[str]]] = {}
        self.branches: list[str] = []
        # The processes the kernel shows, by pid: stat, cgroup and cwd, as /proc gives them.
        self.proc = Path(self.enterContext(tempfile.TemporaryDirectory()))
        for name, value in (("git", mock.Mock(side_effect=self.git)), ("PROC", self.proc)):
            self.enterContext(mock.patch.object(issue, name, value))
        # The issues whose worktree git lists though its directory is gone.
        self.missing: list[int] = []
        # The memory available, in GB.
        self.memory = 32.0

    def issue(self, number: int, *labels: str, blockers: int = 0, state: str = "open") -> None:
        self.issues[number] = {"number": number, "title": f"T{number}", "state": state, "labels": [{"name": label} for label in labels],
                               "issue_dependencies_summary": {"blocked_by": blockers}, "sub_issues_summary": {"total": 0, "completed": 0}}

    def roadmap(self, number: int, *sub_issues: int) -> None:
        self.issue(number, "roadmap", "priority:high")
        closed = sum(self.issues[n]["state"] != "open" for n in sub_issues)
        self.issues[number]["sub_issues_summary"] = {"total": len(sub_issues), "completed": closed}
        self.roadmaps[number] = list(sub_issues)

    def gh(self, directory: Path, *arguments: str) -> str:
        if arguments[-1] == "repos/{owner}/{repo}/issues?state=open&per_page=100":
            # GitHub lists pull requests among the issues.
            pull = {"number": 9999, "state": "open", "labels": [], "pull_request": {}}
            return "\n".join(json.dumps(entry) for entry in [pull, *self.issues.values()] if entry["state"] == "open")
        for number, sub_issues in self.roadmaps.items():
            if arguments[-1] == f"repos/{{owner}}/{{repo}}/issues/{number}/sub_issues?per_page=100":
                return "\n".join(json.dumps(self.issues[n]) for n in sub_issues)
        if re.fullmatch(r"repos/\{owner\}/\{repo\}/issues/\d+/comments", arguments[-1]):
            # No release: an unlabelled issue's work is still a claim (ReleaseTests takes up released work).
            return ""
        raise AssertionError(f"unexpected gh call: {arguments}")

    def git(self, directory: Path, *arguments: str) -> str:
        if arguments[0] == "rev-parse":
            return "/repo/.git"
        if arguments[:2] == ("worktree", "list"):
            listed = "worktree /repo\nHEAD 1\nbranch refs/heads/master\n"
            return listed + "".join(f"\nworktree /repo/.claude/worktrees/{n}-work\nHEAD 2\nbranch refs/heads/agent/{n}-work\n" for n in self.worktrees)
        if arguments[0] == "branch":
            return "\n".join(["master", "origin/master", *self.branches, *(f"agent/{n}-work" for n in self.worktrees)])
        worktree = next((n for n in self.worktrees if directory == Path(f"/repo/.claude/worktrees/{n}-work")), None)
        if worktree in self.missing:
            raise FileNotFoundError(str(directory))
        if worktree is not None and "diff" in arguments:
            return "\n".join(self.worktrees[worktree][0])
        if worktree is not None and "ls-files" in arguments:
            return "\n".join(self.worktrees[worktree][1])
        return ""

    def process(self, pid: int, directory: str, scope: str = "retrosharp-session-{pid}-777.scope") -> None:
        """A running process in that working directory, in the scope contain makes for a session or the one given."""
        (entry := self.proc / str(pid)).mkdir()
        (entry / "stat").write_text(f"{pid} (claude) S {'0 ' * 18}777 0\n")
        (entry / "cgroup").write_text(f"0::/user.slice/retrosharp.slice/{scope.format(pid=pid)}\n")
        (entry / "cwd").symlink_to(directory)

    def pick(self, *arguments: str) -> dict:
        output = io.StringIO()
        with (mock.patch.object(issue, "gh", side_effect=self.gh), mock.patch.object(issue, "available_memory", return_value=self.memory),
              mock.patch.object(issue.time, "time", return_value=1700000000.9), contextlib.redirect_stdout(output)):
            self.assertEqual(0, issue.main(["pick", *arguments]))
        [line] = output.getvalue().splitlines()
        return json.loads(line)

    def candidates(self, *arguments: str) -> list[int]:
        return [candidate["number"] for candidate in self.pick(*arguments)["candidates"]]

    def claim(self, number: int) -> tuple[int, str]:
        """claim's exit code for the issue (3 for one that is held) and what it says of a refusal, on the fixture pick reads."""
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        gh = lambda _, *arguments: json.dumps(self.issues[number]) if arguments == ("api", f"repos/{{owner}}/{{repo}}/issues/{number}") else ""
        with (mock.patch.object(issue, "gh", side_effect=gh), mock.patch.object(issue, "ISSUE_DIRECTORIES", directory),
              mock.patch.object(issue, "base_backup", return_value=directory / "base-backup"),
              mock.patch.object(issue, "CLAIM_LOCK", directory / "lock"), contextlib.redirect_stdout(io.StringIO()),
              contextlib.redirect_stderr(io.StringIO()) as said):
            return issue.main(["claim", str(number), "work"]), said.getvalue()

    def test_the_backlog_goes_by_priority_then_bugs_then_age(self) -> None:
        self.issue(10, "enhancement", "priority:low")
        self.issue(11, "enhancement")
        self.issue(12, "enhancement", "priority:medium")
        self.issue(13, "bug", "priority:medium")
        self.issue(14, "enhancement", "priority:high")
        self.issue(15, "enhancement", "priority:high")
        self.assertEqual([14, 15, 13, 12, 10], self.candidates())
        self.assertEqual([15, 13, 12, 10, 11], self.candidates("--exclude", "14"))

    def test_parked_claimed_blocked_and_excluded_issues_and_roadmaps_are_left_out(self) -> None:
        self.issue(10, "priority:high", "later")
        self.issue(11, "priority:high", "agent:claimed")
        self.issue(12, "priority:high", blockers=1)
        self.issue(13, "priority:high")
        self.issue(14, "priority:high")
        self.issue(15, "priority:high")
        self.issue(16, "priority:high")
        self.issue(17, "priority:low")
        # #3869: the other agent's issue, open and unclaimed between two of its claims.
        self.issue(18, "priority:high", "bug", "gemini")
        self.roadmap(20)
        # Without GitHub's label, a worktree or a branch of the issue's number is the claim: #16's only begins another
        # issue's branch, and #17's is not where a branch names its issue, in the worktree of a branch that names none.
        self.worktrees[13] = self.worktrees["suite-17"] = ([], [])
        self.branches = ["origin/agent/14-left-on-origin", "agent/15-local", "origin/agent/160-other"]
        self.assertEqual([17], self.candidates("--exclude", "16"))
        self.assertEqual({"gemini": 1, "later": 1, "claimed": 4, "blocked": 1, "excluded": 1}, self.pick("--exclude", "16")["left_out"])
        with run_in(claude=True):
            claims = {number: self.claim(number) for number in range(10, 19)}
        self.assertEqual({10: 0, 11: 3, 12: 0, 13: 3, 14: 3, 15: 3, 16: 0, 17: 0, 18: 3}, {number: code for number, (code, _) in claims.items()})
        self.assertIn(": /repo/.claude/worktrees/13-work, agent/13-work.", claims[13][1])
        self.assertIn("#18 is labelled gemini: it belongs to the other agent", claims[18][1])
        with run_in(claude=False):
            self.assertEqual(0, self.claim(18)[0], "The other agent claims its own issue.")

    def test_a_roadmap_goes_by_priority_then_its_own_order_whatever_the_kind_or_age(self) -> None:
        self.issue(30, "enhancement", "priority:medium")
        self.issue(31, "bug", "priority:medium")
        self.issue(32, "enhancement", "priority:high")
        self.issue(33, "enhancement", "priority:medium", blockers=2)
        self.issue(34, "enhancement", "priority:high", state="closed")
        self.roadmap(100, 34, 33, 30, 31, 32)
        self.assertEqual([32, 30, 31], self.candidates("--roadmap", "100"))
        self.assertEqual({"name": "roadmap #100", "open": 4, "held": 0, "done": False}, self.pick("--roadmap", "100")["scope"])

    def test_a_roadmap_with_no_open_sub_issue_is_done(self) -> None:
        self.issue(30, state="closed")
        self.roadmap(100, 30)
        self.assertEqual({"name": "roadmap #100", "open": 0, "held": 0, "done": True}, self.pick("--roadmap", "100")["scope"])

    def test_the_backlog_takes_only_the_next_sub_issue_of_each_roadmap_and_none_of_the_roadmap_it_stays_outside(self) -> None:
        self.issue(30, "bug", "priority:low", "agent:claimed")
        self.issue(31, "enhancement", "priority:low")
        self.issue(32, "bug", "priority:low")
        self.issue(40, "enhancement", "priority:high")
        self.issue(50, "enhancement", "priority:medium")
        self.roadmap(100, 30, 31, 32)
        self.roadmap(200, 40)
        self.assertEqual([40, 50, 31], self.candidates())
        self.assertEqual([50, 31], self.candidates("--outside", "200"))

    def test_a_roadmap_with_two_claims_gives_no_candidate_in_any_scope(self) -> None:
        self.issue(30, "agent:claimed")
        self.issue(31, "agent:claimed")
        self.issue(32, "priority:high")
        self.roadmap(100, 30, 31, 32)
        self.assertEqual([], self.candidates())
        self.assertEqual([], self.candidates("--roadmap", "100"))
        self.assertEqual([], self.candidates("--issues", "32"))
        self.assertEqual({"claimed": 2, "in a roadmap with 2 claims": 1}, self.pick("--roadmap", "100")["left_out"])

    def test_the_roadmaps_cap_counts_the_claim_label_as_claim_does_not_a_branch_left_by_a_released_issue(self) -> None:
        self.issue(30, "agent:claimed")
        self.issue(31)
        self.issue(32)
        self.roadmap(100, 30, 31, 32)
        self.branches = ["origin/agent/31-kept"]
        self.assertEqual([32], self.candidates("--roadmap", "100"))

    def test_a_worktree_whose_directory_is_gone_is_named_and_the_pick_goes_on(self) -> None:
        self.issue(70, "agent:claimed")
        self.issue(71)
        self.worktrees[70] = (["a.cs"], [])
        self.missing = [70]
        self.assertEqual([{"issue": 70, "worktree": "/repo/.claude/worktrees/70-work", "session": False, "files": None}], self.pick()["busy"])
        self.assertEqual([71], self.candidates())

    def test_the_backlog_leaves_flow_work_but_a_flow_bug_and_a_roadmap_or_a_named_issue_does_not(self) -> None:
        self.issue(60, "enhancement", "layer:workflow", "priority:high")
        self.issue(61, "bug", "layer:workflow", "priority:low")
        self.issue(62, "enhancement", "layer:workflow", "priority:high")
        self.issue(63, "enhancement", "layer:workflow", "priority:medium")
        self.roadmap(100, 62)
        self.assertEqual([61], self.candidates())
        self.assertEqual([62], self.candidates("--roadmap", "100"))
        # #64 is closed: GitHub's open issues do not hold it.
        self.assertEqual([60, 63], self.candidates("--issues", "63", "64", "60", "100"))

    def test_only_the_first_candidates_are_printed_with_their_labels_roadmap_and_title(self) -> None:
        for number in range(1, 8):
            self.issue(number, "bug", "priority:high")
        self.roadmap(100, 1)
        picked = self.pick()
        self.assertEqual(([1, 2, 3, 4, 5], 2), ([candidate["number"] for candidate in picked["candidates"]], picked["more"]))
        self.assertEqual([{"number": 1, "title": "T1", "labels": ["bug", "priority:high"], "roadmap": 100},
                          {"number": 2, "title": "T2", "labels": ["bug", "priority:high"], "roadmap": 0}], picked["candidates"][:2])

    def test_the_busy_files_are_those_the_worktrees_of_open_issues_change_committed_or_not(self) -> None:
        self.issue(70, "agent:claimed")
        self.issue(71, "agent:claimed")
        self.issue(72, state="closed")
        self.issue(73)
        self.worktrees[70] = (["src/B.cs", "src/A.cs"], ["docs/New.md", "src/A.cs"])
        self.worktrees[71] = ([], [])
        self.worktrees[72] = (["src/Merged.cs"], [])
        self.process(1, "/repo/.claude/worktrees/70-work/src")
        self.process(2, "/repo")
        busy_71 = {"issue": 71, "worktree": "/repo/.claude/worktrees/71-work", "session": False, "files": []}
        self.assertEqual([{"issue": 70, "worktree": "/repo/.claude/worktrees/70-work", "session": True, "files": ["docs/New.md", "src/A.cs", "src/B.cs"]},
                          busy_71], self.pick()["busy"])
        # #4081: a worktree of a running lane (--running) is left out of busy, and an unclaimed running issue is left
        # out of candidates; an excluded issue that is not running (e.g. left for the owner or released with work)
        # keeps its worktree in busy.
        picked = self.pick("--running", "70", "73", "--exclude", "71")
        self.assertEqual([busy_71], picked["busy"])
        self.assertEqual([], picked["candidates"])

    def test_held_counts_the_roadmaps_sub_issues_a_session_works_on_outside_the_run(self) -> None:
        for number in (30, 31, 32, 80):
            self.issue(number, "agent:claimed")
            self.worktrees[number] = ([], [])
        self.roadmap(100, 30, 31, 32)
        # #30 is the run's own running lane, #31 another session's and #80 is not the roadmap's. #32's session ended:
        # what sits in its worktree is a process it left in its scope and one in no session's scope, neither of them a
        # session. Excluding an ended issue (#32 or a resumed #31) keeps it in busy and, when active, in held.
        for pid, number in ((1, 30), (2, 31), (3, 80)):
            self.process(pid, f"/repo/.claude/worktrees/{number}-work")
        self.process(4, "/repo/.claude/worktrees/32-work", scope="retrosharp-session-9-777.scope")
        self.process(5, "/repo/.claude/worktrees/32-work", scope="../app.slice/terminal.scope")
        for excluded in ("32", "31"):
            with self.subTest(excluded=excluded):
                picked = self.pick("--roadmap", "100", "--running", "30", "--exclude", excluded)
                self.assertEqual({"name": "roadmap #100", "open": 3, "held": 1, "done": False}, picked["scope"])
                self.assertEqual({31: True, 32: False, 80: True}, {busy["issue"]: busy["session"] for busy in picked["busy"]})

    def test_the_machine_has_room_with_over_four_gigabytes_free(self) -> None:
        for memory, free in {4.1: True, 4.0: False}.items():
            with self.subTest(memory=memory):
                self.memory = memory
                self.assertEqual({"free": free, "available_gb": memory, "needed_gb": 4}, self.pick()["room"])

    def test_it_prints_the_time_and_refuses_a_roadmap_that_is_not_an_open_roadmap(self) -> None:
        self.issue(10)
        self.assertEqual(1700000000, self.pick()["at"])
        with mock.patch.object(issue, "gh", side_effect=self.gh), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(2, issue.main(["pick", "--roadmap", "10"]))


class RehearsalTests(unittest.TestCase):
    """issue.py rehearsed on a Sandbox: each command a real process, run from the directory a session runs it from, on
    a real repository with real worktrees and jobs; GitHub is the only stand-in.

    Left out: mutate, which runs the repository's mutate.py (MutateTests); contain, which moves the process into a
    systemd scope; and enter-check, a hook that Claude Code feeds and that reads no checkout."""

    def setUp(self) -> None:
        self.sandbox = Sandbox(self)

    def test_a_session_carries_an_issue_from_its_claim_to_its_cleanup_each_command_from_where_a_session_runs_it(self) -> None:
        sandbox = self.sandbox
        root, worktree, directory = sandbox.root, sandbox.worktree, sandbox.directory
        (root / "notes.txt").write_text("An untracked file of the main checkout.\n")
        master = issue.git(root, "rev-parse", "origin/master")

        def origin(*arguments: str) -> str:
            return issue.git(sandbox.base / "origin.git", *arguments)

        claimed = sandbox.claim()

        self.assertIn(f"Worktree: {worktree}\nBranch:   agent/1570-rehearsal\nDirectory: {directory}", claimed)
        # The directory is made afresh: the earlier work's report is gone, and the copy is master's.
        self.assertEqual({"issue.py": Path(issue.__file__).read_text(), issue.BASE_FILE: "master\n", "repository": "o/r\n", "worktree": f"{worktree}\n"},
                         {entry.name: entry.read_text() for entry in directory.iterdir()})
        self.assertEqual("agent/1570-rehearsal", issue.git(worktree, "branch", "--show-current"))
        self.assertIn("agent:claimed", issue.label_names(sandbox.github["issues"]["1570"]))

        # The design goes from the issue's directory, where its file is; the reviewer and the author's waits run in
        # directories made inside it (AGENTS.md).
        sandbox.ran(directory, "design", "1570", "--body-file", str(sandbox.file("design.md", "## Design\n\nThe rehearsal.")))
        (worktree / "src" / "A.cs").write_text("class A {}\nclass B {}\n")
        opened = sandbox.ran(worktree, "submit", "-m", "First version")
        head = issue.git(worktree, "rev-parse", "HEAD")
        sandbox.ran(Path(tempfile.mkdtemp(dir=directory)), "wait", "checks-1")
        gated = sandbox.ran(Path(tempfile.mkdtemp(dir=directory)), "wait", "gate-1")

        self.assertIn("Checks job to wait for: checks-1\nGate job to wait for: gate-1\n", opened)
        # The version's merge gate runs on the commit publish merges, squashed onto master by GitHub.
        self.assertIn(f"{head} focus --gate --base origin/master --out {directory / 'gate-results'}", gated)
        # Each check ran on the version's commit in a checkout of its own, gone since, the probes with the issue's directory.
        roms, probe = ((directory / "checks" / name).read_text().split() for name in ("roms.txt", "probe.txt"))
        self.assertEqual(([head, "--base", "origin/master"], [head, "--base", str(directory), "--ref", "origin/master", "--out", str(directory / "checks" / "probe")]), (roms[1:], probe[1:]))
        self.assertEqual((2, [False, False]), (len({roms[0], probe[0]}), [Path(where).exists() for where in (roms[0], probe[0])]))

        self.assertIn("checks-1 exited with 0.", sandbox.ran(worktree, "submit"))
        sandbox.ran(worktree, "start", "publish", "--", sys.executable, str(sandbox.base / "machine.py"), "publish", "--title", "The rehearsal",
                    "--body-file", str(sandbox.file("body.md", "Part of #1354.")), "--meets", "1572", str(sandbox.file("note.md", "RehearsalTests holds it.")))
        published = sandbox.ran(worktree, "wait", "publish")

        # #1570 blocked only the issue it met, so publish names no other.
        self.assertNotIn("was blocking", published)
        # Publish takes the version's gate, which passed on that code with that master.
        self.assertIn("The merge gate already passed on this code with this base", published)
        self.assertEqual(1, len(sandbox.runs("gate")))
        github = sandbox.github
        [pull] = github["pulls"]
        self.assertEqual(("MERGED", head, master, issue.git(worktree, "rev-parse", "HEAD^{tree}")),
                         (pull["state"], pull["headRefOid"], origin("rev-parse", "master~1"), origin("rev-parse", "master^{tree}")))
        self.assertTrue(pull["body"].startswith("Closes #1570.\n\nCloses #1572.\n\nPart of #1354."), pull["body"])
        self.assertIn("Production lines: +1 −0", pull["body"])
        # The issue loses its claim; the met one keeps its labels and gets its note, written only after the merge.
        self.assertEqual({"1570": ("closed", ["priority:medium"]), "1572": ("closed", ["priority:low"])},
                         {number: (github["issues"][number]["state"], issue.label_names(github["issues"][number])) for number in ("1570", "1572")})
        self.assertEqual(["From #1570:\n\nRehearsalTests holds it."], [entry["body"] for entry in github["comments"]["1572"]])
        merge, noted = (next(index for index, call in enumerate(github["calls"]) if mark in call) for mark in ("merge", "body=From #1570:\n\nRehearsalTests holds it."))
        self.assertLess(merge, noted)

        sandbox.ran(root, "cleanup", "1570")

        self.assertEqual((False, False, "", ""), (worktree.exists(), directory.exists(), issue.git(root, "branch", "--all", "--list", "*1570*"),
                                                  origin("branch", "--list", "agent/1570*")))
        # The main checkout follows the merge, past its untracked file.
        self.assertEqual((origin("rev-parse", "master"), "?? notes.txt"), (issue.git(root, "rev-parse", "master"), issue.git(root, "status", "--porcelain")))

    def test_each_command_runs_from_the_issues_directory_as_from_the_worktree(self) -> None:
        sandbox = self.sandbox
        sandbox.claim()
        design = str(sandbox.file("design.md", "## Design\n\nThe rehearsal."))
        for place, directory in (("the issue's directory", sandbox.directory), ("the worktree", sandbox.worktree)):
            ran = sandbox.base / f"ran-{directory.name}"
            commands = {
                ("design", "1570", "--body-file", design): (0, "the design comment of #1570"),
                ("read", "1570"): (0, "T1570"),
                ("note", "1571", "--from", "1570", "--body-file", design): (0, "Left the note on #1571"),
                ("block", "1570", "--by", "1571"): (0, "#1570 is now blocked by #1571."),
                ("roadmap-state", "1354"): (0, "#1354 has no state comment"),
                ("roadmap-add", "1354", "1572", "--after", "1571"): (0, "#1572 follows #1571 in #1354."),
                ("lines",): (0, "Production lines: +0"),
                # The job writes where it ran: where the shell is, which a relative path in its command means.
                ("start", f"job-{directory.name}", "--", sys.executable, "-c", f"import os; open({str(ran)!r}, 'w').write(os.getcwd())"):
                    (0, f"Started job-{directory.name}"),
                ("wait", f"job-{directory.name}"): (0, f"job-{directory.name} exited with 0"),
                # submit's refusal of a clean tree comes after it has found the worktree and the issue's directory.
                ("submit", "-m", "Nothing"): (2, "nothing to commit"),
                ("pick",): (0, '"number": 1572'),
                ("carry",): (0, '"merges": []'),
            }
            for command, (expected, said) in commands.items():
                with self.subTest(place=place, command=command[0]):
                    code, output = sandbox.run(directory, *command)
                    self.assertEqual(expected, code, output)
                    self.assertIn(said, output)
            self.assertEqual(str(directory), ran.read_text(), place)

    def test_a_record_left_without_its_worktree_leaves_the_command_where_the_shell_is(self) -> None:
        sandbox = self.sandbox
        sandbox.claim()
        issue.git(sandbox.root, "worktree", "remove", str(sandbox.worktree))

        # lines tells the record apart from the shell's directory: it fails with git's message rather than a traceback.
        # read, which needs no checkout, shows only that the command still runs.
        read, read_output = sandbox.run(sandbox.directory, "read", "1570")
        lines, lines_output = sandbox.run(sandbox.directory, "lines")

        self.assertEqual(0, read, read_output)
        self.assertEqual(1, lines, lines_output)
        self.assertIn("`git rev-parse --show-toplevel` failed", lines_output)

    def test_a_command_run_from_another_checkout_runs_there_and_not_in_the_recorded_worktree(self) -> None:
        sandbox = self.sandbox
        sandbox.claim()

        code, output = sandbox.run(sandbox.root, "wait", "job")

        self.assertEqual(2, code, output)
        self.assertIn("master is not one", output)


class RetryTests(unittest.TestCase):
    def test_server_errors_are_retried_and_others_are_not(self) -> None:
        self.assertTrue(issue.is_server_error("HTTP 500: Internal Server Error"))
        self.assertTrue(issue.is_server_error("fatal: unable to access: The requested URL returned error: 502"))
        self.assertFalse(issue.is_server_error("HTTP 404: Not Found"))
        self.assertFalse(issue.is_server_error("a pull request already exists: https://github.com/o/r/pull/512"))
        self.assertFalse(issue.is_server_error("! [rejected] non-fast-forward"))

    def test_a_server_error_is_retried_until_it_succeeds(self) -> None:
        outcomes = [subprocess.CalledProcessError(1, ["gh"], stderr="HTTP 502: Bad Gateway"), "ok"]

        def action() -> str:
            outcome = outcomes.pop(0)
            if isinstance(outcome, Exception):
                raise outcome
            return outcome

        with mock.patch.object(issue.time, "sleep"):
            self.assertEqual("ok", issue.with_retries(action))


if __name__ == "__main__":
    unittest.main()
