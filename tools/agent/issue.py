#!/usr/bin/env python3
"""Read an issue; claim, check, publish and clean up the work on it, add issues to a roadmap, read and write a roadmap's state comment, write an issue's design comment, record what blocks an issue and leave a finding on another open issue, following docs/workflow/Claiming.md.

Run the copy on origin/master, because the main checkout can be behind: only
cleanup moves it, and only when it is clean on master.
Copy it into the issue's directory /tmp/retrosharp-<issue>-<slug> ($TMP below),
which claim makes afresh with master's copy and prints, and run it from the
checkout or worktree you work in. From the issue's directory, or a directory made
in it, that copy runs git in the issue's worktree, which claim records beside
it; files given as arguments stay relative to where you run it.
A run before you claim an issue uses a directory of your own instead.

  git fetch -q origin
  mkdir -p /tmp/retrosharp-1298-bank-crossing
  git show origin/master:tools/agent/issue.py > /tmp/retrosharp-1298-bank-crossing/issue.py
  python3 /tmp/retrosharp-1298-bank-crossing/issue.py claim 1298 bank-crossing
  python3 $TMP/issue.py publish --title "Tests: ..." --body-file pr.md
  python3 $TMP/issue.py publish --title "Tests: ..." --body-file pr.md --meets 1301 met-1301.md
  python3 $TMP/issue.py lines
  python3 $TMP/issue.py cleanup 1298
  python3 $TMP/issue.py cleanup 1298 --release
  python3 $TMP/issue.py cleanup 1298 --release --met $TMP/met.md
  python3 $TMP/issue.py roadmap-add 1354 1570 --after 1562
  python3 $TMP/issue.py roadmap-state 1354
  python3 $TMP/issue.py roadmap-state 1354 --body-file state.md
  python3 $TMP/issue.py block 1570 --by 1562
  python3 $TMP/issue.py block 1570 --by 1562 --note-file needs.md
  python3 $TMP/issue.py read 1570
  python3 $TMP/issue.py read 1570 --comments 3 4
  python3 $TMP/issue.py design 1570 --body-file $TMP/design.md
  python3 $TMP/issue.py note 1629 --from 1570 --body-file finding.md
  python3 tools/agent/issue.py pick --roadmap 1354 --exclude 1562 --running 1570
  python3 tools/agent/issue.py carry
  python3 $TMP/issue.py start camera -- python3 tools/test/suite.py focus --project GameBoy --filter Camera
  python3 $TMP/issue.py wait camera
  python3 $TMP/issue.py submit -m "Camera: ..."
  python3 $TMP/issue.py submit

Each command's --help says what it does, where it runs and what it refuses:

  python3 $TMP/issue.py submit --help

Exit codes: 0 done, 1 the gate, a check or a git or gh step failed or is owed, 2 bad usage or a
precondition does not hold (the message says which), 3 the work is taken:
another session holds the issue, or its roadmap already has two claims.
"""

from __future__ import annotations

import sys

# Run as a script, issue.py sits in $TMP among the session's own scripts: drop its directory from the import path,
# as `python3 -P` does, so a file there named like a module (bisect.py) cannot load in that module's place.
if __name__ == "__main__" and not sys.flags.safe_path:
    del sys.path[0]

import argparse
import contextlib
import fcntl
import hashlib
import json
import os
import re
import shutil
import signal
import subprocess
import tempfile
import textwrap
import threading
import time
import uuid
from collections.abc import Callable, Iterator, Sequence
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from typing import IO

HOOKS = """\
Claude Code session hooks (.claude/settings.json):
- contain (SessionStart): caps retrosharp.slice and moves $CLAUDE_PID into its own scope.
- enter-check (PreToolUse EnterWorktree): blocks re-entering cwd and tells the session to cd to the main checkout first.
"""

# Concise per-command descriptions printed by `issue.py <command> --help`.
ACCOUNTS = {
    "claim": """\
Claim an open issue from any checkout and create .claude/worktrees/<issue>-<slug> on agent/<issue>-<slug>.
Refuses claimed/taken issues and issues with >= ROADMAP_CLAIMS (2) sibling claims (exit 3).
Reuses kept work from a prior `cleanup --release` and populates /tmp/retrosharp-<issue>-<slug> with origin/master's issue.py.
Serialized by a machine-wide lock.
""",
    "pick": """\
Print free candidate issues for a batch scope as one JSON object (`at`, `room`, `scope`, `candidates`, `more`, `left_out`, `busy`).
Excludes later, claimed, blocked, --exclude, --running, and roadmaps at ROADMAP_CLAIMS.
Default scope is the backlog (excluding non-bug layer:workflow issues); supports --roadmap, --outside, and --issues.
""",
    "checks": """\
Run diff_roms.py and probe.py --base $TMP on committed HEAD in separate detached checkouts (stops any earlier checks run).
Writes checks/roms.txt, checks/probe.txt, and checks/probe/{head,base} under $TMP.
Treats exit 3 (nothing to check) as ok; exits 1 on build/probe failure, 2 on uncommitted changes.
""",
    "gate": """\
Run the merge gate on committed HEAD merged with origin/master in a detached checkout, as a version's gate-<v> job (stops any earlier gate run).
Shows outstanding issue feedback since the claim when the gate ends.
Records gate-passed.json, by which publish skips or narrows its gate, or gate-failed.json; exits 4 on merge conflicts, 2 on uncommitted changes.
""",
    "mutate": """\
Run tools/test/mutate.py against a spec on committed HEAD in a detached checkout (stops any earlier whole-spec run).
Writes mutate.txt and mutate/ under $TMP; exits 2 if the worktree has uncommitted changes.
With --only NAME..., runs a trial on the current working tree into mutate-try.txt / mutate-try/ without affecting submit/publish.
""",
    "publish": """\
Merge origin/master if needed (exit 4 on conflict), run the merge gate (`suite.py focus --gate`), push, open/reuse PR, and squash-merge.
Skips or narrows the gate using gate-passed.json, written by the version's gate-<v> or an earlier publish (`--since <tree>`); records failures in gate-failed.json without pushing.
Refuses commits since the last submit, changed mutations.json, or unfinished/failed checks, gate or mutate jobs; retries GitHub merge for ~15 min.
Exits 5 before pushing for unread issue feedback. After addressing it, repeat with --ack-feedback.
With --meets ISSUE NOTE, closes blocked issues whose acceptance the tests satisfy and posts the note after merge.
""",
    "lines": """\
Print the net production lines (.cs and .rcs in src/ and sdk/, excluding test projects) changed against the merge base with master.
""",
    "cleanup": """\
Run from outside the worktree to remove the worktree, local/remote branches, agent:claimed, and $TMP once merged (and fast-forward master).
With --release, releases an unmerged claim (keeping worktree/branch if work remains and posting a <!-- release --> comment).
With --release --met FILE, closes the issue as completed with FILE as evidence before cleaning up.
""",
    "roadmap-add": """\
Attach an issue as a sub-issue of a roadmap and place it immediately after --after in GitHub's native sub-issue order.
Refuses if --after is not in the roadmap, equals the issue, or the issue belongs to another parent.
""",
    "roadmap-state": """\
Read a roadmap's <!-- roadmap-state --> comment(s) and comments updated since, or write it from --body-file (under STATE_CAP bytes).
Deduplicates multiple state comments by updating the oldest and deleting extras; requires the roadmap label.
""",
    "design": """\
Create or replace the issue's <!-- design --> comment from --body-file (refuses blank files).
""",
    "read": """\
Print an issue's header, body, and comments numbered K/N within READ_CAP bytes (summarizing older comments if over cap).
With --comments K..., prints the header and only those comments whole.
""",
    "block": """\
Register the GitHub blocked-by dependency (`issue` blocked by `--by`), idempotently.
With --note-file, also posts a `From #<issue>:` comment on the blocker.
""",
    "note": """\
Post a `From #<source>:` comment on another open issue from --body-file without editing its body.
Refuses closed issues, pull requests, self-notes, and blank files.
""",
    "carry": """\
Print unread merges of earlier batch runs (no passing design review yet) as JSON (`token`, `merges`).
Reads run records from .git/retrosharp-batch-results/ and records each take in .git/retrosharp-carry.jsonl under a lock until settled by a batch result or TAKE_HOURS (72 h) elapse.
""",
    "start": """\
Start a detached job `<name> -- <command>` in a transient systemd scope under retrosharp.slice (capped at 3/4 RAM, no swap).
Writes logs to $TMP/jobs/<name>/log and exit code to $TMP/jobs/<name>/exit; each job name is single-use per issue.
""",
    "contain": HOOKS,
    "enter-check": HOOKS,
    "wait": """\
Wait for a started job to finish (polling every second, up to --seconds / 540 s, exiting 124 on timeout).
Prints the log tail and `<name> exited with <code>`; surfaces failing merge-gate tests early.
""",
    "submit": """\
Commit (-m) if given, check for merge conflicts with origin/master (exit 4), start checks-<v>, gate-<v> and mut-<v> (when mutations.json exists) in detached checkouts, and print the reviewer context and session id without polling.
Reuses unchanged running or passing jobs across versions (gate-<v> on the same HEAD); when HEAD and mutations.json are unchanged, prints the current version's job status.
""",
}

CLAIM_LABEL = "agent:claimed"
WORKTREES = Path(".claude/worktrees")
BRANCH_PREFIX = "agent/"
CLAIM_LOCK = Path("/tmp/retrosharp-claim.lock")
PUBLISH_LOCK = Path("/tmp/retrosharp-publish.lock")
SLUG = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
ISSUE_BRANCH = re.compile(r"agent/(\d+)-")
ISSUE_DIRECTORIES = Path("/tmp")
# The directory of this copy of issue.py: for the copy claim makes, the issue's directory, which holds its records.
COPY_DIRECTORY = Path(__file__).resolve().parent
# The files of the issue's directory, beside its issue.py, that hold the repository's owner/name and the path of the
# issue's worktree.
REPOSITORY_FILE = "repository"
WORKTREE_FILE = "worktree"
JOB_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
WAIT_SECONDS = 540
POLL_SECONDS = 1
LOG_TAIL_LINES = 40
# The systemd slice every job and session runs in, whose memory start and contain cap at this share of the machine's,
# leaving the rest to the desktop.
JOBS_SLICE = "retrosharp.slice"
# Where the kernel shows the processes.
PROC = Path("/proc")
JOBS_MEMORY_SHARE = 3 / 4
# How long adopt waits for systemd to move a process into its new scope.
ADOPT_SECONDS = 5
ROADMAP_LABEL = "roadmap"
ROADMAP_CLAIMS = 2
PRIORITY_LABELS = ("priority:high", "priority:medium", "priority:low")
LATER_LABEL = "later"
BUG_LABEL = "bug"
# Work on the agents' environment, which backlog picks skip unless it is a bug (carried via --roadmap or --issues instead).
FLOW_LABEL = "layer:workflow"
# How many of its candidates pick prints, which bounds what the pick's agent reads and returns.
PICK_SHOWN = 5
# pick's room for one more lane: more than this many GB available.
ROOM_MEMORY_GB = 4
STATE_MARKER = "<!-- roadmap-state -->"
DESIGN_MARKER = "<!-- design -->"
# The first lines of claim's comment and of the comment of a release that keeps work: the last of them says whether the
# issue's work is a claim or work kept for the next claim (released_work).
CLAIM_MARKER = "<!-- claim -->"
RELEASE_MARKER = "<!-- release -->"
# The state comment's size limit in bytes, under 1k tokens, which every session and reviewer of the roadmap reads.
STATE_CAP = 3000
# What read prints at most, in bytes, when the thread is longer: never fewer than its characters, so a call of its
# own stays under the 30,000 characters past which Claude Code saves a command's output to a file.
READ_CAP = 25_000
GITHUB_ATTEMPTS = 5
GITHUB_PAUSE_SECONDS = 20
GATE_ROUNDS = 3
# In the issue's directory: submit's record of the versions and reviewer session id.
SUBMIT_RECORD = "submit.json"
# In the issue's directory: the tree and master of the last gate that passed, the commit, tree and master of the last
# gate that failed when none passed since, with what each of its failing tests did on that master, and the results of
# the gate's runs.
GATE_RECORD = "gate-passed.json"
GATE_FAILED = "gate-failed.json"
GATE_RESULTS = "gate-results"
# The results of the last gate that failed, kept until another fails: every gate of the issue writes GATE_RESULTS anew.
GATE_FAILED_RESULTS = "gate-failed-results"
GATE_LOCK = "gate.lock"
# In the issue's directory: the record of the issue's gate that runs (running_gate), whose modification time is its
# start, what wait told of its failed tests (tell_gate_failures), and the lock of a version's gate (gate).
GATE_STARTED = "gate-started.json"
GATE_TOLD = "gate-told.json"
# A failed test in a test project's test.log, as dotnet test's console logger writes it when the test ends, and how many
# lines of the log, from it, tell its failure.
FAILED_TEST = re.compile(r"  Failed (?P<test>.+) \[[^\]]*\]")
FAILURE_LINES = 12
# In the issue's directory: the output and results of the run of a failed gate's tests on its master.
MASTER_RUN = "gate-master.txt"
MASTER_RESULTS = "gate-master-results"
# What a failing test of a gate did on its master.
FAILS_ON_MASTER = "fails on master too"
PASSES_ON_MASTER = "passes on master"
NOT_RUN_ON_MASTER = "did not run on master"
# suite.py's outcome of a run, as data, under its results directory, and the name of its Python tests of tools/ in it.
SUITE_SUMMARY = "summary.json"
PYTHON_TESTS = "Python tests of tools/"
# The exit code of a command refused since merging origin/master conflicts (merge_with_master): submit's, gate's and publish's.
MERGE_CONFLICTS = 4
# In the issue's directory: the reports of the last checks run, its lock, and the mutation spec of a version's mut run.
CHECKS_RESULTS = "checks"
CHECKS_LOCK = "checks.lock"
MUTATIONS_SPEC = "mutations.json"
# In a mutate run's directory (the issue's by default): its report, its lock, and the directory of its logs.
MUTATE_REPORT = "mutate.txt"
MUTATE_LOCK = "mutate.lock"
MUTATE_LOGS = "mutate"
# In the issue's directory: the same three of an author's trial of named mutations, which submit and publish never read.
MUTATE_TRY_REPORT = "mutate-try.txt"
MUTATE_TRY_LOCK = "mutate-try.lock"
MUTATE_TRY_LOGS = "mutate-try"
# In the directory of mutate.py's logs (its --out): what the run leaves to settle, how many of each label, once it
# judged every mutation.
MUTATE_OWED = "owed.json"
# The exit code of a tool of checks that found nothing to check, which its report says why: probe.py's (its NO_PROGRAM)
# when the paths it is given hold no program, tools/roms/diff_roms.py's when the change touches no file a ROM is built
# from.
NOTHING_TO_CHECK = 3
# publish tries a merge GitHub has not done yet this many times, this far apart (about 15 min), while the pull request's
# state lets it merge; these merge states mean it cannot.
MERGE_TRIES = 30
MERGE_PAUSE_SECONDS = 30
CLOSE_PAUSE_SECONDS = 3
MERGE_BLOCKED = ("BEHIND", "BLOCKED", "DIRTY", "DRAFT")
# carry's ledger of takes and batch run records, in the main checkout's git directory, and how long a take whose run
# wrote no record holds its merges: the longest batch run recorded took 31 h.
CARRY_LEDGER = "retrosharp-carry.jsonl"
BATCH_RESULTS = "retrosharp-batch-results"
TAKE_HOURS = 72
# The environment variable by which run-job gives the processes of a job its directory (used by running_gate so wait
# surfaces failing merge-gate tests early).
JOB_VARIABLE = "RETROSHARP_JOB"
# Files in a git directory that mark an operation in progress.
OPERATION_MARKERS = ("MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer")


