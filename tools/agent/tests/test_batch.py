"""Unit tests for tools/agent/batch.py: orchestration decisions with stubbed subprocesses and a virtual clock,
plus direct subprocess supervision, GitHub merge recovery, issue.carry round-trip, and worktree lookup (#3833)."""
from __future__ import annotations

import asyncio
import contextlib
import io
import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

from tools.agent import batch, issue

ROADMAP = 100
TOOK = {"Carry": 60, "Pick": 60, "Scout": 10, "Issue": 3600, "Design": 600, "Close": 60}


class RunRecord:
    def __init__(self, result: dict, calls: list[dict], logs: list[str]) -> None:
        self.result = result
        self.calls = calls
        self.logs = logs

    def of(self, kind: str, **fields: object) -> list[dict]:
        return [c for c in self.calls if c["kind"] == kind and all(c.get(k) == v for k, v in fields.items())]

    def cycles(self) -> list[int]:
        return [c["issue"] for c in self.of("Issue")]

    def starts(self) -> list[int]:
        """Each unique issue started, in start order."""
        return list(dict.fromkeys(self.cycles()))

    def during(self, call: dict, kind: str) -> list[dict]:
        return [c for c in self.of(kind) if call["start"] <= c["start"] < call["end"]]

    def after(self, call: dict, *kinds: str) -> list[dict]:
        return [c for c in self.calls if c["kind"] in kinds and c["start"] >= call["end"]]


def picks(*issues: int, **fields: object) -> list[dict]:
    return [{"issue": n, **fields} for n in issues]


def carried(*issues: int, fable: int = 0) -> dict:
    return {"token": "T", "merges": [{"issue": n, "pr": n + 1000, "fable": i < fable} for i, n in enumerate(issues)]}


def _flag(cmd: list[str], name: str) -> str | None:
    return cmd[cmd.index(name) + 1] if name in cmd else None


