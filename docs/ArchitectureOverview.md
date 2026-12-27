# RetroSharp Architecture Overview

Status: current active architecture reference. Last updated: 2026-11-17.

This is the routed answer to "what layer owns a new concept?". It holds the
active layer model, capability model, shared SDK operation model, golden rule,
and shared world-map resource. It describes the code as it is; where the
layers are going is
[ADR 0019](adr/0019-three-layers-targets-offer-hardware-work.md). GitHub
issues own live work; completed planning records are indexed under
[`history/`](history/README.md).

## Goals

- Keep the RetroSharp language small, explicit, and target-neutral.
- Define a portable 2D SDK for common tile/sprite machines.
- Keep hardware out of the language: no register, port or memory access in it,
  and a developer never sees hardware (ADR 0019 D2).
- Make Game Boy and NES the first compatibility pair for the portable 2D contract.
- Preserve the Game Boy runner as the acceptance sample while reducing target-specific leakage.
- Fail early when a feature does not fit a target's declared capabilities.

## Non-goals

- No hidden VM, heap, GC, exceptions, or dynamic runtime.
- No promise of unlimited sprites, free palette changes, or arbitrary VRAM writes.
- No automatic physics engine in the portable SDK.
- No portable guarantee for scanline effects, mapper-specific tricks, or machine-specific register behavior.
- No requirement that every target supports HUD, diagonal scrolling, or software sprites.

## Layer Model

The layer model is enforced by `src/RetroSharp.Architecture.Tests`: the
packable `RetroSharp.Sdk.Plugin.Abstractions` assembly must remain a leaf;
plugin implementations depend only on that contract from RetroSharp, and
CompilerModel only on it and `RetroSharp.Core`. Language projects must not
reference the plugin contract, compiler model, SDK frontend, or target
assemblies; language source must stay free of portable-SDK/target domain
terms; portable SDK projects must not reference concrete targets; and any
non-target raw hardware terminology must be explicitly allowlisted.

ADR 0019 defines three layers. The language owns parsing, types and
control flow. Targets offer named hardware work, allocate physical RAM and
ROM, and enforce the safe transfer window. Libraries implement gameplay
concepts in source and, where timing or asset preparation requires it, in
their own compile-time assemblies. The generic SDK host binds the libraries
selected by the composition root. The CLI uses `RetroSharp.Sdk.Bundle`.

`CompilerModelArchitectureTests` checks project and assembly dependencies.
`SdkHostVocabularyTests` checks names, parameters, package and operation
identifiers, calls, labels and diagnostics across the language, host and
machines. The
[board sample](../samples/hardware-board/README.md) runs its own source
library on all five profiles with `--no-default-libraries`.

### Language

The language defines source syntax, types, data layout, and ABI. It must not know about cameras, sprites, tilemaps, or controller semantics.

The language is split by ownership without duplicating its program model:

- `RetroSharp.Parser` owns the grammar, `ProgramSyntax` canonical AST, printing,
  and the exhaustive `SyntaxWalker` / identity-preserving `SyntaxRewriter`.
- `RetroSharp.Language.Frontend` owns semantic facts, target-neutral validation,
  specialization, normalization, and zero-cost erasure over that same AST. Its
  small production seam is `ILanguageFrontend`; it exposes authored preparation
  and generated-program finalization with named result types. A target reads
  constants and operand types through one `OperandTypes` it binds to its own
  declared types and cast check.

Language work belongs here:

- Fixed-width primitives: `u8`, `i8`, `u16`, `i16`, `bool`.
- Internal addressability and ABI policy for static data, ROM data, RAM data,
  and target intrinsics. Public gameplay source should use SDK/resource facades
  instead of `ptr<T>`, raw buffers, or hardware addresses.
- `struct`, `enum`, fixed-size arrays, constants, casts, operators, and
  structured control flow. The current cartridge path already has the first
  zero-cost slice of type aliases, top-level and block-local constants with
  optional type annotations, decimal/hex/binary integer literal spellings with
  `_` separators and width suffixes, `sizeof(type)`, `offsetof(type, field)`,
  `countof(array)`, enums, local structs with named and shorthand initializer
  lists, fixed-size local arrays of scalar values or mixed-width structs,
  byte-array initializer lists and initializer-inferred lengths, per-element
  struct-array initializer lists, constant or runtime indices, struct-array
  field access such as `actors[i].x`, explicit casts to scalar local types, byte
  and direct 16-bit arithmetic/compare/assignment, bitwise compound assignment,
  statement-only `++`/`--`, half-open range membership expressions,
  `if`/`else if`/`else`, no-fallthrough `switch` with multi-value and half-open
  range cases, post-test `do while`, `while (true)` infinite loops,
  short-circuit logical conditions and byte-backed 0/1 logical value expressions
  including unary `!`, byte-backed conditional value expressions, inline
  statement helpers, inline single-return expression helpers, expression-bodied
  helpers, named arguments and default parameter values for inline helpers,
  counted `for` loops, half-open range `for` loops, and `break`/`continue`; the
  broader shared ABI/layout work remains outside this slice.
