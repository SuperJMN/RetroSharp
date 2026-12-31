# ADR 0019: Three layers: the language, targets that offer hardware work, and SDK libraries over it

- Status: Implemented (#4829)
- Date: 2026-11-17
- Amends: ADR 0016 D1 (where layer 1 lives) and D6 (layer 1 as "the SDK layer
  that already exists"); keeps its D2, D3, D4, D5, D7 and D8
- Roadmap: #3341

Paths are under `src/` unless they say otherwise. Facts about the code are
those of master on 2026-11-17; counts of lines are roadmap #3341's of
2026-11-16.

## Context

`docs/ArchitectureOverview.md` (golden rule 4) has long named the end of the
SDK: a library written in the language over per-target intrinsics, with the
operation model as a bridge. ADR 0016 then put the SDK's semantics, as plans,
in the compiler assemblies (`RetroSharp.Sdk.CompilerModel`,
`RetroSharp.Sdk.Frontend`) and said in its D6 that "layer 1 is the SDK layer
that already exists". The two point in different directions, and the code has
followed ADR 0016:

- The language compiler (`RetroSharp.Core`, `RetroSharp.Parser`,
  `RetroSharp.Language.Frontend`) references no SDK or target project and
  names Portable2D in no code, only in comments.
- The SDK host is mostly Portable2D: about 8,200 of the 18,600 lines of
  `RetroSharp.Sdk.Frontend` and 13,700 of the 18,600 of
  `RetroSharp.Sdk.CompilerModel` are its concepts as C# types
  (`Sdk2DOperation`, `SdkAudioOperation`, `PalettePlan`, `WorldPack`, the
  camera and sprite plans, the Tiled reader, `SdkStaticSetupPlan`).
- The plugin contract, `RetroSharp.Sdk.Plugin.Abstractions`, holds
  Portable2D's own target ports, lowering contexts and resource binders (such
  as those of `SdkPluginPortable2DTargetPorts.cs` and
  `SdkPluginPortable2DResources.cs`; `docs/SdkPluginBoundary.md` lists them),
  so a new concept cannot be written in the plugin alone.
- The targets implement the SDK: of the 88,000 lines of `RetroSharp.GameBoy`,
  `RetroSharp.NES`, `RetroSharp.MasterSystem` and `RetroSharp.Z80Family`,
  about 56,000 are Portable2D concepts (camera, streaming, scene activation,
  collision, tile changes, sprites, effects, palettes, audio).
- A library cannot ask a target for hardware work. Its `[intrinsic] extern`
  declarations reach a fixed catalog, `TargetIntrinsicOperation`
  (`Sdk.CompilerModel/Sdk/TargetIntrinsicCatalog.cs`), whose 33 members are
  named after the SDK (`camera_apply`, `world_set_tile`,
  `world_begin_activate`, `sprite_effect_show_level`...); none names
  hardware. So every new concept means C# in the compiler: by lines, the SDK's
  run-time code is about 95 % C# emitters and 5 % source.
- Some of the SDK already follows the other direction: `follow.rcs`,
  `kinematics.rcs`, `random.rcs`, `game.rcs`, the screen-fade state machine
  (`screen.rcs`) and the triggers the plugin's analyzers generate are source
  that no file of the SDK host or of a target knows. `ActorSlots` and the
  spawns are source too, and the plugin's descriptor says which storage
  report group each is in (`StorageGroups`, #3469).

A limit does not move: the work done inside a vertical blank is priced by the
cycle. On the Game Boy a streamed column costs about 1,400 T of 4,560
(ADR 0017); on the NES a 30-row column takes 480 of about 2,000 cycles.

## Decision

### D1. Three layers

Each layer knows only the one below it.

| Layer | Knows | Does not know | Lives in |
| --- | --- | --- | --- |
| The language compiler | the language | any SDK, any target | `RetroSharp.Core`, `RetroSharp.Parser`, `RetroSharp.Language.Frontend` |
| A target | its CPU and its machine: code generation, ROM, banks, memory, and hardware work named as hardware (write these cells in the vertical blank, set the scroll, publish the sprite table, read the pad, read a byte of banked data) | scenes, cameras, logical sprites, effects, a HUD, or any other concept of a library | `RetroSharp.GameBoy`, `RetroSharp.NES`, `RetroSharp.MasterSystem` (with the Game Gear as its profile, ADR 0013), `RetroSharp.Z80Family` |
| An SDK library (Portable2D) | its concepts, over the target's hardware work | nothing of it lives in the layers above | its own source (`sdk/`) and its own assemblies: RetroSharp source where it fits the budgets, its own C# emitters where it does not |

The SDK host (`RetroSharp.Sdk.Frontend`, `RetroSharp.Sdk.CompilerModel`,
`RetroSharp.Sdk.Plugin.Abstractions`) is not a fourth layer of concepts: it
gives any library the stages a library needs (collect its operations, plan
its static setup, bind its resources) without naming that library's
concepts.

### D2. The language gains no hardware access

The language does not come closer to the machine: it gains no register, port
or memory access, and a developer never sees hardware (owner, 2026-11-16). A
library calls a target's work by name, through the `[intrinsic] extern`
declarations and `[target]` variants the language already has. Writing the
whole SDK in RetroSharp is welcome where it comes cheaply; it is not the aim.

Two opt-in calls expose hardware choices. Portable2D implements
`Tilemap.SetScroll` over `vblank_scroll_set`. Its `Palette.Set` resource
writes one entry in the target's own palette at setup.

### D3. A target offers its hardware work, named as hardware

A target's surface to a library is a list of hardware work, each entry named
as what the machine does, never as a library concept. The entries are ADR
0016 D4's primitives, made the target's public surface. The source-facing
catalog is `TargetIntrinsicCatalog`. Portable2D implements its input handling over
`pad_read`. A target also offers a
RAM-block reservation allocator (`IZ80FamilyRamAllocator` on Z80-family
targets, #4863; `INesRamAllocator` on the NES, #4884) so a library carves the
RAM blocks its active families need from the target's memory pool on demand, under its own
library name, rather than keeping library state in the target's fixed layout.
The library declares a block once, as an ordered list of sized fields
(`RamBlock`, target-neutral, #4875): their offsets, the block's size, its
symbols and the error of reading a field the program did not reserve come from
that declaration, and no class writes an offset.

### D4. What moves to source and what stays machine code

- The policy of a concept moves to the library: when to write ahead, what to
  invalidate, what an activation does in which order, what a HUD row holds.
  It is RetroSharp source where it fits the frame budgets and the fixed
  bank's room, and otherwise the library's own C# emitter, one per CPU family
  as ADR 0016 D3 says.
- Machine code with a cycle budget stays in the corresponding emitter.
  The library handles packed map decoding and audio driver updates.
  The target handles the timing of transfers in vertical blank, sprite
  publication, banking and register access.

A move that only relocates code leaves every ROM unchanged (`diff_roms.py`);
a move that replaces an emitter by source stays inside the frozen
benchmarks' frame budgets and the fixed bank's room, measured in its pull
request. Maintainability comes before performance during the move, never
safety or correctness.

### D5. Separation by references first, vocabulary second

The build enforces a boundary that cannot leak unseen: once no project of
the language compiler, of a target or of the SDK host references a library
assembly, a new leak does not compile. Architecture tests then check the
vocabulary that crosses: no library's name, id or coined name in those
projects.

### D6. Amendments to ADR 0016

- **D1.** Layer 1, the common semantics, lives in the library (its source and
  its compile-time assembly), not in `RetroSharp.Sdk.CompilerModel` or
  `RetroSharp.Sdk.Frontend`. Layer 2's SDK emitters are the library's, one
  per CPU family. Layer 3's primitives are the target's offer of D3.
- **D6.** Layer 1 is no longer "the SDK layer that already exists": the SDK
  host becomes generic (D1 here), and the targets reference no library
  assembly (D5).
- Kept: D2 (plans are immutable data) and D3 (one emitter per CPU family)
  for their rules, while the homes their first points name (D2.1: the compiler
  model and the SDK frontend; D3.1: `RetroSharp.Z80Family`, with no new
  assembly) move with D1; D4 (hardware per machine), D5 (what is not
  unified), D7 (one family per change, with its migration rules) and D8 (the
  brake).

### D7. Mechanisms, their invariants and their guards

| Mechanism | Invariant | Guard | Targets |
| --- | --- | --- | --- |
| The language compiler | references no SDK or target project | `CompilerModelArchitectureTests`, `LanguageFrontendArchitectureTests`, `ArchitectureBoundaryTests` | all |
| No hardware in the language | no register, port or memory access in the grammar or the language model | review; roadmap #3341 changes no grammar | all |
| Portable2D's ids | the targets and the storage report read no `Portable2DIds`; only the code that collects Portable2D's operations does | `Portable2DIdsArchitectureTests` (#3344) | all |
| The SDK host decides by data | no decision by a library's package name or a name coined from it | `SdkHostVocabularyTests` | all |
| The target's hardware work | named as hardware, offered to a library's source | `LayerRatchetTests` | all |
| The proof and the gate | one family in source, measured against its emitter; where each family goes; a ratchet | `LayerRatchetTests` and #3347 | GB, NES, SMS, GG |
| Language, machines and SDK host | No Portable2D project or binary references, ids, calls or package names. No library concepts in types, members, parameters, labels or diagnostics. | `CompilerModelArchitectureTests`, `SdkHostVocabularyTests` | all |
| Catalog and result port | All built-ins name hardware. The plugin contract retains only the integer result port. | `LayerRatchetTests` | all |
| Library RAM block reservation | a library reserves named RAM blocks with size, alignment, memory class, and optional debugger symbols from the target's RAM pool on demand; unused families take zero bytes, reserved blocks are zeroed at boot and reported under the reserving library in build/capacity reports, `.sym`, and `.runtime-abi.json` | `Z80FamilyMachineLoweringTests`, `GameBoyRuntimeMemoryLayoutTests`, `GameBoyCapacityReportTests`, `GameBoySymbolFileProjectionTests`, `MasterSystemCapacityReportTests`, `NesLibraryRamTests` | GB, NES, SMS, GG |
| Independent source library | The board displays a checkerboard and sprite and responds to Right with no default SDK. | `SpriteTableTests.Hardware_board_library_shows_its_tiles_and_moves_the_sprite_with_the_pad_without_plugins`, `SpriteTests.The_board_without_plugins_shows_four_cells_and_moves_its_sprite_with_the_pad` | all |

## Consequences

- A new concept of a library is written in the library: in its source, or in
  its own emitter over the target's hardware work. It no longer needs a member
  of `TargetIntrinsicOperation`, a case in each target's lowerer or a port in
  the plugin contract.
- [Tiny.Board](../../samples/hardware-board/README.md) exercises the boundary
  with RetroSharp source alone. Portable2D keeps its own typed analysis and
  machine code where its frame costs require it.

## Considered alternatives

### Raw hardware access in the language

GBDK and cc65 write their libraries in C and assembly over memory-mapped
registers and ports the language reaches. It would let a library reach the
machine with no target work at all, but every program could then reach it
too. The owner rejected it (D2): the targets name their work instead.

### Keep the SDK in the compiler, as ADR 0016 left it

It works and is guarded, but every new concept means C# in the SDK host and
in each target, and the plugin contract grows a port per concept. The
compiler then cannot host another library, and the targets keep about 56,000
lines that are not hardware.

### Write the whole SDK in RetroSharp source

The work priced by the cycle does not fit in source on these machines today
(the column copy, the packed decode, the sprite publish). D4 keeps it machine
code behind named hardware work; source takes the policy only.

### Guard by vocabulary alone

An architecture test over names finds a leak only in the words it lists; a
reference the build refuses finds every one. D5 puts the references first.