def run_batch(case: dict, root: Path | None = None) -> RunRecord:
    """Drive BatchRunner with stubbed subprocesses and a deterministic virtual clock."""
    args = case.get("args", {})
    config = batch.Config(
        roadmap=args.get("roadmap"),
        issues=list(args.get("issues") or []),
        max_merges=args.get("max"),
        lanes=args.get("lanes", 2),
        backlog=args.get("backlog", True),
    )
    pick_queues = {k: list(v) for k, v in (case.get("picks") or {}).items()}
    scout_queues = {k: list(v) for k, v in (case.get("scouts") or {}).items()}
    cycle_queues = {int(k): list(v) for k, v in (case.get("cycles") or {}).items()}
    design_queue = list(case.get("designs") or [])
    close_queue = list(case.get("closes") or [])
    carry_spec = case.get("carry", {"token": "take", "merges": []})
    gh_merged = dict(case.get("gh_merged") or {})
    worktrees = dict(case.get("worktrees") or {})

    now = float(case.get("now", 0.0))
    seq = 0
    pending: list[tuple[float, int, asyncio.Future, object]] = []
    calls: list[dict] = []
    logs: list[str] = []
    session_counter = 0

    def next_session_id() -> str:
        nonlocal session_counter
        session_counter += 1
        return f"s{session_counter}"

    async def schedule(duration: float, value_or_exc: object, call: dict | None = None) -> object:
        nonlocal seq
        loop = asyncio.get_running_loop()
        fut = loop.create_future()
        seq += 1
        end = now + duration
        if call is not None:
            call["end"] = end
        pending.append((end, seq, fut, value_or_exc))
        return await fut

    async def fake_sleep(seconds: float) -> None:
        call = {"kind": "Sleep", "start": now, "seconds": seconds}
        calls.append(call)
        await schedule(seconds, None, call)

    async def fake_run_command(cmd: list[str], cwd: Path) -> tuple[int, str, str]:
        if len(cmd) >= 3 and cmd[2] == "carry":
            call = {"kind": "Carry", "start": now}
            calls.append(call)
            if carry_spec is None or (isinstance(carry_spec, dict) and carry_spec.get("fail")):
                return await schedule(TOOK["Carry"], (1, "", "carry failed"), call)
            if isinstance(carry_spec, dict) and "printed" in carry_spec:
                return await schedule(TOOK["Carry"], (0, carry_spec["printed"], ""), call)
            return await schedule(TOOK["Carry"], (0, json.dumps(carry_spec), ""), call)

        if len(cmd) >= 3 and cmd[2] == "pick":
            scope = "backlog" if "--outside" in cmd else "own"
            pick_args = " ".join(cmd[3:])
            q = pick_queues.get(scope, [])
            spec = q.pop(0) if q else {}
            call = {"kind": "Pick", "start": now, "scope": scope, "command": pick_args}
            calls.append(call)
            if spec is None or spec.get("fail"):
                return await schedule(TOOK["Pick"], (1, "", "pick failed"), call)
            took = spec.get("took", TOOK["Pick"])
            if "printed" in spec:
                return await schedule(took, (0, spec["printed"], ""), call)
            at = spec.get("at", int(now + took))
            if "candidates" in spec:
                cands = spec["candidates"]
            elif spec.get("issue"):
                cands = [{"number": spec["issue"], "title": f"T{spec['issue']}", "labels": spec.get("labels", []), "roadmap": spec.get("roadmap", 0)}]
            else:
                cands = []
            payload = {
                "at": at,
                "room": {"free": spec.get("room", True)},
                "scope": {"open": spec.get("open", 0), "held": spec.get("held", 0), "done": spec.get("done", False)},
                "candidates": cands,
                "more": spec.get("more", 0),
                "busy": spec.get("busy", []),
            }
            if "reason" in spec:
                payload["reason"] = spec["reason"]
            # Remember optional inline scout judgement from pick spec when no explicit scouts queue is set.
            if cands and ("skipped" in spec or "scout" in spec):
                scout_queues.setdefault(scope, []).append(spec.get("scout") or {
                    "issue": 0 if any(s.get("owner") for s in spec.get("skipped", [])) else spec.get("issue", 0),
                    "skipped": spec.get("skipped", []),
                    **({"reason": spec["reason"]} if "reason" in spec else {}),
                })
            call["spec"] = spec
            return await schedule(took, (0, json.dumps(payload), ""), call)

        if cmd[:3] == ["gh", "issue", "view"]:
            issue_num = int(cmd[3])
            pr_info = gh_merged.get(issue_num)
            if pr_info:
                return 0, json.dumps({"state": "CLOSED", "closedByPullRequestsReferences": [{"number": pr_info["number"]}]}), ""
            return 0, json.dumps({"state": "OPEN", "closedByPullRequestsReferences": []}), ""

        if cmd[:3] == ["gh", "pr", "view"]:
            pr_num = int(cmd[3])
            match = next((info for info in gh_merged.values() if isinstance(info, dict) and info.get("number") == pr_num), None)
            return 0, json.dumps({"mergedAt": match["mergedAt"] if match else None}), ""

        raise AssertionError(f"unexpected command: {cmd}")

    async def fake_run_claude(cmd: list[str], *, cwd: Path, session_id: str | None, max_seconds: float, rules: str | None = None) -> batch.ClaudeOutcome:
        agent = _flag(cmd, "--agent")
        model = _flag(cmd, "--model")
        prompt = cmd[2]
        resume = _flag(cmd, "--resume")

        if agent == "retrosharp-scout":
            # Identify scope from the most recent Pick call.
            last_pick = next(c for c in reversed(calls) if c["kind"] == "Pick")
            scope = last_pick["scope"]
            q = scout_queues.get(scope)
            spec = q.pop(0) if q else None
            call = {"kind": "Scout", "start": now, "scope": scope, "model": model}
            calls.append(call)
            if spec is None:
                # Choose the first candidate from the pick spec.
                p_spec = last_pick.get("spec") or {}
                chosen = p_spec.get("issue") or (p_spec["candidates"][0]["number"] if p_spec.get("candidates") else 0)
                ans = {"issue": chosen, "skipped": []}
                return await schedule(TOOK["Scout"], batch.ClaudeOutcome(0, json.dumps({"structured_output": ans}), "", True), call)
            if spec.get("fail"):
                return await schedule(TOOK["Scout"], RuntimeError("scout failed"), call)
            if spec.get("no_output"):
                return await schedule(TOOK["Scout"], batch.ClaudeOutcome(1, "", "err", False), call)
            ans = {"issue": spec.get("issue", 0), "skipped": spec.get("skipped", []), **({"reason": spec["reason"]} if "reason" in spec else {})}
            return await schedule(spec.get("took", TOOK["Scout"]), batch.ClaudeOutcome(0, json.dumps({"structured_output": ans}), "", True), call)

        if prompt.startswith("/issue ") or prompt == batch.RESUME_PROMPT:
            if prompt.startswith("/issue "):
                issue_num = int(prompt.split()[1])
            else:
                issue_num = next(c["issue"] for c in reversed(calls) if c["kind"] == "Issue" and c.get("session_id") == resume)
            q = cycle_queues.get(issue_num, [])
            spec = q.pop(0) if q else {}
            call = {"kind": "Issue", "start": now, "issue": issue_num, "model": model, "resume": resume, "session_id": session_id}
            calls.append(call)
            if case.get("on_issue"):
                case["on_issue"](issue_num)
            if spec is None:
                return await schedule(TOOK["Issue"], batch.ClaudeOutcome(1, json.dumps({"is_error": True, "api_error_status": 429, "result": "You've hit your weekly limit · resets Dec 9, 11pm"}), "", False), call)
            took = spec.get("took", TOOK["Issue"])
            if spec.get("fail_exc"):
                return await schedule(took, RuntimeError(spec["fail_exc"]), call)
            output = spec.get("output", True)
            started = spec.get("started", spec.get("session", True) is not None)
            stalled = spec.get("stalled", False)
            if not output:
                status = spec.get("status", "failed")
                is_limit = status == "died"
                kill_reason = spec.get("summary") if stalled else None
                result_text = "" if stalled else ("You've hit your weekly limit · resets Dec 9, 11pm" if is_limit else spec.get("summary", ""))
                payload = {"structured_output": None, "is_error": is_limit, "api_error_status": 429 if is_limit else spec.get("api_error_status"), "result": result_text}
                stdout = json.dumps(payload) if started else ""
                if spec.get("status") == "merged":
                    merged_at = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(now + took))
                    gh_merged[issue_num] = {"number": spec.get("pr", issue_num), "mergedAt": merged_at}
                return await schedule(took, batch.ClaudeOutcome(1, stdout, spec.get("stderr", ""), started, stalled, kill_reason), call)
            structured = {
                "status": spec.get("status", "merged"),
                "pr": spec.get("pr", issue_num if spec.get("status", "merged") == "merged" else 0),
                "summary": spec.get("summary", ""),
                "newIssues": spec.get("newIssues", []),
                **({"pieces": spec["pieces"]} if "pieces" in spec else {}),
                **({"question": spec["question"]} if "question" in spec else {}),
            }
            return await schedule(took, batch.ClaudeOutcome(0, json.dumps({"structured_output": structured}), "", started), call)

        if "Every sub-issue of RetroSharp roadmap" in prompt:
            spec = close_queue.pop(0) if close_queue else {}
            call = {"kind": "Close", "start": now, "model": model}
            calls.append(call)
            ans = {"summary": spec.get("summary", "done"), "newIssues": spec.get("newIssues", [])}
            return await schedule(spec.get("took", TOOK["Close"]), batch.ClaudeOutcome(0, json.dumps({"structured_output": ans}), "", True), call)

        # Design review
        spec = design_queue.pop(0) if design_queue else {}
        call = {"kind": "Design", "start": now, "model": model, "prompt": prompt}
        calls.append(call)
        took = spec.get("took", TOOK["Design"])
        if spec.get("fail"):
            return await schedule(took, RuntimeError("design failed"), call)
        ans = {
            "verdict": spec.get("verdict", "continue"),
            "filed": spec.get("filed", []),
            "blocked": spec.get("blocked", []),
            "closed": spec.get("closed", []),
            "notice": spec.get("notice", ""),
        }
        return await schedule(took, batch.ClaudeOutcome(0, json.dumps({"structured_output": ans}), "", True), call)

    def fake_worktree(r: Path, n: int) -> str | None:
        if n in worktrees:
            return worktrees[n]
        return f"/worktrees/{n}"

    deps = batch.Deps(
        run_command=fake_run_command,
        run_claude=fake_run_claude,
        worktree_of=fake_worktree,
        now=lambda: now,
        sleep=fake_sleep,
        new_session_id=next_session_id,
        log=logs.append,
    )

    async def drive(run_root: Path) -> dict:
        nonlocal now
        loop = asyncio.get_running_loop()
        task = asyncio.create_task(batch.BatchRunner(run_root, config, deps).run())

        async def flush() -> None:
            steps = 0
            while steps < 25:
                f = loop.create_future()
                loop.call_soon(f.set_result, None)
                await f
                steps += 1

        while not task.done():
            await flush()
            if task.done():
                break
            pending[:] = [item for item in pending if not item[2].cancelled()]
            if not pending:
                raise AssertionError("deadlock: runner waits with no pending call or timer")
            pending.sort(key=lambda item: (item[0], item[1]))
            end, _, fut, value = pending.pop(0)
            now = end
            if not fut.cancelled():
                if isinstance(value, BaseException):
                    fut.set_exception(value)
                else:
                    fut.set_result(value)
        return await task

    if root is not None:
        result = asyncio.run(drive(root))
    else:
        with tempfile.TemporaryDirectory() as tmp:
            run_root = Path(tmp)
            (run_root / ".git").mkdir()
            result = asyncio.run(drive(run_root))
    return RunRecord(result, calls, logs)


