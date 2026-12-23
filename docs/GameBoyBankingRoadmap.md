# Game Boy Banking Roadmap (code + data overlays)

Status: **transparent MBC1 foundation with multi-bank code/data/audio overlays landed.**
This document records what is known, what is done, and the remaining limits for
transparent MBC1 banking. The current implementation lets large programs such as
`samples/runner/runner.retrosharp.json` build as an MBC1 ROM without source banking calls.
Multi-bank subroutine bodies, read-only data, and banked music are handled by the
generated runtime; linear main-flow fall-through across switchable program banks
is handled by compiler-inserted continuations.

The executable specification for the landed foundation lives in
`src/RetroSharp.GameBoy.Tests/GameBoyBankingRoadmapTests.cs`. Those tests are
currently un-skipped and passing; add new failing/skipped specs before expanding
the known limits below.

## 1. Problem statement

`samples/runner/runner.retrosharp.json` no longer fits a 32 KiB ROM-only cartridge and could not
be banked by the original music-only banking. Measured payload at roadmap creation
(GB target, delight music):

| Component | Bytes | Source of truth |
|---|---:|---|
| Generated **code** | ~22,261 | overflow message: `fixed-bank program is 27369 bytes` minus data below |
| `tile_data` | 1,568 | `(FirstSpriteTile+SpriteTileCount)*16` |
| `tilemap` | 1,024 | `program.TileMap.Length` |
| map / scene data | 2,516 | `map_row + background + flags` |
| music (`delight.gbapu`, a trace format since retired) | 10,907 | `MusicAssetsInLoadOrder[].Data.Length` |
| **ROM-only total** | **~38,276** | > `RomOnlyPayloadLimit` 32,432 |

Key constants (`GameBoyRomBuilder.cs`): `BankSize=16384`, `FixedBankProgramStart=0x150`,
`RomOnlyPayloadLimit=32,432`, `FixedBankPayloadLimit=16,048`.

## 2. Root-cause findings (verified in code)

The first and third findings below describe the constraints at roadmap creation.
The current implementation supports real banked subroutines and preserves SDK
operations as separate main and named-subroutine streams; use the current-code
pointers in section 6 when extending that landed design.

1. **Every user function was inlined at each call site.** At roadmap creation,
   `GameBoyRuntimeCompiler.TryEmitUserFunction` emitted a substituted function block directly;
   there was no `CALL`/`RET` mechanism and the `inline` keyword was effectively a no-op.
   The measured consequence was that de-duplicating the few multi-call methods still left
   the runner above the 16 KB fixed-bank limit. Banked subroutine emission has since landed.

2. **Executing code that touches banked data must live in bank 0.** On MBC1 the switchable
   window is `0x4000-0x7FFF`; code cannot switch the window it is executing from. So banked
   functions must be reached via **bank-0 trampolines** and must route any banked-data access
   through **bank-0 helpers** (the pattern the audio runtime already uses for banked music reads).

3. **The SDK-operation pipeline assumed whole-program inlining.** At roadmap creation, the
   SDK collectors inline-expanded functions and the targets consumed one flattened list with
   a single cursor. Emitting a function containing SDK calls as a real subroutine would have
   desynchronised that cursor. Phase 0 resolved this prerequisite with separate main and
   named-subroutine streams plus target-owned stream readers; since #3849 no cursor exists:
   a target reads the operation of each SDK call from the call it emits (`Sdk2DCallReader`).

4. **Existing music banking is the template.** `GameBoyRomLayout.CreateBankedMusicLayout`
   places music assets in banks; `UsesBankedMusic`; the compiler pads a trace's pool so no frame
   body straddles a bank, and only the order stream keeps a banked cursor (`MusicCurrentBank`,
   `SfxCurrentBank`). Non-banked output is byte-identical. Extend this layout
   model to code and data.

## 3. Landed foundation

- **SDK operation streams:** `Sdk2DProgram` represents a main stream plus per-subroutine
  streams, for what a target plans from the program whole. No target emits from them.
