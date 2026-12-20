# ADR 0004: Shared Z80-family codegen with dialect encoders

- Status: Accepted; amended by ADR 0016 (SDK operation lowerers)
- Date: 2026-10-01

## Context

The Sega Master System and Game Gear use a Zilog Z80. Game Boy uses the SM83,
a Z80-family CPU with the same accumulator-and-`HL` code generation strategy
but a different instruction set. RetroSharp generates SM83 directly from the
AST in `GameBoyRuntimeCompiler` through `GbBuilder`. NES is a file-by-file
mirror of that backend for the 6502 with its own `PrgBuilder`; no code
generation abstraction is shared between targets today.

A measurement of the Game Boy backend (October 2026) found:

- About 90% of instructions go through named `GbBuilder` helpers (about 4,170
  calls) rather than raw `Emit(0x..)` bytes (about 470). The jump and call
  encodings used at 546 sites (`JP`/`JP cc`/`CALL`/`JR`) are identical on Z80.
- The language-core partials (`Calls`, `ControlFlow`, `Expressions`,
  `Functions`, `Storage`, `SdkStorage`; about 4,000 lines) contain two raw
  instruction sites and no Game Boy I/O. They reach hardware state in a few places only:
  camera and scene activation in `Expressions`, and bank restore in `Calls`.
- Hardware dependence is concentrated elsewhere: 86 high-RAM I/O sites (`LDH`),
  24 LY/LCDC polls, 88 MBC1 banking sites (some inside `GbBuilder`), 45 audio
  register sites, OAM DMA, and the WRAM/HRAM memory layout.
- SM83 encodings that differ on Z80, as used today:

  | SM83 use | Z80 meaning of the same byte | Sites |
  |---|---|---|
  | `0x2A` `LD A,(HL+)` | `LD HL,(nn)` | 14 raw |
  | `0x22` `LD (HL+),A` | `LD (nn),HL` | about 11 raw and in `CopyBBytesFromDeToHl` |
  | `0xE0`/`0xF0`/`0xE2` `LDH` | `RET PO`/`RET P`/`JP PO` | about 18 raw, 65 via high-RAM helpers |
  | `0xF8` `LD HL,SP+e` | `RET M` | 4 raw, 1 in a helper |
  | `0xEA`/`0xFA` `LD (nn),A`/`LD A,(nn)` | `JP PE`/`JP M` | about 1,240, all inside `StoreA`/`LoadA` |
  | `CB 37` `SWAP A` | `SLL A` | 7 via `SwapA` |

  `0x08`, `0x10`, `0xD9`, `0xE8`, `0xF2`, the SM83-illegal Z80 prefixes, and
  the `PO`/`PE`/`P`/`M` conditions are unused. No generated code depends on
  `DAA` or the layout of the flag register; `Z` and `C` behave the same for the
  compare, subtract, increment, and decrement forms used; `RLCA` clears `Z` on
  SM83 but preserves it on Z80, which matters only where `Z` is tested after
  it. Cycle units differ (M-cycles versus T-states).

## Decision

Introduce a shared Z80-family code generation layer, consumed by the Game Boy
target first and later by Master System and Game Gear. It has three seams:

1. **Instruction builder and encoding dialect.** A Z80-family builder owns
   labels, fixups, and the named instruction helpers. A dialect encodes the
   divergent forms: `LoadA`/`StoreA`, post-increment and post-decrement `HL`
   transfers (`LD (HL),A` plus `INC HL` on Z80), `SwapA`, `HL = SP + e`, block
   copies (a `DJNZ` loop on Z80, because `LDIR` counts in `BC` and copies the
   other way), and instruction costs in the dialect's cycle unit.
   Raw opcodes outside the dialect are allowed only for encodings that are
   identical in both dialects. The Z80 dialect may use Z80-only instructions
   (`DJNZ`, `LDIR`, `IX`/`IY`) inside its own helpers; shared code asks for
   the operation, not the instruction. Bytes supplied by SDK plugins remain
   per target (`SdkPluginTargetEmitter` is keyed by target), so a plugin
   supplies Z80 bytes for Z80 targets.
2. **Injectable banking model.** The placement of the emitted program (jump
   forms, bank continuation stubs, cross-bank jumps through veneers, spans
   kept in one bank) and bank selection stay out of the builder behind a
   banking model: MBC1 at `$2000` for Game Boy, the Sega mapper at `$FFFC-$FFFF`
   for Master System.