class ResumeTests(unittest.TestCase):
    """A session ending without structured output and not merged is resumed once, unless it died on a usage limit."""

    def run_first(self, *answers: dict | None, worktrees: dict | None = None) -> RunRecord:
        return run_batch({"args": {"lanes": 1}, "picks": {"own": picks(1, 2)}, "cycles": {1: list(answers)}, "worktrees": worktrees or {}})

    def test_a_session_without_its_structured_output_is_resumed_once_and_the_run_goes_on(self) -> None:
        r = self.run_first({"status": "failed", "output": False}, {})
        self.assertEqual([1, 1, 2], r.cycles())
        self.assertEqual("s1", r.of("Issue")[1]["resume"])
        self.assertEqual(2, r.result["merged"])
        self.assertEqual([], r.result["resumable"])

    def test_the_log_names_why_a_session_is_resumed(self) -> None:
        stall = "session s1 stalled: no transcript of it changed for 20 min the machine was awake"
        r = self.run_first({"status": "failed", "output": False, "stalled": True, "summary": stall}, {})
        self.assertEqual([1, 1, 2], r.cycles())
        self.assertIn(stall, "\n".join(line for line in r.logs if "resuming" in line))

    def test_a_failure_the_session_returned_is_not_resumed(self) -> None:
        r = self.run_first({"status": "failed"})
        self.assertEqual([1], r.cycles())
        self.assertEqual([], r.result["resumable"])

    def test_a_resume_that_returns_no_result_lists_the_first_session(self) -> None:
        for resume in ({"status": "died", "output": False}, {"status": "failed", "output": False}, None,
                       {"status": "failed", "output": False, "session": None}):
            with self.subTest(resume=resume):
                r = self.run_first({"status": "failed", "output": False}, resume)
                self.assertEqual([1, 1], r.cycles())
                self.assertEqual([{"issue": 1, "session": "s1", "worktree": "/worktrees/1"}], r.result["resumable"])

    def test_a_session_that_died_on_a_usage_limit_is_not_resumed_but_listed_and_stops_the_run(self) -> None:
        r = self.run_first({"status": "died", "output": False})
        self.assertEqual([1], r.cycles())
        self.assertEqual([{"issue": 1, "session": "s1", "worktree": "/worktrees/1"}], r.result["resumable"])
        self.assertTrue(any("died" in s for s in r.result["stops"]))

    def test_non_429_output_mentioning_quota_or_rate_limit_is_resumed_not_treated_as_died(self) -> None:
        r = self.run_first({"status": "failed", "output": False, "summary": "The mutation quota and rate limit stayed under bound"}, {})
        self.assertEqual([1, 1, 2], r.cycles())
        self.assertEqual(2, r.result["merged"])

    def test_a_merge_recovered_from_github_is_not_resumed(self) -> None:
        r = self.run_first({"status": "merged", "output": False})
        self.assertEqual([1, 2], r.cycles())
        self.assertEqual(2, r.result["merged"])

    def test_a_session_that_never_started_is_not_resumed(self) -> None:
        r = self.run_first({"status": "failed", "output": False, "started": False})
        self.assertEqual([1], r.cycles())
        self.assertEqual([], r.result["resumable"])

    def test_a_session_that_left_no_worktree_is_not_listed(self) -> None:
        r = self.run_first({"status": "failed", "output": False}, {"status": "died", "output": False}, worktrees={1: None})
        self.assertEqual([1, 1], r.cycles())
        self.assertEqual([], r.result["resumable"])