class Refused(Exception):
    """A precondition does not hold; the message tells the agent what to do."""

    def __init__(self, message: str, code: int = 2) -> None:
        super().__init__(message)
        self.code = code


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(prog="issue.py", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)

    def command(name: str, **options) -> argparse.ArgumentParser:
        """Adds a command, whose --help prints its account."""
        return commands.add_parser(name, description=ACCOUNTS[name], formatter_class=argparse.RawDescriptionHelpFormatter, **options)

    claim_parser = command("claim", help="claim an issue and create its worktree")
    claim_parser.add_argument("issue", type=int)
    claim_parser.add_argument("slug", help="a few lowercase words joined by hyphens, e.g. bank-crossing")
    command("checks", help="run the committed version's ROM diff and probes, each in a checkout of its own")
    command("gate", help="run the merge gate on the committed version merged with origin/master, in a checkout of its own")
    mutate_parser = command("mutate", help="run tools/test/mutate.py on a spec, whose mutants never reach the worktree")
    mutate_parser.add_argument("spec", type=Path, help="the mutations, as tools/test/mutate.py takes them")
    mutate_parser.add_argument("--only", action="append", default=[], metavar="NAME",
                               help="try this entry on the worktree as it stands, beside the version's run; repeatable")
    publish_parser = command("publish", help="gate, push, open and squash-merge the current branch")
    publish_parser.add_argument("--title", required=True, help="pull request title, in English")
    publish_parser.add_argument("--body-file", required=True, type=Path, help="pull request body")
    publish_parser.add_argument("--ack-feedback", action="store_true", help="acknowledge the feedback the previous publish showed")
    publish_parser.add_argument("--meets", nargs=2, action="append", default=[], metavar=("ISSUE", "NOTE"),
                                help="also close this open issue the branch's issue blocks, whose acceptance the change's tests "
                                     "hold, and leave on it the file NOTE, which says which tests; repeatable")
    cleanup_parser = command("cleanup", help="remove a merged issue's worktree and branches")
    cleanup_parser.add_argument("target", help="issue number or agent/ branch name")
    cleanup_parser.add_argument("--release", action="store_true", help="you hold the issue and let it go unmerged: also remove work that origin/master already holds, keep other work and release the claim")
    cleanup_parser.add_argument("--met", type=Path, metavar="COMMENT", help="with --release: master already meets the issue, so first "
                                "close it as completed with this file, the evidence, as its comment")
    command("lines", help="print the production lines this worktree adds and removes against master")
    roadmap_parser = command("roadmap-add", help="make an issue a sub-issue of a roadmap and move it right after another of its sub-issues")
    roadmap_parser.add_argument("roadmap", type=int)
    roadmap_parser.add_argument("issue", type=int)
    roadmap_parser.add_argument("--after", required=True, type=int, help="the roadmap's sub-issue the issue follows")
    state_parser = command("roadmap-state", help="print a roadmap's state comment with the comments updated since, or write it under a size cap")
    state_parser.add_argument("roadmap", type=int)
    state_parser.add_argument("--body-file", type=Path, help="write this file as the state comment")
    read_parser = command("read", help="print an issue's header, body and comments, under READ_CAP bytes")
    read_parser.add_argument("issue", type=int)
    read_parser.add_argument("--comments", type=int, nargs="+", metavar="K", help="print only these comments whole, numbered as read prints them")
    design_parser = command("design", help="write the issue's design comment: add it on the first call, replace its body on later ones")
    design_parser.add_argument("issue", type=int)
    design_parser.add_argument("--body-file", required=True, type=Path, help="the design")
    block_parser = command("block", help="record that an issue is blocked by another")
    block_parser.add_argument("issue", type=int)
    block_parser.add_argument("--by", required=True, type=int, dest="blocker", help="the issue that blocks it")
    block_parser.add_argument("--note-file", type=Path, help="also leave this file on the blocker, as note does")
    note_parser = command("note", help="leave a finding on another open issue as one comment from this issue")
    note_parser.add_argument("issue", type=int, help="the open issue the finding belongs to")
    note_parser.add_argument("--from", required=True, type=int, dest="source", help="the issue whose session found it")
    note_parser.add_argument("--body-file", required=True, type=Path, help="the finding")
    pick_parser = command("pick", help="print what a batch pick chooses from: a scope's free issues in order, the busy worktrees' files and the machine's room")
    pick_scope = pick_parser.add_mutually_exclusive_group()
    pick_scope.add_argument("--roadmap", type=int, help="the free sub-issues of this roadmap, instead of the backlog")
    pick_scope.add_argument("--outside", type=int, metavar="ROADMAP", help="the backlog without this roadmap's sub-issues")
    pick_scope.add_argument("--issues", type=int, nargs="+", metavar="N", help="these issues only, flow work included")
    pick_parser.add_argument("--exclude", type=int, nargs="*", default=[], metavar="N", help="issues the run handled or set aside (left out of candidates)")
    pick_parser.add_argument("--running", type=int, nargs="*", default=[], metavar="N", help="issues this run's lanes are running now (left out of candidates, held and busy)")
    command("carry", help="print the merges of earlier batch runs that no design review read, and take them")
    start_parser = command("start", usage="%(prog)s name -- command ...", help="run a command detached, as a job of this worktree's issue that wait waits for")
    start_parser.add_argument("name", help="the job's name, used once per issue, e.g. publish")
    start_parser.add_argument("misplaced", nargs=argparse.REMAINDER, help=argparse.SUPPRESS)
    submit_parser = command("submit", help="commit (with -m), start checks, the merge gate and mutation runs for HEAD, and print the reviewer context")
    submit_parser.add_argument("-m", "--message", help="commit the whole tree with this message first; without it, submit HEAD")
    wait_parser = command("wait", help="wait for a job of this worktree's issue to end")
    wait_parser.add_argument("name", help="the job's name")
    wait_parser.add_argument("--seconds", type=float, default=WAIT_SECONDS, help="how long to wait before exiting 124")
    command("contain", help="SessionStart's hook: move the session into a scope of its own in the memory-capped slice")
    command("enter-check", help="EnterWorktree's PreToolUse hook: stop a call to enter the worktree the shell is in, saying how to get in")
    # start's command follows the first -- (argparse would drop it; argv[0] is the command, as no top-level option takes a value); words before it land in misplaced, which start refuses.
    # start's job wrapper: run-job <exit file> <slice> <cap> -- <command>.
    if argv[:1] == ["run-job"] and argv[4:5] == ["--"]:
        return run_job(Path(argv[1]), argv[2], int(argv[3]), argv[5:])
    separator = argv.index("--") if argv[:1] == ["start"] and "--" in argv else len(argv)
    args = parser.parse_args(argv[:separator])
    if args.command == "publish" and not all(number.isdigit() for number, _ in args.meets):
        publish_parser.error("--meets takes an issue's number and the file with its note")
    commands: dict[str, Callable[[], int]] = {
        "start": lambda: start(working_directory(), args.name, [] if args.misplaced else argv[separator + 1:]),
        "wait": lambda: wait(working_directory(), args.name, args.seconds),
        "submit": lambda: submit(working_directory(), args.message),
        "contain": contain,
        "enter-check": lambda: enter_check(hook_input()),
        "carry": lambda: carry(main_checkout(working_directory())),
        "pick": lambda: pick(main_checkout(working_directory()), args.roadmap, args.outside, args.issues, args.exclude, args.running),
        "claim": lambda: claim(main_checkout(working_directory()), args.issue, args.slug),
        "checks": lambda: checks(working_directory()),
        "gate": lambda: gate(working_directory()),
        "mutate": lambda: mutate(working_directory(), args.spec, args.only),
        "publish": lambda: publish(working_directory(), args.title, args.body_file, [(int(number), Path(note)) for number, note in args.meets],
                                   ack_feedback=args.ack_feedback),
        "lines": lambda: print(production_lines(worktree_root(working_directory()))) or 0,
        "roadmap-add": lambda: roadmap_add(working_directory(), args.roadmap, args.issue, args.after),
        "roadmap-state": lambda: roadmap_state(working_directory(), args.roadmap, args.body_file),
        "read": lambda: read(working_directory(), args.issue, args.comments),
        "design": lambda: design(working_directory(), args.issue, args.body_file),
        "block": lambda: block(working_directory(), args.issue, args.blocker, args.note_file),
        "note": lambda: note(working_directory(), args.issue, args.source, args.body_file),
        "cleanup": lambda: cleanup(main_checkout(working_directory()), args.target, args.release, args.met)}
    try:
        return commands[args.command]()
    except Refused as refusal:
        print(refusal, file=sys.stderr)
        return refusal.code
    except subprocess.CalledProcessError as error:
        print(f"`{' '.join(error.cmd)}` failed: {(error.stderr or '').strip()}", file=sys.stderr)
        return 1


def hook_input() -> dict:
    """The JSON object a Claude Code hook reads on its standard input; empty when there is none."""
    with contextlib.suppress(ValueError):
        value = json.loads(sys.stdin.read() or "{}")
        return value if isinstance(value, dict) else {}
    return {}


@contextlib.contextmanager
def locked(path: Path, waiting: str):
    """Holds the lock at path, printing `waiting` when it has to wait for the run that holds it."""
    with open(path, "a+") as lock:
        if not took(lock):
            print(waiting, flush=True)
            fcntl.flock(lock, fcntl.LOCK_EX)
        yield


# claim


def claim(root: Path, issue: int, slug: str) -> int:
    if not SLUG.fullmatch(slug):
        raise Refused(f"The slug {slug!r} must be lowercase words joined by hyphens, e.g. bank-crossing.")
    # Inside the lock no other session claims, so the checks hold and a rollback only undoes this claim.
    with locked(CLAIM_LOCK, "Another claim runs on this machine; waiting for it to end."):
        claim_locked(root, issue, slug)
    return 0


def claim_locked(root: Path, issue: int, slug: str) -> None:
    name = f"{issue}-{slug}"
    branch = BRANCH_PREFIX + name
    worktree = root / WORKTREES / name
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))

    details = json.loads(gh(root, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    if details["state"] != "open":
        raise Refused(f"#{issue} is {details['state']}.")
    if CLAIM_LABEL in label_names(details):
        raise Refused(f"#{issue} is labelled {CLAIM_LABEL}: another session is on it.", 3)
    machine = list(machine_work(root).values())
    work = [entry for entry in machine if entry.issue == issue]
    kept = released_work(root, issue, work)
    if work and kept is None:
        taken = [name for entry in work for name in (*([str(entry.worktree)] if entry.worktree else []), *entry.refs)]
        raise Refused(f"#{issue} already has work on this machine or on origin: {', '.join(taken)}.", 3)
    if kept is not None:
        # The claim takes up the kept work under its branch's name, whatever the slug.
        branch = kept.branch
        worktree = kept.worktree or root / WORKTREES / branch.removeprefix(BRANCH_PREFIX)
    parent = parent_issue(root, details)
    if ROADMAP_LABEL in label_names(parent):
        claimed = [entry for entry in roadmap_claims(listed(root, f"{parent['url']}/sub_issues")) if entry["number"] != issue]
        if len(claimed) >= ROADMAP_CLAIMS:
            names = ", ".join(f"#{entry['number']}" for entry in claimed)
            raise Refused(f"Roadmap #{parent['number']} already has {len(claimed)} claimed sub-issues ({names}), and takes at most "
                          f"{ROADMAP_CLAIMS} at once; pick another issue or wait for one to end.", 3)

    directory = make_issue_directory(root, branch, worktree)
    gh(root, "issue", "edit", str(issue), "--add-label", CLAIM_LABEL)
    try:
        if kept is None:
            git(root, "worktree", "add", "--quiet", "--no-track", "-b", branch, str(worktree), "origin/master")
        elif kept.worktree is None:
            # Without a local branch, only origin holds the kept work.
            git(root, "worktree", "add", "--quiet", *((str(worktree), branch) if branch in kept.refs
                                                     else ("--no-track", "-b", branch, str(worktree), f"origin/{branch}")))
    except subprocess.CalledProcessError:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        raise
    taking_up = ", taking up the work kept at its release" if kept is not None else ""
    gh(root, "issue", "comment", str(issue), "--body",
       f"{CLAIM_MARKER}\nClaimed: branch `{branch}`, worktree `{in_checkout(root, worktree)}`{taking_up}.")
    print(f"Claimed #{issue}: {details['title']}")
    print(f"Worktree: {worktree}")
    print(f"Branch:   {branch}")
    print(f"Directory: {directory} (holds origin/master's issue.py; cleanup removes it)")
    if kept is not None:
        print(take_up(worktree, branch))


def released_work(root: Path, issue: int, work: Sequence[Work]) -> Work | None:
    """The work that a released claim of an issue without agent:claimed (which claim and pick check first) kept, which
    claim takes up and pick offers: its one agent branch, with no session in its worktree, when the last of the issue's
    claim and release comments is a release. None when the issue has no work or its work is still a claim, another
    session's."""
    if len(work) != 1 or work[0].session:
        return None
    history = [comment["body"] for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
               if is_marked(comment["body"], CLAIM_MARKER) or is_marked(comment["body"], RELEASE_MARKER)]
    return work[0] if history and is_marked(history[-1], RELEASE_MARKER) else None


def take_up(worktree: Path, branch: str) -> str:
    """What claim says of the kept work it takes up: its commits since origin/master, which claim has just fetched, and
    the merge of origin/master into it, done when it merges cleanly into a clean worktree, else what to do."""
    commits = git(worktree, "log", "--oneline", "origin/master..HEAD")
    said = [f"Took up the work kept on {branch}: " + (f"its commits since origin/master are\n{textwrap.indent(commits, '  ')}"
                                                     if commits else "it has no commit since origin/master.")]
    if git(worktree, "status", "--porcelain"):
        said.append("Its worktree has uncommitted changes, so origin/master was not merged: commit them first, then merge "
                    "origin/master and commit the merge with submit -m.")
        return "\n".join(said)
    try:
        tree, _ = merge_with_master(worktree, git(worktree, "rev-parse", "HEAD"), "submit")
    except Refused as refusal:
        if refusal.code != MERGE_CONFLICTS:
            raise
        said.append(str(refusal))
        return "\n".join(said)
    if tree is None:
        said.append("It already contains origin/master.")
    else:
        git(worktree, "merge", "--quiet", "--no-edit", "origin/master")
        said.append("Merged origin/master into it.")
    return "\n".join(said)


def make_issue_directory(root: Path, branch: str, worktree: Path) -> Path:
    """Makes the issue's directory afresh with a copy of the fetched origin/master's issue.py, the repository gh
    resolves in the main checkout, which that copy's gh calls address from any directory, and the issue's worktree,
    where that copy runs git from a directory that is no checkout (working_directory), and returns it.

    The claim's checks have found no worktree or branch of the issue, or only work a released claim kept, so what a
    directory of this name holds is left from abandoned or released work, whose records were another session's (an old
    submit.json would confuse publish). The copy that runs the claim may be one of those files;
    Python has already read it.
    """
    directory = issue_directory(branch)
    if directory.exists():
        shutil.rmtree(directory)
    directory.mkdir(parents=True)
    # git() and gh() strip the output's final newline.
    (directory / "issue.py").write_text(git(root, "show", "origin/master:tools/agent/issue.py") + "\n")
    (directory / REPOSITORY_FILE).write_text(gh(root, "repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner") + "\n")
    (directory / WORKTREE_FILE).write_text(f"{worktree}\n")
    return directory


def roadmap_claims(sub_issues: list[dict]) -> list[dict]:
    """The roadmap's open sub-issues labelled agent:claimed, which the cap of ROADMAP_CLAIMS counts, for claim and for pick."""
    return [entry for entry in sub_issues if entry["state"] == "open" and CLAIM_LABEL in label_names(entry)]


@dataclass
class Work:
    """What this machine and origin hold of one agent branch: its name, the issue its name gives (None when it names
    none), its refs (the local branch, origin's), its worktree and whether a session works in that worktree."""
    branch: str
    issue: int | None
    refs: list[str]
    worktree: Path | None = None
    session: bool = False


def machine_work(root: Path) -> dict[str, Work]:
    """The work on this machine and on origin, by agent branch: the one answer to which issues have a worktree or a
    branch and which a session works on, for claim, pick and cleanup. A session works in a worktree when the working
    directory of its process (session_processes) is the worktree or inside it."""
    work: dict[str, Work] = {}
    for ref in git(root, "branch", "--all", "--format=%(refname:short)").splitlines():
        branch = ref.removeprefix("origin/")
        if branch.startswith(BRANCH_PREFIX):
            work.setdefault(branch, Work(branch, issue_of(branch), [])).refs.append(ref)
    directories = session_processes().values()
    path = None
    for line in git(root, "worktree", "list", "--porcelain").splitlines():
        if line.startswith("worktree "):
            path = Path(line.removeprefix("worktree "))
        elif (entry := work.get(line.removeprefix("branch refs/heads/"))) is not None:
            entry.worktree = path
            entry.session = any(path == directory or path in directory.parents for directory in directories)
    return work


def session_processes() -> dict[int, Path]:
    """The process of each Claude Code session that runs on this machine, with its working directory: the one in the
    scope contain made for it. A scope's other processes are the session's children, or what an ended session left."""
    found = {}
    for entry in PROC.iterdir():
        # A process can end while it is read; one outside cgroup v2's hierarchy has no such line.
        with contextlib.suppress(OSError, IndexError):
            if entry.name.isdigit() and own_scope(int(entry.name)):
                found[int(entry.name)] = Path(os.readlink(entry / "cwd"))
    return found


# publish


def publish(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]] = (), *, ack_feedback: bool = False) -> int:
    with locked(PUBLISH_LOCK, "Another publish runs on this machine; waiting for it to end."):
        return publish_locked(worktree, title, body_file, meets, ack_feedback=ack_feedback)