3. **Shared language core.** The language-core partials become a Z80-family
   compiler parameterized by a storage layout (locals and scratch) and a target
   lowering port. The port generalizes today's `GameBoySdkLoweringContext`
   and absorbs the camera, scene activation, and bank-restore leaks.
   As built (#1075), the port `IZ80FamilyTargetLowering` carries what the core
   asks of the target: statement and value calls the target owns (SDK, audio,
   scene activation and target intrinsics), word values kept at fixed
   addresses (the camera position), values known at compile time (sprite
   widths), reads from read-only tables placed in switchable banks,
   where the core emits a call (the `for` loops around it and the helper
   expanded there, which decide the band of a sprite draw and the site of
   an operation, #3849), narrowing checks on
   target values, and an opaque flow state
   that if/else arms advance and join (the hardware sprite cursor on Game
   Boy). Bank restoration after audio and SDK helpers lives entirely behind
   it. `GameBoySdkLoweringContext` stays as the opposite direction, the core
   services the target's SDK lowerers use, and stays with the target. ADR 0016
   (D3.2) replaces it, for SDK operation families migrated to the shared
   Z80-family emitters, with one Z80 SDK lowering context.
   The storage layout (`Z80FamilyStorageLayout`, #1076) gives the core where
   user locals start, its word scratch (one little-endian word), and the
   target's check for locals
   that exceed their allocation; Game Boy builds it from
   `GameBoyRuntimeMemoryLayout`, and Master System will build it from
   `MasterSystemRuntimeMemoryLayout`.
   The core is its own class, `Z80FamilyLanguageCompiler` (#1083), with its
   dependencies explicit: a `Z80FamilyBuilder`, a neutral program view
   (`Z80FamilyLanguageProgram`), the storage layout, the lowering port and
   the target name for diagnostics. It owns the language state (variables,
   scopes, loop and return targets, captures, preallocated storage); the
   Game Boy runtime compiler composes it, implements the port and calls its
   services from the SDK lowering context.
   The Master System implements the banking model as
   `MasterSystemSegaMapperBanking` (#1036): banks 0 and 1 are the fixed region
   and switchable banks from 2 appear at `$8000` through `$FFFF`.
   The core, its port and its storage layout live in `RetroSharp.Z80Family`
   (#1084). The library references only the language model it compiles:
   `RetroSharp.Core`, `RetroSharp.Parser`, `RetroSharp.Language.Frontend`,
   and the SDK compiler model and frontend (`RetroSharp.Sdk.CompilerModel`,
   `RetroSharp.Sdk.Frontend`) whose call readers, intrinsic catalog and
   storage locations the core already used. It never references a target,
   an SDK plugin or the CLI (only the plugin contract arrives, through the
   compiler model); an architecture test pins that list.

Hardware lowering stays target-specific: video, audio, input poll, ROM header
and layout, WorldPack emitters, and physical frame plans (ADR 0001). SDK
operation lowerers were on this list; ADR 0016 takes them off it one operation
family at a time, moving their semantics into SDK plans written once and their
emission into one emitter per CPU family, so the Z80-family targets keep only
hardware primitives and the NES keeps its 6502 emitter beside its own
primitives. The language compiler remains target-neutral; the Z80-family layer
is a target backend library, not part of the language.

While the Game Boy target moves onto the shared layer, its tracked ROMs must
remain byte-identical; that is the regression oracle for each step.

## Consequences

- A Master System target writes only its hardware lowering, banking model, and
  dialect choice; it does not copy the about 6,000 lines of compiler and
  builder that a NES-style mirror would need.
- Fixes to expression, control-flow, and call generation reach every
  Z80-family target at once, avoiding the drift visible between the Game Boy
  and NES mirrors.
- The refactor costs roughly two to three weeks before Master System work can
  use it: about 1,500 lines moved for the builder and dialect, and about 4,000
  lines plus about 30 layout or banking points put behind ports for the core.
- NES keeps its separate 6502 backend; this decision does not try to share
  code generation across CPU families.

## Implementation sequence

1. #1056: Z80-family builder and SM83/Z80 encoding dialect.
2. #1057: injectable banking model (MBC1, Sega mapper), after #1056.
3. #1058: shared language core with a target lowering port, after #1056.

Master System boot (#1030) depends on #1056 and #1058; its Sega mapper banking
(#1036) depends on #1057.

## Considered alternatives

### Dialect inside the Game Boy project

Parameterizing `GameBoyRuntimeCompiler` by dialect without a separate layer is
the smallest change, but Master System I/O (VDP and PSG through `OUT` ports,
the Sega mapper) would live beside Game Boy hardware code and the two targets
would share hardware assumptions. Rejected.

### Independent Z80 backend

Mirroring the Game Boy backend for Z80, as NES mirrors it for the 6502, keeps
targets isolated but duplicates code whose encodings are about 90% identical
and repeats the drift already seen between the existing mirrors. Rejected.