class BacklogTests(unittest.TestCase):
    """A roadmap lane with no free sub-issue carries a backlog issue while the roadmap is being worked on."""

    def test_a_sub_issue_held_by_another_session_lets_a_lane_carry_the_backlog(self) -> None:
        for lanes in (1, 2):
            with self.subTest(lanes=lanes):
                r = run_batch({"args": {"roadmap": ROADMAP, "lanes": lanes},
                               "picks": {"own": [{"open": 1, "held": 1}], "backlog": picks(7)}})
                self.assertEqual([7], r.starts())
                self.assertTrue(r.result["results"][0]["backlog"])

    def test_with_nothing_held_or_running_the_run_stops_without_a_backlog_pick(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1}, "picks": {"own": [{"open": 1, "held": 0, "reason": "R-own"}]}})
        self.assertEqual([], r.of("Pick", scope="backlog"))
        self.assertIn("R-own", r.result["stops"][0])

    def test_a_run_without_backlog_takes_no_backlog_pick(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1, "backlog": False}, "picks": {"own": [{"open": 1, "held": 1}]}})
        self.assertEqual([], r.of("Pick", scope="backlog"))
        self.assertEqual([], r.cycles())

    def test_an_empty_backlog_stops_the_run_with_both_picks_reasons(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1},
                       "picks": {"own": [{"open": 1, "held": 1, "reason": "R-own"}], "backlog": [{"reason": "R-backlog"}]}})
        self.assertEqual([], r.cycles())
        self.assertIn("R-own", r.result["stops"][0])
        self.assertIn("R-backlog", r.result["stops"][0])

    def test_an_idle_lane_carries_the_backlog_while_the_other_lane_runs_a_sub_issue(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP}, "picks": {"own": [{"issue": 1}, {"reason": "R"}], "backlog": picks(8)}})
        self.assertEqual([1, 8], r.starts())
        self.assertEqual([8], [x["issue"] for x in r.result["results"] if x.get("backlog")])

    def test_a_lane_without_backlog_stays_idle_from_its_empty_pick_to_its_end_over_its_empty_re_picks(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "backlog": False},
                       "picks": {"own": [{"issue": 1}, {"reason": "R"}, {"reason": "R2"}]}})
        [stretch] = r.result["idle"]
        self.assertEqual(2, stretch["lane"])
        self.assertIn("R; ", stretch["why"])
        self.assertIn("picks found nothing, the last:", stretch["why"])


class PickTests(unittest.TestCase):
    """Direct issue.py pick calls, zero-scout fast paths, scout validation, pagination, and CLI argument parsing."""

    def test_a_backlog_pick_runs_without_scope_and_excludes_handled(self) -> None:
        r = run_batch({"args": {"lanes": 1, "max": 2}, "picks": {"own": picks(1, 2)}})
        self.assertEqual(["", "--exclude 1"], [c["command"] for c in r.of("Pick")])

    def test_a_roadmap_run_picks_in_its_roadmap_and_its_backlog_pick_outside_it(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1}, "picks": {"own": [{"open": 1, "held": 1}], "backlog": picks(7)}})
        self.assertEqual([f"--roadmap {ROADMAP}"], [c["command"] for c in r.of("Pick", scope="own")][:1])
        self.assertEqual([f"--outside {ROADMAP}"], [c["command"] for c in r.of("Pick", scope="backlog")][:1])

    def test_a_run_over_named_issues_picks_among_them_and_ends_when_none_is_left(self) -> None:
        named = list(range(11, 18))
        r = run_batch({"args": {"issues": named, "lanes": 1}, "picks": {"own": picks(*named)}})
        self.assertEqual(named, r.starts())
        listed = "--issues " + " ".join(map(str, named))
        self.assertEqual([listed, f"{listed} --exclude 11"], [c["command"] for c in r.of("Pick")][:2])
        self.assertEqual(["nothing is free"], r.result["stops"])

    def test_empty_candidates_and_no_room_skip_the_scout_entirely(self) -> None:
        r = run_batch({"args": {"lanes": 2}, "picks": {"own": [{"issue": 1}, {"issue": 2, "room": False}, {"candidates": []}]}})
        # Only pick #1 (with candidate 1) called scout; no-room and empty-candidates did not.
        self.assertEqual(1, len(r.of("Scout")))

    def test_invalid_pick_json_or_unknown_scout_choice_fails_the_pick(self) -> None:
        for case in (
            {"args": {"lanes": 1}, "picks": {"own": [{"printed": "not json"}]}},
            {"args": {"lanes": 1}, "picks": {"own": [{"printed": "{}"}]}},
            {"args": {"lanes": 1}, "picks": {"own": [{"fail": True}]}},
            {"args": {"lanes": 1}, "picks": {"own": picks(2)}, "scouts": {"own": [{"issue": 99}]}},
            {"args": {"lanes": 1}, "picks": {"own": picks(2)}, "scouts": {"own": [{"no_output": True}]}},
        ):
            with self.subTest(case=case):
                r = run_batch(case)
                self.assertEqual([], r.cycles())
                self.assertEqual(["the picker failed"], r.result["stops"])

    def test_scout_skipping_all_candidates_paginates_when_more_follow(self) -> None:
        r = run_batch({
            "args": {"lanes": 1, "max": 1},
            "picks": {"own": [{"issue": 1, "more": 1}, {"issue": 2, "more": 0}]},
            "scouts": {"own": [{"issue": 0, "skipped": [{"issue": 1, "why": "busy", "owner": False}]}, {"issue": 2}]},
        })
        self.assertEqual([2], r.cycles())
        self.assertEqual(["", "--exclude 1"], [c["command"] for c in r.of("Pick")])

    def test_parse_args_and_issues_validation(self) -> None:
        self.assertEqual([11, 12, 13], batch.parse_args(["--issues", "#11, #12", "13"]).issues)
        self.assertFalse(batch.parse_args(["--roadmap", "10", "--no-backlog"]).backlog)
        for bad in (["--issues"], ["--issues", "none"], ["--issues", "11, 12x"], ["--roadmap", "10", "--issues", "7"], ["--roadmap", "0"], ["--max", "0"]):
            with self.subTest(bad=bad), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                batch.parse_args(bad)


