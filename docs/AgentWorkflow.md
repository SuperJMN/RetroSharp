# Agent Workflow

This index holds what every session needs and names the workflow document to
read when an activity applies; read only those your task touches. `AGENTS.md`
owns the project principles; `docs/AgentContext.md` routes to the owner
document of a feature or target. Each rule lives in one document, and the
others point to it.

| Read when you | Document |
| --- | --- |
| coordinate an unattended roadmap or resume one in a fresh session | [Roadmap coordination](workflow/RoadmapCoordination.md) |
| choose, claim, publish or clean up an issue, or need its labels | `docs/workflow/Claiming.md` |
| run or write tests, run the merge gate, do mutation checks, or build and compare ROMs | `docs/workflow/Validation.md` |
| judge gameplay, measure performance, or touch the frozen benchmarks | `docs/workflow/Gameplay.md` |
| add a target, a compiler assembly, a sample or a game | `docs/workflow/AddingATarget.md` |

## Code navigation and local dependencies

- Find definitions, literals, every spelling of a name, tests, documentation
  and RetroSharp sources (`.rcs`) with bounded `Grep` and `Read` (`offset` and
  `limit`), editing with `Edit`; keep `git grep` for shell scripts.
- For RetroSharp sources, also find definitions, references and signatures
  with the language server. In Claude Code it is the `LSP` tool of the
  `retrosharp-lsp` plugin (`docs/LanguageServer.md`), a deferred tool that
  ToolSearch loads (`select:LSP`). It runs the `retrosharp` CLI on `PATH`,
  so it does not see a worktree's changes to the compiler or to
  `sdk/RetroSharp.Portable2D`, and one server serves the whole session,
  other worktrees included. Its diagnostics are evidence, never proof: for a
  change to the compiler or Portable2D, check with the worktree's own
  compiler:

  ```bash
  python3 tools/agent/probe.py <game>.retrosharp.json
  ```

  It also builds each program's ROM, symbols and build report into
  `out/probe/head` (`--out` names another directory), and with `--base` into
  `out/probe/base` too, and prints how the two sides' ROMs differ, as
  `diff_roms.py` does for the games and samples.

  To probe a changed copy of a sample or a game, make it with `probe.py copy
  <directory>... $TMP/<dir> [--ref <ref>]`, which also copies every file
  outside it that its build reads (shared assets, local libraries, or files of
  other projects, without another project's manifest) and prints what to edit
  and probe.

- The parser projects use `Zafiro.Core` mixins; read their source in
  `$HOME/Repos/Zafiro` when their behaviour matters.
- The owner supplies and edits a game's art and sound in
  `$HOME/RetroSharp-arte/<folder>`, never in `games/`: copy it into your
  branch, and ask the owner for what is missing with its sizes and colour
  limits.

## Mechanisms

Recovering by reading text, or by guessing, a datum the system already had
is a defect, however small the patch that does it: an exception's message,
generated code or names parsed back, a heuristic such as "the first match".
The datum travels as data instead. For a new mechanism, look first at how a
reference compiler (Roslyn, clang, rustc) does it; a design that departs
from that is justified in the issue. Existing code is not precedent: a
mechanism a change extends is judged as a new one, and
`src/RetroSharp.Architecture.Tests/MechanismBaseline.txt` counts the known
cases per file, which only go down; `MechanismKept.txt` beside it keeps, by
method and with its reason, a site a rule matches that is not a defect.

## Reporting

A report says what changed, what was verified and what the user must decide,
naming issues, pull requests and files, in the language and without the ids
that `AGENTS.md` sets. A subagent's brief repeats those rules, because its
report reaches the user through its parent. The report names each design that
departs from a reference compiler ("Mechanisms") as a notice, not a question.

A defect or test gap that review finds within the issue's scope is fixed in the
same pull request; so is a path the change leaves duplicated or unused (the old
answer to a decision it answers anew, code it left uncalled), unless deleting
it is another change (another target, work beyond the acceptance), a follow-up
that the pull request justifies in one sentence. A finding within another open
issue's scope (a defect it covers, work it should take over) goes there with
`python3 $TMP/issue.py note <issue> --from <n> --body-file <file>`, never into
its body: its next session reads the note with its comments and folds it into
the body if it agrees. Outside both, a follow-up issue takes only a regression
of an earlier change; a reset, corruption or unsafe hardware write; a compiler
crash or emitted code that does not do what the source says; a defect that a
game in `games/`, a copy in `benchmarks/` or a sample shows; a duplicate (name
both) or unused path older than the change, outside the mechanism it extends; a
mechanism that "Mechanisms" calls a defect; or a product question for the
owner. It says why in one sentence, and for a defect how it reproduces (a test,
a ROM and a frame, or steps). One defect is one issue, naming every target it
shows on. Any other defect outside the scope gets one line in the pull request
under "Not filed", where a later change to that code finds it.
