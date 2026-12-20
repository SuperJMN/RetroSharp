# Coordinating an unattended roadmap

Use this pattern when a roadmap spans several issues and sessions. The
coordinator keeps the order, dependencies, decisions and timings. Each issue
gets its own implementation context and independent review. The repository
still owns its acceptance criteria, tools and publication policy.

## Start a run

Copy this request into the repository where the work will happen. Replace the
bracketed fields and choose how far the work may go. Check what merging
triggers before choosing a stopping point.

> Work through [roadmap link] in dependency order. Read the local instructions
> and verify the roadmap's completion criteria against the current default
> branch. You may [prepare draft PRs only / merge reviewed PRs without
> releases / merge reviewed PRs and allow the releases those merges trigger].
> Use a lightweight coordinator.
> Delegate each issue to a fresh implementation agent and require an independent
> reviewer. Allow at most two independent implementations at once. Serialize
> validation and integration across issues. Keep going while eligible work
> remains. Escalate unresolved product choices or missing permissions. Record
> timings, waits and review findings. Verify the roadmap outcome and report
> the evidence, outstanding risks and anything awaiting my action.

Before starting, identify where this repository records issue ownership,
dependencies and progress, which commands demonstrate the promised outcome,
and who can approve a release. If merging would publish packages outside
the authorized scope, stop at draft PRs.

## Schedule the work

1. **Pick the next issue.** Check priority, blockers and existing claims.
   Confirm the problem still exists. Write down what will demonstrate success
   and which parts of the system the issue owns.
2. **Give one implementer a fresh context.** Pass the issue, relevant local
   instructions, prerequisite decisions, acceptance checks and permission
   boundary. Use an isolated branch and worktree. Keep design, implementation
   and review fixes with that implementer. Leave the full transcript and test
   logs out of the coordinator's context.
3. **Overlap only independent edits.** A second implementer can start when
   neither change depends on the other's result and they can edit disjoint
   areas. Defer shared files until the second issue's turn. A shared contract
   still under design makes its consumers dependent. When in doubt, finish
   one issue first.
4. **Give one issue the validation slot.** Update it from the integrated
   branch, resolve conflicts and recheck assumptions. Run the required tests,
   comparisons and integration checks. The other implementer may edit and
   compile locally, then pause. Tests, benchmarks, submissions and merges
   wait for the slot. Checks for the same issue may overlap where local
   tooling supports it.
5. **Require independent review.** Give a fresh reviewer the acceptance
   criteria, diff, relevant design decisions and evidence. Ask them to probe
   failure cases and report what they verified themselves. Return defects to
   the implementer. Repeat affected checks and review the fixes. A passing
   suite alone cannot approve the change. If the integrated branch moves,
   revalidate the combined result under the repository's rules.
6. **Integrate or hand off.** After approval and passing checks, follow the
   local PR process. Verify the PR reached the authorized stopping point. Record
   the result, notify dependent issues and release the validation slot. Clean
   up completed work according to local policy. A draft PR leaves dependencies
   requiring an integrated change blocked.

For example, A and B implement different backends against a settled contract.
C consumes both. While A validates, B can edit its backend. After A merges,
B updates its branch, edits the shared registry and validates. Start C once
both changes are integrated. If A changes the contract, pause B and revisit
its assumptions before proceeding.

## Resume after interruption or context compaction

Keep one short, durable handoff in the project's usual tracker.

> A merged. B owns the packaging worktree and is waiting to validate against
> the updated registry. C depends on B. No validation is running. Next, sync
> B and run the package installation check. Publishing is outside this run.

On resume, reconcile that note with current claims, branches, local changes,
running jobs and PR status. Reconnect to existing work before claiming or
restarting it. Keep a paused worktree intact. If an issue needs an owner
decision, record the alternatives and impact, then continue independent work.

## Close on evidence

Check the original completion criteria on the integrated branch. Review the
combined changes for duplicated decisions, obsolete paths and gaps between
issues. Follow local rules for any remaining work. Close only when the
criteria hold and closure is authorized. Report exceptions, including any
baseline failures, adjusted inputs and platforms left unverified.

Useful checks depend on the project. A deployment tool can demonstrate its
planned destinations without uploading anything. A reactive library can
exercise cancellation and error propagation through its public API. A
packaging tool can install a generated package in a disposable environment
and launch the packaged program.

## Compare runs

Record UTC times for the run, each claim, first review submission, pauses
and resumptions, integration and cleanup. Link split issues to their original
scope. Record review rounds, final check results and any closing work.

- **Elapsed time** runs from the start to the agreed stopping point. Include
  waiting and report closing work separately. Overlapping issue times do not
  add up to elapsed time.
- **Time per issue** runs from claim to cleanup, or to handoff for a draft.
  Report explicit pauses separately. Keep validation and review time visible.
- **Throughput** counts original issues and merged PRs separately. Compare
  similar scopes and checks. Splitting one issue into four PRs can lower
  median PR time without delivering the roadmap any sooner.

## Using this in RetroSharp

[Claiming and publishing](Claiming.md) owns the issue lifecycle, roadmap
state and closing check. [Validation](Validation.md) owns the test runner,
review evidence and merge gate. [Gameplay](Gameplay.md) covers game and
benchmark measurements. Use those procedures here. In another repository,
replace this section with links to its own commands and policies.