- Functions, parameters, returns, calling convention, and attributes.
- Memory placement attributes such as `[section]`, `[bank]`, `[zeropage]`, or `[align]`.
- Target attributes such as `[target("gb")]` or `[intrinsic]`.
- Namespaces or modules if needed to separate SDK and intrinsics.
- Zero-cost high-level ergonomics such as SDK namespaced dot calls, type-aware
  receiver methods, immutable `let` locals, switch expressions, purity/inline
  contracts, restricted class syntax, static interfaces,
  closed generics, and nominal fixed-layout unions.
  `GenericSpecializationLowerer` closes canonical aggregate/helper/union type
  vectors; `StaticInterfaceCatalog` validates concrete capabilities;
  `UnionInterfaceProjectionLowerer` materializes a conforming union's exhaustive
  case receivers; static-interface lowering resolves and erases receiver
  identities; and `FixedUnionLowerer` turns closed alternatives into ordinary
  explicit tag/payload storage and direct branches. All three surfaces erase in
  the shared frontend and are permitted only when targets receive concrete
  storage and calls they already understand. These features must not require
  heap allocation, delegates, closure objects, boxing, virtual dispatch, runtime
  interface tables, RTTI, generic dictionaries, or hidden object identity.

### Portable 2D SDK

The portable SDK defines game-facing concepts that can be lowered to multiple machines when the target has enough capability.
The public facades live in `sdk/RetroSharp.Portable2D`. The plugin
`RetroSharp.Sdk.Plugins.Portable2D` declares their resources and operations.
`RetroSharp.Sdk.Portable2D` analyzes calls and builds plans. Its machine
extensions emit the code using the target's hardware services.

SDK work belongs here:

- Frame boundary: wait for frame, begin/end frame if needed.
- Tick-based input: poll, down, just pressed, just released, hold ticks.
- Logical resources: tilesets, maps, sprite sheets, palettes, animations, collision flags.
- Tile/world API: read tile id and tile flags from scene data.
- Camera API: set viewport position, apply scroll, stream map columns/rows.
- Logical sprites: variable logical sizes, metasprite lowering, flip, palette slot, animation frame.
- Collision queries: tile flags and AABB checks.
- HUD API: text rows at the bottom of the screen, shown as each target can.

### Target Intrinsics