def publish_locked(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]] = (), *, ack_feedback: bool = False) -> int:
    root, branch = committed_branch(worktree, "Publish")
    if refusal := unsettled_version(root, branch):
        raise Refused(refusal)
    issue = issue_of(branch)
    body = body_file.read_text(encoding="utf-8")

    merged = merged_pull_request(root, branch, git(root, "rev-parse", "HEAD"))
    notes = met_notes(root, issue, meets, merged is not None)
    if merged is not None:
        print(f"#{merged} already merged this branch; finishing the issue.")
        return finish(root, issue, branch, merged, notes)

    for closed in (*reversed(notes), issue):
        body = with_closing_reference(body, closed)
    tested = gate_until_current(root, branch)
    check_feedback(root, branch, publishing=tested is not None, acknowledge=ack_feedback)
    if tested is None:
        return 1
    with_retries(lambda: git(root, "push", "--quiet", "-u", "origin", "HEAD"))
    body = f"{body.rstrip()}\n\n{production_lines(root)}"
    number = open_pull_request(root, branch, title, body)
    merge_pull_request(root, number, tested)
    return finish(root, issue, branch, number, notes)


def met_notes(root: Path, issue: int | None, meets: Sequence[tuple[int, Path]], merged: bool) -> dict[int, str]:
    """The note to leave on each issue --meets names, in that order. It refuses one that GitHub does not list as blocked by
    the branch's issue, that another session holds, whose note file is blank or, before the merge, that is closed: the
    merge closes the issues its pull request names, so a run on a merged branch takes them closed."""
    if not meets:
        return {}
    if issue is None:
        raise Refused("--meets names issues that the branch's issue blocks, and this branch names no issue.")
    blocked = {entry["number"]: entry for entry in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")}
    notes = {}
    for number, note_file in meets:
        entry = blocked.get(number)
        if entry is None:
            raise Refused(f"#{issue} does not block #{number}: --meets closes only an issue GitHub lists as blocked by #{issue} "
                          f"(`issue.py block {number} --by {issue}` records it). Close another issue by hand, with its evidence.")
        if CLAIM_LABEL in label_names(entry):
            raise Refused(f"Another session holds #{number} ({CLAIM_LABEL}): leave it out of --meets and tell it what this change "
                          f"holds with `issue.py note {number} --from {issue} --body-file <file>`.")
        if entry["state"] != "open" and not merged:
            raise Refused(f"#{number} is closed already: leave it out of --meets.")
        notes[number] = note_from(issue, number, note_file)
    return notes


def committed_branch(worktree: Path, action: str) -> tuple[Path, str]:
    """The worktree's root and agent branch, refused when it is not on one or has uncommitted changes."""
    root = worktree_root(worktree)
    branch = git(root, "branch", "--show-current")
    if not branch.startswith(BRANCH_PREFIX):
        raise Refused(f"{action} from an agent branch (agent/<issue>-<slug>); this is {branch or 'a detached HEAD'}.")
    if changes := git(root, "status", "--porcelain"):
        # A porcelain line is its two status letters, a space and the path; the git helper strips the first line's leading
        # space.
        paths = "".join(f"\n  {line.split(maxsplit=1)[1]}" for line in changes.splitlines())
        raise Refused(f"The worktree has uncommitted changes, which {action.lower()} would not see, since it runs on HEAD:{paths}\n"
                      "Commit them with submit -m, or set them aside, first.")
    return root, branch


def checks(worktree: Path) -> int:
    """Runs the version's ROM diff and probes on HEAD, each in a checkout of its own and both at once, and writes each
    one's whole output to the issue's directory, checks/<tool>.txt."""
    root, branch = committed_branch(worktree, "Checks")
    head = git(root, "rev-parse", "HEAD")
    directory = issue_directory(branch)
    directory.mkdir(parents=True, exist_ok=True)
    results = directory / CHECKS_RESULTS
    with interruptible(), sole(directory, CHECKS_LOCK, "checks"):
        shutil.rmtree(results, ignore_errors=True)
        results.mkdir()
        tools = [Tool("roms", lambda checkout: [sys.executable, str(checkout / "tools/roms/diff_roms.py")], results / "roms.txt"),
                 Tool("probe", lambda checkout: [sys.executable, str(checkout / "tools/agent/probe.py"), "--base", str(directory),
                                                 "--out", str(results / "probe")], results / "probe.txt")]
        print(f"Running {', '.join(tool.name for tool in tools)} on HEAD, each in a checkout of its own.", flush=True)
        codes = run_in_checkouts(root, head, tools)
    failed = False
    for tool, code in zip(tools, codes):
        if code == NOTHING_TO_CHECK:
            print(f"{tool.name}: nothing to check; {tool.report} says why.")
            continue
        print(f"{tool.name}: exit {code}; its output is {tool.report}.")
        failed = failed or code != 0
    return 1 if failed else 0


def gate(worktree: Path) -> int:
    """The version's merge gate, submit's gate-<v>: run_gate on the code publish tests, so publish need not run it again
    on the same code and master. A later run stops an earlier one of the issue, whose results it would write over."""
    root, branch = committed_branch(worktree, "Gate")
    directory = issue_directory(branch)
    directory.mkdir(parents=True, exist_ok=True)
    with interruptible(), sole(directory, GATE_LOCK, "merge gate"):
        tested, master = commit_to_test(root, git(root, "rev-parse", "HEAD"), "submit")
        result = run_gate(root, branch, tested, master)
        check_feedback(root, branch)
        return result


def mutate(worktree: Path, spec: Path, only: list[str]) -> int:
    """Runs tools/test/mutate.py on the spec's entries and returns its exit code. On the whole spec it is the version's
    run: on HEAD in a checkout of its own, so the worktree stays free to edit and commit, with its report in mutate.txt
    and its logs in mutate/ in the issue's directory; an earlier one is stopped, and its logs go; it refuses uncommitted
    changes, which it would not see. On the entries `only` names it is the author's trial: on the worktree as it stands,
    which mutate.py never writes (it applies each mutant in a checkout of its own with the worktree's changes), with its
    report in mutate-try.txt and its logs in mutate-try/; it stops an earlier trial, never the version's run."""
    if only:
        root = worktree_root(worktree)
        out = worktree_issue_directory(root, "Run mutate").resolve()
        report, logs, lock, what = MUTATE_TRY_REPORT, MUTATE_TRY_LOGS, MUTATE_TRY_LOCK, "mutate trial"
        starting = "Trying the named mutations on the worktree as it stands, each in a checkout of its own."
        run = lambda tools: run_tools(tools, [root])
    else:
        root, branch = committed_branch(worktree, "Run mutate")
        out = issue_directory(branch).resolve()
        report, logs, lock, what = MUTATE_REPORT, MUTATE_LOGS, MUTATE_LOCK, "mutate"
        starting = "Running mutate.py on HEAD in a checkout of its own."
        head = git(root, "rev-parse", "HEAD")
        run = lambda tools: run_in_checkouts(root, head, tools)
    if not spec.is_file():
        raise Refused(f"There is no spec at {spec}.")
    out.mkdir(parents=True, exist_ok=True)
    tool = mutation_run(spec.resolve(), only, out / report, out / logs)
    with interruptible(), sole(out, lock, what):
        shutil.rmtree(out / logs, ignore_errors=True)
        print(starting, flush=True)
        [code] = run([tool])
    print(f"{tool.name}: exit {code}; its output is {tool.report}.")
    return code


def file_digest(path: Path) -> str | None:
    """The hash of the file's bytes, None when there is no file."""
    return hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else None


def mutation_run(spec: Path, only: list[str], report: Path, logs: Path) -> Tool:
    """mutate.py on the spec, in the checkout it is given, with its report at `report` and its logs in `logs`."""
    selected = [word for name in only for word in ("--only", name)]
    return Tool("mutate", lambda checkout: [sys.executable, str(checkout / "tools/test/mutate.py"), str(spec), *selected, "--out", str(logs)],
                report)


def commit_to_test(root: Path, head: str, command: str) -> tuple[str, str]:
    """The commit the gate tests and publish merges, with the origin/master commit it contains: head when it already
    contains master, otherwise the merge of the two, made without touching the worktree. `command` is what to run again
    once a conflict with master is merged (merge_with_master)."""
    tree, master = merge_with_master(root, head, command)
    if git(root, "rev-list", "--count", f"origin/master..{head}") == "0":
        raise Refused("The branch has no commits on top of origin/master.")
    if tree is None:
        return head, master
    return git(root, "commit-tree", tree, "-p", head, "-p", master, "-m", "Merge origin/master"), master


def merge_with_master(root: Path, head: str, command: str) -> tuple[str | None, str]:
    """Fetches origin/master and returns the tree of its merge with head, None when head already contains it, and its
    commit. A merge that conflicts is refused with MERGE_CONFLICTS, the paths and what to do: merge master by hand and
    run `command` again, which for submit is the commit of the merge with submit -m."""
    with_retries(lambda: git(root, "fetch", "--quiet", "origin", "master"))
    master = git(root, "rev-parse", "origin/master")
    if is_ancestor(root, master, head):
        return None, master
    merge = subprocess.run(["git", "-c", "core.quotePath=false", "merge-tree", "--write-tree", "--name-only", "--no-messages",
                            master, head], cwd=root, capture_output=True, text=True)
    if merge.returncode == 1:
        paths = "".join(f"\n  {path}" for path in merge.stdout.splitlines()[1:])
        then = "merge origin/master and commit the merge with submit -m" if command == "submit" else \
            f"merge origin/master by hand, commit, and run {command} again"
        raise Refused(f"Merging origin/master conflicts in:{paths}\nBefore anything else, {then}.", MERGE_CONFLICTS)
    if merge.returncode != 0:
        raise Refused(f"Merging origin/master failed (exit {merge.returncode}).\n{merge.stdout}{merge.stderr}".rstrip())
    return merge.stdout.split()[0], master


def run_gate(root: Path, branch: str, tested: str, master: str) -> int:
    """The merge gate's exit code on `tested` (suite.py's: 0 passed), or 0 when it already passed on its tree with the
    same master, or on a tree, with any master, from which the paths changed reach no test (gate_reach), unless a gate
    failed on its tree since: that pass covers it, and is recorded for it. After a pass on another tree, with any
    master, it runs only what both the paths changed since that
    tree and those changed since master can change: every project it leaves out sees the inputs it passed with, or
    master's. A failure runs its failing tests alone on that master (on_master) and records the commit it tested, for
    submit, until a gate passes, with its tree, its master and what each failing test did there; on that tree and master,
    when every one fails on master too, no gate runs again and it returns 1. It keeps a copy of its results,
    which the next gate of the issue would write over while the round of its fix reads them: the copy stays, past that
    gate's pass, until another failure replaces it. It runs to its end in a temporary detached checkout, so the
    worktree stays free, and leaves its results in the issue's directory."""
    directory = issue_directory(branch)
    gate_record = directory / GATE_RECORD
    key = {"tree": git(root, "rev-parse", f"{tested}^{{tree}}"), "master": master}
    directory.mkdir(parents=True, exist_ok=True)
    passed = recorded(gate_record)
    if passed == key:
        print("The merge gate already passed on this code with this master; it does not run again.", flush=True)
        return 0
    failure = recorded(directory / GATE_FAILED)
    # A failure on this very tree, since that pass, is no code the pass covers.
    if passed and (failure or {}).get("tree") != key["tree"] and covers(gate_reach(root, passed["tree"], tested)):
        print(f"The merge gate passed on the tree {passed['tree']}, and what changed since reaches no test (suite.py reach): its pass "
              "covers this code; it does not run again.", flush=True)
        return gate_passed(directory, key)
    if failure and {"tree": failure.get("tree"), "master": failure.get("master")} == key and master_bug(failure):
        print(f"The merge gate already failed on this code with this master, only on tests that fail on master too; it does not "
              f"run again. {on_master_line(failure)}", file=sys.stderr)
        return 1
    since = ["--since", passed["tree"]] if passed else []
    print(f"Running the merge gate: suite.py focus --gate on the final code{', since the tree that last passed' if since else ''}, "
          "in a checkout of its own.", flush=True)
    suite = Tool("gate", lambda checkout: [sys.executable, str(checkout / "tools/test/suite.py"), "focus", "--gate", *since,
                                           "--out", str(directory / GATE_RESULTS)])
    with interruptible(), running_gate(directory):
        [code] = run_in_checkouts(root, tested, [suite])
    if code != 0:
        kept = directory / GATE_FAILED_RESULTS
        shutil.rmtree(kept, ignore_errors=True)
        # A gate that could not start left no results.
        if (directory / GATE_RESULTS).is_dir():
            shutil.copytree(directory / GATE_RESULTS, kept)
        failure = {**key, "commit": tested, "on_master": on_master(root, directory, master, failing_tests(kept))}
        record(directory / GATE_FAILED, failure)
        print(f"The merge gate failed (exit {code}); its results are in {kept}. {on_master_line(failure)}".rstrip(), file=sys.stderr)
        return code
    return gate_passed(directory, key)


def gate_passed(directory: Path, key: dict) -> int:
    """Records a pass of the merge gate on the tree and master of `key`, which ends the record of a failure; returns 0."""
    record(directory / GATE_RECORD, key)
    (directory / GATE_FAILED).unlink(missing_ok=True)
    return 0


def gate_reach(root: Path, old: str, new: str) -> dict | None:
    """What the merge gate can run for what changed between two commits or trees, by the selection rules of the
    worktree's suite.py (`suite.py reach`): its test projects and its Python test modules. None when suite.py cannot
    say (an older checkout's has no reach), which callers take as no answer: no pass covers. It reads the worktree as it
    stands, its project files and selection tables, which publish refuses to run with uncommitted."""
    run = subprocess.run([sys.executable, str(root / "tools/test/suite.py"), "reach", old, new], cwd=root, capture_output=True, text=True)
    try:
        return json.loads(run.stdout) if run.returncode == 0 else None
    except ValueError:
        return None


def covers(reach: dict | None) -> bool:
    """Whether a gate's pass on the older side of `reach` (gate_reach) covers the newer: what changed between them reaches
    no test, so a gate since that pass would run nothing."""
    return reach is not None and not reach["projects"] and not reach["python"]


@contextlib.contextmanager
def running_gate(directory: Path):
    """Records, for the block, the gate that runs in the issue's directory: this process, the job it runs in, if any,
    and, as the record's modification time, when it started; the record goes when the block ends. tell_gate_failures
    reads it."""
    job = os.environ.get(JOB_VARIABLE)
    path = directory / GATE_STARTED
    record(path, {"pid": os.getpid(), "job": Path(job).name if job else "the merge gate"})
    try:
        yield
    finally:
        path.unlink(missing_ok=True)


def gate_that_runs(directory: Path) -> tuple[int, dict] | None:
    """When it started, in nanoseconds, and the record of the issue's gate that runs (running_gate); None when none
    runs. A record whose process no longer runs (a kill) or started over a second after it (its process id reused) is
    none."""
    path = directory / GATE_STARTED
    try:
        started, gate = path.stat().st_mtime_ns, recorded(path)
        process = process_start(gate["pid"])
    except (OSError, TypeError, AttributeError, KeyError):
        return None
    return None if process is None or process > started / 1e9 + 1 else (started, gate)


def gate_failures(directory: Path, started: int) -> list[tuple[str, list[str], Path]]:
    """Each test that failed in the gate that started then, from the test.log its .NET projects write as they run, as
    dotnet test writes it when the test ends: its name, its failure's first lines and its log, once each. Only a log
    written since the gate started is its own; a project it has not reached yet holds an earlier gate's."""
    found: dict[str, tuple[str, list[str], Path]] = {}
    for log in sorted((directory / GATE_RESULTS).glob("*/test.log")):
        with contextlib.suppress(FileNotFoundError):
            if log.stat().st_mtime_ns < started:
                continue
            lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
            for index, line in enumerate(lines):
                if (failed := FAILED_TEST.fullmatch(line)) and failed["test"] not in found:
                    following = lines[index + 1:index + FAILURE_LINES]
                    end = next((at for at, later in enumerate(following) if FAILED_TEST.fullmatch(later)), len(following))
                    found[failed["test"]] = (failed["test"], [line, *following[:end]], log)
    return list(found.values())


def tell_gate_failures(directory: Path, job: str) -> bool:
    """Prints each test that failed in the issue's gate that runs as the job `job` (gate_that_runs), and that
    no run told yet (gate_failures), and returns whether it told one: so a failure reaches the author when the test
    ends, not when its project, or the gate, does. A gate that ended told its own."""
    gate = gate_that_runs(directory)
    if gate is None or gate[1]["job"] != job:
        return False
    started, last = gate
    told = recorded(directory / GATE_TOLD) or {}
    said = told.get("tests", []) if told.get("started") == started else []
    new = [failure for failure in gate_failures(directory, started) if failure[0] not in said]
    for test, failure, log in new:
        print(f"{last['job']}: {test} failed; the gate still runs.")
        print("\n".join(failure))
        print(f"log: {log}", flush=True)
    if new:
        record(directory / GATE_TOLD, {"started": started, "tests": said + [test for test, _, _ in new]})
    return bool(new)


def failing_tests(results: Path) -> dict[str, list[str]]:
    """Each project of a suite.py run that did not pass, with its tests that failed, hung or crashed as its summary
    names them, or, when it names none (an empty project), the project as a whole and its status:
    none when the run wrote no summary or its build failed."""
    failing = {}
    for project in (recorded(results / SUITE_SUMMARY) or {}).get("projects", []):
        if project["status"] not in ("passed", "no tests"):
            names = [failure["name"] for failure in project["failures"]] + project["unfinished"]
            failing[project["project"]] = list(dict.fromkeys(names)) or [f"{project['project']} as a whole ({project['status']})"]
    return failing


def rerun_project(project: str, test: str) -> str | None:
    """What suite.py --project takes to run the failing test alone, None when nothing can: a name that is no test's (a
    Python position between tests, "after <test>"; a project and its status), or a Python failure outside a package of
    tools/ (unittest's for a module that does not import)."""
    if " " in test_filter(test):
        return None
    if project != PYTHON_TESTS:
        return project
    package = re.match(r"tools\.(\w+)\.", test)
    return package and f"tools/{package.group(1)}"


def test_filter(name: str) -> str:
    """The test's name as suite.py's --filter selects it, for a .NET project (a bare value is FullyQualifiedName~value)
    and for the Python tests (a substring of the test's id) alike: before its arguments, a theory's or a subtest's."""
    return name.split("(", 1)[0].strip()


def on_master(root: Path, directory: Path, master: str, failing: dict[str, list[str]]) -> dict[str, str]:
    """What each of a failed gate's tests did on the master it merged with: it runs them alone there, with suite.py, in a
    checkout of its own, its output in MASTER_RUN and its results in MASTER_RESULTS. One that cannot run alone
    (rerun_project) did not run there."""
    reruns = {test: rerun for project, tests in failing.items() for test in tests if (rerun := rerun_project(project, test))}
    ran = {}
    if reruns:
        results = directory / MASTER_RESULTS
        shutil.rmtree(results, ignore_errors=True)
        print(f"Running the gate's failing tests on master {master}, in a checkout of its own; its output is {directory / MASTER_RUN}.",
              flush=True)
        names = dict.fromkeys(test_filter(test) for test in reruns)
        rerun = Tool("master", lambda checkout: [sys.executable, str(checkout / "tools/test/suite.py"), "focus",
                                                 *[word for project in dict.fromkeys(reruns.values()) for word in ("--project", project)],
                                                 "--filter", "|".join(names), "--out", str(results)], directory / MASTER_RUN)
        with interruptible():
            run_in_checkouts(root, master, [rerun])
        ran = {project["project"]: project for project in (recorded(results / SUITE_SUMMARY) or {}).get("projects", [])}
    return {test: verdict_on_master(ran.get(project) if test in reruns else None, test) for project, tests in failing.items() for test in tests}


def verdict_on_master(project: dict | None, test: str) -> str:
    """What a test did on master, given its project's result there (None: it did not run, or master's build failed)."""
    if project is None:
        return NOT_RUN_ON_MASTER
    if test in project["unfinished"] or any(failure["name"] == test for failure in project["failures"]):
        return FAILS_ON_MASTER
    return PASSES_ON_MASTER if project["status"] in ("passed", "failed") else NOT_RUN_ON_MASTER


def master_bug(failure: dict) -> bool:
    """Whether every failing test of a failed gate's record fails on master too."""
    verdicts = failure.get("on_master") or {}
    return bool(verdicts) and all(verdict == FAILS_ON_MASTER for verdict in verdicts.values())


def on_master_line(failure: dict) -> str:
    """What a failed gate's record says its failing tests did on master, empty when it ran none there."""
    verdicts = failure.get("on_master") or {}
    if not verdicts:
        return ""
    said = "; ".join(f"{test} {verdict}" for test, verdict in verdicts.items())
    again = " Every one fails on master too: no gate runs again on this code with this master." if master_bug(failure) else ""
    return f"Its failing tests on master: {said}.{again}"


@dataclass(frozen=True)
class Tool:
    """A command to run in a checkout (one of its own, or the worktree itself): its name, its command given the
    checkout, and the file its output goes to (None: the caller's output)."""
    name: str
    command: Callable[[Path], list[str]]
    report: Path | None = None


@contextlib.contextmanager
def detached_checkouts(root: Path, commit: str, names: list[str]) -> Iterator[dict[str, Path]]:
    """A temporary detached checkout of the commit for each name, so the worktree stays free and no two builds share a
    checkout; the checkouts go in every case."""
    with tempfile.TemporaryDirectory(prefix="retrosharp-checkouts-") as temporary, contextlib.ExitStack() as stack:
        checkouts = {}
        for name in names:
            checkouts[name] = Path(temporary) / name
            git(root, "worktree", "add", "--detach", str(checkouts[name]), commit)
            stack.callback(git, root, "worktree", "remove", "--force", str(checkouts[name]))
        yield checkouts


def run_in_checkouts(root: Path, commit: str, tools: list[Tool]) -> list[int]:
    """Runs each tool at once in a detached checkout of the commit of its own (detached_checkouts), as run_tools does,
    and returns their exit codes."""
    with detached_checkouts(root, commit, [tool.name for tool in tools]) as checkouts:
        return run_tools(tools, list(checkouts.values()))


def run_tools(tools: list[Tool], checkouts: list[Path]) -> list[int]:
    """Runs each tool at once in its checkout and returns their exit codes. On any exception, a stop included, it sends
    SIGTERM to each tool it started (each stops its own children) and waits for it."""
    with contextlib.ExitStack() as stack:
        processes: list[subprocess.Popen] = []
        try:
            for tool, checkout in zip(tools, checkouts):
                output = stack.enter_context(open(tool.report, "wb")) if tool.report else None
                processes.append(subprocess.Popen(tool.command(checkout), cwd=checkout, stdout=output, stderr=output and subprocess.STDOUT))
            return [process.wait() for process in processes]
        except BaseException:
            for process in processes:
                process.terminate()
            for process in processes:
                process.wait()
            raise


@contextlib.contextmanager
def sole(directory: Path, name: str, what: str):
    """Runs the block as the issue's only `what` (checks, the mutation run). The running one holds the lock `name` in the
    issue's directory until it ends, with its process id in it. One that runs when this one starts works on an older
    version, so it is stopped first. The process id goes when the block ends, so no later run stops a process of one
    that ended."""
    with open(directory / name, "a+") as lock:
        if not took(lock):
            stop_holder(lock, f"earlier {what}")
            fcntl.flock(lock, fcntl.LOCK_EX)
        lock.truncate(0)
        lock.write(json.dumps({"pid": os.getpid()}))
        lock.flush()
        try:
            yield
        finally:
            lock.truncate(0)


def stop_holder(lock: IO[str], what: str) -> None:
    """Given a lock another run holds, stops that run with SIGTERM. One that has just taken the lock may not have
    written its process id yet, and one that has just ended frees the lock: neither is stopped."""
    running = holder(lock)
    if running and not took(lock):
        print(f"Stopping the {what} of this issue (process {running['pid']}): this version supersedes it.", flush=True)
        with contextlib.suppress(ProcessLookupError):
            os.kill(running["pid"], signal.SIGTERM)


def took(lock: IO[str]) -> bool:
    """Whether this process took the lock at once, without waiting."""
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return False
    return True


def holder(lock: IO[str]) -> dict | None:
    """The record of the run that holds the lock, None when it has not written it yet."""
    lock.seek(0)
    try:
        return json.loads(lock.read())
    except ValueError:
        return None


def recorded(path: Path) -> dict | None:
    """A run's record (a gate that passed or failed, a whole mutation run), None when there is none or it cannot be read."""
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def record(path: Path, value: dict) -> None:
    """Writes a run's record whole, so a reader never sees half of it."""
    partial = path.with_name(path.name + ".tmp")
    partial.write_text(json.dumps(value), encoding="utf-8")
    os.replace(partial, path)


@contextlib.contextmanager
def interruptible():
    """Ends the block with KeyboardInterrupt on SIGTERM or SIGHUP too, so that its cleanup runs when a job is stopped;
    a later signal of these does not cut that cleanup short. A handler that does nothing, unlike SIG_IGN, is not passed on to
    the processes that cleanup starts. Only the main thread can handle signals; elsewhere the block runs as it is."""
    def interrupt(number: int, _: object) -> None:
        for each in raised:
            signal.signal(each, lambda *_: None)
        raise KeyboardInterrupt

    raised = (signal.SIGTERM, signal.SIGHUP) if threading.current_thread() is threading.main_thread() else ()
    previous = {number: signal.signal(number, interrupt) for number in raised}
    try:
        yield
    finally:
        for number, handler in previous.items():
            signal.signal(number, handler)


def gate_until_current(root: Path, branch: str) -> str | None:
    """Runs the gate until it has passed on the branch with the latest master merged in; returns the commit it tested."""
    for _ in range(GATE_ROUNDS):
        tested, master = commit_to_test(root, git(root, "rev-parse", "HEAD"), "publish")
        if tested != git(root, "rev-parse", "HEAD"):
            print("master moved: merging origin/master into the branch.", flush=True)
            git(root, "merge", "--ff-only", "--quiet", tested)
        if run_gate(root, branch, tested, master) != 0:
            print("Nothing was pushed.", file=sys.stderr)
            return None
        if git(root, "rev-parse", "HEAD") != tested or git(root, "status", "--porcelain"):
            raise Refused("The branch changed while the gate ran. Commit what belongs to it and publish again.")
        with_retries(lambda: git(root, "fetch", "--quiet", "origin", "master"))
        if is_ancestor(root, "origin/master", "HEAD"):
            return tested
        print("master moved during the gate: merging it and running the gate again.", flush=True)
    raise Refused(f"master kept moving during {GATE_ROUNDS} gates; publish again later.", 1)


def merged_pull_request(root: Path, branch: str, *tips: str) -> int | None:
    """The merged pull request of the branch whose head contains every tip, if any."""
    for pull in json.loads(gh(root, "pr", "list", "--head", branch, "--state", "merged", "--json", "number,headRefOid")):
        if all(tip == pull["headRefOid"] or is_ancestor(root, tip, pull["headRefOid"]) for tip in tips):
            return pull["number"]
    return None


def issue_of(branch: str) -> int | None:
    match = ISSUE_BRANCH.match(branch)
    return int(match.group(1)) if match else None


def with_closing_reference(body: str, issue: int | None) -> str:
    """The body, opening with `Closes #N.` when it does not already close the issue."""
    if issue is None or re.search(rf"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?) #{issue}\b", body, re.IGNORECASE):
        return body
    return f"Closes #{issue}.\n\n{body}"


def production_lines(root: Path) -> str:
    """The line the PR body and the reviewer give: production lines (.cs and .rcs outside test projects) this worktree adds and removes against the merge base with master, uncommitted and untracked files included."""
    base = git(root, "merge-base", "origin/master", "HEAD")
    rows = [line.split("\t", 2) for line in git(root, "diff", "--numstat", "--no-renames", base, "--", "src", "sdk").splitlines()]
    rows += [[None, "0", path] for path in git(root, "ls-files", "--others", "--exclude-standard", "--", "src", "sdk").splitlines()]
    added = removed = 0
    for plus, minus, path in rows:
        if is_production(path):
            plus = plus or len((root / path).read_text(encoding="utf-8").splitlines())
            added, removed = added + int(plus), removed + int(minus)
    return f"Production lines: +{added} \u2212{removed} (net {added - removed:+}), src/ and sdk/ without tests."


def is_production(path: str) -> bool:
    """Whether a path of the checkout is production source: .cs or .rcs in src/ or sdk/, outside test projects and their
    support."""
    return path.startswith(("src/", "sdk/")) and path.endswith((".cs", ".rcs")) and not is_test(path)


def is_test(path: str) -> bool:
    """Whether a path of the checkout is in a test project or its support (a directory named *Tests, *Testing,
    *TestSupport, *TestFixture) or in a tests/ directory, where tools/ keeps its Python tests."""
    directory = path.rpartition("/")[0]
    return bool(re.search(r"Test(s|ing|Support|Fixture)", directory)) or "tests" in directory.split("/")


def open_pull_request(root: Path, branch: str, title: str, body: str) -> int:
    existing = json.loads(gh(root, "pr", "list", "--head", branch, "--state", "open", "--json", "number"))
    if existing:
        number = existing[0]["number"]
        gh(root, "pr", "edit", str(number), "--title", title, "--body", body)
        return number
    url = with_retries(lambda: gh(root, "pr", "create", "--base", "master", "--head", branch, "--title", title, "--body", body))
    print(url)
    return int(url.rstrip("/").rsplit("/", 1)[1])


def merge_pull_request(root: Path, number: int, tested: str) -> None:
    """Squash-merges the pull request at the tested commit. GitHub can fail a merge call and still be merging (a server
    error, then "Merge already in progress" until its lock clears), so the pull request's state decides, never the
    call's error: the call is made again while the pull request is open at the tested commit and nothing blocks it."""
    for attempt in range(1, MERGE_TRIES + 1):
        if attempt > 1:
            time.sleep(MERGE_PAUSE_SECONDS)
        failure = ""
        try:
            gh(root, "pr", "merge", str(number), "--squash", "--match-head-commit", tested)
        except subprocess.CalledProcessError as error:
            failure = last_line(error)
        try:
            pull = json.loads(gh(root, "pr", "view", str(number), "--json", "state,mergeStateStatus,headRefOid"))
        except subprocess.CalledProcessError as error:
            if not is_server_error(error.stderr or ""):
                raise
            print(f"#{number}, try {attempt}/{MERGE_TRIES}: reading its state failed ({last_line(error)}).", flush=True)
            continue
        if pull["state"] == "MERGED":
            print(f"Merged #{number}.")
            return
        blocker = merge_blocker(pull, tested)
        if blocker:
            raise Refused(f"#{number} cannot merge: {blocker}." + (f" The merge said: {failure}" if failure else ""), 1)
        waiting = f"the merge failed ({failure})" if failure else "GitHub accepted the merge"
        print(f"#{number} is not merged yet, try {attempt}/{MERGE_TRIES}: {waiting}; it is {pull['mergeStateStatus']}.", flush=True)
    raise Refused(f"#{number} is still open at the tested commit after {MERGE_TRIES} tries. Run publish again later, which "
                  "finishes the issue when GitHub merged it meanwhile; do not merge by hand, which skips publish's "
                  "finishing steps.", 1)


def last_line(error: subprocess.CalledProcessError) -> str:
    return ((error.stderr or "").strip().splitlines() or ["no message"])[-1]


def merge_blocker(pull: dict, tested: str) -> str | None:
    """Why the pull request's state says it cannot merge at the tested commit, or None while it still can."""
    if pull["state"] != "OPEN":
        return f"it is {pull['state']}"
    if pull["headRefOid"] != tested:
        return f"its head is {pull['headRefOid']}, not the tested {tested}"
    if pull["mergeStateStatus"] in MERGE_BLOCKED:
        return f"GitHub reports it {pull['mergeStateStatus']}"
    return None


def finish(root: Path, issue: int | None, branch: str, number: int, notes: dict[int, str]) -> int:
    """Closes the branch's issue and the issues the change meets, each with its note unless it already holds it (a publish
    run again), and names the open issues the merged one was blocking that it was not told it meets."""
    if issue is not None:
        # GitHub closes them from the pull request, but not always at once.
        time.sleep(CLOSE_PAUSE_SECONDS)
        if CLAIM_LABEL in finish_issue(root, issue, number):
            gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        for met, note in notes.items():
            if note not in (comment["body"].strip() for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{met}/comments")):
                post_comment(root, met, note)
                print(f"Left the note on #{met}.")
            finish_issue(root, met, number)
        blocking = listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")
        # GitHub's list can still give as open an issue closed a moment ago.
        waiting = [entry for entry in blocking if entry["state"] == "open" and entry["number"] not in notes]
        if waiting:
            print(f"#{issue} was blocking {len(waiting)} open issue(s):")
            for entry in waiting:
                print(f"  #{entry['number']} {entry['title']}")
            print("For each whose acceptance this change's tests hold, run publish again with `--meets <n> <note file>` (the note "
                  "says which tests), which leaves the note and closes it; on each other, say what remains with "
                  f"`issue.py note <n> --from {issue} --body-file <file>`.")
    print(f"Next: leave this worktree, then run `issue.py cleanup {issue or branch}` from outside it.")
    return 0


def finish_issue(root: Path, issue: int, number: int) -> list[str]:
    """Closes an issue the merged pull request closes, if GitHub has not yet; returns its labels. A met issue keeps
    them: a session that claimed it since publish checked it releases its own claim."""
    details = json.loads(gh(root, "issue", "view", str(issue), "--json", "state,labels"))
    if details["state"] == "OPEN":
        gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", f"Closed by #{number}.")
    print(f"Closed #{issue}.")
    return label_names(details)


# cleanup


def cleanup(root: Path, target: str, release: bool = False, met: Path | None = None) -> int:
    """Removes the issue's work when nothing would be lost: its worktree has no change and a merged pull request holds
    every tip of its branch or, when the holder releases the issue, origin/master already does. Plain cleanup refuses
    work that is not lost; release keeps it, says why, and still releases the claim. With `met`, the holder releases an
    issue master already meets: it is first closed as completed, with that file as the comment."""
    if met is not None and not release:
        raise Refused("--met closes an issue that its holder releases: pass --release with it.")
    if not target.isdigit() and not target.startswith(BRANCH_PREFIX):
        raise Refused(f"Cleanup only removes agent branches; {target} is not one.")
    branches = machine_work(root)
    # A number names the only agent branch of that issue.
    found = sorted(name for name, entry in branches.items() if entry.issue == int(target)) if target.isdigit() else [target]
    if len(found) != 1:
        raise Refused(f"Expected one agent/{target}-* branch, found {found or 'none'}. Pass the branch name.")
    branch = found[0]
    worktree = branches[branch].worktree if branch in branches else None
    if worktree is not None and Path.cwd().resolve().is_relative_to(worktree.resolve()):
        raise Refused(f"Run cleanup from outside {worktree}: it removes that directory.")
    issue = issue_of(branch)
    labels = label_names(json.loads(gh(root, "issue", "view", str(issue), "--json", "labels"))) if issue is not None else []
    work = None
    if worktree is not None and git(worktree, "status", "--porcelain"):
        work = f"{worktree} has uncommitted changes; look at them before removing it."
    if work is not None and not release:
        raise Refused(work)
    if met is not None:
        # Before anything is removed: a run that fails at GitHub can be run again, since the branch still names the issue.
        close_met(root, issue, met)

    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    local = git(root, "branch", "--list", "--format=%(objectname)", branch)
    remote = remote_tip(root, branch)
    tips = [tip for tip in (local, remote) if tip]
    in_master = release and all(is_ancestor(root, tip, "origin/master") for tip in tips)
    if work is None and not in_master and merged_pull_request(root, branch, *tips) is None:
        if not release:
            raise Refused(f"No merged pull request contains every tip of {branch}; it may hold unmerged work. Cleanup only removes merged work.")
        work = f"{branch} has commits that neither origin/master nor a merged pull request holds."

    if work is not None:
        print(f"Kept {worktree or branch} and its branches: {work}")
    else:
        if worktree is not None:
            git(root, "worktree", "remove", str(worktree))
            print(f"Removed {worktree}")
        if local:
            git(root, "branch", "-D", branch)
            print(f"Deleted {branch}")
        if remote:
            with_retries(lambda: git(root, "push", "--quiet", "origin", "--delete", branch))
            print(f"Deleted origin/{branch}")
    if CLAIM_LABEL in labels:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        print(f"Removed {CLAIM_LABEL} from #{issue}")
    if work is not None:
        # An issue closed by --met is taken up by no claim.
        if issue is not None and met is None:
            kept = f"branch `{branch}`" + (f" and worktree `{in_checkout(root, worktree)}`" if worktree is not None else "")
            gh(root, "issue", "comment", str(issue), "--body", f"{RELEASE_MARKER}\nReleased with its work kept: {work} `claim` takes "
               f"up {kept} again once nothing blocks #{issue}.")
            print(f"Commented on #{issue} that its release kept {kept}")
        return 0
    directory = issue_directory(branch)
    if issue is not None and directory.exists():
        shutil.rmtree(directory)
        print(f"Removed {directory}")
    fast_forward_main(root)
    return 0


def close_met(root: Path, issue: int | None, comment_file: Path) -> None:
    """Closes as completed, with the file as the comment, the issue its holder found master already meets; one that is
    closed is left as it is."""
    if issue is None:
        raise Refused("--met closes the branch's issue, and this branch names none.")
    comment = comment_file.read_text(encoding="utf-8").strip()
    if not comment:
        raise Refused(f"{comment_file} is blank; write in it the evidence that master already meets #{issue}.")
    if json.loads(gh(root, "issue", "view", str(issue), "--json", "state"))["state"] != "OPEN":
        print(f"#{issue} is already closed; left it as it is.")
        return
    gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", comment)
    print(f"Closed #{issue} as completed, with {comment_file} as its comment.")


def fast_forward_main(root: Path) -> None:
    """Brings the main checkout's master up to origin/master, which cleanup just fetched, so new sessions load the merged rules.

    It only moves a clean master with no operation in progress. Otherwise it warns and leaves the checkout as it was: the
    cleanup itself is done.
    """
    try:
        branch = git(root, "branch", "--show-current")
        if branch != "master":
            reason = f"it is on {branch or 'a detached HEAD'}, not master"
        elif is_ancestor(root, "origin/master", "HEAD"):
            print("The main checkout's master is already up to date with origin/master.")
            return
        elif git(root, "--no-optional-locks", "status", "--porcelain", "--untracked-files=no"):
            reason = "it has uncommitted changes to tracked files"
        elif operation := operation_in_progress(root):
            reason = f"an operation is in progress ({operation})"
        else:
            git(root, "merge", "--ff-only", "--quiet", "origin/master")
            print("Fast-forwarded the main checkout's master to origin/master.")
            return
    except subprocess.CalledProcessError as error:
        reason = f"`{' '.join(error.cmd)}` failed ({failure_reason(error)})"
    print(f"Warning: left the main checkout {root} as it was, because {reason}. Update it by hand to load the merged rules.", file=sys.stderr)


def failure_reason(error: subprocess.CalledProcessError) -> str:
    """The line of git's stderr that says why it failed: the first error or fatal line, else the last line, else the exit code.

    The last line alone can be a bare "Aborting" that hides the reason given above it.
    """
    lines = [line.strip() for line in (error.stderr or "").splitlines() if line.strip()]
    reason = next((line for line in lines if line.startswith(("error:", "fatal:"))), lines[-1] if lines else None)
    return reason or f"exit {error.returncode}"


def operation_in_progress(root: Path) -> str | None:
    """The marker of the merge, rebase, cherry-pick or revert in progress in the checkout, if any."""
    git_dir = Path(git(root, "rev-parse", "--absolute-git-dir"))
    return next((marker for marker in OPERATION_MARKERS if (git_dir / marker).exists()), None)


def remote_tip(root: Path, branch: str) -> str:
    try:
        return git(root, "rev-parse", "--verify", "--quiet", f"refs/remotes/origin/{branch}")
    except subprocess.CalledProcessError:
        return ""


# start and wait


def issue_directory(branch: str) -> Path:
    """The temporary directory of the issue an agent/<issue>-<slug> branch works on."""
    return ISSUE_DIRECTORIES / f"retrosharp-{branch.removeprefix(BRANCH_PREFIX)}"


def worktree_issue_directory(directory: Path, action: str) -> Path:
    """The directory of the issue whose worktree holds `directory`, refused for `action` off an agent branch."""
    branch = git(directory, "branch", "--show-current")
    if issue_of(branch) is None:
        raise Refused(f"{action} in an issue's worktree, on its agent/<issue>-<slug> branch; {branch or 'a detached HEAD'} is not one.")
    return issue_directory(branch)


def jobs_directory(directory: Path) -> Path:
    return worktree_issue_directory(directory, "Run start and wait for a job") / "jobs"


def start(directory: Path, name: str, command: list[str]) -> int:
    """Starts the command as the job of the issue whose worktree `directory` is, in the shell's working directory, where
    a relative path in the command was written."""
    log = start_job(directory, name, command, Path.cwd())
    print(f"Started {name}; its output goes to {log}.")
    print(f"Wait for it with `python3 {Path(__file__).resolve()} wait {name}`, as a Bash call with a timeout of 600000.")
    return 0


def start_job(directory: Path, name: str, command: list[str], where: Path) -> Path:
    """Starts the command detached, as the job <name> of the worktree's issue, in `where`, and returns its log; the job
    holds its lock while it runs."""
    if not JOB_NAME.fullmatch(name):
        raise Refused(f"A job's name is letters, digits, dots, underscores and hyphens, starting with a letter or digit; {name!r} is not one.")
    if not command:
        raise Refused("Give the command after --: issue.py start <name> -- <command>.")
    jobs = jobs_directory(directory)
    jobs.mkdir(parents=True, exist_ok=True)
    job = jobs / name
    try:
        job.mkdir()
    except FileExistsError:
        raise Refused(f"A job named {name} was already started for this issue; choose another name.") from None
    cap = capped_slice()
    wrapper = [sys.executable, "-I", str(Path(__file__).resolve()), "run-job", str(job / "exit"), JOBS_SLICE, str(cap or 0), "--", *command]
    lock = os.open(job / "lock", os.O_WRONLY | os.O_CREAT, 0o644)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX)
        with open(job / "log", "wb") as log:
            subprocess.Popen(
                wrapper,
                cwd=where,
                stdin=subprocess.DEVNULL,
                stdout=log,
                stderr=subprocess.STDOUT,
                start_new_session=True,
                pass_fds=(lock,),
            )
    finally:
        os.close(lock)
    if not cap:
        print(f"systemd could not cap the memory of {name}, so it runs with no memory cap: a runaway in it can take down the terminal that started it.")
    return job / "log"


def run_job(exit_file: Path, jobs_slice: str, cap: int, command: list[str]) -> int:
    """Runs a job's command, in a scope of its own of the slice when it has a cap, and writes its exit code atomically.

    start passes the job's lock to it, which it keeps for its whole life; the command gets no descriptor but its standard
    ones, so nothing it leaves running holds the lock. When the kernel killed any process of the job's scope for memory,
    it says so and ends with 137 whatever the command returned.
    """
    contained = bool(cap) and adopt(os.getpid(), "job", jobs_slice)
    if cap and not contained:
        print("issue.py: systemd could not put this job in its slice, so it runs with no memory cap.", flush=True)
    try:
        code = subprocess.run(command, stdin=subprocess.DEVNULL, env={**os.environ, JOB_VARIABLE: str(exit_file.parent)}).returncode
    except OSError as error:
        print(error, file=sys.stderr, flush=True)
        code = 127
    # An uncontained job runs in its caller's scope, whose kills are not the job's.
    if contained:
        try:
            killed, peak = scope_kills(cgroup_of(os.getpid()))
            if killed:
                print(kill_message(killed, cap, peak), flush=True)
                code = 137
        except OSError as error:
            print(f"issue.py: could not read the job's memory events: {error}", file=sys.stderr, flush=True)
    temporary = exit_file.with_name(exit_file.name + ".tmp")
    temporary.write_text(f"{code if code >= 0 else 128 - code}\n")
    os.replace(temporary, exit_file)
    return 0


def contain() -> int:
    """SessionStart's hook: caps the slice and moves the session's process into a scope of its own there, so what the
    session starts afterwards runs under the cap; a session that cannot be contained hears so."""
    pid = int(os.environ.get("CLAUDE_PID", "0"))
    cap = capped_slice()
    if pid and cap and (own_scope(pid) or adopt(pid, "session", JOBS_SLICE)):
        return 0
    print("issue.py contain: systemd could not put this session in a scope of the memory-capped slice, so what it runs has "
          "no memory cap: a runaway in it can take down the terminal and every session in it.")
    return 0


def enter_check(hook_input: dict) -> int:
    """EnterWorktree's PreToolUse hook: EnterWorktree refuses to enter the directory the shell is in, and a session read
    that refusal as final, so this blocks the call first (exit 2, the reason on stderr) and says how to get in."""
    cwd = Path(str(hook_input.get("cwd") or "."))
    requested = (hook_input.get("tool_input") or {}).get("path")
    if not requested or (cwd / requested).resolve() != cwd.resolve():
        return 0
    try:
        main = main_checkout(cwd)
    except subprocess.CalledProcessError:
        return 0
    print(f"The shell is already in {cwd}, so EnterWorktree would refuse it: run `cd {main}` as a Bash call of its own, "
          "then call EnterWorktree again.", file=sys.stderr)
    return 2


def adopt(pid: int, kind: str, jobs_slice: str) -> bool:
    """Moves the running process pid into a new scope retrosharp-<kind>-<pid>-<start time>.scope of the slice, in which
    a kill for memory leaves the scope's other processes running, and says whether it is there."""
    try:
        scope = scope_name(kind, pid)
        result = subprocess.run(
            ["busctl", "--user", "call", "org.freedesktop.systemd1", "/org/freedesktop/systemd1", "org.freedesktop.systemd1.Manager",
             "StartTransientUnit", "ssa(sv)a(sa(sv))", scope, "fail", "4", "PIDs", "au", "1", str(pid), "Slice", "s", jobs_slice,
             "OOMPolicy", "s", "continue", "CollectMode", "s", "inactive-or-failed", "0"],
            stdin=subprocess.DEVNULL, capture_output=True,
        )
        # The call returns once systemd queued the move, which it makes later.
        deadline = time.monotonic() + ADOPT_SECONDS
        while result.returncode == 0 and time.monotonic() < deadline:
            if cgroup_of(pid).name == scope:
                return True
            time.sleep(POLL_SECONDS / 50)
    except OSError:
        pass
    return False


def own_scope(pid: int) -> bool:
    """Whether the process pid is in the scope contain made for it."""
    return cgroup_of(pid).name == scope_name("session", pid)


def scope_name(kind: str, pid: int) -> str:
    # The process's start time, field 22 of its stat, keeps the name unique when a scope outlives its process, as
    # MSBuild's reused nodes make it do.
    return f"retrosharp-{kind}-{pid}-{process_stat(pid)[19]}.scope"


def process_stat(pid: int) -> list[str]:
    """The fields of the process's stat that follow its command's name, which may hold spaces and parentheses: the
    first is its state, the 20th (field 22) its start in clock ticks since boot. OSError once it has gone."""
    return (PROC / str(pid) / "stat").read_text().rsplit(")", 1)[1].split()


def cgroup_of(pid: int) -> Path:
    return Path("/sys/fs/cgroup" + (PROC / str(pid) / "cgroup").read_text().strip().split("::", 1)[1])


def scope_kills(scope: Path) -> tuple[int, float]:
    """The count of the scope's processes the kernel killed for memory, and the scope's peak in GiB."""
    events = dict(line.split() for line in (scope / "memory.events").read_text().splitlines())
    return int(events["oom_kill"]), int((scope / "memory.peak").read_text()) / 2**30


def kill_message(killed: int, cap: int, peak: float) -> str:
    return (f"issue.py: the kernel killed {killed} of this job's processes for memory: the sessions and jobs on this machine "
            f"reached their shared cap of {cap / 2**30:.1f} GiB, and this job peaked at {peak:.1f} GiB. The kernel kills the "
            "largest process: a runaway allocation in the change or a mutant, or too many runs at once (a compile peaks near "
            "350 MB). Look for a runaway before running it again.")


def capped_slice() -> int | None:
    """Caps the memory of the slice of jobs and sessions, without swap, and returns the cap in bytes; None when systemd cannot."""
    try:
        cap = int(jobs_memory_cap())
        result = subprocess.run(
            ["systemctl", "--user", "set-property", "--runtime", JOBS_SLICE, f"MemoryMax={cap}", "MemorySwapMax=0"],
            stdin=subprocess.DEVNULL, capture_output=True,
        )
    except OSError:
        return None
    return cap if result.returncode == 0 else None


def jobs_memory_cap() -> float:
    match = re.search(r"^MemTotal:\s+(\d+) kB$", Path("/proc/meminfo").read_text(), re.MULTILINE)
    return int(match.group(1)) * 1024 * JOBS_MEMORY_SHARE


def wait(directory: Path, name: str, seconds: float) -> int:
    """Waits until the job ends, prints its output and returns its code."""
    deadline = time.monotonic() + seconds
    check = job_check(directory, name)
    while True:
        code = check()
        if code is not None:
            return code
        if tell_gate_failures(jobs_directory(directory).parent, name):
            print(f"{name} still runs: fix the failure, and run wait again for its end.")
            return 1
        if time.monotonic() >= deadline:
            print(f"{name} did not end within {seconds:g} s; run wait again.", file=sys.stderr)
            return 124
        time.sleep(POLL_SECONDS)


def process_start(pid: int) -> float | None:
    """The epoch seconds the process started, from its start in ticks on the clock since boot; None once it has ended,
    a zombie included."""
    with contextlib.suppress(OSError):
        fields = process_stat(pid)
        if fields[0] != "Z":
            return time.time() - time.clock_gettime(time.CLOCK_BOOTTIME) + int(fields[19]) / os.sysconf("SC_CLK_TCK")
    return None


def job_check(directory: Path, name: str) -> Callable[[], int | None]:
    """A check of the job: None while it runs; once it ended, prints its log's tail and how it ended, and returns its
    exit code."""
    job = jobs_directory(directory) / name
    if not (job / "lock").exists():
        started = sorted(entry.name for entry in job.parent.iterdir()) if job.parent.is_dir() else []
        raise Refused(f"No job named {name} was started for this issue; the jobs started are: {', '.join(started) or 'none'}.")
    log = job / "log"

    def check() -> int | None:
        code, running = job_code(job)
        if running:
            return None
        print_tail(log)
        if code is None:
            print(f"{name} died without an exit code (killed?); output in {log}", file=sys.stderr)
            return 1
        print(f"{name} exited with {code}; output in {log}")
        return code

    return check


def job_code(job: Path) -> tuple[int | None, bool]:
    """A job's exit code (None if it has none) and whether it is still running (holding its lock)."""
    code = exit_code(job)
    if code is not None:
        return code, False
    if holds_lock(job):
        return None, True
    # Re-read exit code once the lock is free, since the job may have written it between the two reads.
    return exit_code(job), False


def exit_code(job: Path) -> int | None:
    try:
        return int((job / "exit").read_text())
    except FileNotFoundError:
        return None


def holds_lock(job: Path) -> bool:
    """Whether the job's wrapper still runs: it holds the job's lock until it ends, however it ends."""
    lock = os.open(job / "lock", os.O_RDONLY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except BlockingIOError:
        return True
    finally:
        os.close(lock)


def print_tail(log: Path) -> None:
    for line in log.read_text(errors="replace").splitlines()[-LOG_TAIL_LINES:]:
        print(line)


# submit


# A version's jobs, in the order submit starts them: the run of the mutation spec, when there is one, the checks and the gate.
VERSION_JOBS = ("mut", "checks", "gate")


def submit(directory: Path, message: str | None) -> int:
    """Commits the working tree when `message` is given, checks that HEAD merges cleanly with origin/master,
    starts checks, the merge gate and (when $TMP/mutations.json exists) mutation runs in detached checkouts—reusing unchanged
    passing or running jobs from the previous version—and prints the reviewer context and session id without
    polling. When HEAD and the mutation spec have not changed since the last version, prints its job status."""
    root = worktree_root(directory)
    base = worktree_issue_directory(root, "Submit")
    state = recorded(base / SUBMIT_RECORD) or {"versions": [], "reviewer": str(uuid.uuid4())}
    if message is not None:
        if not git(root, "status", "--porcelain"):
            raise Refused("There is nothing to commit; run submit without -m to submit HEAD.")
        git(root, "add", "--all")
        git(root, "commit", "--quiet", "-m", message)
        print(git(root, "show", "--stat", "--format=Committed %h: %s", "HEAD"))
    committed_branch(root, "Submit")
    if owed := gate_owed(root, base):
        print(f"{owed} Fix it and commit the fix with submit -m.")
        return 1
    head = git(root, "rev-parse", "HEAD")
    merge_with_master(root, head, "submit")
    inputs = version_inputs(root, base, head)
    last = state["versions"][-1] if state["versions"] else None
    if (last is not None and last["commit"] == head and last["inputs"]["mut"] == inputs["mut"]
            and not any(job_died(*job_code(base / "jobs" / name)) for name in last["jobs"].values())):
        return version_status(base, state)
    number = len(state["versions"]) + 1
    kept = taken_over(base, last, head, inputs) if last else {}
    version = {"commit": head, "inputs": inputs, "jobs": kept}
    state["versions"].append(version)
    for kind in VERSION_JOBS:
        if kind not in version["jobs"] and (kind != "mut" or (base / MUTATIONS_SPEC).is_file()):
            name = f"{kind}-{number}"
            version["jobs"][kind] = name
            start_job(root, name, job_command(kind, base), root)
            print(f"Started {name}.", flush=True)
    record(base / SUBMIT_RECORD, state)
    print(f"Version {number} submitted ({head[:12]}). Reviewer session id: {state['reviewer']}.\n\n"
          f"{handoff(root, base, state, number)}")
    return 0


def job_died(code: int | None, running: bool) -> bool:
    """Whether a job died without finishing normally (killed without an exit code, or killed by OOM/signal >= 128)."""
    return not running and (code is None or code >= 128)


def job_status_text(code: int | None, running: bool) -> str:
    """Short status phrase for a job's (code, running) state from job_code."""
    if running:
        return "is still running"
    return "died without an exit code" if code is None else f"exited with {code}"


def version_status(base: Path, state: dict) -> int:
    """Prints the latest submitted version's job status without polling; returns 1 if any job failed, else 0."""
    number = len(state["versions"])
    version = state["versions"][-1]
    failed = False
    all_passed = True
    print(f"Version {number} (HEAD unchanged). Reviewer session id: {state['reviewer']}.")
    for kind, name in version["jobs"].items():
        code, running = job_code(base / "jobs" / name)
        status = job_status_text(code, running)
        if running:
            print(f"  {name} {status} (wait with `issue.py wait {name}`).")
            all_passed = False
        elif code == 0:
            print(f"  {name} {status}.")
        else:
            print(f"  {name} {status} (log: {base / 'jobs' / name / 'log'}).")
            if kind == "mut":
                print(f"  {left_to_settle(base, code, name)} Report: {base / MUTATE_REPORT}")
            failed, all_passed = True, False
    if all_passed:
        print(f"Checks reports are in {base / CHECKS_RESULTS}. Ready to publish once the reviewer says READY TO MERGE.")
    return 1 if failed else 0


def spec_changed(base: Path, version: dict) -> bool:
    """Whether the mutation spec was written, edited or removed since the version opened."""
    return version["inputs"]["mut"] != file_digest(base / MUTATIONS_SPEC)


def version_inputs(root: Path, base: Path, head: str) -> dict:
    """What each kind of a version of HEAD's job runs on besides the commit: the mutation spec (its bytes' hash, None
    when there is none), the checks' input and the gate's, HEAD."""
    return {"mut": file_digest(base / MUTATIONS_SPEC), "checks": checks_input(root, base, head), "gate": head}


def checks_input(root: Path, base: Path, head: str) -> list[str]:
    """What the checks of HEAD read of the checkout, as their two tools in it say: the ROM diff's digest of the files
    the CLI and a ROM are built from, with its scripts, and the probe's of its scripts. The probe programs in the
    issue's directory are no part of it: one written since the last checks run was probed by who wrote it, and the
    next run probes it with the rest. When either tool cannot say, the commit: the checks read all of it."""
    commands = [[sys.executable, str(root / "tools/roms/diff_roms.py"), "--inputs"],
                [sys.executable, str(root / "tools/agent/probe.py"), "--inputs"]]
    runs = [subprocess.run(command, cwd=root, capture_output=True, text=True) for command in commands]
    return [run.stdout.strip() for run in runs] if all(run.returncode == 0 for run in runs) else [head]


def taken_over(base: Path, last: dict, head: str, inputs: dict) -> dict:
    """The jobs of the last version that a version of HEAD with these inputs takes over instead of starting them again:
    those that run or passed, whose input is the same, and, for the mutation run, whose commit is too, since its input
    does not hold the lines it mutates; the checks' input holds all they read, the gate's is HEAD. A job that
    failed or died runs again."""
    reusable = {}
    for kind, job in last["jobs"].items():
        code, running = job_code(base / "jobs" / job)
        if (running or code == 0) and last["inputs"][kind] == inputs[kind] and (kind != "mut" or last["commit"] == head):
            reusable[kind] = job
    return reusable


def left_to_settle(base: Path, code: int, job: str) -> str:
    """What a mutation run that exited non-zero leaves to settle, by label, as mutate.py recorded it; or that it did
    not judge every mutation, when it recorded nothing."""
    owed = recorded(base / MUTATE_LOGS / MUTATE_OWED)
    if owed is None:
        return f"{job} exited with {code} before judging every mutation: its report says why."
    total = sum(owed.values())
    parts = [f"{count} {label}" for label, count in owed.items()]
    listed = f"{', '.join(parts[:-1])} and {parts[-1]}" if len(parts) > 1 else "".join(parts)
    return f"{job} leaves {total} mutation{'' if total == 1 else 's'} to settle: {listed}."


def unsettled_version(root: Path, branch: str) -> str | None:
    """Why HEAD cannot be published after the versions submit opened: it holds commits of the branch that the last
    version does not (a merge of master aside), the mutation spec changed since that version opened, or a job of the
    version (checks, gate or mut) has not ended cleanly. None when it can, or when submit opened none."""
    base = issue_directory(branch)
    state = recorded(base / SUBMIT_RECORD)
    if not state or not state["versions"]:
        return None
    version = state["versions"][-1]
    if git(root, "rev-list", "--no-merges", f"{version['commit']}..HEAD", "^origin/master"):
        return "HEAD has commits since the last submit: run submit before you publish."
    if spec_changed(base, version):
        return "The mutation spec changed since the last submit: run submit before you publish."
    for kind in VERSION_JOBS:
        run = version["jobs"].get(kind)
        if run is None:
            continue
        code, running = job_code(base / "jobs" / run)
        if code != 0:
            status = job_status_text(code, running)
            if job_died(code, running):
                return f"{run} {status}: run submit, which starts it again, before you publish."
            return f"{run} {status}: wait for it with `issue.py wait {run}` and fix any failure before you publish."
    return None


def job_command(kind: str, base: Path) -> list[str]:
    """The command of a job of this kind, run by this issue.py: a version's mutation run, checks or merge gate."""
    arguments = {"mut": ["mutate", str(base / MUTATIONS_SPEC)], "checks": ["checks"], "gate": ["gate"]}[kind]
    return [sys.executable, str(Path(__file__).resolve()), *arguments]


def failed_gate(base: Path) -> str | None:
    """The commit the merge gate (a version's or publish's) last failed on, when no gate passed since; None otherwise."""
    failure = recorded(base / GATE_FAILED)
    return failure["commit"] if failure else None


def gate_failed(root: Path, base: Path, version: dict) -> bool:
    """Whether the merge gate failed on the version's code, its commit or its merge with master."""
    failed = failed_gate(base)
    return bool(failed) and is_ancestor(root, version["commit"], failed)


def gate_owed(root: Path, base: Path) -> str | None:
    """What the author owes while the merge gate failed on HEAD: the commit it failed on is HEAD or its merge with
    master; None otherwise, once a commit past it, the fix, is made."""
    failed = failed_gate(base)
    if not (failed and is_ancestor(root, git(root, "rev-parse", "HEAD"), failed)):
        return None
    line = on_master_line(recorded(base / GATE_FAILED) or {})
    return f"The merge gate failed on HEAD; its results are in {base / GATE_FAILED_RESULTS}.{f' {line}' if line else ''}"


def handoff(root: Path, base: Path, state: dict, number: int) -> str:
    """The reviewer context for this version: worktree, issue directory, checks, gate and mutation jobs, failed gate notice,
    and changed files since the previous version."""
    issue = issue_of(git(root, "branch", "--show-current"))
    version = state["versions"][-1]
    def job(kind: str, unchanged: str) -> str:
        owner = next(i for i, earlier in enumerate(state["versions"], 1) if earlier["jobs"].get(kind) == version["jobs"][kind])
        return version["jobs"][kind] + ("" if owner == number else f", version {owner}'s, taken over: {unchanged}")
    lines = [
        f"Version {number} of #{issue}.",
        f"Worktree: {root}",
        f"Issue directory ($TMP): {base}",
        f"Checks job to wait for: {job('checks', 'nothing the CLI or a ROM is built from changed since')}",
        f"Gate job to wait for: {job('gate', 'HEAD is the same')}",
        f"Mutation run to wait for: {version['jobs'].get('mut', 'none (no mutations.json)')}",
    ]
    if number > 1 and gate_failed(root, base, state["versions"][-2]):
        lines.append(f"The merge gate failed on the previous version; its results are in {base / GATE_FAILED_RESULTS}.")
    if number > 1:
        previous = state["versions"][-2]
        changed = git(root, "diff", "--name-only", previous["commit"], version["commit"]).splitlines()
        lines += [f"Files changed since version {number - 1} ({previous['commit'][:12]}):", *(f"- {name}" for name in changed)]
    return "\n".join(lines)


# roadmap-add


def roadmap_add(directory: Path, roadmap: int, issue: int, after: int) -> int:
    """Makes the issue a sub-issue of the roadmap and moves it right after #<after> in the native order; it refuses before writing anything."""
    details, follows = (json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{number}")) for number in (issue, after))
    if parent_issue(directory, follows).get("number") != roadmap:
        raise Refused(f"#{after} is not a sub-issue of #{roadmap}; pass --after with one of its sub-issues.")
    if issue == after:
        raise Refused(f"#{issue} cannot follow itself; pass --after with another sub-issue of #{roadmap}.")
    parent = parent_issue(directory, details).get("number")
    if parent not in (None, roadmap):
        raise Refused(f"#{issue} is a sub-issue of #{parent}, and GitHub gives an issue one parent; record what it waits for with `issue.py block`.")
    if parent is None:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues", "-F", f"sub_issue_id={details['id']}")
        print(f"#{issue} is now a sub-issue of #{roadmap}.")
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues/priority", "-F", f"sub_issue_id={details['id']}", "-F", f"after_id={follows['id']}")
    print(f"#{issue} follows #{after} in #{roadmap}.")
    return 0


# roadmap-state


def roadmap_state(directory: Path, roadmap: int, body_file: Path | None) -> int:
    """Prints the roadmap's state comment with the comments updated since it, or writes the body file as that comment."""
    body = None if body_file is None else marked_body(body_file.read_text(encoding="utf-8"), STATE_MARKER)
    if body is not None and len(body.encode()) > STATE_CAP:
        raise Refused(f"The state comment would be {len(body.encode()):,} bytes, over the cap of {STATE_CAP:,}. Keep only what "
                      "neither the code nor GitHub holds: what merged, what is open, how merged code works and the follow-ups are there.")
    if ROADMAP_LABEL not in label_names(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{roadmap}"))):
        raise Refused(f"#{roadmap} has no {ROADMAP_LABEL} label; pass the roadmap's number.")
    if body is None:
        comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{roadmap}/comments")
        print_state(roadmap, [comment for comment in comments if is_marked(comment["body"], STATE_MARKER)], comments)
    else:
        action, url = write_marked_comment(directory, roadmap, STATE_MARKER, body)
        print(f"{action} the state comment of #{roadmap} ({len(body.encode()):,} bytes of {STATE_CAP:,}): {url}")
    return 0


def is_marked(body: str, marker: str) -> bool:
    """A marked comment's first line is the marker; a comment edited on the web comes back with CRLF line endings."""
    return body.partition("\n")[0].strip() == marker


def marked_body(text: str, marker: str) -> str:
    """The comment for a body file: the marker as its first line, once, whether the file starts with it or not."""
    content = text.partition("\n")[2] if is_marked(text, marker) else text
    return f"{marker}\n{content}"


def write_marked_comment(directory: Path, issue: int, marker: str, body: str) -> tuple[str, str]:
    """Writes the body as the issue's comment marked by the marker: into the oldest marked comment, deleting the others,
    or as a new comment when there is none. Returns what it did, Created or Updated, and that comment's URL."""
    marked = [comment for comment in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments") if is_marked(comment["body"], marker)]
    if not marked:
        return "Created", post_comment(directory, issue, body)["html_url"]
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/comments/{marked[0]['id']}", "-f", f"body={body}")
    for extra in marked[1:]:
        gh(directory, "api", "-X", "DELETE", f"repos/{{owner}}/{{repo}}/issues/comments/{extra['id']}")
        print(f"Deleted the extra comment {extra['html_url']}")
    return "Updated", marked[0]["html_url"]


def print_state(roadmap: int, states: list[dict], comments: list[dict]) -> None:
    """Prints each state comment, oldest first, then the other comments updated at or after the latest of them (all,
    without one)."""
    for state in states:
        size = len(state["body"].encode())
        over = f"; over the cap: the next write must trim it to {STATE_CAP:,} bytes" if size > STATE_CAP else ""
        print(f"State comment of #{roadmap}: {state['html_url']}\nupdated {state['updated_at']}, {size:,} bytes of {STATE_CAP:,}{over}\n")
        print(f"{state['body']}\n")
    # GitHub's times have one-second resolution: a comment updated in the state's last second counts as newer.
    since = max((state["updated_at"] for state in states), default="")
    newer = [comment for comment in comments if comment not in states and comment["updated_at"] >= since]
    print(f"{len(newer)} comment(s) updated since it:" if states else f"#{roadmap} has no state comment; its {len(newer)} comment(s):")
    for comment in newer:
        print(f"\n{comment_text(comment)}")


def comment_text(comment: dict, label: str = "") -> str:
    """How issue.py shows a comment to an agent: a header line, with the label before the author, then the body."""
    return f"{comment_header(comment, label)}\n{comment['body']}"


def comment_header(comment: dict, label: str = "") -> str:
    return f"--- {label}{comment['user']['login']}, updated {comment['updated_at']}: {comment['html_url']}"


def check_feedback(root: Path, branch: str, *, publishing: bool = False, acknowledge: bool = False) -> None:
    """Preview feedback after the gate. Only publish, under its lock, can acknowledge what it previously showed."""
    issue = issue_of(branch)
    if issue is None:
        return
    comments = listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
    # GitHub orders the thread oldest first, even when a claim and a reply share a timestamp.
    claim = next((i for i in reversed(range(len(comments))) if is_marked(comments[i]["body"], CLAIM_MARKER)), None)
    if claim is None:
        return
    path = issue_directory(branch) / "feedback.json"
    previous = recorded(path) or {}
    accepted = previous.get("accepted", {})
    if publishing and acknowledge:
        accepted.update(previous.get("shown", {}))
    shown = {}
    for comment in comments[claim + 1:]:
        # The owner and other sessions can post under the same account as the claimant.
        if is_marked(comment["body"], STATE_MARKER) or (
                is_marked(comment["body"], DESIGN_MARKER) and comment["user"]["login"] == comments[claim]["user"]["login"]):
            continue
        key = str(comment["id"])
        version = [comment["updated_at"], comment["body"]]
        if accepted.get(key) != version:
            print(comment_text(comment), flush=True)
            shown[key] = version
    if publishing and (shown or acknowledge):
        record(path, {"accepted": accepted, "shown": shown})
    if shown:
        print(f"#{issue}: {len(shown)} unacknowledged comment(s) since the claim. See the full thread with issue.py read {issue}.", flush=True)
        if publishing:
            raise Refused("Nothing was pushed. Address the feedback and repeat publish with --ack-feedback.", 5)


# read


def read(directory: Path, issue: int, only: list[int] | None) -> int:
    """Prints the issue's header, then its body and every comment, or with `only` those comments alone. Over READ_CAP
    bytes, the newest comments go whole while they fit, the newest always, and each older one by its first line."""
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    parent = parent_issue(directory, details)
    comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
    if only and not all(1 <= number <= len(comments) for number in only):
        raise Refused(f"#{issue} has {len(comments)} comment(s); number them from 1 as read prints them.")
    labels = ", ".join(label_names(details)) or "none"
    parent_line = f"; parent #{parent['number']} {parent['title']}" if parent else ""
    head = f"#{issue} {details['title']} ({details['state']}; labels: {labels}{parent_line})\n{details['html_url']}"
    if not only:
        head = f"{head}\n\n{details.get('body') or ''}"
    if not comments:
        print(f"{head}\n\n#{issue} has no comments.")
        return 0
    numbers = sorted(set(only or range(1, len(comments) + 1)))
    label = {number: f"{number}/{len(comments)}, " for number in numbers}
    whole = {number: comment_text(comments[number - 1], label[number]) for number in numbers}
    short = {number: f"{comment_header(comments[number - 1], label[number])}\n{first_line(comments[number - 1]['body'])} "
                     f"[... {len(comments[number - 1]['body'].encode()):,} bytes]" for number in numbers}

    def printout(shortened: int) -> str:
        """The first `shortened` of the numbered comments by their first line and the rest whole, then how to print those."""
        older = " ".join(map(str, numbers[:shortened]))
        hint = (f"Comments shown by their first line: {older}. `python3 {Path(__file__).resolve()} read {issue} --comments {older}` "
                "prints them, under the same cap.")
        return "\n\n".join([head, *(short[number] for number in numbers[:shortened]), *(whole[number] for number in numbers[shortened:]),
                            *([hint] if shortened else [])])

    # The newest comments go whole while the printout fits, stopping at the first that does not, so they stay the latest
    # run; the newest always does, so a call with --comments always prints one more.
    shortened = len(numbers) - 1
    while shortened and len(printout(shortened - 1).encode()) <= READ_CAP:
        shortened -= 1
    print(printout(shortened))
    return 0


def first_line(text: str) -> str:
    return next((line.strip() for line in text.splitlines() if line.strip()), "")


# design


def design(directory: Path, issue: int, body_file: Path) -> int:
    """Writes the body file as the issue's design comment: added on the first call, its body replaced on later ones."""
    body = marked_body(body_file.read_text(encoding="utf-8"), DESIGN_MARKER)
    if not body.partition("\n")[2].strip():
        raise Refused(f"{body_file} is blank; write the design of #{issue} in it.")
    action, url = write_marked_comment(directory, issue, DESIGN_MARKER, body)
    print(f"{action} the design comment of #{issue}: {url}")
    return 0


# block


def block(directory: Path, issue: int, blocker: int, note_file: Path | None) -> int:
    """Records that the blocker blocks the issue, unless GitHub already lists it, then leaves the note file on the blocker from the issue.
    The note's checks come first, so a refusal writes neither; GitHub itself refuses an issue blocked by itself."""
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{blocker}"))
    note_body = None if note_file is None else checked_note(details, issue, note_file)
    if blocker in (entry["number"] for entry in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by")):
        print(f"#{issue} is already blocked by #{blocker}.")
    else:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by", "-F", f"issue_id={details['id']}")
        print(f"#{issue} is now blocked by #{blocker}.")
    if note_body is not None:
        print(f"Left the note on #{blocker}: {post_comment(directory, blocker, note_body)['html_url']}")
    return 0


# note


def note(directory: Path, issue: int, source: int, body_file: Path) -> int:
    """Leaves the body file on another open issue as one comment from the source issue; it never edits the issue."""
    body = checked_note(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}")), source, body_file)
    print(f"Left the note on #{issue}: {post_comment(directory, issue, body)['html_url']}")
    return 0


def checked_note(target: dict, source: int, body_file: Path) -> str:
    """The comment that leaves the body file on the target from the source; it refuses a target that is not another open issue, or a blank file."""
    number = target["number"]
    if number == source:
        raise Refused(f"A note goes to another issue; put what #{source} learned in its own comments.")
    if "pull_request" in target or target["state"] != "open":
        raise Refused(f"#{number} is not an open issue; file a follow-up issue instead, as docs/AgentWorkflow.md \"Reporting\" says.")
    return note_from(source, number, body_file)


def note_from(source: int, number: int, body_file: Path) -> str:
    """The comment that leaves the body file on issue `number` from the source; it refuses a blank file."""
    text = body_file.read_text(encoding="utf-8").strip()
    if not text:
        raise Refused(f"{body_file} is blank; write the finding for #{number} in it.")
    # `#<source>` is GitHub's cross-reference: the note also shows on the source's timeline.
    return f"From #{source}:\n\n{text}"


def post_comment(directory: Path, issue: int, body: str) -> dict:
    return json.loads(gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/comments", "-f", f"body={body}"))


# pick


def pick(root: Path, roadmap: int | None, outside: int | None, only: list[int] | None, exclude: list[int], running: list[int]) -> int:
    """Prints what a batch pick chooses from, as one JSON object: the scope's free issues in Claiming.md's order, the
    busy worktrees outside `running` and the machine's room."""
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    listed_issues = listed(root, "repos/{owner}/{repo}/issues?state=open&per_page=100")
    issues = {entry["number"]: entry for entry in listed_issues if "pull_request" not in entry}
    if roadmap is not None and not is_roadmap(issues.get(roadmap, {})):
        raise Refused(f"#{roadmap} is not an open roadmap.")
    # Each open roadmap's sub-issues, closed ones included, in the roadmap's order.
    roadmaps = {number: listed(root, f"repos/{{owner}}/{{repo}}/issues/{number}/sub_issues?per_page=100")
                for number, entry in issues.items() if is_roadmap(entry) and has_open_sub_issues(entry)}
    parents = {entry["number"]: number for number, sub_issues in roadmaps.items() for entry in sub_issues}
    # The roadmaps of which claim would refuse one more sub-issue.
    full = {number for number, sub_issues in roadmaps.items() if len(roadmap_claims(sub_issues)) >= ROADMAP_CLAIMS}
    work = [entry for entry in machine_work(root).values() if entry.issue is not None]
    worked: dict[int, list[Work]] = {}
    for entry in work:
        worked.setdefault(entry.issue, []).append(entry)
    worktrees = {entry.issue: entry for entry in work if entry.worktree is not None}
    left: dict[str, int] = {}

    def leave(reason: str, entries: list[dict]) -> None:
        if entries:
            left[reason] = left.get(reason, 0) + len(entries)

    def claimed(entry: dict) -> bool:
        """Labelled, or with work that is not kept for the next claim (released_work), as claim decides."""
        return CLAIM_LABEL in label_names(entry) or (entry["number"] in worked and released_work(root, entry["number"], worked[entry["number"]]) is None)

    def free(entries: list[dict]) -> list[dict]:
        """The entries no rule of Claiming.md sets aside, counting the others by the first rule that does."""
        reasons = {
            "later": lambda entry: LATER_LABEL in label_names(entry),
            "claimed": claimed,
            "blocked": lambda entry: entry["issue_dependencies_summary"]["blocked_by"] > 0,
            "excluded": lambda entry: entry["number"] in exclude or entry["number"] in running,
            f"in a roadmap with {ROADMAP_CLAIMS} claims": lambda entry: parents.get(entry["number"]) in full,
        }
        kept = []
        for entry in entries:
            reason = next((name for name, applies in reasons.items() if applies(entry)), None)
            if reason is None:
                kept.append(entry)
            else:
                leave(reason, [entry])
        return kept

    def open_sub_issues(number: int) -> list[dict]:
        return [entry for entry in roadmaps.get(number, []) if entry["state"] == "open" and not is_roadmap(entry)]

    def roadmap_free(number: int) -> list[dict]:
        """The roadmap's free sub-issues by priority, then its order (the sort is stable)."""
        return sorted(free(open_sub_issues(number)), key=priority)

    if roadmap is not None:
        sub_issues = open_sub_issues(roadmap)
        held = [entry["number"] for entry in sub_issues if entry["number"] not in running
                and entry["number"] in worktrees and worktrees[entry["number"]].session]
        scope = {"name": f"roadmap #{roadmap}", "open": len(sub_issues), "held": len(held), "done": not sub_issues}
        candidates = roadmap_free(roadmap)
    elif only is not None:
        scope = {"name": "the issues " + ", ".join(f"#{number}" for number in only)}
        candidates = sorted(free([issues[n] for n in only if n in issues and not is_roadmap(issues[n])]), key=backlog_rank)
    else:
        scope = {"name": "the backlog" + (f" outside roadmap #{outside}" if outside is not None else "")}
        alone = free([entry for number, entry in issues.items() if number not in parents and not is_roadmap(entry)])
        nexts = []
        for number in roadmaps:
            if number != outside:
                ranked = roadmap_free(number)
                nexts.extend(ranked[:1])
                leave("after its roadmap's next sub-issue", ranked[1:])
        flow = [entry for entry in alone + nexts if FLOW_LABEL in label_names(entry) and BUG_LABEL not in label_names(entry)]
        leave("flow work", flow)
        candidates = sorted([entry for entry in alone + nexts if entry not in flow], key=backlog_rank)

    available = available_memory()
    print(json.dumps({
        "at": int(time.time()),
        "room": {"free": available > ROOM_MEMORY_GB, "available_gb": round(available, 1), "needed_gb": ROOM_MEMORY_GB},
        "scope": scope,
        "candidates": [{"number": entry["number"], "title": entry["title"], "labels": label_names(entry),
                        "roadmap": parents.get(entry["number"], 0)} for entry in candidates[:PICK_SHOWN]],
        "more": max(0, len(candidates) - PICK_SHOWN),
        "left_out": left,
        "busy": [{"issue": number, "worktree": str(entry.worktree), "session": entry.session, "files": busy_files(entry.worktree)}
                 for number, entry in sorted(worktrees.items()) if number in issues and number not in running],
    }))
    return 0


def is_roadmap(entry: dict) -> bool:
    return ROADMAP_LABEL in label_names(entry)


def has_open_sub_issues(entry: dict) -> bool:
    summary = entry["sub_issues_summary"]
    return summary["completed"] < summary["total"]


def priority(entry: dict) -> int:
    """The issue's place by its priority label: high, medium, low, then none."""
    labels = label_names(entry)
    return next((place for place, label in enumerate(PRIORITY_LABELS) if label in labels), len(PRIORITY_LABELS))


def backlog_rank(entry: dict) -> tuple[int, bool, int]:
    """Outside a roadmap's order: priority, then bugs before features, then age."""
    return priority(entry), BUG_LABEL not in label_names(entry), entry["number"]


def busy_files(worktree: Path) -> list[str] | None:
    """The files the worktree changes against its merge base with origin/master, committed or not, and its untracked files;
    a renamed file counts under both names. None for a worktree git still lists whose directory is gone."""
    try:
        changed = git(worktree, "-c", "core.quotePath=false", "diff", "--name-only", "--no-renames", "--merge-base", "origin/master")
        untracked = git(worktree, "-c", "core.quotePath=false", "ls-files", "--others", "--exclude-standard")
    except FileNotFoundError:
        return None
    return sorted({*changed.splitlines(), *untracked.splitlines()})


def available_memory() -> float:
    """The available memory in GB."""
    available = re.search(r"^MemAvailable:\s+(\d+) kB$", Path("/proc/meminfo").read_text(), re.MULTILINE)
    return int(available.group(1)) / 1024 ** 2


# git and gh


def carry(root: Path) -> int:
    """Prints the merges of earlier batch runs that no design review read and no open take holds, and records the take."""
    ledger = root / ".git" / CARRY_LEDGER
    with open(ledger, "a+", encoding="utf-8") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        now = time.time()
        takes = [json.loads(line) for line in ledger.read_text(encoding="utf-8").splitlines() if line.strip()]
        since = takes[0]["at"] if takes else now
        unread: dict[int, dict] = {}
        settled: set[str] = set()
        for result in batch_results(root / ".git" / BATCH_RESULTS, since):
            for entry in result.get("results", []):
                if entry.get("status") == "merged":
                    unread[entry["issue"]] = {"issue": entry["issue"], "pr": entry["pr"], "fable": bool(entry.get("fable"))}
            for review in result.get("designs", []):
                if review.get("verdict") != "failed":
                    for number in review.get("issues", []):
                        unread.pop(number, None)
            settled.add((result.get("carry") or {}).get("token"))
        for take in takes:
            if take["token"] not in settled and now - take["at"] < TAKE_HOURS * 3600:
                for number in take["issues"]:
                    unread.pop(number, None)
        token = uuid.uuid4().hex
        lock.write(json.dumps({"token": token, "at": now, "issues": list(unread)}) + "\n")
    print(json.dumps({"token": token, "merges": list(unread.values())}))
    return 0


def batch_results(records: Path, since: float) -> list[dict]:
    """Runs first recorded at or after since, in publication order, including incomplete runs."""
    published = []
    for path in records.glob("*.json"):
        with contextlib.suppress(ValueError, OSError, KeyError):
            record = json.loads(path.read_text(encoding="utf-8"))
            first = datetime.fromisoformat(record["timestamp"].replace("Z", "+00:00")).timestamp()
            if isinstance(record.get("result"), dict) and first >= since:
                published.append((first, record["result"]))
    return [result for _, result in sorted(published, key=lambda entry: entry[0])]


def in_checkout(root: Path, path: Path) -> Path:
    """The path as a comment names it: relative to the main checkout when it lies inside it, as a worktree does."""
    return path.relative_to(root) if path.is_relative_to(root) else path


def working_directory() -> Path:
    """Where a command runs git and gh: the shell's working directory, unless it is no checkout and this copy has the
    worktree its claim recorded, the copy in the issue's directory run from there or from a directory made in it; then
    that worktree, as if run from it, while it stands (a failed claim or cleanup can leave the record without it). Files
    given as arguments stay relative to the shell's working directory."""
    here = Path.cwd()
    recorded = COPY_DIRECTORY / WORKTREE_FILE
    if not recorded.is_file():
        return here
    worktree = Path(recorded.read_text(encoding="utf-8").strip())
    if not worktree.is_dir() or subprocess.run(["git", "rev-parse", "--git-dir"], cwd=here, capture_output=True).returncode == 0:
        return here
    return worktree


def main_checkout(directory: Path) -> Path:
    """The main checkout of the repository that contains the directory, from any of its worktrees."""
    return Path(git(directory, "rev-parse", "--path-format=absolute", "--git-common-dir")).parent


def worktree_root(directory: Path) -> Path:
    return Path(git(directory, "rev-parse", "--show-toplevel"))


def is_ancestor(directory: Path, ancestor: str, descendant: str) -> bool:
    return subprocess.run(["git", "merge-base", "--is-ancestor", ancestor, descendant], cwd=directory, capture_output=True).returncode == 0


def parent_issue(directory: Path, details: dict) -> dict:
    """The issue's parent, {} when it has none; the URL GitHub gives is followed as it is, so a parent in another repository is read where it lives."""
    url = details.get("parent_issue_url")
    return json.loads(gh(directory, "api", url)) if url else {}


def listed(directory: Path, endpoint: str) -> list[dict]:
    """Every entry of a paginated GitHub list, in GitHub's order (an issue's comments oldest first); with this --jq, gh prints one object per line."""
    return [json.loads(line) for line in gh(directory, "api", "--paginate", "--jq", ".[]", endpoint).splitlines()]


def label_names(entry: dict) -> list[str]:
    return [label["name"] for label in entry.get("labels", [])]


def git(directory: Path, *arguments: str) -> str:
    return subprocess.run(["git", *arguments], cwd=directory, check=True, capture_output=True, text=True).stdout.strip()


def gh(directory: Path, *arguments: str) -> str:
    """Runs gh in the directory; the copy in an issue's directory names the repository the claim recorded beside it, which
    gh needs where the directory is no checkout."""
    environment = {**os.environ, "GH_PROMPT_DISABLED": "1"}
    recorded = COPY_DIRECTORY / REPOSITORY_FILE
    if recorded.is_file():
        environment["GH_REPO"] = recorded.read_text(encoding="utf-8").strip()
    return subprocess.run(["gh", *arguments], cwd=directory, check=True, capture_output=True, text=True, env=environment).stdout.strip()


def with_retries(action):
    """Runs a git or gh call that reaches GitHub, retrying while GitHub answers with a server error."""
    for attempt in range(GITHUB_ATTEMPTS):
        try:
            return action()
        except subprocess.CalledProcessError as error:
            if attempt == GITHUB_ATTEMPTS - 1 or not is_server_error(error.stderr or ""):
                raise
            print(f"GitHub failed ({last_line(error)}); retrying.", file=sys.stderr, flush=True)
            time.sleep(GITHUB_PAUSE_SECONDS)


def is_server_error(stderr: str) -> bool:
    pattern = r"(?:HTTP|error:?)\s*5\d\d\b|Internal Server Error|Bad Gateway|Service Unavailable|Gateway Time-?out|timed out"
    return re.search(pattern, stderr, re.IGNORECASE) is not None


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