class IdleTests(unittest.TestCase):
    """Idle lane waits IDLE_SECONDS via asyncio, waking immediately when the other lane finishes."""

    def test_an_idle_lane_picks_again_after_the_interval_and_carries_what_was_freed_meanwhile(self) -> None:
        r = run_batch({"picks": {"own": [{"issue": 1}, {"reason": "R"}, {"issue": 2}]}})
        self.assertEqual([1, 2], r.cycles())
        sleeps = r.of("Sleep")
        self.assertEqual(batch.IDLE_SECONDS, sleeps[0]["seconds"])
        self.assertLess(r.of("Issue", issue=2)[0]["start"], r.of("Issue", issue=1)[0]["end"])

    def test_an_idle_lane_wakes_immediately_when_the_other_lane_finishes(self) -> None:
        r = run_batch({"args": {"max": 2}, "picks": {"own": [{"issue": 1}, {"reason": "R"}, {"issue": 2}]},
                       "cycles": {1: [{"took": 100}]}})
        # Lane 2 started sleeping at t=130, lane 1 finished #1 at t=170 (well before 130+540).
        self.assertEqual([1, 2], r.cycles())
        self.assertLess(r.of("Issue", issue=2)[0]["start"], batch.IDLE_SECONDS)

    def test_without_room_a_lane_starts_nothing_beside_the_other_lanes_session(self) -> None:
        # First pick has room=False with no running session: lane 1 alone still starts #1.
        r = run_batch({"picks": {"own": [{"issue": 1, "room": False}, {"issue": 2, "room": False}, {"issue": 2}]}})
        self.assertEqual([1, 2], r.cycles())
        self.assertEqual("no room", r.result["idle"][0]["why"])

    def test_an_idle_stretch_ends_when_its_lane_meets_the_merge_cap_not_at_the_end_of_the_run(self) -> None:
        r = run_batch({"args": {"max": 2}, "picks": {"own": [{"issue": 1}, {"reason": "R"}, {"issue": 2}]},
                       "cycles": {1: [{"took": 300}]}})
        [stretch] = r.result["idle"]
        self.assertEqual(2, stretch["lane"])
        self.assertEqual("R", stretch["why"])
        self.assertLess(stretch["to"], r.of("Issue", issue=2)[0]["end"])


