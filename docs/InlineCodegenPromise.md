# `inline` Code-Generation Promise

Status: accepted language decision from issue #608. Every target implements the
contract.

This document is the source of truth for the distinct code-generation promise
communicated by the lowercase `inline` keyword.

## Accepted Rule

`inline` is a hard, target-neutral promise that every reachable call to the annotated
user helper is lowered by call-site substitution.

For each call, the shared frontend or target substitutes the bound arguments into the
helper body (or the single return expression for an expression-only value helper) and
emits that result at the call site. A target must not override the keyword with an outlining, placement, or size
heuristic. If a target cannot perform the substitution, compilation must fail with a
diagnostic instead of silently emitting a callable helper.

Statement-helper substitution is capture-avoiding. Bindings introduced by the helper
are made fresh before arguments are substituted, so an identifier in a caller
argument keeps its caller-side lexical binding even when the helper declares a local
with the same source name. Freshening only renames the helper's existing fixed local
storage; it adds no hidden temporary, call frame, object, or runtime dispatch.
A parameter is a value bound once at every expanded call by one rule (#3949):
an argument stays substituted where that costs nothing, and otherwise is held
once in a compiler-owned fixed local scoped to the call or the branch that
reads it (`RetroSharp.Language.md`, section 6).
Three more documented locals are held for other reasons (same section): the
runtime index of an array element a call selects, an argument that reaches an
operand a call reads in place, such as a sprite draw's position or a camera query's
box, when it is not in a form that operand reads in place, such as a constant or fixed
storage, and, for a `void` helper the fixed-union lowering copies for a case view or a
case value, a `bool` that its `return;` sets when code follows it, which a copy cannot
otherwise skip. Each is at most one compiler-owned fixed local: the first two are
stored once before the call or the statement that evaluates it, the local a developer
would otherwise write; the flag is cleared once per call, set once per return and read
where the code after the return would run. A helper that needs none keeps its exact cost.

Omitting `inline` makes no opposite promise. It permits each target to choose a
documented, deterministic policy: the target may substitute the helper or emit one
shared callable body. A program never needs `inline` to compile: a target never
rejects a helper because it is not `inline`, and where only substitution can compile
a helper, the compiler decides it (#3050). A function a parameter of which each call
must give as a constant, a `string` parameter, one the condition of a choice of
strings reads, or one passed on to such a parameter of another function, is expanded
at each call as if it were `inline` (`CompileTimeParameters`, on the folded program);
a helper that takes a view of a selected union payload, or a value helper that takes
a case value for a union parameter, is copied at each call by the union lowering
(`FixedUnionLowerer`), whatever its modifiers. That freedom lets targets improve code
placement without turning `inline` into an opaque optimizer hint.

`pure` is independent. `pure` constrains the supported side-effect-free expression
subset; it neither requests nor guarantees call-site substitution. `inline` controls
placement; it does not imply purity. A helper may carry both keywords when it needs
both contracts.

## What The Promise Guarantees

An explicitly `inline` user helper guarantees:

- there is no separately emitted shared body for that helper;
- the call site does not use a Game Boy `CALL`/`RET`, NES `JSR`/`RTS`, or a target
  trampoline or thunk whose only purpose is to invoke that helper;
- the helper does not acquire target user-function parameter slots, a result slot,
  or a shared call-frame ABI;
- receiver syntax does not weaken the promise: receiver lowering first produces the
  equivalent static helper call, then the same substitution rule applies;
- static-interface specialization does not weaken the promise: a specialized clone
  retains `inline`, resolves its concrete receivers, and is then subject to the same
  call-site substitution rule with no interface thunk or parameter frame; a conforming
  union first projects an exhaustive case-receiver surface that fixed-union lowering
  reduces to ordinary tag branches and concrete receiver bodies;
- constrained-generic specialization does not weaken the promise: every closed clone
  retains `inline`, performs the same capture-avoiding substitution after named,
  default, and `ref` binding, and adds no dictionary, generic slot, thunk, or frame;
- fixed-union erasure does not weaken the promise: an inline helper over a union uses
  the same call-site substitution after case-to-union conversion, while a receiver on
  a selected declaration-pattern view addresses the existing payload directly and
  adds no case wrapper, dispatch thunk, or parameter frame; projected tag branches may
  therefore be duplicated at explicit `inline` call sites, just like any other
  substituted branch body;
- expression-only value helpers use the existing single-return-expression substitution contract;
- a `bool` single-return helper used as a condition branches on its returned
  condition, so `if (IsSolid(...))` costs the same as writing that condition at the
  call site instead of producing `0`/`1` and testing it again;
- a non-`pure`, non-`void` value helper, `inline` or not, may use supported
  statements and return a value from anywhere in its body, on every path; without
  `inline` it is expanded the same way today, and only `inline` promises that no
  target will outline it. Its call
  may stand wherever its statement evaluates it once whenever the statement runs
  (`RetroSharp.Language.md`, section 11). The shared frontend freshens locals and
  indexed-ref captures by deterministic call-site ordinal, substitutes the body, and
  rewrites each return into a store to the authored mutable local when the call is
  that local's whole value, or else to a compiler-owned local of the helper's return
  type declared just before the statement, before target collection or lowering;
  nothing of the copy runs after a return: what follows an `if` one branch of which
  always returns goes into its other branch, and a return that may not run, in a
  loop or before code its `if` goes on to, sets a compiler-owned `bool`, which the
  build report lists, and breaks out of the body's loops; a struct the
  body returns in a local of its own, from its one return, is built in that
  destination directly, the body's local becoming it;
- a call of a value helper, of either form, that is a statement of its own expands
  where it stands: an argument whose parameter the helper never reads runs first,
  then its statements, and its returned expression is kept for its effects (a
  returned `switch` runs the arm it selects), so `Open();` over
  `bool Open() => Scene.SetTile(...);` or `return !Scene.SetTile(...);` still
  changes the tile, and the value is dropped with no result storage; and
- the keyword remains meaningful if a future target learns to outline a category
  that it currently has to substitute.

These guarantees concern the user helper boundary. Code in the substituted body may
still invoke SDK operations or target intrinsics with their own documented runtime
implementation. Fixed locals used by an expansion may still reserve fixed storage;
they are not a hidden user-function call frame.

The statement-bodied result form runs its statements before the statement that
uses its value, under its condition when guarded by `&&`, `||`, `?:` or
`switch`, at the top of each pass for a `while` or `for` condition, in a block
holding the loop for a `for` initializer, or scoped in place on each pass for a
`do`-`while` condition, a `for` increment or a range end (#2987); only where
the language needs a constant (an array length, a `case` pattern) is it
reported (RS1114). A value helper whose returned expression holds such a call becomes
statement-bodied itself. Indexed `ref` arguments keep the evaluate-once
fixed scalar capture, exact aggregate type, writable-local storage, named argument,
and nested-forwarding rules. A value used anywhere but as the whole value of a local
takes one compiler-owned local of its type, listed in the build report's `compilerStorage`,
the local a developer would otherwise declare, so it costs what that local costs;
expansion creates no other result slot, runtime result convention,
runtime reference, stack frame, heap object, implicit bounds check, or target-specific
source form.

## What The Promise Does Not Guarantee

`inline` does not guarantee:

- smaller ROMs, faster code, an exact instruction sequence, exact cycles, or an exact
  address or bank;
- that two identical call sites are deduplicated, or that local storage is reused;
- that omitting the keyword will produce a shared body;
- purity, general constant folding, tail-call elimination, recursion, or support for an
  otherwise unsupported helper body; or
- the absence of calls made explicitly by the helper body to SDK operations,
  intrinsics, or other unannotated helpers.

Constant branch pruning is a separate language rule (see `RetroSharp.Language.md`):
after substitution, an `if` whose condition became a compile-time constant emits only
the taken block. It applies whether or not the helper is marked `inline`, and it does
not remove the dead arm from validation.

A call whose value is a constant is a separate language rule too, with or without
`inline`: a helper with one return expression, called with constant arguments, whose
expression folds to a constant compiles as that constant at the call site, keeping the
helper's type and the value that type holds (`pure i16 HitWidth() => 8;`,
`Clamp(Lead, 0, 64)`; a `u8` helper that sums 200 and 100 gives 44), so a condition over
it emits one arm (`RetroSharp.Language.md`). The shared frontend folds these calls
before target lowering (`ConstantFolder`).

Trivial word accessors are a separate language rule too, with or without `inline`: a
call to a value helper, `pure` or not, that returns `i16` or `u16` and whose one return
expression is a field path of that same type, read through a field of one of its
aggregate parameters, the receiver included (`i16 HitLeft() => x;`), or a static field
or a field of one, compiles as that field written at the call site, keeping the helper's
word width. This holds through receivers, closed generics, static-interface requirements
and an accessor whose value is another's, so comparing or adding `actor.HitLeft()` costs
what `actor.x` costs, and `Camera.X()` what the follow's camera field costs. The shared frontend substitutes these calls before target lowering
(`TrivialAccessorSubstitution`); other value helpers keep the rules above.

The promise deliberately allows code duplication: explicit substitution is the
cost the author requested. Exact bytes, hashes, addresses, and cycle counts remain
diagnostics, not acceptance gates.

## Current Cross-Target Decision Matrix

The table describes user-authored helpers after frontend receiver/static lowering.
"Shared body" means a Z80-family subroutine or an NES body (in pinned R7 / fixed PRG on
fixed-program builds, or in switchable R6 program banks on code-banked builds) or a 68000
subroutine on Mega Drive, each reached by a call with the parameters in fixed slots. Every target takes the compiler's one decision
(`RetroSharp.Language.md`, "One body or a copy at each call"; the Master System and the
Game Gear since #3761, the NES since #3762): "worth sharing" below is a helper whose
copies cost more than one body and its calls, and whose calls a frame are paid by what
it saves, wherever its calls sit.

| Helper category | With `inline` | Without `inline` |
| --- | --- | --- |
| Value helper of one returned expression that returns a scalar or an enum, worth sharing | Substituted | Shared body, its value in a result slot each call reads (#3819), for the storage its calls give a receiver as the `void` rows below say |
| Value helper computed by statements that returns a scalar or an enum, worth sharing | Substituted | Shared body, its value in a result slot that each call stores in the local it fills (#3825); a call that stands as a statement of its own is substituted |
| Value helper that returns a struct | Substituted | Substituted: the frontend expands it where it is called, building the value in the local the call fills |
| Receiver `void`, worth sharing, called on one variable of the program | Substituted | Shared body for that variable (#1479) unless it draws or writes the tilemap |
| Receiver `void`, worth sharing, called on elements of an array of the program chosen at run time | Substituted | Shared body for the array's elements, the element's index in a slot (#3805), unless it draws or writes the tilemap |
| Receiver `void` called on other storage chosen at run time, such as a local of the function that calls | Substituted | Substituted: the body would need the receiver's address |
| Non-receiver `void`, worth sharing | Substituted | Shared body unless it draws or writes the tilemap |

A single-call helper remains substituted because no target benefits from introducing a
shared call. A helper that draws a sprite, directly or through a helper it calls,
remains substituted so that every call keeps a sprite range of its own (#1293). Those
are the decision's reasons for an unmarked helper, not additional meanings of `inline`.

Every target lowering therefore implements the promise for every user-helper
shape. Some receiver and value cases happen to produce the same lowering without the
keyword, but that does not make the annotation redundant as a future-facing contract.

## Reference Games and SDK

The original platformer games and their shared library dropped `inline` (#3024). Removing each of their annotations left
all twelve ROMs byte-identical on Game Boy, NES, Master System and Game Gear: the
targets already expanded every call those annotations marked, so the keyword
bought nothing there. The SDK libraries (`sdk/RetroSharp.Portable2D` and `sdk/RetroSharp.Kinematics`)
and the Portable2D plugin's generated source drop `inline` everywhere the
compiler's decision covers the code (#3486): constant-argument calls stay
expanded where substitution fixes array addresses, shifts or branches, and
repeated helpers such as `Camera.Present` share one body using target-supplied
inline intrinsic sizes. The library methods that keep `inline`, such as
`Random`'s, need it: `random.rcs` documents its reason (zero extra RAM and
literal-bound shift-and-add multiplication even on cold calls). The frozen copies under
`benchmarks/` keep the annotations they were frozen with.

## Cross-check With Active Contracts

The accepted rule was cross-checked against the active documentation, whose current
summaries are updated by the same #608 change:

- [`RetroSharp.Language.md` section 11](RetroSharp.Language.md#11-high-level-surface)
  states the same rule: `inline` must use source-level substitution and distinguishes
  expression-only value helpers from the bounded terminal-return statement form. Sections 6 and 11 also
  distinguish the accepted contract from each target's deterministic policy for
  unmarked helpers.
- [`GameBoyBankingRoadmap.md` section 3](GameBoyBankingRoadmap.md#3-landed-foundation)
  matches the Game Boy matrix: eligible repeated helpers can use a shared
  `CALL`/`RET` body and fixed WRAM parameter slots, a receiver helper one for each
  variable it is called on, and a value helper that returns a scalar or an enum one whose value a
  result slot hands back. The production selector's separate `IsInline` gate is the
  evidence that an explicit annotation stays substituted.
- [`NesCodeBankingV1.md`](NesCodeBankingV1.md#linker-module) says where the NES
  keeps a shared body: explicit `inline` helpers are substituted, and a helper the
  decision shares has one body in fixed PRG, whatever phase calls it.

## Production Evidence

- [`FunctionSyntax.IsInline`](../src/RetroSharp.Parser/FunctionSyntax.cs) retains the
  source marker, which `RetroSharpParser.ParseFunction` recognizes, or the compiler's
  decision to expand a function whose parameter each call must give as a constant
  ([`CompileTimeParameters`](../src/RetroSharp.Language.Frontend/Helpers/CompileTimeParameters.cs)),
  which the targets then treat alike.
- [`StaticInterfaceLowerer`](../src/RetroSharp.Language.Frontend/Interfaces/StaticInterfaceLowerer.cs)
  rewrites receiver calls to static helper calls without a runtime receiver object.
- [`CallExpansion.ExpandStatement`](../src/RetroSharp.Language.Frontend/Helpers/CallExpansion.cs)
  expands statement helpers, while `ExpandValue` owns value-helper
  substitution.
  Both bind arguments by the program's
  [`ProgramFunctions`](../src/RetroSharp.Language.Frontend/Helpers/ProgramFunctions.cs),
  whose `StatementAt` and `ValueAt` give SDK collectors and targets the same expansion
  for each call site. The fold shares a return by definition and typed constant arguments
  before lowering, when the caller’s location belongs only to the resulting literal.
- [`SharedBodies.Decide`](../src/RetroSharp.Language.Frontend/Helpers/SharedBodies.cs)
  keeps expanded `inline` helpers (written or decided) and the calls that give a
  receiver, a `ref` or an aggregate parameter storage that is neither a variable of the program
  nor an element of an array of one, binds the other calls of such a helper to a body for the
  storage they give (`SharedBodyPlan.Of`), an array's elements chosen at run time being one
  storage reached by the index in a slot, measures constant-argument copies with their folded
  branches, direct array accesses and constant shifts, includes target-supplied inline intrinsic
  byte sizes (`TargetIntrinsicDescriptor.InlineBytes`), and chooses among the bodies by size and heat;
  [`SdkSharedBodies.Plan`](../src/RetroSharp.Sdk.Portable2D/SdkSharedBodies.cs), called through `IFrontendProgram.PlanSharedBodies`, adds the
  helpers that set or fill tilemap cells or emit `TextLine` print parts (a run-time `Tilemap.Set` is emitted once per
  call), those whose SDK stream draws a sprite, those with no run-time work and those a
  parameter of which reaches an operand an SDK operation reads at compile time
  (`ParameterSyntax.IsCompileTime`, #3760), and those whose value a table in
  ROM gives. Every
  target then lowers its calls through [`FunctionLowering`](../src/RetroSharp.Sdk.Frontend/FunctionLowering.cs),
  which asks `SharedBodyPlan.Of` at each call and either calls the shared body,
  whose value is read from its result slot, or substitutes the parameters.

## Canary Results

The focused canaries compare source twins differing only by the presence of
`inline`. They assert placement decisions and call-site counts, plus storage shape and
runtime results where those observations are cheap and stable. They do not assert
bytes, addresses, banks, hashes, or cycles.

| Canary | Game Boy result | NES result |
| --- | --- | --- |
| Mutating receiver, two one-shot calls on one variable, no `ref` receiver | Annotated twin substitutes; unmarked twin is one body for `counter` (`Bump@counter`); both produce `counter.value == 5` with the same storage shape | Annotated twin substitutes twice; unmarked twin is one body for `counter` with two call sites; both produce `counter.value == 5` with the same storage shape |
| Value helper, two calls | Both twins substitute, use the same storage shape, and produce `result == 7` | Neither twin is outlined; both report two substituted copies, use the same storage shape, and produce `result == 7` |
| `void` helper worth sharing, one parameter, two calls | Annotated twin substitutes and has no slot for `amount`; unmarked twin is among `SharedBodyPlan.Bodies` and has that fixed parameter slot | The annotated twin substitutes twice and has no slot for `amount`; the unmarked twin is one body with two call sites and that fixed parameter slot; both leave the same total |

CPU evidence is deliberately qualitative. The NES call-accounting report exposes the
one-shot phase, call sites, calls, and emitted copies/bodies; together with the GB
placement decision these provide a bounded invocation/call-boundary budget and show
whether a helper is duplicated or reached through a shared call. The GB report does
not expose per-helper call/copy counts, so no stronger CPU claim is made for it. Exact
cycles were not measured because they cannot change the substitution-versus-outlining
verdict. No CPU timing, exact instruction count, or exact call cost is claimed.

Parameter handling is observed at the available target seams. Both targets report
the fixed slot of `amount` (`SharedBody.Slot`) among the unmarked shared
body's variables and no such slot for the substituted twin.

Executable evidence lives in
[`GameBoyInlineCodegenPromiseTests`](../src/RetroSharp.GameBoy.Tests/GameBoyInlineCodegenPromiseTests.cs)
and
[`NesInlineCodegenPromiseTests`](../src/RetroSharp.NES.Tests/NesInlineCodegenPromiseTests.cs).
