# RetroSharp

RetroSharp is a .NET 10 compiler for a C#-like language targeting 8-bit retro
machines. Its targets are the NES, the Game Boy and the Master System, whose
backend also builds the Game Gear. Developers should get high-level, friendly
abstractions by default and opt into advanced control when needed, while the
generated program remains predictable and free of hidden cost.

## Product and architecture

- Keep the language compiler general-purpose and target-neutral. It does not
  know games or the SDK. The SDK is a separate layer; hardware-specific behavior
  belongs to target intrinsics or target lowering. Check portable SDK
  capabilities before lowering for a target.
- Prefer source-based SDK abstractions where they preserve direct, efficient
  compilation. High-level syntax should lower to static data, direct calls and
  branches, fixed storage, or constants. Do not add heap allocation, GC, RTTI,
  boxing, delegates, closures, virtual dispatch, or hidden object identity.
- The language takes C# as its model: it follows C# where that serves the
  games and machines it targets, and departs from it where a form of its own
  is better, for instance clearer, safer or cheaper. It copies nothing from C#
  only because C# has it: a form enters the language when a game or a sample
  needs it, as one form per idea, without what C# keeps only for
  compatibility.
- Keep the language free of quirks, special rules and leaky abstractions, so
  that compiling holds no surprises: what a developer would naturally write
  compiles and does what it reads as, and the compiler does the work. A
  construct with no cheap lowering still compiles, through fixed storage the
  compiler owns and the build report shows, never through the heap, objects
  or dispatch ruled out above, and the compiler warns when its cost is
  significant, naming the construct and a cheaper form, so the developer can
  redesign. An error is only for what cannot work or what the rules above
  forbid, and says why and what to write instead. Games ask for portable
  capabilities, not for the target they run on; target-specific control stays
  an explicit opt-in.
- Make resources first-class SDK concepts. Handle colors, palettes,
  quantization, scrolling, and animation for developers as far as each target
  permits; surface real target constraints when they affect the result.
- Aim for compact output that uses each machine's capabilities well. For
  gameplay, prioritize a useful step on every displayed frame over perfect
  fidelity. Resets, corruption, and unsafe hardware writes are never acceptable
  trade-offs.
- Cover most use cases with the least compiler, SDK, runtime, test and
  test-tooling code. First make a feature work well, then optimize it: prefer
  one general path to several special ones, and add a special case or an
  optimization only when the general path already works well on the targets
  that need it and a measured need asks for it, such as something a player
  notices or a frame or size budget the general path overruns.
- RetroSharp is in its design phase and keeps no backward compatibility, not
  even with its own earlier versions: nothing is set in stone. What a change
  replaces, internal or public, is deleted, with no migration errors, and no
  shims or rules kept only so that older code still compiles.

## Runtime debugging

Use `retrodebug` to play and inspect ROMs on all five targets. Start with
`retrodebug --help` and `retrodebug capabilities --system <id>`. Build the ROM
and its symbols together with `--symbols-out`. Prefer reproducible
`retrodebug script <file.rdbg> --json` runs for input, memory and screenshots.
Use the CLI directly without configuring debugger servers or writing a custom
harness for operations it provides. See `docs/RuntimeDebugging.md`.

## Working in this repository

The live user request or issue defines the task. Current source and executable
tests describe implemented behavior; `docs/history/` is background, not active
status. Use `docs/AgentContext.md` to find the relevant owner document when a
task needs more context than the current source.

Do not use commit ids or artifact hashes in agent workflow, functional
scenarios, reports, baselines, or acceptance decisions.

Run tests only through `python3 tools/test/suite.py`, never `dotnet test`
directly. Before choosing or starting an issue, follow
`docs/workflow/Claiming.md` "Choosing and claiming work": other sessions share
this machine, and `tools/agent/issue.py` claims, publishes and cleans up an
issue's work. Put scratch files in a fresh directory of your own (`mktemp -d -p
<session temp dir>`, inside `$TMP` once claimed). In a worktree, run `git` as
a plain command with literal paths and write scripts or message bodies as files
rather than inline shell text.

Report to the user briefly, in the user's language and plain words; commits,
pull requests, issues and their comments are in English, whatever language an
older issue uses. `docs/AgentWorkflow.md` is the index of the workflow: it
holds what every session needs and names the document under `docs/workflow/`
to read when an activity applies (validation, gameplay and benchmarks, adding
a target). Change the rules of those documents, of the agents in
`.claude/agents/` and of the skills in `.claude/skills/` in a change of their
own, not inside a feature change; a feature change only updates what they say
about the code it changes, such as a tool, a test helper or a checklist step.
Keep the rules few and short: a change of rules adds one only for a failure
that neither review nor a tool catches, and removes what it replaces.
Update the owning documentation when public behavior, syntax, SDK calls, target
capabilities, or sample workflows change.