class DesignReviewTests(unittest.TestCase):
    """Periodic reviews, trajectory alarms holding lanes, and roadmap closing check."""

    def test_repeated_splits_without_a_merge_do_not_escape_all_review(self) -> None:
        cycles = {n: [{"status": "split", "newIssues": [n + 1, 200 + n], "pieces": [n + 1, 200 + n]}] for n in range(1, 13)}
        picks_growing = [{"issue": n, "open": 5 + n} for n in range(1, 13)]
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1}, "picks": {"own": picks_growing}, "cycles": cycles})
        self.assertEqual([r.of("Issue")[i]["end"] for i in (5, 11)], [review["start"] for review in r.of("Design")])
        self.assertEqual(["no progress", "no progress"], [alarm.partition(":")[0] for alarm in r.result["alarms"]])

    def test_a_merge_between_short_split_runs_breaks_the_streak(self) -> None:
        cycles = {n: [{"status": "split", "pieces": [100 + n]}] for n in (1, 2, 3, 5, 6, 7)}
        r = run_batch({"args": {"lanes": 1}, "picks": {"own": picks(*range(1, 8))}, "cycles": cycles})
        self.assertEqual([], r.result["alarms"])

    def test_an_updated_checkpoint_cannot_reopen_an_already_reviewed_merge(self) -> None:
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (root / ".git").mkdir()

        def take():
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                issue.carry(root)
            return json.loads(out.getvalue())

        take()
        now = time.time() + 1
        first = {"issue": 1, "pr": 11, "status": "merged"}
        second = {"issue": 2, "pr": 12, "status": "merged"}
        active = batch.write_run_record(root, {"results": [first], "designs": []}, now)
        taken = take()
        self.assertEqual([1], [m["issue"] for m in taken["merges"]])
        batch.write_run_record(root, {"results": [], "designs": [{"issues": [1], "verdict": "continue"}],
                                      "carry": {"token": taken["token"], "issues": [1]}}, now + 1)
        batch.write_run_record(root, {"results": [first, second], "designs": []}, now + 2, active)
        self.assertEqual([2], [m["issue"] for m in take()["merges"]])

    def assert_held(self, r: RunRecord, after_cycle: int) -> dict:
        [review] = r.of("Design")
        self.assertEqual(r.of("Issue")[after_cycle - 1]["end"], review["start"])
        self.assertEqual([], r.during(review, "Pick"))
        return review

    def test_a_chain_alarm_holds_the_lanes_until_its_design_review_returns(self) -> None:
        for lanes in (1, 2):
            with self.subTest(lanes=lanes):
                r = run_batch({"args": {"lanes": lanes}, "picks": {"own": picks(1, 2)},
                               "cycles": {1: [{"newIssues": [2]}], 2: [{"newIssues": [3]}]}})
                review = self.assert_held(r, 2)
                self.assertEqual(1, len(r.result["alarms"]))
                self.assertNotEqual([], r.after(review, "Pick"))

    def test_a_review_that_says_stop_or_fails_after_an_alarm_stops_the_run(self) -> None:
        for answer, verdict in (({"verdict": "stop", "notice": "N"}, "stop"), ({"fail": True}, "failed")):
            with self.subTest(verdict=verdict):
                r = run_batch({"args": {"lanes": 1}, "picks": {"own": picks(1, 2, 4)}, "designs": [answer],
                               "cycles": {1: [{"newIssues": [2]}], 2: [{"newIssues": [3]}]}})
                review = self.assert_held(r, 2)
                self.assertEqual([], r.after(review, "Pick", "Issue"))
                self.assertEqual(verdict, r.result["designs"][0]["verdict"])

    def test_an_alarm_raised_during_a_periodic_review_holds_the_lanes_until_the_review_that_reads_it_returns(self) -> None:
        for lanes in (1, 2):
            with self.subTest(lanes=lanes):
                r = run_batch({"args": {"lanes": lanes, "max": 12}, "picks": {"own": picks(*range(1, 11))},
                               "cycles": {8: [{"newIssues": [9]}], 9: [{"newIssues": [99]}]}, "designs": [{"took": 20000}]})
                periodic, alarmed = r.of("Design")
                [ninth] = r.of("Issue", issue=9)
                self.assertGreater(periodic["end"], ninth["end"], "the periodic review no longer outlasts the alarm")
                self.assertEqual(1, len(r.result["alarms"]))
                self.assertEqual([], [p for p in r.of("Pick") if ninth["end"] <= p["start"] < alarmed["end"]])

    def test_a_periodic_review_after_eight_merges_does_not_hold_the_lanes(self) -> None:
        r = run_batch({"args": {"lanes": 1, "max": 9}, "picks": {"own": picks(*range(1, 10))}})
        [review] = r.of("Design")
        self.assertEqual(r.of("Issue")[7]["end"], review["start"])
        self.assertNotEqual([], r.during(review, "Pick"))
        self.assertEqual([], r.result["alarms"])

    def test_more_than_seven_new_issues_per_ten_merges_holds_the_lanes(self) -> None:
        cycles = {n: [{"newIssues": [100 + n]}] for n in range(1, 6)}
        r = run_batch({"args": {"lanes": 1}, "picks": {"own": picks(*range(1, 6))}, "cycles": cycles})
        self.assert_held(r, 5)
        self.assertEqual(1, len(r.result["alarms"]))

    def test_the_pieces_of_a_split_raise_no_alarm(self) -> None:
        for name, cycles, issues in (
            ("chain", {1: [{"status": "split", "newIssues": [2], "pieces": [2]}], 2: [{"newIssues": [3], "pieces": [3]}]}, (1, 2, 3)),
            ("growth", {n: [{"newIssues": [100 + n], "pieces": [100 + n]}] for n in range(1, 6)}, tuple(range(1, 6))),
        ):
            with self.subTest(name):
                r = run_batch({"args": {"lanes": 1}, "picks": {"own": picks(*issues)}, "cycles": cycles})
                self.assertEqual([], r.result["alarms"])
                self.assertEqual([], [d for d in r.of("Design") if d["start"] < r.of("Issue")[-1]["end"]])

    def test_an_issue_a_piece_finds_raises_the_chain_alarm(self) -> None:
        r = run_batch({"args": {"lanes": 1}, "picks": {"own": picks(1, 2)},
                       "cycles": {1: [{"newIssues": [2], "pieces": [2]}], 2: [{"newIssues": [3]}]}})
        self.assert_held(r, 2)
        self.assertEqual(1, len(r.result["alarms"]))

    def test_the_design_review_prompt_does_not_ask_to_label_alarm_pieces_model_fable(self) -> None:
        scenarios = (
            ("chain", {"args": {"lanes": 1}, "picks": {"own": picks(1, 2)}, "cycles": {1: [{"newIssues": [2]}], 2: [{"newIssues": [3]}]}}),
            ("growth", {"args": {"lanes": 1}, "picks": {"own": picks(*range(1, 6))}, "cycles": {n: [{"newIssues": [100 + n]}] for n in range(1, 6)}}),
        )
        for kind, config in scenarios:
            with self.subTest(alarm=kind):
                r = run_batch(config)
                self.assertTrue(any(a.startswith(f"{kind}:") for a in r.result["alarms"]), f"the scenario no longer raises a {kind} alarm")
                [review] = r.of("Design")
                fable_lines = [line for line in review["prompt"].splitlines() if "model:fable" in line]
                self.assertEqual(1, len(fable_lines), fable_lines)
                line = fable_lines[0]
                self.assertIn('docs/workflow/Claiming.md "Labels"', line)
                self.assertIn("root-cause", line)
                self.assertNotIn("chain", line.lower())
                self.assertNotIn("growth", line.lower())
                self.assertNotIn("opened last", line.lower())

    def test_six_roadmap_merges_without_fewer_open_sub_issues_hold_the_lanes(self) -> None:
        stalled = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1}, "picks": {"own": picks(*range(1, 7), open=5)}})
        self.assert_held(stalled, 6)
        self.assertEqual(1, len(stalled.result["alarms"]))
        converging = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1},
                                "picks": {"own": [{"issue": n, "open": 7 - n} for n in range(1, 7)]}})
        self.assertEqual([], converging.result["alarms"])

    def test_the_closing_check_runs_when_the_roadmap_is_done_unless_a_review_ending_after_the_last_pick_filed_an_issue(self) -> None:
        for merges, filed, closes in ((4, [], 1), (4, [77], 0), (8, [77], 0)):
            with self.subTest(merges=merges, filed=filed):
                r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1},
                               "picks": {"own": [*picks(*range(1, merges + 1)), {"done": True}]},
                               "designs": [{"filed": filed, "took": 20000}]})
                [review] = r.of("Design")
                self.assertGreater(review["end"], r.of("Pick")[-1]["end"], "the review no longer ends after the last pick")
                self.assertEqual(closes, len(r.of("Close")))


