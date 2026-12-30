# Claiming and publishing work

How to choose, claim, publish and clean up an issue, and its labels.

## Choosing and claiming work

Several sessions share this machine and repository. `tools/agent/issue.py`
claims, publishes and cleans up an issue's work (run `issue.py <command> --help`
for command details). Because the main checkout can be behind, run the copy on
`origin/master` from `/tmp/retrosharp-<issue>-<slug>` (`$TMP`), which `claim`
creates afresh and prints:

```bash
git fetch -q origin
mkdir -p /tmp/retrosharp-<issue>-<slug>
git show origin/master:tools/agent/issue.py > /tmp/retrosharp-<issue>-<slug>/issue.py
python3 /tmp/retrosharp-<issue>-<slug>/issue.py claim <issue> <slug>
```

When GitHub cannot be reached, claim by hand:

1. Skip any issue labelled `agent:claimed`, or with an existing worktree or
   branch of its number (`git fetch --prune`, `git worktree list`,
   `git branch -a`).
2. Label the issue `agent:claimed` and comment with the branch and worktree.
   Put `<!-- claim -->` alone on the first line so the gate can identify replies.
   Abandoned work loses its label, worktree, branches and `$TMP` via
   `issue.py cleanup <issue> --release` (add `--met <file>` when `master`
   already satisfies the issue).
3. Work in `.claude/worktrees/<issue>-<slug>` on `agent/<issue>-<slug>`, from a
   freshly fetched `origin/master`. Never edit, move or remove another
   session's worktree or branch.

Priority decides: `priority:high`, then `medium`, then `low`; within one
priority, bugs before features. Within a `roadmap`, follow its order, which
wins over bugs before features. An issue labelled `later` is parked by the
owner: do not start it unless asked.

Every new issue gets a `priority:*` label, or `later` when parked. Record
dependencies with `python3 $TMP/issue.py block <n> --by <blocker>` (adding
`--note-file <file>` when the issue needs something specific from the blocker).

## Publication

Run `issue.py publish --title <title> --body-file <file>` inside the worktree
on committed work (pass `--meets <n> <note file>` for any open blocked issue
whose acceptance the change's tests satisfy). It merges `origin/master`, runs
the serialized merge gate unless the version's `gate-<v>` passed on that code
with that master, pushes, adds net production lines to the PR body,
squash-merges, and closes the issue. Never merge by hand.

The version gate shows comments posted on the issue since its latest claim.
It skips the claimant's marked design and the roadmap state. Ordinary replies
from the same GitHub account still count. After the final gate, even a reused
pass, `publish` checks again before pushing. Unread comments stop it with
**exit 5**. Read the feedback in the job log or with `issue.py read <n>`.
After addressing it, repeat `publish` with `--ack-feedback`. This acknowledges
only the comment versions shown by the previous publication attempt. A new
reply or edit stops publication again.

Once no subagent works in the worktree, run `issue.py cleanup <issue>` from
outside the worktree to remove the worktree, branches and `$TMP`, and
fast-forward the main checkout.

- An issue with tests (documentation alone has none), a passing gate and a
  clean independent review is merged without asking again. The review is
  defect-first, by a reviewer without the author's context; for emitted code or
  target lowering it builds and probes the affected targets.
- Mark a new script executable with `git update-index --chmod=+x <path>`:
  this checkout ignores file modes.
- Never run `git config` in a worktree: it writes the configuration every
  checkout shares. Pass one-off settings with `git -c`.
- Update the parent roadmap before `cleanup`, which removes `$TMP` and its
  `issue.py`.

## Claude Code and batch

In Claude Code, `/issue <n>` runs the issue cycle in one session, with
`retrosharp-reviewer` (`.claude/agents/`) reviewing independently.

The batch runner (`python3 tools/agent/batch.py`) runs `/issue` directly on the
host over the backlog, a roadmap (`--roadmap <n>`), or named issues (`--issues
<n>...`) in up to two lanes (`--lanes 1|2`, `--max <n>`, `--no-backlog`),
calling `issue.py pick` and `issue.py carry` directly and using read-only
`retrosharp-scout` for candidate judgement. Backlog runs skip non-bug
`layer:workflow` issues, which run through `--roadmap` or `--issues`. Prefer
those agents to generic ones, which do not load `AGENTS.md`.

`batch.py` must be started from the main checkout in a terminal (it blocks for
the whole run, logging progress to stderr and printing the result JSON,
including `resumable`, to stdout). It supervises each `claude -p` session
directly (2-hour timeout, sleep-safe transcript stall detection, GitHub merge
verification, 1x resume) and runs cross-model Design Reviews beside the lanes
every 8 merges (carrying unread merges across runs via `issue.py carry`), at
run end when 4 or more unread merges remain, and immediately on trajectory
alarms (holding the lanes until the review returns).

## Roadmaps

A roadmap is an issue labelled `roadmap` whose body holds its goal and its done
condition: each line of the done condition is a command over a game, sample or
frozen copy in `benchmarks/` with its bound ("every sub-issue is closed" is not
a done condition). `batch.py` carries one with `--roadmap <n>`.

- Sub-issues use GitHub's native sub-issue order (`sub_issues` API; at most 100
  per roadmap, continuing in a successor roadmap if full). An issue belongs to
  one roadmap; cross-roadmap waits use `blocked_by`. Read the roadmap's body,
  sub-issues, and state comment with `python3 $TMP/issue.py roadmap-state
  <roadmap>`, and confirm against `master` what the state comment says of your
  area.