- **GB subroutine emission:** the compiler's one decision (`SharedBodies`, with the SDK's reasons
  from `SdkSharedBodies`, #3485) chooses the helpers emitted once. The Game Boy backend emits
  one `user_fn_*` body with `CALL`/`RET`, passes scalar and enum parameters through fixed WRAM
  slots, emits a receiver, `ref` or aggregate-parameter helper once for each variable its calls give
  it (#1479), and keeps inline return-value functions, the calls that give such a parameter storage
  chosen at run time, helpers that draw sprites or write the tilemap and helpers not worth a call.
- **Stream-aware GB lowering:** the Game Boy SDK 2D/audio consumers enter the matching
  subroutine stream while emitting a subroutine body and consume call markers at call sites.
- **Runner-scale MBC1 layout:** when ROM-only output overflows, the builder first removes music
  from the fixed payload, then reserves as many switchable program tail banks as the supported
  MBC1 layout needs, rebuilding with the count each build needs. The code depends on that count,
  so the builds can cycle (one without a tail bank needs one, one with it fits bank 0); the builder
  then keeps the fewest tail banks of a tried build that fits them (#4595). Bank 0 holds
  `$0150-$3FFF`; switchable program banks hold contiguous code/data tails at `$4000-$7FFF`;
  banked read-only data and music start after those program banks. Fixed-bank helpers restore
  the current program bank after banked data or music access so code in the tail window can
  continue executing.
- **Bank-0 subroutine entry:** when a banked layout has subroutines, each call loads the body's
  bank and address and calls one helper in bank 0 (`program_bank_call_shared`, the windowed banking
  model's, which the Master System and Game Gear share, #3761). The helper saves the caller's
  current program bank, selects the callee body's bank, enters the shared body, restores the
  caller's bank, and returns. Bank 0 pays for it once, whatever the number of shared bodies. User
  source still calls ordinary RetroSharp functions.
- **Multi-bank subroutine overlays:** labels in switchable program banks resolve to
  `0x4000+offset_within_bank`, and each call's bank immediate is patched from the callee label's
  actual bank.
- **Placement after emission (#3895):** the shared Z80-family builder emits the program once, on
  the Game Boy, the Master System and the Game Gear, with no bank stub or padding and every direct
  `JP`/`JP cc` in its three-byte form, and places it when it is built (`Z80FamilyLayout`,
  `Z80FamilyWindowedBankingModel.Place`). The placement fills the banks in order: each takes the
  most emissions that fit it with their jumps in the forms that range gives them, its continuation
  stub and its veneers. Which jumps of a bank cross depends only on where the bank starts and
  ends, so each end is evaluated exactly, the banks before it never change, and nothing is learned
  from one build for the next. In banked code, removing code leaves neither a direct `JP` where
  a `JR` reaches nor room for an unused transfer (#3045, #3890). Each emission must fit in one
  bank's payload or the build fails.
- **Multi-bank main-flow continuations:** a switchable program bank the flow runs past ends with a
  small stub, right after its last instruction, that loads the next program bank and jumps to a
  bank-0 continuation helper (the windowed banking model, with the MBC1 subclass
  `GameBoyMbc1Banking`). The helper updates `ProgramCurrentBankAddress`, selects the
  next MBC1 bank, and jumps to `$4000`, so linear fall-through continues without source-level bank
  calls. The rest of the bank, after the stub and the veneers, never runs.
- **Relative direct jumps (#1477):** before removing unreachable jumps, every direct `JP` and
  `JP cc` shared by both CPUs uses the shorter `JR` form wherever it reaches (-128 to +127 bytes
  in the same bank). Each jump starts relative and grows only when its target falls out of reach.
  Placement repeats until no jump grows. Calls, `JP (HL)`, continuation stubs and bank transfers
  keep their absolute forms. On the SM83, `JR` costs 12 or 8 cycles against 16 or 12 for `JP`.
  On the Z80, a taken `JR` costs 12 T-states against 10 for `JP`, and an untaken `JR` costs 7.
  In a flat Master System or Game Gear program without hardware access, the linker can then
  remove unreachable jumps (#186). It keeps every surviving jump's form, even when the shorter
  layout brings a target into `JR` range, to avoid those two extra T-states.
- **Main-flow jumps across banks:** a structural jump whose target lands in another switchable
  program bank is a `JP`/`JP cc` to a veneer in its own bank, after that bank's continuation stub
  (after the code, in the last bank of code): the transfer through the bank-0 `program_bank_jump`
  helper. The jumps of one bank to one target share a veneer, and the jump is three bytes whether
  or not it crosses. The transfer saves AF and HL and reserves a stack slot; the helper selects
  the target bank, writes the target into that slot, restores AF and HL, and returns to it. A value
  held in A, HL, or the flags across the jump, such as a value expression's result at its merge
  label, therefore survives the bank change. A conditional jump that is not taken runs nothing of
  it.
- **Internal spans kept in one bank:** a jump that cannot use the transfer, such as a relative `JR`
  in an SDK helper loop or a `JP` outside the main flow, shares a bank with its target: no bank is
  cut between them. A cut that would fall there is taken before the earlier of the two instead,
  which then starts the next bank and needs no bank change, so loops and both arms of
  a branch run without extra transfers; the rest of the bank it left is padding that never
  executes. The executed cost is the continuation that the boundary
  already required (about 29 M-cycles), only moved earlier; the room costs ROM bytes, not
  cycles. A span that starts in the fixed region's tail, after the program start, is kept the same
  way: the fixed region ends before it, so the span starts the first switchable bank (#1718). A
  jump back to a target that stays in the fixed region needs nothing, the fixed region being always
  visible. A jump never crosses from
  the fixed region into a switchable bank without selecting it; a span before the program start,
  which never moves, fails the build. Only jumps whose code selects the target's bank first are
  exempt: the entry of a shared body from its call helper, and the boot's jump to the program start, which boot makes
  right after selecting the first switchable bank (on the Master System and Game Gear, after a
  startup scene activation, which may leave another bank mapped). A span larger than one bank's
  payload, or one that shares a bank with spans that do not fit one together, is reported with the
  source unit (for example `Main` or a subroutine) and the reason. Code whose emitter declares it in
  one bank (`InOneBank`) is kept the same way, as a requirement: code bounded to the vertical blank,
  such as the packed camera's commit from its read of LY to its last tilemap write, whose bound
  counts no continuation (about 116 T-cycles) and no far transfer, so a jump
  from it never crosses banks and shares its bank with its target instead. Each Game Boy LY guard fails the build
  where a bank may end under the code it admits outside such a declaration (`RequireOneBank`), so a
  new region cannot forget it (#1823). A run of a run-time print's constant text is declared the
  same way: its tiles lie in the code, jumped over, and the fixed-region routine its call enters
  reads them by address in the bank mapped at the call, so the run, from the jump over the tiles to
  that call, stays in the bank its tiles lie in (#4312).
- **Loops and branches kept in one bank (#1277, #4807):** a jump back to an earlier bank closes a loop that
  straddles a bank boundary, so each pass pays a far transfer and a continuation, about 300 cycles.
  A loop that runs from the end of the fixed region into the first switchable bank, whatever jump
  closes it, needs no far jump back, the fixed region being always visible, but each pass runs the
  fixed region's continuation, about 150 cycles: enough to push a camera commit's copy loop out of
  its vertical blank (#1816). The placement avoids a cut inside a loop that starts in the bank it
  is filling and fits one bank's payload: the bank ends before the loop, which starts the next, and
  the code before the loop crosses once, through a
  continuation, on its way in. Within the bank's last bytes (up to a quarter of a switchable bank
  before its fullest valid end), it then picks the fullest valid cut that minimizes crossing backward
  jumps starting in that bank and, among those, crossing single-bank jumps, so branches (such as `if`
  blocks around loops or large inlined branches) move whole into the next bank instead of paying a far
  transfer on every step, while jumps larger than one bank do not pull the cut back. This is a
  preference, not a requirement: when no other cut fits, the loop straddles and keeps its crossings.
  Each placed cut is listed in the build report's `bankCuts` section with its banks, address,
  enclosing function, crossing jump counts, and unused padding bytes.
- **Banked runtime routines (#3699, #3720):** in a program whose code spans switchable banks, the
  runtime routines that need not stay in bank 0 go to switchable banks after the program's code
  and its subroutines, arranged in named groups (`BankedRoutine(emit, group)`): the event routines
  of `Scene.Collect` and `Scene.SetTile`, the world-pack visual lookup group, and the world-pack
  edge preparation group (`GameBoyTarget.md` "What stays in bank 0" says which and why). Every
  call or jump to a routine from outside its group uses `CallBanked` or `JumpBanked`; in a
  ROM-only program, and on the Master System and Game Gear, whose code and data have separate
  slots, the three emit the routine in place and a plain `CALL` or `JP`. A far call is
  `CALL program_bank_call` followed by the target's address (2 bytes) and bank (1 byte). The
  bank-0 helper reads those three bytes, pushes the return address past them, the visible bank
  and the flow bank, makes the target's bank both, and enters the target; the routine returns
  into `program_bank_return`, which restores both banks. Both use only loads, pushes and pops,
  which change no flag, and keep A, HL, and the target record in six bytes of high RAM meanwhile
  (`$FF8E`-`$FF93`), so every register and flag crosses both ways, as with a plain call; nothing
  they keep there outlives them, so far calls nest (including calls across groups in different
  banks). A far call costs about 560 T-cycles and 6 bytes of stack more than a call. The build
  keeps each named group together in one bank (the kept-span placement above, asked once per
  group), where routines in the same group call each other and bank 0 directly, and checks every
  address the program takes inside a group from outside that group: one that is not a far call's
  target (a plain call or jump, a data address, a low or high byte), a far call to a routine
  outside the banked groups, and a ROM bank selection emitted inside a banked routine, are
  internal compiler errors. So a banked routine is never entered, nor its bytes read, with
  another bank mapped over it, and never maps another bank over itself.
- **Banked read-only data:** when the linear banked program would need more than the supported
  one switchable program tail bank, the builder can move read-only data into dedicated data-bank
  placements. Startup-copied blobs (`tile_data`, `tilemap`, and `window_tilemap`) are copied from
  their data bank into VRAM, and runtime map/background/flag row reads go through fixed-bank
  helpers that select the data bank, read the byte, restore the program bank, and return.
- **Banked audio entry points:** in every layout, `Music.Play(...)` and `Sfx.Play(...)` call the
  program's one fixed-bank play routine for their kind, passing the asset's address, bank and
  channel mask in registers; when a program tail bank and banked music are both present,
  `Audio.Update()` calls a fixed-bank helper too. These routines switch to the asset's bank, read or
  initialize audio state, restore the program bank, and return, so RetroSharp source never needs
  manual bank switching even when the call site lives in `$4000-$7FFF`.
- **Validation:** `GameBoyBankingRoadmapTests` are un-skipped, the runner builds as a 64 KiB MBC1
  ROM, the test CPU supports `CALL`/`RET`, and Game Boy execution tests cross the bank boundary
  without faulting.

## 4. Known limits and follow-ups

### Phase 0 accounting invariant
- `FrameBudgetCollector` intentionally remains source-call-expanded instead of consuming the
  shared emitted subroutine body. This keeps budget checks tied to actual runtime work per call
  site; tests cover a streaming helper called twice in one frame still counting twice.

### Code overlay limits
- Multi-bank subroutine bodies work through the fixed-bank call helper.
- Linear main-flow fall-through across switchable program banks now works through compiler-inserted
  continuations and a fixed-bank helper.
- Banked code must not switch away from the window it is executing from. New banked-data access
  forms inside a banked body should call a bank-0 helper that saves/switches/reads/restores.
- Non-linear control-flow edges still need care: main-flow jumps cross banks through veneers and
  short internal spans are kept in one bank, but a direct `JP`/`CALL` whose span is larger than one bank is
  rejected explicitly unless it goes through a fixed-bank trampoline/helper.

### Helper hardening
- Startup-copied tile/tilemap data and runtime map/background/flag row data now have explicit
  data-bank metadata when the layout needs it.
- If new read-only data categories are added, route any runtime reads through the same fixed-bank
  helper pattern instead of switching banks inline from code that may live in `$4000-$7FFF`.
- `Music.Play(...)` and `Sfx.Play(...)` call one fixed-bank play routine per kind in every layout, and
  `Audio.Update()` a fixed-bank helper in the tail-program/banked-music layout. If future audio
  operations need to select ROM banks, route them through the same pattern.

### Validation invariants
- Banking work keeps ROM-only output byte-identical for programs that fit.
- Add tests for any future non-linear cross-bank control-flow design before implementing it.

## 5. Risks / invariants
- **Byte-identical ROM-only output** for programs that don't need banking (many tests assert
  exact bytes). Every phase must preserve this; gate new behavior behind "needs banking".
- **NES parity:** the SDK-op rework touches the shared frontend; keep NES green (its consumer
  must accept the new stream shape even if it never subroutines).
- **Relative jumps (`JR`)** cannot cross a 16 KB bank boundary; a direct jump's relative form
  is only taken where its target is in reach in its own bank or the fixed region, and a `JR` or
  `DJNZ` written as such keeps its span within a bank.

## 6. Pointers
- Builder/layout/limits: `src/RetroSharp.GameBoy/GameBoyRomBuilder.cs`,
  `GameBoyRomLayout.cs`, `GbBuilder.cs`, and `GameBoyMbc1Banking.cs`; the bank-placement
  mechanism (the placement of the emitted program, `Z80FamilyLayout`, with its continuation stubs,
  veneers and spans kept in one bank) is `src/RetroSharp.Z80Family/Banking/`.
- Runtime calls and banked subroutines: the `GameBoyRuntimeCompiler*.cs` partials.
- SDK operations: the `GameBoySdkOperationLowerer*.cs` partials emit them; the reading of
  a call (`Sdk2DCallReader`) and the collection of a program are under
  `src/RetroSharp.Sdk.Portable2D`.
- Runtime addresses: `src/RetroSharp.GameBoy/GameBoyRuntimeMemoryLayout.cs`.
- Music banking reference: the `UsesBankedMusic` branches and `Music*BankAddress` runtime state.
- ROM execution tests: `src/RetroSharp.GameBoy.Testing/GameBoyTestCpu.cs`,
  `GameBoyMusicTests.cs`.