class CarryTests(unittest.TestCase):
    """Unread merges of earlier runs are carried into the next design review and round-trip through issue.carry."""

    def test_merges_earlier_runs_left_unread_are_read_at_the_end_of_a_run_that_merged_none(self) -> None:
        r = run_batch({"args": {"lanes": 1}, "carry": carried(91, 92, 93, 94, 95, fable=3)})
        [take] = r.of("Carry")
        [review] = r.of("Design")
        self.assertEqual(0, take["start"])
        self.assertGreaterEqual(review["start"], r.of("Pick")[-1]["end"])
        self.assertEqual([91, 92, 93, 94, 95], r.result["designs"][0]["issues"])
        self.assertEqual("opus", review["model"])
        self.assertEqual({"token": "T", "issues": [91, 92, 93, 94, 95]}, r.result["carry"])

    def test_carried_merges_count_towards_the_eight_with_the_runs_own_and_come_first(self) -> None:
        r = run_batch({"args": {"lanes": 1, "max": 3}, "carry": carried(91, 92, 93, 94, 95), "picks": {"own": picks(1, 2, 3)}})
        [review] = r.of("Design")
        self.assertEqual(r.of("Issue")[2]["end"], review["start"])
        self.assertEqual([91, 92, 93, 94, 95, 1, 2, 3], r.result["designs"][0]["issues"])

    def test_eight_carried_merges_start_a_review_beside_the_first_picks(self) -> None:
        r = run_batch({"args": {"lanes": 1, "max": 1}, "carry": carried(*range(91, 99)), "picks": {"own": picks(1)}})
        review, *rest = r.of("Design")
        self.assertEqual(r.of("Carry")[0]["end"], review["start"])
        self.assertNotEqual([], r.during(review, "Pick"))
        self.assertEqual([], rest)

    def test_fewer_than_four_carried_and_none_merged_start_no_review(self) -> None:
        r = run_batch({"args": {"lanes": 1}, "carry": carried(91, 92, 93)})
        self.assertEqual([], r.of("Design"))
        self.assertEqual({"token": "T", "issues": [91, 92, 93]}, r.result["carry"])

    def test_a_take_that_fails_or_prints_no_object_carries_nothing_and_the_run_goes_on(self) -> None:
        for answer in ({"fail": True}, None, {"printed": "Traceback"}, {"merges": None}):
            with self.subTest(answer=answer):
                r = run_batch({"args": {"lanes": 1, "max": 4}, "carry": answer, "picks": {"own": picks(1, 2, 3, 4)}})
                self.assertEqual([1, 2, 3, 4], r.result["designs"][0]["issues"])
                self.assertIsNone(r.result["carry"])

    def test_the_merges_of_a_run_that_never_ends_are_read_by_issue_carry(self) -> None:
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (root / ".git").mkdir()
        taken: dict[int, list] = {}

        def take(issue_num: int) -> None:
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(0, issue.carry(root))
            taken[issue_num] = json.loads(out.getvalue())["merges"]

        run_batch({"now": time.time() + 10, "args": {"lanes": 1, "max": 2}, "picks": {"own": picks(10, 11)}, "on_issue": take}, root=root)
        self.assertEqual([], taken[10])
        self.assertEqual([{"issue": 10, "pr": 10, "fable": False}], taken[11])
        self.assertEqual(1, len(list((root / ".git" / issue.BATCH_RESULTS).glob("*.json"))))

    def test_completed_run_record_is_read_by_issue_carry(self) -> None:
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (root / ".git").mkdir()
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(0, issue.carry(root))
        r = run_batch({"now": time.time() + 10, "args": {"lanes": 1, "max": 2},
                       "picks": {"own": [{"issue": 10}, {"issue": 11, "labels": ["model:fable"]}]}}, root=root)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(0, issue.carry(root))
        taken = json.loads(out.getvalue())
        self.assertEqual([{"issue": 10, "pr": 10, "fable": False}, {"issue": 11, "pr": 11, "fable": True}], taken["merges"])
        self.assertEqual(2, r.result["merged"])


class ModelTests(unittest.TestCase):
    """model:fable issues run on Fable (resumes too); Design Reviews run cross-model."""

    def test_an_issue_marked_fable_runs_on_fable_its_resume_too_and_any_other_on_opus(self) -> None:
        r = run_batch({"args": {"lanes": 1}, "picks": {"own": [{"issue": 1, "labels": ["model:fable"]}, {"issue": 2}]},
                       "cycles": {1: [{"status": "failed", "output": False}, {}]}})
        self.assertEqual([(1, "fable"), (1, "fable"), (2, "opus")], [(c["issue"], c["model"]) for c in r.of("Issue")])
        self.assertEqual([True, False], [x.get("fable", False) for x in r.result["results"]])

    def test_the_design_review_runs_on_opus_when_most_merges_ran_on_fable_and_on_fable_otherwise(self) -> None:
        for on_fable, model in ((5, "opus"), (4, "fable")):
            with self.subTest(on_fable=on_fable):
                r = run_batch({"args": {"lanes": 1, "max": 8},
                               "picks": {"own": [{"issue": n, "labels": ["model:fable"] * (n <= on_fable)} for n in range(1, 9)]}})
                [review] = r.of("Design")
                self.assertEqual(model, review["model"])


class StopTests(unittest.TestCase):
    def test_a_failed_or_died_session_or_a_roadmap_issue_waiting_for_the_owner_stops_the_other_lane_too(self) -> None:
        for args, first in (({}, {"status": "failed"}), ({}, None), ({"roadmap": ROADMAP}, {"status": "owner"})):
            with self.subTest(first=first):
                r = run_batch({"args": args, "picks": {"own": picks(1, 2, 3)}, "cycles": {1: [first]}})
                self.assertEqual([1, 2], r.cycles())

    def test_a_roadmap_pick_that_skips_an_issue_for_the_owner_stops_the_run_with_the_question(self) -> None:
        r = run_batch({"args": {"roadmap": ROADMAP, "lanes": 1},
                       "picks": {"own": [{"issue": 7, "skipped": [{"issue": 7, "owner": True, "why": "Q"}]}]}})
        self.assertEqual(["#7 waits for the owner: Q"], r.result["stops"])

    def test_a_backlog_run_with_two_lanes_starts_its_six_merges_and_no_more(self) -> None:
        r = run_batch({"picks": {"own": picks(*range(1, 11))}})
        self.assertEqual(6, len(r.cycles()))
        self.assertEqual(6, r.result["merged"])