- The next sub-issue is the first open one by priority and roadmap order with
  no open blocker. Skip any sub-issue held by another session and what it
  blocks. At most two sub-issues of a roadmap may be claimed at once (`claim`
  exits 3 on a third).
- An issue joins the roadmap, by your own technical choice, when the done
  condition does not hold without it (a split part or follow-up included): its
  comment names the done-condition line, the game, sample or frozen copy that
  shows the case, and the measuring command. A split part that fails that test
  is not filed (the build error says what to write instead, and a line goes in
  the PR's "Not filed"); a follow-up that fails it is filed only as "Reporting"
  allows, outside the roadmap.
- An issue also joins when it is a reset, corruption or unsafe write that the
  roadmap introduced or exposed, or when the owner asks. If the roadmap has no
  done condition, ask the owner for one before adding by the first criterion.
  Add joining issues with `python3 $TMP/issue.py roadmap-add <roadmap> <issue>
  --after <m>`, never by hand; a part of a split goes right after the sub-issue
  it came from, with that sub-issue's priority. A follow-up whose cause a
  planned sub-issue removes is blocked by it, and first checks whether `master`
  already meets its acceptance.
- After each merge or split of a sub-issue, update the state comment with
  `roadmap-state <roadmap> --body-file <file>` (writing the full updated body
  to a new file first). Keep only what neither the code nor GitHub holds: owner
  decisions not yet in the body, measured pitfalls, what a later sub-issue now
  owns under its number, and whether the closing check ran. Drop entries once
  their sub-issue merges or they no longer hold.
- When every sub-issue is closed and the state comment does not say the closing
  check ran, brief a `retrosharp-scout` with the merged PRs to list internal
  paths they added that duplicate another, are no longer selected, or violate
  `docs/AgentWorkflow.md` "Mechanisms". Add a sub-issue for each standalone
  retirement, or check the done condition and close the roadmap if it holds.

## Labels

`agent:claimed`, `roadmap`, `later`, `bug`, `enhancement`,
`documentation`, `wontfix`, `model:fable`, and the `priority:*`, `layer:*`
and `target:*` categories. Other labels on old issues belong to
an earlier workflow; new work does not use them.

`model:fable` makes `batch` run the issue's `/issue` session and its reviewer
on Fable instead of Opus. The owner, coordinating session, or an agent filing
or splitting an issue applies it only when the issue's own work is a mechanism
redesign, a public API or language-semantics decision; a piece carrying an
existing design to another target, scene or case never takes it, even when an
alarm's chain or a growth alarm opened it or its parent carried the label.