A library's source reaches a target through `[intrinsic("id")] extern`
declarations. The ids form one catalog, `TargetIntrinsicOperation`
(`RetroSharp.Sdk.CompilerModel`, `TargetIntrinsicCatalog.cs`), plus the
namespaced operations a plugin declares. The 17 built-in operations name hardware work (ADR 0019 D3, #3346).
A source library can use them without importing Portable2D.

- `vblank_wait()` waits for a fresh vertical blank, publishes the sprite
  and scroll shadows and drains pending cell writes, palette writes, tile
  transfers and registered jobs within the machine's safe window. It does
  not advance the library's timers or sprite clock.

- `vblank_cell_write(u8 column, u8 row, u8 tile)`: cell `column` (mod 32),
  `row` of the background map shows the machine's own tile from the next
  frame boundary, written in its vertical blank; a row past the map is
  dropped, and a write that finds the queue full waits for a vertical blank.
  It goes through the queue of run-time `Tilemap.Set`, whatever scene is
  active.
- `vblank_cell_room() -> u8`: how many more such writes the next vertical
  blank takes before one waits (the target's `TilemapQueueCapacity` less the
  writes queued).
- `vblank_cell_flush()`: every cell write the target has queued for the next
  vertical blank, the redraws of changed and collected cells included, written
  now; only while a commit holds the display off, when video memory is open
  on every target. The scenes' memory draws a remembered cell with it (#3329).
- `pad_read() -> u8`: the buttons of player 1's pad held now, bit n for the
  portable button n (`A`, `B`, `Select`, `Start`, `Right`, `Left`, `Up`,
  `Down`); a button the pad lacks is never held. Portable2D's `Input` is source
  over it (`input.rcs`, #3347), and tells the target's missing buttons from the
  target constant `__rs_pad_buttons`.
- The cartridge's battery-backed RAM, which keeps its bytes while the console
  is off (`TargetIntrinsicCatalog.BatteryRam`, #3085). A place is a byte of
  that RAM, counted from its first; the RAM is open only while one of these
  runs, and a program that calls any of them gets a cartridge that has it.
  The catalogs of the Game Boy (`docs/GameBoyTarget.md`, "Battery RAM"), the
  Master System and the Game Gear (`docs/MasterSystemTarget.md`, "ROM and
  Boot") and the NES (`docs/NesTarget.md`, "Cartridge Profiles") hold them.
  What every target decides the same way, whether a program calls them, where
  a copy goes and whether it fits, and the build report's `batteryRam`
  section, is `BatteryRamWork`'s; the Z80 targets lower them once by
  `Z80FamilyBatteryRam`, whose routines lie in the fixed region and differ
  only in how the target opens the RAM, and the NES by its own 6502 routines
  in the pinned R7 bank. Portable2D's `Save` is source over them
  (`save.rcs`).
  - `battery_ram_out<T>(u16 at, T storage)`: the bytes a storage holds, written
    from the place `at` on. A storage is a variable, a field or an element at
    a constant index, of a struct, class or union type; its bytes go in the
    order its type declares them, wherever the compiler placed them. `at` is a
    constant, and bytes that would pass the RAM's end are an error at the
    storage (RS3302).
  - `battery_ram_in<T>(u16 at, ref T storage)`: the same bytes, read back into
    the storage.
  - `battery_ram_read(u16 at) -> u8` and `battery_ram_write(u16 at, u8 value)`: the
    byte at a place, read or written. The place is a run-time value and wraps
    at the RAM's size, so none lies outside the RAM.
  - `battery_ram_bytes() -> i16`: the bytes of battery-backed RAM this build's
    cartridge provides for `Save` (8,192 on Game Boy, Master System, Game Gear,
    and Save-only NES builds; 2,048 on partitioned NES PRG-RAM builds). Resolved
    to a constant literal once the target knows its partition, without itself
    requiring a battery-backed cartridge.
- `sprite_entry_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs)`: writes one raw
  hardware entry into the target's RAM shadow sprite table (indices `0..39` on
  Game Boy; `0..63` on NES, Master System, Game Gear and Mega Drive. Out-of-range indices
  are dropped safely without corrupting adjacent RAM), published to hardware
  OAM/SAT at the next frame boundary inside VBlank (#3346, #4823). Coordinates,
  tile index, and attributes are raw machine bytes: on Game Boy sprites are
  8x16 (`tile & 0xFE` top, `tile | 1` bottom), OAM X/Y are biased by (+8, +16)
  and `y == 0` hides; on NES hardware renders at `y + 1` and `y >= 240` hides;
  on Master System and Game Gear hardware renders at `y + 1` (with Game Gear's
  window offset `(48, 24)`), `y == $D0` terminates the sprite list, `y == $E0`
  hides an individual slot, and `attrs` is evaluated for side effects and
  ignored. On Mega Drive, the VDP adds a bias of 128 to both coordinates
  for 8×8 entries. The attributes byte supplies the high byte of the tile word.
  The shadow table is shared with `Sprite.Draw` (logical sprite draws
  overwrite and auto-hide entries in their own range, while raw entries outside
  that range persist across frames), and `Scene.Activate` clears all non-HUD
  shadow sprite entries on every target (preserving a Master System / Game Gear
  HUD drawn with sprites in its reserved leading entries) so gameplay sprites
  never ghost across scenes.
- `vblank_scroll_set(u8 x, u8 y)`: sets the hardware background scroll to pixel
  `(x, y)` for the next frame boundary, published inside VBlank alongside the
  sprites (#3346, #4818). In a program that never waits for a frame, Game Boy
  and Master System/Game Gear write the scroll registers directly (under
  `DI`/`EI` on SMS/GG) and NES waits for VBlank before writing `PPUSCROLL`.
  Hardware background surfaces differ by machine: Game Boy wraps 256×256,
  Master System/Game Gear wrap 256×224 (with the Game Gear LCD window offset),
  and NES wraps `y` modulo 240 (avoiding the attribute table `240..255`) over
  a 512 px-wide horizontal pair of nametables (`$2000` then `$2400` under
  2-screen vertical mirroring). The shadow is shared with `Camera.Apply()`, so
  the last write before a frame wait wins, and Portable2D's `Scene.Cover()`
  overrides the registers while the whole page shows without clobbering the
  shadow (band covers `Scene.Cover(rows)` keep the hardware Window fixed on
  Game Boy and are rejected alongside `vblank_scroll_set` on NES, Master
  System, and Game Gear).
- `vblank_palette_write(u8 entry, u8 color)`: one byte of the machine's palette
  memory, shown from the next frame boundary, written in its vertical blank
  (#3346, #4825). The entry wraps at the palette's size and the color is the
  machine's own byte: on Game Boy entries 0-2 are `BGP`, `OBP0` and `OBP1`
  (entry 3 is dropped); on NES the 32 entries at `$3F00` (an entry whose index
  is a multiple of 4 also writes its `$3F10` mirror, as the PPU does); on
  Master System the 32 CRAM entries; on Game Gear the 64 CRAM bytes, two to an
  entry (`GGGGRRRR`, then `----BBBB`). On Mega Drive the 128 bytes are in
  CRAM word order (`----BBB-`, then `GGG-RRR-`). Each target keeps the palette in a RAM
  shadow, which boot and every scene activation load with what the palette
  shows, and uploads the whole shadow in the next vertical blank after a write,
  so a write lasts until a later write or an activation loads that entry. In a
  program that never waits for a frame, Game Boy writes the register at once
  and the other targets wait for the next vertical blank and upload there. The
  Game Boy keeps the shadow at a fixed `$C0E4-$C0E7`; the other targets reserve
  it only in a program that calls the intrinsic.
- `vblank_palette_read(u8 entry) -> u8`: the byte of the machine's palette
  memory that shows from the next frame boundary (#4952). That is what boot or
  the last scene activation loaded, or what a `vblank_palette_write` left since,
  read from the same shadow, with the entry numbered and wrapped as for the
  write. On Game Boy, entry 3 answers 0, and a program that never waits for a
  frame reads the register itself. A program that only reads keeps the shadow
  too. Library source reads a scene's colors with it.
- `vblank_tile_upload(string table, u16 offset)` schedules a hardware pattern
  transfer from a named ROM table. The offset selects an eight-byte row of
  tile numbers on [Game Boy](GameBoyTarget.md) or an eight-byte row pointing
  to ROM patterns on [Master System and Game Gear](MasterSystemTarget.md).
  `vblank_tile_upload_hold(bool paused)` pauses or resumes the transfer queue.
  Portable2D steps its background animation timers before the wait and requests
  transfers only when a frame changes.
- `bank_read(string table, u16 offset) -> u8`: reads one byte at a 16-bit
  offset from a compile-time-named read-only ROM data table (`DeclareBankedData`
  up to 64 KiB, `DeclareRomTable`, or project `immutableData`) (#3346, #4821). The first
  argument is a compile-time string (propagated through `const string` and
  helper parameters). Each target places referenced banked tables in its native
  ROM banking window (MBC1 `$4000..$7FFF` 16 KiB banks on Game Boy, Sega mapper
  slot 2 `$8000..$BFFF` 16 KiB banks on Master System / Game Gear, and MMC3 R6
  `$8000..$9FFF` 8 KiB banks on NES), maps the target bank in a fixed-bank
  helper when banked, and restores the caller's active code bank on return so
  callers in both fixed and switchable code banks resume safely. Tables that
  never exceed one bank pack inline or into single-bank data pools; tables
  larger than one bank split into bank-sized chunks transparently. Programs
  that never read a named table emit no helpers or banked tables for it.

No intrinsic names a register or a port, and the language has no raw
hardware access. `LayerRatchetTests` checks the catalog against the hardware
work above and limits the plugin contract to its integer result port.

## Current API Classification

| API | Layer | Notes |
| --- | --- | --- |
| `WorldMap2D` | Portable SDK resource | Dimensions plus per-tile collision `WorldTileFlags`, with each tile's game-defined kind in the same byte. Holds no target tile numbers. |
| `SdkWorldCatalog` | Portable SDK resource catalog | Preserves every typed `WorldAssetDeclaration` in source order; exactly one scene is the compatible startup scene, while two or more select none by declaration order. |
| `SdkWorldActivationProgram` | Portable SDK activation lifecycle | Separate neutral stream for `Scene.BeginActivate(SceneAsset)`, `Scene.AdvanceActivation()`, and the compiler-internal active-world query used to bind actor spawn passes. Game Boy, NES and Master System/Game Gear implement bounded runtime adapters. See [`SceneActivation.md`](SceneActivation.md). |
| `WorldTileGrid` | Target render data | Already-lowered per-target background tile numbers, produced and consumed per target. |
| `WorldTileFlags` | Portable SDK resource | Defines `Empty`, `Solid`, `Hazard`, and `Platform` in bits 0..2; bits 3..7 of a cell's byte hold its game-defined tile kind (`WorldTileKinds`, see [`WorldCoordinateCollisionContract.md`](WorldCoordinateCollisionContract.md#tile-kinds-and-collected-cells)). |
| `Scene.Flags(...)` | Portable SDK resource/setup | The `world_flags` declaration of one scene column's collision flags, beside `Scene.Column`. |
| `Scene.Map(...)` | Portable SDK resource/setup | The `world_map` declaration: builds the scene from the declared columns and flags, on Game Boy, NES and Master System/Game Gear. |
| Portable2D operation streams | Compiler architecture boundary | Each Portable2D machine extension collects its own operations. The test hosts read them from the extension before emission. |
| `Video.WaitVBlank()` | Portable SDK | Source steps active effects and tile animation before `vblank_wait`, then advances the sprite clock if needed. |
| `Input.Poll()` | Portable SDK | Current tick boundary: source over the `pad_read` hardware work, keeping the held, previous and hold-count state in static fields. |
| `Input.IsDown(...)` | Portable SDK | Good shared input semantics. |
| `Input.WasPressed(...)` | Portable SDK | Good shared input semantics. |
| `Input.WasReleased(...)` | Portable SDK | Good shared input semantics. |
| `Input.HoldTicks(...)` | Portable SDK | Available duration-count seam; the frozen runner's jump uses `Input.IsDown` plus a source-owned signed-velocity threshold and no jump cut. |
| `Button.*` arguments | Portable SDK | Input helpers accept enum members; bare lowercase button names are no longer public source. |
| `Sprite.Asset(...)` | Portable SDK resource | The plugin's `RetroSharp.Portable2D.SpriteAsset` resource declaration; each target lowers its art. |
| `Sprite.Draw(...)` | Portable SDK | The plugin's `RetroSharp.Portable2D.SpriteDraw` operation, with compile-time operands, lowered by Game Boy, NES and Master System/Game Gear. |
| `Sprite.Width(...)` | Portable SDK | The plugin's `RetroSharp.Portable2D.SpriteWidth` operation. |
| `Tilemap.SetScroll(x, y)` | Portable SDK raw escape hatch | Source over the `vblank_scroll_set` hardware work (#4818): sets the background scroll for dynamic boards drawn with `Tilemap.Set` without a `Scene` on Game Boy, NES, Master System, and Game Gear. Scrolling scenes should use `Camera` instead. |
| `Camera.Init(...)` | Portable SDK | The plugin's `RetroSharp.Portable2D.CameraInit` operation, lowered by Game Boy, NES and Master System/Game Gear. |
| `Camera.SetPosition(...)` | Portable SDK camera | Position-based camera API; Game Boy supports X and Y within the declared write budget, while NES supports four-screen X/Y movement with horizontal column streaming, vertical row streaming, and staggered diagonal edge updates. |
| `Camera.Apply()` | Portable SDK | The plugin's `RetroSharp.Portable2D.CameraApply` operation: commits the requested camera position at the frame boundary. |
| `Camera.AabbOverlaps(...)` | Portable SDK capability-gated query | Camera-relative AABB overlap as `bool`, for fixed-screen actors and projected world-space actors on long maps. `Camera.AabbTiles(...)` is its `u8` form. |
| `Camera.AabbHitTop(...)` | Portable SDK capability-gated query | Camera-relative AABB tile-hit bridge. Returns an aligned world-pixel `i16` top or `-1`/`0xFFFF` for no hit; byte destinations remain compatible only for active scenes up to 32 hardware rows. |
| `Scene.Column(...)` | Portable SDK resource/setup | The `world_column` declaration: compact source authoring for one scene column of tile ids; use `Scene.Load(...)` for editable Tiled maps. |
| `Palette.Set(...)` | Raw palette resource | Hardware a game sees: the `palette_set` resource declaration writes one entry of the target's own palette, over the colors planned from art, and is not portable. Hardware work of ADR 0019 D3 (#3346); `palette_background` and `palette_sprite` are the portable forms. |
| `palette_background(...)` | Portable SDK capability-gated declaration | Declares a logical background palette slot with four logical tones (0..3) that the target projects onto its hardware palette; see ADR 0005. |
| `palette_sprite(...)` | Portable SDK capability-gated declaration | Declares a logical sprite palette slot with four logical tones (0..3) that the target projects onto its hardware palette; see ADR 0005. |

## Capability Model

Every portable 2D API must be checked against the target descriptor before it is lowered.

Target descriptors should start with:

```text
Target2DCapabilities:
  name
  screenPixels
  screenTiles
  tileSize
  backgroundBufferTiles
  scrollAxes
  supportsFineScrollX
  supportsFineScrollY
  maxBackgroundTileWritesPerFrame
  maxAttributeWritesPerFrame
  scrollEdgeWrites
  clipsSpritesAtLeftEdge
  spriteCount
  spriteSizeModes
  maxSpritesPerScanline
  spritePaletteSlots
  backgroundPaletteSlots
  supportsSpriteFlipX
  supportsSpriteFlipY
```

Capability failures should be explicit compiler errors unless the API call requests a documented fallback.

Capability checks should use the shared targeting helpers so diagnostics stay
stable. `TargetCapabilityChecks` holds the reusable checks, such as
`RequireScrollAxis(...)`, which format unsupported-feature messages through
`TargetCapabilityErrorFormatter`.

## Library planning and target emission

Portable2D binds its declarations by resource id and walks the prepared
program in `Portable2DAnalysis`. It visits `SpriteDraw` values directly and
keeps separate typed streams for camera, collision and tile changes. A
physical wait separates concurrent draws. The library checks those frame
budgets before assigning hardware sprite slots. `TargetIntrinsicDescriptor`
records intrinsic id, runtime arity, return kind, and compile-time operand roles:
`AssetRef`, `ConstPaletteSlot`, `EnumFlags`, and `FoldedConstant`. Runtime operands
remain constants or fixed storage descriptors rather than a general expression
tree. SDK storage identity stays structured through target lowering:
`SdkStorageLocation.Local`, `Field`, `IndexedElement` (constant index), and
`RuntimeIndexedField` distinguish the supported access forms. Target runtime
compilers register field/element bindings at their existing allocation points
and resolve these descriptors with the active scope, retaining physical offsets,
strides, parameter aliases, and preallocated addresses. The NES lowering context
also carries storage descriptors. Diagnostic display text is never a lookup key
on this path; legacy source/ABI names remain available to the language mechanics
and user-variable reports. Flattened aggregate metadata is expanded into field
components at registration; this does not add support for ordinary nested struct
layouts that the target still rejects.

## Layer Boundary and Golden Rule

1. Keep framework concepts in library source, plans and emitters. Give a
   target a physical request, such as a pattern upload, banked payload or
   palette write. It places data, publishes addresses and checks costs.
2. Keep shared rules in one library plan. Portable2D uses shared Z80-family
   emitters on Game Boy and Sega, and a separate 6502 implementation for NES.
3. The operand IR (`SdkByteExpression`) stays at the level of "immediate value"
   or "storage location". Typed storage descriptors such as `Local`, `Field`,
   and `IndexedElement` are acceptable because they describe storage, not
   expression evaluation. Do not add `BinaryOp` or other general expression-tree
   cases: that would pull source syntax into the portable IR.
4. Source libraries reach hardware through `[intrinsic] extern` and use
   `[target]` variants for differences in coordinates or byte formats.

Where each piece lives:

- Source syntax, AST, printing, walker, and rewriter: `RetroSharp.Parser`.
- Target-neutral semantic preparation and erasure: `RetroSharp.Language.Frontend`
  through `ILanguageFrontend`.
- Operation collection from source, static setup and the frontend preparation: Portable2D's compile-time assembly,
  `RetroSharp.Sdk.Portable2D`, over the public stages of the SDK frontend, `RetroSharp.Sdk.Frontend`.
- Importers of Portable2D's resources (the Tiled reader, the logical Tiled map
  and the plans over a map, the packed world, VGM, sprite sheets), and its
  operation model (the operation records, their validators and the plans the
  library extensions read): `RetroSharp.Sdk.Portable2D`, the Tiled reader under
  `RetroSharp.Sdk.Portable2D.Tiled`.
- Target capabilities, intrinsic descriptors, resource contracts, requirement
  lifetimes and reports: `RetroSharp.Sdk.CompilerModel`.
- Plugin authoring descriptors, contexts, operand values, and minimal emitter:
  `RetroSharp.Sdk.Plugin.Abstractions`, under `RetroSharp.Sdk.Plugin`. Static
  registration, capability resolution, and intrinsic adaptation remain in
  CompilerModel; see [`SdkPluginBoundary.md`](SdkPluginBoundary.md).
- Portable2D's facades, descriptors, analyzers and generated documents:
  `sdk/RetroSharp.Portable2D` and `RetroSharp.Sdk.Plugins.Portable2D`.
- Portable2D lowering lives in `RetroSharp.Sdk.Portable2D.GameBoy`,
  `RetroSharp.Sdk.Portable2D.MasterSystem` (including Game Gear),
  `RetroSharp.Sdk.Portable2D.NES` and `RetroSharp.Sdk.Portable2D.Z80Family`.
  The targets expose machine extensions and implement the named intrinsics.
- Debugger symbol metadata: `GameBoySymbolFileProjection` /
  `NesSymbolFileProjection` consume their target-owned runtime-memory layouts
  and final build reports; the CLI only writes the requested sidecar.
- Ownership validation: `RetroSharp.Architecture.Tests` resolves compiled symbols and IL dependency edges; use exact source paths only for an intentionally physical module contract.

## Where Validation Lives

`RetroSharp.SemanticAnalysis` was an unconnected experiment — 2,052 lines that no production build
path ever called, only its own tests did, and those tests `Skip`ped `return`, `if/else`, and function
calls as unsupported. Issue #543 correctly deleted that second, incomplete node tree. The current
`RetroSharp.Language.Frontend` is deliberately different: production enters it twice through
`ILanguageFrontend`, it transforms the canonical `ProgramSyntax`, and it owns the semantic passes
that were previously live inside Parser. It must never introduce a second complete AST.

| Layer | Owner | Rejects | Example diagnostic |
| --- | --- | --- | --- |
| Syntax | `RetroSharp.Parser`: `RetroSharpParser.Parse` over the generated `RetroSharp.g4` ANTLR grammar | Malformed syntax; explicitly disallowed managed-object forms | `RetroSharpParser` marks each node's `Span` and returns syntax errors as coded `Diagnostic`s; `ParseRecovering` also gives the `ProgramSyntax` of text with syntax errors, each unreadable statement, declaration or member a `SkippedSyntax` with its span, and a statement, declaration or member whose expression the text cuts short (`x.`, `x.M(a,`, `a +`, `players[1].`, `if (x.`, `u8 F() => x.;`) kept with what is missing marked (`MissingExpressionSyntax`, an empty name, an unclosed call, an empty block), while compilation still stops at those errors; `"virtual dispatch requires a runtime method table"` for `virtual`/`override`/`abstract`, while managed allocation, destructors, concrete inheritance, and RTTI retain their cost-naming diagnostics |
| Local semantics | `RetroSharp.Language.Frontend`: `ConstantFolder` (over `ConstantEvaluator`, the one evaluator of constant values), `ConstantOperandValidator`, `TypeAliasResolver`, `LetTypeInference`, `BoolConversionValidator` (bool and integer-literal stores), `FunctionContractValidator`, `SwitchExpressionValidator`, `LanguageRulesValidator` | Constant/type-alias redeclaration, division by zero, constant zero divisors, negative constant shift counts and arithmetic or a comparison with a constant that fits no integer type, unknown symbols, ambiguous `let` word types, invalid declared-destination literal or literal-cast conversions, non-single-return `pure` helpers, malformed switch expressions, recursion (through parameter default values too), `break`/`continue` outside a loop of their function, arrays of structs over 255 bytes, initializer lists longer than their array or naming a field the struct lacks, repeats or cannot set | `"'a / Level.Nothing' divides by the constant zero in function 'Main'."`; `"Constant 300 does not fit u8 'p.X' (allowed -128..255). Use a value in that range, or store it in a wider type."`; `"pure helper '{name}' contains side-effecting statements..."`; `"switch expression requires a default arm"`; `"Function 'Bounce' calls itself through 'Main'; ... so write the repetition as a loop."` |
| Imports | `RetroSharp.Sdk.Frontend.SdkLibrarySource.Merge`, which resolves each file's imports against the library registry | Unknown `import` paths | `"Unknown import '{path}'."` |
| Target-selected language lowering | `RetroSharp.Language.Frontend`: `GenericSpecializationLowerer`, `StaticInterfaceCatalog`/`UnionInterfaceProjectionLowerer`/static-interface receiver erasure, then the `let` types and the bool and enum checks, then the recursion check of `LanguageRulesValidator` (on the program as written, so the union lowering's copies of helpers called on case views end), then `FixedUnionLowerer`, then `StorageZeroLowerer` (the compiler's internal zero form, which the SDK generates, to one store per field), then `StructAssignmentLowerer` (whole-struct assignments to field stores), hidden behind `ILanguageFrontend.PrepareAuthoredProgram` | Unknown/open/arity-invalid generics, invalid or unsatisfied constraints, inference conflicts/ambiguity, infinitely expanding specialization, illegal/recursive/ambiguous union layouts or conversions, non-exhaustive union patterns, invalid conformances or projected case requirements, runtime interface storage, ambiguous receiver identity, whole-struct copies between different struct types or of a struct with a nested struct or array field, zero-form storage with a field of a type that has no zero value | `"Type argument 'Hero' ... does not satisfy the full transitive constraint set..."`; `"Non-exhaustive fixed union switch over 'Mode'; missing case(s): Complete."`; `"Interface type 'IValue' may only appear as a helper parameter..."` |
| Portable SDK capability | `RetroSharp.Sdk.Portable2D`: `Portable2DChecks`, `SdkPaletteValidator`, checked against `Target2DCapabilities` | Portable calls a target's declared capabilities do not support: sprite size modes, scroll axes, palette slot ranges, per-frame/per-scanline hardware sprite budgets | `"Target '{name}' does not support horizontal fine scrolling."`; `"Target '{name}' supports {n} hardware sprites per scanline, but {m} are required on scanline {y} for drawing logical sprites in one frame."`; `"Target '{name}' supports {n} hardware sprites per scanline, but actor '{actor}' sprite '{sprite}' uses {m} hardware sprites on its busiest scanline."` |
| Target lowering | `RetroSharp.GameBoy` / `RetroSharp.NES` / `RetroSharp.MasterSystem`: `GameBoyRomCompiler`/`NesRomCompiler`/`MasterSystemRomCompiler` and their runtime compilers | Missing `Main`, unsupported local/field types, and hardware/resource limits (256 VRAM tile indexes, 40-sprite OAM, CHR ROM size, ROM bank count, WorldPack bank offsets) | `"The program has no entry; declare 'void Main()', where it starts."`; `"Game Boy sprite asset '{name}' exceeds the 256 tile VRAM index range together with the tiles placed before it."` (RS3302 in the sprite file) |
| CLI | `RetroSharp.Cli`: `TargetBuildExecutor`, `ProjectBuildInputResolver`, `ProjectManifestReader` | Bad manifests/paths, and every exception the layers above raise | Caught exceptions print `ex.Message` to stderr and return exit code 1; a manifest error is a diagnostic placed in the manifest and printed `path:line:column: error RS1234: message` (a missing source is RS3002 on its `sources` entry); a `CompilerDiagnosticException` prints each diagnostic as `path:line:column: error RS1234: message` at the place it carries, and a compiler message that is plain text, with no code or place, as `error: message`, never at a position guessed from its text. Command-line errors (an unknown option, `--help` included, or a missing value) print one line on stderr that ends with the help pointer or the command's usage (`check --json` puts it in the JSON `error`), and return exit code 1; no stack trace. |

`TargetFrontendPreparation.Prepare`, in Portable2D's compile-time assembly `RetroSharp.Sdk.Portable2D`, is the single cross-layer orchestration
owner. It reads the author's text once and reports its syntax errors, then
orders source merge and parsing (the merge reads each file once, resolves its imports and parses
the files into one program, keeping the author's tree) → class lowering (`LanguageFrontend.LowerClasses`: the
parser returns classes and qualified calls as written; this step turns them into structs,
`Class::Method` functions and `Class::field` storage, after binding every name; `LanguageFrontend.Bind`
runs that same bind alone, for a client such as the language server, and gives each name's symbol with
the declarations, name spans and documents that introduce it, the symbol of each name of a type as the
parser read it (`TypeSyntax`, a node's `WrittenType`), the type of each value expression, such as a call's
receiver, and of each type as written, with its type's symbol, aliases followed (`NameBinding.TypeOf`: the
type rule of the pipeline reading each name as its symbol), and `ProgramSyntax.NodesAt` the nodes at a position, outermost first) → target selection and viewport constants →
`ILanguageFrontend.PrepareAuthoredProgram` → resource binding →
source-package facade lowering →
`ILanguageFrontend.FinalizeGeneratedProgram`. The first language phase closes generics, validates
and erases interfaces, lays out and erases unions, resolves authored local semantics and validates
effects. The second repeats only the validations and normalizations required after SDK-generated
code, preserving the established diagnostic order. Only then do target collectors and emitters add
capability and hardware-resource checks. SDK preparation never names the individual language passes.

The erasure postcondition is architectural: SDK/resource collectors and every target may observe
only concrete parameter types, unique callable names, concrete receiver calls, ordinary fixed
aggregates, and direct scalar branches. Union declarations and type/declaration patterns, interface
declarations, conformance metadata, generic templates/type parameters/type references/calls,
interface storage, dispatch tables, RTTI, boxing, generic dictionaries/slots, thunks, and
interface-, generic-, or union-specific runtime ABI state must all be absent. Targets only honor
the ordinary explicit aggregate offsets produced by language erasure; they do not interpret union
cases or exhaustiveness.

The CLI's opt-in `--world-budget-report` in `RetroSharp.Sdk.Bundle` (`WorldBudgetReportFactory`,
`WorldBudgetProfileValidator`) is a diagnostic report, not a build gate: it prints ROM/CHR/staging/
VBlank usage versus per-profile limits as JSON with an `"ok"`/`"overflow"` status per category, and
never blocks a normal build.

## Shared Scene Map Resource

The first portable scene resource lives under `RetroSharp.Sdk.Portable2D`:

- `WorldMap2D`
- `WorldTileFlags`

`WorldMap2D` stores dimensions plus per-tile collision `WorldTileFlags` only —
it is the portable collision resource and deliberately carries no background
tile numbers. The same byte also holds the tile's game-defined kind in bits 3..7
(see "Tile Kinds And Collected Cells" in
[`WorldCoordinateCollisionContract.md`](WorldCoordinateCollisionContract.md#tile-kinds-and-collected-cells)).
Already-lowered, target-specific background tile numbers live in a separate
`WorldTileGrid` (also under `RetroSharp.Sdk.Portable2D`, but explicitly target render
data, not a portable promise), which each target's importer produces and that
target's rendering path consumes. Keeping the two apart means the portable
collision map is not conflated with target render payload.

Interpreting Tiled collision data into portable `WorldTileFlags` is
target-neutral and lives in `RetroSharp.Sdk.Portable2D.Tiled.TiledCollisionFlags`. It
reads Tiled JSON/XML objectgroups, `retrosharpCollision`/`retrosharpFlags`
custom properties, and collision-layer GIDs without any Game Boy or NES
specifics, so collision modeling is shared rather than owned by a target
backend. The importer in `RetroSharp.Sdk.Portable2D.GameBoy` calls this
shared code and handles Game Boy tile quantization, deduplication and
single-tilemap flattening.

The first Game Boy integration is `Scene.Column(...)`, `Scene.Flags(...)`, and
`Scene.Map(width, streamY, height)`. `Scene.Map(...)` builds a `WorldMap2D`,
derives the initial visible background rows from it, regenerates the streaming
ROM column tables, and generates parallel collision flag tables from the same
resource. `Scene.Column(...)` and `Scene.Flags(...)` remain the compact
source-authored path; editable runner-level maps should use `Scene.Load(...)`.