class SupervisionTests(unittest.TestCase):
    """Direct child-process supervision, sleep-safe stall detection, GitHub merge check, and machine_work lookup."""

    SLEEPS = "import time; time.sleep(60)"
    IGNORES_TERM = "import signal, time; signal.signal(signal.SIGTERM, signal.SIG_IGN); time.sleep(60)"

    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.projects = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.main_t = self.projects / "-repo" / "s1.jsonl"
        self.sub_t = self.projects / "-repo" / "s1" / "subagents" / "a.jsonl"
        self.sub_t.parent.mkdir(parents=True)
        for t in (self.main_t, self.sub_t):
            t.write_text("{}\n")
            os.utime(t, (time.time() - 7200,) * 2)

    def test_stalled_session_is_terminated_even_when_ignoring_sigterm(self) -> None:
        for code in (self.SLEEPS, self.IGNORES_TERM):
            with self.subTest(code=code):
                outcome = asyncio.run(batch.real_run_claude(
                    [sys.executable, "-c", code], cwd=self.root, session_id="s1", max_seconds=30,
                    projects=self.projects, stall_seconds=0.2, poll_seconds=0.02, stop_grace=0.2,
                ))
                self.assertTrue(outcome.stalled)
                self.assertIn("s1", outcome.kill_reason or "")
                self.assertFalse(outcome.started)

    def test_session_writing_main_or_subagent_transcript_is_not_killed_for_stall(self) -> None:
        for transcript in (self.main_t, self.sub_t):
            with self.subTest(transcript=transcript.name):
                # Child runs ~0.40s (> stall_seconds=0.25s) while refreshing the transcript every 0.08s.
                code = (
                    f"import json, pathlib, time\n"
                    f"p = pathlib.Path({str(transcript)!r})\n"
                    "p.touch(); time.sleep(0.08); p.touch(); time.sleep(0.08); p.touch(); time.sleep(0.08); p.touch(); time.sleep(0.08); p.touch(); time.sleep(0.08); p.touch()\n"
                    "print(json.dumps({'structured_output': {'status': 'merged', 'pr': 1, 'summary': 'ok', 'newIssues': []}}))\n"
                )
                outcome = asyncio.run(batch.real_run_claude(
                    [sys.executable, "-c", code], cwd=self.root, session_id="s1", max_seconds=30,
                    projects=self.projects, stall_seconds=0.25, poll_seconds=0.02, stop_grace=0.2,
                ))
                self.assertFalse(outcome.stalled)
                self.assertIsNone(outcome.kill_reason)
                self.assertTrue(outcome.started)
                structured, _, _ = batch.parse_claude_output(outcome)
                self.assertEqual("merged", structured["status"])

    def test_machine_sleep_does_not_trigger_stall_because_supervise_uses_monotonic_clock(self) -> None:
        # Advance wall clock by 2 hours after the first call while injected awake clock advances by 0.05s per poll.
        awake = [100.0]

        def fake_awake() -> float:
            awake[0] += 0.05
            return awake[0]

        code = "import json, time; time.sleep(0.15); print(json.dumps({'structured_output': {'ok': True}}))"
        real_time = time.time
        seen = [0]

        def jumping_wall() -> float:
            seen[0] += 1
            return real_time() + (7200 if seen[0] > 1 else 0)

        with mock.patch.object(batch.time, "time", jumping_wall):
            outcome = asyncio.run(batch.real_run_claude(
                [sys.executable, "-c", code], cwd=self.root, session_id="s1", max_seconds=30,
                projects=self.projects, stall_seconds=10.0, poll_seconds=0.02, stop_grace=0.2, monotonic=fake_awake,
            ))
        self.assertFalse(outcome.stalled)
        self.assertIsNone(outcome.kill_reason)

    def test_session_exceeding_timeout_is_terminated_as_non_stall(self) -> None:
        outcome = asyncio.run(batch.real_run_claude(
            [sys.executable, "-c", self.SLEEPS], cwd=self.root, session_id=None, max_seconds=0.15,
            projects=self.projects, stall_seconds=30, poll_seconds=0.02, stop_grace=0.2,
        ))
        self.assertFalse(outcome.stalled)
        self.assertIn("timed out", outcome.kill_reason or "")

    def test_check_github_merged_reads_closing_pr_references_and_checks_merge_time(self) -> None:
        launched = 1765670400.0  # 2025-12-14T00:00:00Z

        async def run_check(state: str, refs: list[dict], merged_at: dict[int, str | None]) -> int | None:
            async def fake_cmd(cmd: list[str], cwd: Path) -> tuple[int, str, str]:
                if cmd[:3] == ["gh", "issue", "view"]:
                    return 0, json.dumps({"state": state, "closedByPullRequestsReferences": refs}), ""
                if cmd[:3] == ["gh", "pr", "view"]:
                    return 0, json.dumps({"mergedAt": merged_at.get(int(cmd[3]))}), ""
                raise AssertionError(f"unexpected cmd: {cmd}")
            return await batch.check_github_merged(fake_cmd, self.root, 12, launched)

        self.assertIsNone(asyncio.run(run_check("OPEN", [{"number": 50}], {50: "2025-12-14T01:00:00Z"})))
        self.assertIsNone(asyncio.run(run_check("CLOSED", [{"number": 50}], {50: "2025-12-13T23:59:59Z"})))
        self.assertIsNone(asyncio.run(run_check("CLOSED", [{"number": 50}], {50: None})))
        self.assertEqual(51, asyncio.run(run_check(
            "CLOSED", [{"number": 50}, {"number": 51}],
            {50: "2025-12-13T23:59:59Z", 51: "2025-12-14T00:00:00Z"},
        )))

    def test_issue_worktree_reads_from_machine_work_without_globbing(self) -> None:
        # #3833: worktree comes directly from issue.machine_work, even outside .claude/worktrees.
        wt = Path("/elsewhere/wt-3831")
        work = {"agent/3831-fix": issue.Work("agent/3831-fix", 3831, ["agent/3831-fix"], worktree=wt)}
        with mock.patch.object(issue, "machine_work", return_value=work):
            self.assertEqual(str(wt), batch.issue_worktree(self.root, 3831))
            self.assertIsNone(batch.issue_worktree(self.root, 9999))

    def test_main_refuses_running_outside_main_checkout(self) -> None:
        other = Path(self.enterContext(tempfile.TemporaryDirectory()))
        with mock.patch.object(issue, "main_checkout", return_value=other), \
                contextlib.redirect_stderr(io.StringIO()) as err:
            code = batch.main(["--lanes", "1"])
        self.assertEqual(2, code)
        self.assertIn("main checkout", err.getvalue())


if __name__ == "__main__":
    unittest.main()
