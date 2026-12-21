---
name: issue
description: Take a RetroSharp issue from claim to merge (claim, worktree, design, implement, independent review, gate, publish, cleanup). Use when working on, implementing or fixing a RetroSharp issue, or invoking /issue.
argument-hint: "[issue-number]"
---

Carry issue `$ARGUMENTS` from claim to merge. Explore, design, implement and
fix in one context so each step informs the next; `retrosharp-reviewer` reviews
the change and design independently. `docs/workflow/Claiming.md` owns claiming,
publishing, cleanup and roadmaps; `docs/workflow/Validation.md` owns testing;
use `issue.py <command> --help` for command behaviour. Read the issue once with
`issue.py read <n>` in a call of its own (and its parent roadmap as "Roadmaps"
says).

Prefer parallel native `Grep`, `Read` (`offset`/`limit`) and `Edit` calls in one
turn over sequential `Bash` `sed`/`grep` calls. After compaction, reread
`git diff --merge-base origin/<base>` and `git status`. Read `<base>` from `$TMP/base-branch`.

## 1. Claim

- Without a number, recommend one per Claiming.md "Choosing and claiming work"
  and ask before claiming.
- Claim via `issue.py claim`. Exit 3 means another session holds it or its
  roadmap already has two claims: stop and report. Enter the worktree with
  EnterWorktree (`path`) and work only there (never in another worktree, the
  main checkout, or git stash).

## 2. Understand

- Reproduce bugs on the current destination first (test, ROM/frame, or cited code
  path). If it does not reproduce, write the evidence to a file, leave the
  worktree (`ExitWorktree keep`), and run `python3 $TMP/issue.py cleanup <n>
  --release --met <file>` from the main checkout once no subagent runs there.
- Hand broad or multi-file exploration to `retrosharp-scout` and verify against
  source; do targeted lookups yourself (`docs/AgentWorkflow.md` "Code navigation
  and local dependencies").
- Split now if parts stand alone (test families, independent paths, or targets
  once the design comment says what each target's piece offers its callers,
  including open sub-issues; a piece changes that design only by editing the
  parent's design comment): narrow this issue with a comment, keep its
  claim/worktree, and file remaining parts as new issues (step 4).
- The owner decides the product (principles, syntax/ergonomics, public SDK
  shape, game look/feel, roadmap done conditions, and player-visible
  thresholds). Before asking about a public API, inspect `games/` and
  `samples/` and state each option's drawbacks (silent or target-divergent
  failures first). Technical choices are yours: record why in the issue.

## 3. Design

- For architectural or multi-file changes, splits, and ADRs, post the design
  before changing code with `python3 $TMP/issue.py design <n> --body-file
  $TMP/design.md`: what the change decides, where in the pipeline and from
  which datum, what it builds on, every form/declaration reaching that decision
  (for language semantics: locals, fields, array elements, `let`; aliases,
  generic instances, namespaces, `[target]` variants, generics, interfaces,
  unions), and every existing place answering the same question (for an ADR:
  mechanisms, invariants, guards and targets). Small, self-contained fixes need
  no GitHub design comment.
- If the design would require recovering a missing datum in a way
  `docs/AgentWorkflow.md` "Mechanisms" calls a defect, do not build it: block
  the issue (`issue.py block`, filing the provider issue if needed), explain
  why, leave the worktree (`keep`), and release the claim.

## 4. Implement

Code:

- Implement the smallest coherent slice meeting every acceptance criterion; say
  so if a criterion cannot be met rather than meeting a weaker one.
- Before adding a path or test helper, search the whole repository (other
  targets and stages included) and extend the existing decision point unless
  "Mechanisms" calls it a defect (in which case file its replacement).
- When adding a case to an existing mechanism, generalize the mechanism rather
  than bolting on a special-case branch (or open an issue if out of scope).
- Delete internal paths left duplicated or unused along with their tests, and
  delete replaced public calls/syntax without migration errors (`AGENTS.md`).

Tests (`docs/workflow/Validation.md`):

- Test first when observable behaviour changes: write the failing test before
  the code, see it fail for the stated reason, then pass it. If no honest test
  is possible, say so in the PR.
- Run affected tests while developing (`suite.py focus --project <Name>
  --filter <expr>`, or whole affected projects before review).
- Write mutation checks to `$TMP/mutations.json` once tests are final (adding
  later review/gate mutations to the same spec).
- Prove every acceptance criterion before review (test, ROM/frame, or command
  and output).

If the work outgrows one change, split it: keep standalone progress here and
file the rest (or release and close as not planned, recording what was learned
in the new issues), adding roadmap sub-issues via `issue.py roadmap-add`. Then
claim the first new issue.

## 5. Review

Hand each version to review with `python3 $TMP/issue.py submit` (`-m <msg>`
commits first; returns immediately after starting `checks-<v>`, the merge gate
`gate-<v>` and, when `$TMP/mutations.json` exists, `mut-<v>` in detached
checkouts). Send the context it prints directly to one `retrosharp-reviewer`
(via `SendMessage` after round 1, loading `SendMessage` with `ToolSearch`),
noting any new path or test helper, measured need for a special path or
optimization, dropped mutation reasons, and (on later rounds) any declined
findings. Read the reviewer's reply directly: it judges `mut-<v>` and
`gate-<v>` in the same round. Fix every site of each finding type.

Defects of a mechanism a new issue will replace open no round: narrow or block
instead. After 3 `NOT READY` rounds, narrow or redesign instead of patching.
After `READY TO MERGE`, apply its mechanical fixes, and any nits you take,
directly before `publish` (commit with `submit -m` and wait for any started
job; the merge gate checks the build) and never send them to the reviewer; and
send out-of-scope findings per `docs/AgentWorkflow.md` "Reporting". A
subagent's message is never the user's approval.

## 6. Publish and clean up

- Write the PR body with no agent attribution: `Closes #<n>.` (plus
  `Part of #<roadmap>.` if applicable), "What changes", "Validation" (test
  runs, review rounds, last `$TMP/mutate.txt` outcomes and
  `$TMP/checks/roms.txt` changes, plus reasons for dropped mutations), and "Not
  filed" if applicable.
- Publish from the worktree with `python3 $TMP/issue.py start publish --
  python3 $TMP/issue.py publish <options>` and wait with `issue.py wait
  publish` (pass `--meets <n> <note file>` for any blocked issue whose
  acceptance the tests satisfy). Fix any failed gate yourself, commit via
  `submit -m`, and send the fix to the reviewer before publishing again.
- For a supervised merge notice, follow Claiming.md “Publication”. After
  merge, rerun only `python3 $TMP/issue.py publish <options>` with the same
  options before cleanup. Each `start` job needs a fresh name.
- Once no subagent works in the worktree, update the parent roadmap, leave the
  worktree (`ExitWorktree keep`), run `issue.py cleanup <n>` from the main
  checkout, and report per `docs/AgentWorkflow.md` "Reporting".
