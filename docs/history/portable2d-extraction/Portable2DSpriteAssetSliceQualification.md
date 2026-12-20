# Portable2D SpriteAsset resource slice qualification (#781, implemented by #786)

Status: the #781 qualification remains the acceptance baseline. #786 implements
the bounded production extraction described below: Portable2D owns the immutable
`SpriteAsset` descriptor and the `Sprite.Width`/draw operations, while Game Boy
and NES retain physical sprite policy.

Authority and baseline: live issues #781 and #767 plus the current tree at
`ab83d3da9a6597531eb2453a2a753c7b80454cf7` (2026-09-06), integrating PR #776's
`Input.Poll` typed target port. (Note: companion issue #777 for compiler-only
build is not integrated in this baseline commit). The baseline consumers
explicitly supply Portable2D; the default registry is empty and no longer
discovers bundled SDK source.

## Decision

Select the **typed `SpriteAsset` declaration, portable factory validation,
canonical handle identity, compile-time width query witness (`Sprite.Width`),
and bounded target materialization port** as the first external resource slice
to qualify for Portable2D.

A compile-time resource declaration is fundamentally different from a runtime
operation like `Input.Poll`:

1. It is declared at top level or as a straight-line block local in `Main()`.
2. It is bound by `SdkResourceBinder` before Actor Framework transformations,
   facade lowering, requirement-lifetime analysis, and static setup planning.
3. It has no runtime storage, address, pointer, or object identity; the
   declaration and handle are fully erased from `RuntimeProgram` before code
   generation.
4. Its consumer operations are typed witnesses: `Sprite.Width` is a
   `compileTimeOnly` query that folds to an immediate constant, while
   `Sprite.Draw` is a `frameLocal` requirement that populates target shadow OAM.
5. Target materialization (file decoding, 2bpp DMG/NES conversion, 8x16 vs 8x8
   slicing, VRAM/CHR placement, and rebasing) occurs during static setup
   through target-owned adapters.

This decision does **not** treat `SpriteAsset` as a generic byte table (such as
PushBox level data or asset-importer tables). Emitting raw byte arrays would
bypass typed handle binding, requirement-lifetime tracking, shadow OAM
allocation, hardware sprite assembly, and target frame safety. Neither does
this decision rename built-in compiler switches. Instead, it qualifies a
bounded, parser-free authoring descriptor and typed target port.

## Current ownership and phase ledger

The lifecycle of an authored `SpriteAsset` crosses discrete compiler phases
strictly ordered as defined in `TargetFrontendPreparation.cs`. The ledger below
separates Portable2D domain semantics, compiler handle mechanics, and target
physical hardware policy:

| Phase | Current owner and implementation | Coupling and frontier |
| --- | --- | --- |
| 1. Library source & descriptor merge | `SdkLibrarySource.Merge` with `SdkPluginRegistry`. Merges library sources and registers `SdkResourceFactoryContract` entries. | `Portable2DPlugin` supplies the facade source and immutable resource forms; CompilerModel registers the descriptor without owning Sprite binding or interpretation policy. |
| 2. Syntax & parsing | `RetroSharp.Parser` (`RetroSharpParser.cs`) parses generic top-level `type name = expr;` and block-local declarations into `ProgramSyntax.TopLevelDeclarations` and `DeclarationSyntax`. | Parser remains completely target-neutral and knows nothing about sprites, assets, palettes, or hardware. No language grammar changes are required or permitted. |
| 3. Contract & target validation | `SdkRequirementEffectContractValidator.Validate`, `TargetProgramSelector.Select`, `TargetViewportConstants.Inject`, `SdkImportResolver.ValidateImports`. | Validates requirement effect annotations against declared factories and injects target-neutral constants. |
| 4. Language frontend preparation | `LanguageFrontend.PrepareAuthoredProgram`. Transforms authored constructs into standard syntactic forms. | Language-level lowering; operates purely on target-neutral AST. |
| 5. Shared binding & handle canonicalization | `SdkResourceBinder.Bind` enforces generic scope, naming, identity, erasure and form matching, then invokes the descriptor's pure `Bind` hook for Sprite-specific validation. It creates `SdkResourceHandle` with canonical symbol `__rs_resource_<pkg>_<res>_<owner>_<name>`. | SpriteAsset's 1/3/4/8 forms, roles, defaults, validation and immutable descriptor are plugin-owned. The binder has no built-in SpriteAsset declaration or `sprite_asset` binding case. A narrow resolver compatibility maps an existing `SpriteAsset` handle consumer expecting `sprite_asset`; it does not recreate a compiler-owned resource kind. |
| 6. Actor Framework analysis & lowering | `ActorFrameworkLowerer.Analyze` and `ActorFrameworkLowerer.Lower`. Validates the `sprite:` operand of `Enemies.Def` via `SdkResourceHandleResolver` as `sprite_asset`. | Consumes the parser-free handle resolver; does not inspect target hardware details. |
| 7. Source package facade lowering | `SdkSourcePackageFacadeLowerer.Lower` lowers the Portable2D facade to namespaced plugin operations. | `Sprite.Width`, `Sprite.Draw`, and `Sprite.DrawTransformed` stay descriptor-owned; there is no central Sprite operation enum addition. |
| 8. Language frontend finalization | `LanguageFrontend.FinalizeGeneratedProgram`. Normalizes statements, blocks, and local declarations. | Finalizes AST structure before requirement-lifetime analysis. |
| 9. Requirement-lifetime analysis | `SdkRequirementLifetimeAnalyzer.Analyze` inspects the plugin-owned `SpriteWidth` (`compileTimeOnly`) and `SpriteDraw` (`frameLocal`) operations. Validates execution regions and scope containment; erases `scope` blocks; produces `retrosharp-requirement-lifetimes-v1` snapshot. | Logical region analysis only. Contains no byte sizes, banks, VRAM addresses, or physical upload schedules. It runs after facade lowering so namespaced plugin operations are visible. |
| 10. Program indexing & static setup planning | `SdkProgramIndex.Create` and `SdkStaticSetupPlanner.Create`. Organizes static setup steps: typed plugin resources first in binder order, followed by `LegacySteps` in direct call order. | The plan carries the plugin's immutable `SdkPluginSpriteAssetResourceDeclaration`, not a CompilerModel `SpriteAssetDeclaration`. |
| 11. Target materialization | `GameBoyStaticSetupMaterializer` / `NesStaticSetupMaterializer` consume the plugin declaration. They resolve the path, call plugin `Interpret` and `Validate`, then perform the existing target physical compile, placement, rebasing and registration. | Hardware format, memory placement, rebasing, and scanline limits are 100% target-owned. The plugin sees no VRAM addresses, CHR banks, or OAM layouts. NES keeps the existing typed-resource-before-world activation policy. |
| 12. Code generation & target lowering | `GameBoyCodeGenerator` / `NesCodeGenerator` dispatch the namespaced operations through `SdkPluginSpriteTargetPort`. The target port folds width and emits draw with runtime operand evaluation (`X`, `Y`, `Frame`, `FlipX`, `FlipY`) into the existing shadow OAM/DMA mechanisms. | The port exposes neither raw target memory nor a mutable compiler callback. Target instruction emission and register allocation remain target-owned; width remains zero-cost. |

## End-to-end trace of existing supported fixture

The qualification traces the stable fixture `validation/fixtures/portable2d-sprite-asset-v1`
(backed by `assets/marker.json`, identical to `samples/cross-target-camera/marker.json`):

```csharp
import RetroSharp.Portable2D;

SpriteAsset Marker = Sprite.Asset("assets/marker.json");

void Main()
{
    Video.Init();

    u8 sampledWidth = 0;
    u8 frameCount = 0;
    u8 posX = 16;
    u8 posY = 24;

    sampledWidth = (u8)Sprite.Width(Marker);

    while (true)
    {
        Video.WaitVBlank();
        Sprite.Draw(Marker, posX, posY, 0);
        frameCount += 1;
    }
}
```

### Trace through compiler phases

1. **Package metadata:**
   `retrosharp-library.json` supplies the Portable2D library source only. The
   separately loaded `Portable2DPlugin` owns the `SpriteAsset` resource
   descriptor, its 1/3/4/8 immutable forms, and the namespaced
   `SpriteWidth`/draw operation descriptors. It is passed through
   `--sdk-plugin-path`; the frozen compiler references only Plugin.Abstractions,
   never the concrete plugin.

2. **Declaration binding:**
   `SdkResourceBinder.Bind` matches `Sprite.Asset("assets/marker.json")` against
   the registered plugin descriptor. It performs generic lexical identity and
   form matching, then invokes the descriptor's pure `Bind` hook for the
   SpriteAsset-specific immutable facts. It constructs:
   ```text
   Handle:
     Name: Marker
     ResourceId: RetroSharp.Portable2D.SpriteAsset
     DeclarationType: SpriteAsset
     PackageImportPath: RetroSharp.Portable2D
     LexicalOwnerPath: program/top-level
     Symbol: __rs_resource_<hex(package)>_<hex(resourceId)>_<hex(owner)>_<hex(name)>
   SdkPluginSpriteAssetDescriptor:
     DeclaredPath: assets/marker.json
     SourceFrameWidth: null (self-describing JSON)
     SourceFrameHeight: null
     MaxPaletteSlots: 2 (default)
   ```
   The symbol notation above abbreviates `SdkResourceSymbol.Create`'s uppercase
   UTF-8 hex encoding; it is not a literal identifier to copy into source.
   References to `Marker` in `Main` are replaced by `IdentifierSyntax(handle.Symbol)`.
   The declaration `SpriteAsset Marker = ...` is removed from `RuntimeProgram`.

3. **Actor Framework analysis:**
   No actor definitions present in this minimal fixture; passes through.

4. **Facade lowering & program finalization:**
   - `Sprite.Width(Marker)` lowers to the namespaced plugin operation
     `RetroSharp.Portable2D.SpriteWidth(__rs_resource_...)`.
   - `Sprite.Draw(Marker, posX, posY, 0)` lowers to
     `RetroSharp.Portable2D.SpriteDraw(__rs_resource_..., posX, posY, 0, false, 0)`.
   - `LanguageFrontend.FinalizeGeneratedProgram` normalizes the AST.

5. **Requirement lifetime:**
   - `SpriteWidth` is plugin-declared `compileTimeOnly`: it creates no active edge or execution-region ownership.
   - `SpriteDraw` is plugin-declared `frameLocal`: it creates an active logical usage edge in `Main`'s loop region for the current frame.
   - The frozen snapshot records the bound resource identity and exit containment.

6. **Static setup plan:**
   `plan.TypedResources` retains `SdkPluginSpriteAssetResourceDeclaration` at
   index 0. A raw legacy `Sprite.Asset(Marker, ...)` setup form remains in
   ordered `LegacySteps` as `PluginSpriteAsset`, after typed resources.

7. **Game Boy materialization & lowering:**
   - `GameBoyStaticSetupMaterializer` calls the plugin descriptor's `Interpret`
     and `Validate` hooks before `GameBoySpriteAssetCompiler` reads
     `platforms.gb.frames`.
   - The plugin reports explicit contract diagnostics for invalid JSON,
     missing/non-object `platforms`, absent/non-array `frames`, and an empty or
     non-string first row. The target compiler remains responsible for every
     subsequent frame and pixel-row validation.
   - The Game Boy compiler:
     converts ASCII pixel rows ('0', '1', '2', '3') to 2bpp DMG tile data.
   - Slices into 8x16 hardware sprite tiles (Game Boy LCDC bit 2 mode).
   - Allocates VRAM tile index (starting at `FirstGeneratedBackgroundTile` or rebased offset).
   - The plugin target port folds `Sprite.Width(Marker)` to immediate `LD A, 8`.
   - The plugin target port emits `Sprite.Draw(Marker, posX, posY, 0)` through the existing Game Boy lowerer:
     evaluates runtime local variables `posX` and `posY` into register `A`, adds
     hardware offsets, and populates shadow OAM (`$C600`, length 160 bytes)
     slot 0 with hardware coordinates `Y = posY + 16 = 40`, `X = posX + 8 = 24`,
     tile index, and attributes `0`.
   - During VBlank, `$FF46` DMA transfers shadow OAM (`$C600..$C69F`) to `$FE00..$FE9F`.

8. **NES materialization & lowering:**
   - `NesStaticSetupMaterializer` invokes the same immutable descriptor before
     `NesSpriteAssetCompiler` reads `platforms.nes.frames`; NES retains its
     typed-resource-before-world ordering.
   - The NES compiler:
     converts to 2bpp planar NES tile data (plane 0 + plane 1, 16 bytes/tile).
   - Allocates CHR tile index in pattern table 1 (`$1000..$1FFF`).
   - Asserts `RequireSpriteWorkingSetFits()` (total tiles <= 256).
   - The plugin target port folds `Sprite.Width(Marker)` to `LDA #$08`.
   - The plugin target port emits `Sprite.Draw(Marker, posX, posY, 0)` through the existing NES lowerer:
     evaluates runtime local variables `posX` and `posY` into register `A`, adds
     hardware offsets, and populates shadow OAM (`$0200`, length 256 bytes)
     slot 0 with hardware coordinates `Y = posY - 1 = 23`, `Tile`,
     `Attributes = 0`, `X = posX = 16`.
   - Clears slots 1..63 to `Y = $FF`.
   - During VBlank, `$4014` DMA transfers shadow OAM (`$0200..$02FF`) to PPU OAM.

The frozen V1 acceptance recompiles this fixture with a copied compiler and a
separately built external plugin on both targets. It proves width `8`, at least
three published frames, shadow-OAM snapshot and DMA source page, inactive OAM
slots, safe video/OAM writes, reset counts, bounded cycles and NES VBlank slack.
V2 changes only the external plugin validator and deterministically rejects the
same logical width, while the copied compiler inventory and hashes remain frozen.

### Diagnostic boundary and negative controls

The trace reveals an exact diagnostic boundary between the compiler binder and
target lowerers:

| Diagnostic scenario | Triggering source | Responsible owner | Diagnostic message |
| --- | --- | --- | --- |
| Wrong resource kind | `MusicAsset Song = Music.Asset(...); Sprite.Draw(Song, ...);` | Compiler (`SdkResourceBinder`) | `Unknown SpriteAsset resource 'Song'.` |
| Undeclared symbol | `Sprite.Draw(Missing, ...);` | Target Lowerer (`GameBoySdkOperationLowerer` / `NesSdkOperationLowerer`) | `Unknown <target> sprite asset 'Missing'. Declare it with sprite_asset(...).` |
| Invalid casing | `SpriteAsset marker = Sprite.Asset(...);` at top level | Compiler (`SdkResourceBinder`) | `Resource symbol 'marker' must use PascalCase and contain no underscores.` |
| Invalid casing (local) | `SpriteAsset Marker = Sprite.Asset(...);` in `Main` | Compiler (`SdkResourceBinder`) | `Block-local resource symbol 'Marker' must use camelCase and contain no underscores.` |
| Unsupported scope | `void Helper() { SpriteAsset S = Sprite.Asset(...); }` | Compiler (`SdkResourceBinder`) | `Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main.` |
| Runtime storage | `SpriteAsset x = Marker;` | Compiler (`SdkResourceBinder`) | `Resource type 'SpriteAsset' is compile-time only and cannot be stored in local 'x'.` |
| Arity error | `Sprite.Asset("path.png", 16);` | Compiler (`SdkResourceBinder`) | Rejected against the effective package's four forms (arities 1, 3, 4, 8); do not copy the older three-form diagnostic from historical docs. |
| Missing dimension partner | `Sprite.Asset(path: "path.png", frameWidth: 16);` | Compiler (`SdkResourceBinder`) | `Sprite asset '<name>' must specify frameWidth and frameHeight together.` |
| Missing file | `SpriteAsset M = Sprite.Asset("does-not-exist.json");` | Target Materializer (`GameBoySpriteAssetCompiler` / `NesSpriteAssetCompiler`) | `<Target> sprite asset file '<path>' does not exist.` |
| Capacity overflow (GB) | Sprite tiles + background tiles > 256 | Target Materializer (`GameBoyRomCompiler`) | `Generated Game Boy tiles exceed the 256 tile VRAM index range.` |
| Capacity overflow (NES) | Sprite tiles > 256 | Target Materializer (`NesRomCompiler`) | `NES sprite tiles exceed the 256 tile CHR capacity.` |

## Distinguishing identity, lifetime, and residency

A fundamental architectural invariant is that a resource handle is **never** a
target address or a residency guarantee:

```mermaid
flowchart LR
    subgraph Frontend["Language & Binder"]
        Decl["SpriteAsset Player = Sprite.Asset(...)"]
        Handle["SdkResourceHandle\n(Package, ResourceId, Owner, Name)"]
        Decl --> Handle
        Handle -.->|"Erased before\nruntime emission"| Erased["No Runtime Storage"]
    end
    subgraph Analysis["Requirement Lifetime"]
        Draw["Sprite.Draw(Player, posX, posY, 0)"]
        Edge["frameLocal Usage Edge\nin Region"]
        Draw --> Edge
        Edge -.->|"Logical model only\nNo allocation"| Logical["Zero Hardware RAM"]
    end
    subgraph Backend["Target Materialization"]
        StaticPlan["StaticSetupPlan.TypedResources"]
        VRAM["VRAM / CHR Pattern Memory\n(Target Slicing & Rebasing)"]
        OAM["Shadow OAM -> DMA -> PPU/OAM\n($C600 on GB / $0200 on NES)"]
        StaticPlan --> VRAM
        StaticPlan --> OAM
    end
    Handle --> StaticPlan
```

1. **Lexical / Resource Identity:**
   The handle `SdkResourceHandle` exists strictly in compiler memory during
   frontend preparation. It provides unique identification across packages,
   lexical blocks, and declaration names. It has no runtime address, no pointer,
   no bank index, and no RAM slot.

2. **Requirement Lifetime:**
   The requirement-lifetime graph models logical operation-to-resource edges
   over structured execution regions. A `frameLocal` annotation indicates that an
   operation references the asset for the current frame. It is a logical contract
   for structured containment and coexistence analysis; it does not allocate
   VRAM, load tiles, or execute DMA.

3. **Physical Residency:**
   Physical residency is target-private:
   - **Game Boy:** Determines when sprite tiles reside in VRAM (`$8000..$8FFF`),
     rebases them dynamically relative to background tile allocations, populates
     shadow OAM in WRAM at `$C600` (`SpriteOamShadow`, 160 bytes for 40 sprites),
     and initiates `$FF46` DMA during VBlank.
   - **NES:** Allocates CHR pattern memory (`$1000..$1FFF`), populates shadow
     OAM in RAM at `$0200` (256 bytes for 64 sprites), and triggers `$4014` DMA
     during VBlank.
   Holding an authored `SpriteAsset` handle confers no guarantee of permanent
   physical residency; the target retains full authority over placement,
   eviction, and streaming.

## Demonstrated executable baseline

The baseline is implemented in:

- Fixture: `validation/fixtures/portable2d-sprite-asset-v1/`
- Game Boy tests: `src/RetroSharp.GameBoy.Tests/Portable2DSpriteAssetBaselineTests.cs`
- NES tests: `src/RetroSharp.NES.Tests/Portable2DSpriteAssetBaselineTests.cs`

Both suites execute against the pinned baseline with explicit Portable2D library
composition (`SdkLibraryImportMode.ExplicitOnly` and `Portable2DPlugin.Create()`).

### Observed hardware state and safety metrics

| Metric / Check | Game Boy Baseline | NES Baseline |
| --- | --- | --- |
| Width Query (`Sprite.Width`) | Evaluated to `8` (immediate constant), stored in WRAM `sampledWidth` | Evaluated to `8` (immediate constant), stored in RAM `sampledWidth` |
| Runtime Operands (`posX`, `posY`) | Dynamic local variables evaluated via accumulator, offset by +8/+16, stored in shadow OAM | Dynamic local variables evaluated via accumulator, offset by 0/-1, stored in shadow OAM |
| Frame Loop Execution | Reached 3 authored loop iterations | Reached at least 3 authored loop iterations |
| OAM DMA Transfers | >= 3 transfers recorded | >= 3 transfers recorded |
| Shadow OAM Physical Address | `$C600` (`SourcePage = 0xC6`, matching `GameBoyRuntimeMemoryLayout.SpriteOamShadow.Start`) | `$0200` (`SourcePage = 0x02`, matching `NesRuntimeMemoryLayout.Sprite.OamShadow`) |
| Slot 0 Hardware Coordinates | `Y = 40` (24 + 16), `X = 24` (16 + 8) | `Y = 23` (24 - 1), `X = 16` |
| Slot 0 Attributes | `0` (palette 0, no flip, top priority) | `0` (palette 0, top priority) |
| Inactive Slots | Slots 1..39 cleared (`Y = 0`) | Slots 1..63 cleared (`Y = $FF`) |
| VRAM / PPU Write Safety | All 1,152 VRAM writes verified `Applied == true` (`EnforceVblankVramWrites = true`); zero dropped writes; all LCD-enabled writes confirmed at `LY` in 144..153 | Direct `cpu.PpuWrites` verified zero rendering writes outside VBlank; 120-frame `NesVideoSafeObserver` reports `UnsafePpuWrites == 0` |
| OAM Write Safety | Zero direct OAM writes when LCD enabled outside VBlank; DMA only | Direct `cpu.OamWrites` verified zero rendering writes outside VBlank; 120-frame `NesVideoSafeObserver` reports `UnsafeOamWrites == 0` |
| VBlank Margin / Slack | Cycle-accurate LY safety checks; no separate slack measurement | Minimum VBlank slack: 1,747 CPU cycles remaining (> 1,000 cycles required) |
| Total Execution Cycles | Observed 347,480 including boot/waits; upper-bound gate 400,000 | Observed 178,684 including boot/waits; upper-bound gate 300,000 |
| CPU Resets | `ResetCount == 0` (zero unexpected resets) | `ResetCount == 1` (clean boot reset only) |

Both suites also verify the negative diagnostics catalog (wrong resource kind,
undeclared symbol, invalid top-level casing, unsupported scope, and missing
file), ensuring zero divergence across targets.

## Gap analysis: where current plugin interfaces stop

To externalize `SpriteAsset` cleanly into `RetroSharp.Sdk.Plugins.Portable2D`,
the current static plugin boundary (`RetroSharp.Sdk.Plugin.Abstractions`) has six
demonstrable gaps:

1. **`SdkPluginResourceDeclarationDescriptor` is an unelaborated stub:**
   Currently defined as:
   ```csharp
   public sealed record SdkPluginResourceDeclarationDescriptor(string ResourceId);
   ```
   It carries only an ID string. It cannot specify the factory method name
   (`Sprite.Asset`), declaration type (`SpriteAsset`), operand roles, arity
   rules, default values, or portable validation logic.

2. **Asset importers (`SdkPluginAssetImporterDescriptor`) run pre-parse and produce byte tables:**
   Current asset importers take raw file bytes and produce `GeneratedSource`
   plus `IReadOnlyList<SdkPluginAssetImportTable>` (which compile to
   `inline pure u8 <name>(u8 index)` ROM tables). They do not integrate with
   typed resource binding, handle canonicalization, or target hardware sprite
   materializers.

3. **`SdkResourceBinder` uses closed hardcoded switches:**
   `SdkResourceBinder.BindResource` switches on string constants (`"sprite_asset"`,
   `"animation_clip"`, `"music_asset"`, etc.). It cannot dispatch to external
   plugin resource factory contracts.

4. **Static setup rejects plugin resources:**
   In `GameBoyStaticSetupMaterializer.ApplyStep` and `NesStaticSetupMaterializer.ApplyStep`:
   ```csharp
   case SdkStaticSetupStep.PluginResource plugin:
       throw new InvalidOperationException(
           $"Target '{target}' does not support SDK plugin resource '{plugin.Descriptor.PluginResource.ResourceId}'.");
   ```
   Plugin resources currently have no target materialization path.

5. **No typed target port for resource materialization:**
   `SdkPluginTargetLoweringContext` provides `Input` (for `Input.Poll`) and raw
   byte `Emitter`, but has no port for sprite asset materialization, tile
   allocation, or shadow OAM emission.

6. **Plugin descriptors cannot declare requirement effects:**
   `SdkPluginDescriptor` has no member for `requirementEffects` (which currently
   reside only in `retrosharp-library.json`). Therefore, plugin-owned operations
   cannot declare that `Sprite.Draw` consumes a `SpriteAsset` handle as a
   `frameLocal` requirement.

## Proposed small vertical extraction

The extraction must be bounded: it must not create a universal resource IR, a
general compiler pass scheduler, or an arbitrary build hook.

### 1. Public Interface expansion (`RetroSharp.Sdk.Plugin.Abstractions`)

Add only the immutable facts needed for typed compile-time resources and
runtime operand preservation:

```csharp
// Proposed shapes, not implemented types. Hooks execute on the compiler host;
// no delegate, descriptor, path or resource object exists in the generated ROM.
// This first registration has a narrow Sprite contract, not a universal resource IR.
public sealed record SdkPluginResourceDeclarationDescriptor(
    string ResourceId,
    string Factory,
    string DeclarationType,
    IReadOnlyList<SdkPluginResourceFormDescriptor> Forms,
    Func<SdkPluginResourceBindingContext, SdkPluginSpriteAssetDescriptor> Bind,
    Func<SdkPluginResourceInterpretationContext, SdkPluginSpriteAssetMetadata> Interpret,
    Action<SdkPluginResourceValidationContext> Validate);

public sealed record SdkPluginResourceFormDescriptor(
    IReadOnlyList<SdkPluginResourceOperandDescriptor> Operands);

public sealed record SdkPluginResourceOperandDescriptor(
    string Name,
    SdkPluginResourceOperandRole Role,
    int? DefaultValue = null,
    int? Minimum = null,
    int? Maximum = null);

public enum SdkPluginResourceOperandRole
{
    AssetPath,
    CompileTimeConstant,
    PositiveConstant,
    PaletteLimit,
}

// Only literal strings and evaluated integer constants cross the binding seam.
// The compiler validates the form, freezes these values and retains source spans
// privately for diagnostics. Exactly one value is present in each constant.
public sealed record SdkPluginResourceConstant(string? Text, int? Integer);

public sealed record SdkPluginResourceBindingContext(
    string HandleSymbol,
    string DisplayName,
    IReadOnlyDictionary<string, SdkPluginResourceConstant> Operands);

// 2. Interpretation runs at this resource's ordered static-setup slot, not binding.
public sealed record SdkPluginResourceInterpretationContext(
    string TargetId,
    IReadOnlyList<string> PlatformAliases,
    string ResolvedPath,
    SdkPluginSpriteAssetDescriptor Declaration);

public sealed record SdkPluginSpriteAssetMetadata(
    int LogicalWidth,
    int LogicalHeight,
    int FrameCount);

// 3. Preserve authored source dimensions independently of interpreted geometry.
// Null ExplicitLogicalRect means compatibility form, even once width is known.
public sealed record SdkPluginSpriteAssetDescriptor(
    string HandleSymbol,
    string DisplayName,
    string DeclaredPath,
    int? SourceFrameWidth,
    int? SourceFrameHeight,
    int MaxPaletteSlots,
    (int X, int Y, int Width, int Height)? ExplicitLogicalRect);

// 4. Resource validation context
public sealed record SdkPluginResourceValidationContext(
    string TargetId,
    SdkPluginSpriteAssetDescriptor Declaration,
    SdkPluginSpriteAssetMetadata Metadata);

// 5. Requirement effect metadata on SdkPluginOperationDescriptor
public sealed record SdkPluginRequirementBinding(string ParameterName, string ResourceId);
// Carry the existing compileTimeOnly / frameLocal effect kind as well as bindings;
// neither the compiler nor the target may infer it from a sprite operation name.

// 6. Typed target sprite port in SdkPluginTargetLoweringContext (runtime lowering and queries only)
public sealed class SdkPluginSpriteTargetPort
{
    private readonly Action<string, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand?, SdkPluginRuntimeOperand?, int> emitDraw;
    private readonly Func<string, int> queryWidth;

    public SdkPluginSpriteTargetPort(
        Action<string, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand, SdkPluginRuntimeOperand?, SdkPluginRuntimeOperand?, int> emitDraw,
        Func<string, int> queryWidth)
    {
        this.emitDraw = emitDraw;
        this.queryWidth = queryWidth;
    }

    /// <summary>
    /// Emits sprite drawing by evaluating dynamic runtime operands and populating
    /// target shadow OAM with hardware offsets and VBlank DMA scheduling.
    /// </summary>
    public void EmitDraw(
        string spriteSymbol,
        SdkPluginRuntimeOperand x,
        SdkPluginRuntimeOperand y,
        SdkPluginRuntimeOperand frame,
        SdkPluginRuntimeOperand? flipX = null,
        SdkPluginRuntimeOperand? flipY = null,
        int paletteSlot = 0) =>
        emitDraw(spriteSymbol, x, y, frame, flipX, flipY, paletteSlot);

    /// <summary>
    /// Evaluates the compiled logical width of the sprite asset at compile time.
    /// </summary>
    public int QueryWidth(string spriteSymbol) => queryWidth(spriteSymbol);
}
```

### 2. External Portable2D descriptor ownership

`RetroSharp.Sdk.Plugins.Portable2D` owns factory meaning, operand binding,
interpretation and semantic validation. The compiler owns phase order and
handles; targets own materialization and physical policy:

1. **Source package facades:**
   - Resource factory: `Sprite.Asset(...)` with its four accepted forms.
   - Query: `Sprite.Width(asset)`. No new `Sprite.Height` facade is introduced.
   - Drawing: `Sprite.Draw(...)`, `Sprite.DrawTransformed(...)`.

2. **Pure declaration binding (`Bind`):**
   - Register `sprite_asset` under package `RetroSharp.Portable2D`, factory
     `Sprite.Asset`, type `SpriteAsset`, with all four current forms. The host
     handles syntax, named-argument mapping and constant evaluation; the plugin
     owns the form contract, paired dimensions, palette defaults and rectangle
     containment. Use widened arithmetic for origin + extent, as today.
   - The returned descriptor retains nullable source frame dimensions and the
     optional *authored* logical rectangle. Binding does not open the asset file.
     Lists/dictionaries passed across the Interface must be defensive immutable
     snapshots, not read-only views of mutable parser/compiler state.

3. **File interpretation and validation (`Interpret`, then `Validate`):**
   - Run at Phase 16, after target preflight, at this declaration's original
     binder-order position in `TypedResources`. Resolve `DeclaredPath` against
     the target's `BaseDirectory` and apply the existing target-owned
     `PlatformAssetPathResolver.ResolvePngVariant` here, as the current
     materializer does. `ResolvedPath` is the selected variant's actual path;
     interpretation and physical decoding must read that same file.
     Do not pre-interpret all sprites before earlier typed resources or move
     file errors ahead of canonical/requirement diagnostics.
   - JSON keeps the existing `platforms` format and target-selected variants:
     the adapter supplies aliases `["gb", "gameboy"]` or `["nes"]`. Select the
     first matching document entry case-insensitively, as `SpriteFrameAsset`
     does today. There is no invented `portable` fallback or cross-target union.
     Preserve empty/inconsistent frame and color-index diagnostics.
   - The marker yields logical size 8×8 and one frame; source dimensions remain
     null, the explicit rectangle remains null, and the palette *cap* remains
     the authored/default value **2**, not the observed number of palettes.
   - PNG requires both source frame dimensions. Missing dimensions retain
     `PNG sprite asset '<path>' requires frame width and height arguments.`;
     do not infer an omitted cell size from IHDR. For valid input, image size
     determines frame count using the existing sheet rules. Logical size is
     the authored rectangle size when present, otherwise the source cell size.
   - Production validation preserves current accepted inputs: positive logical
     extents, nonnegative explicit origins, rectangle inside source, palette
     cap 1..2. **No multiple-of-8, power-of-two or new size restriction.** Padding,
     physical piece limits and palette conversion remain target policy. Keep
     exception wording and ordering, including missing files and explicit-layout
     JSON rejection; order source-specific checks as the current target does.
   - `Interpret` owns portable file/geometry meaning; `Validate` can apply
     author rules to the interpreted immutable metadata. The stricter width
     validator described below exists only in experimental replacement V2.

4. **Exact delivery to the current target compiler:**
   The generic plan entry retains the handle, registered plugin owner and
   descriptor. Its registered Sprite setup adapter runs interpretation and
   validation, then calls `CompileFromFile` with this mapping:

   | Current parameter | New fact / owner |
   | --- | --- |
   | `name`, `path` | `DisplayName` and selected resolved path, consumed by the current target materializer |
   | `firstTile` | Allocated by the target, never supplied by the plugin |
   | `frameWidth`, `frameHeight` | `SourceFrameWidth`, `SourceFrameHeight`, including nulls |
   | `maxPaletteSlots` | Authored/default `MaxPaletteSlots` (2 for marker) |
   | `logicalWidth`, `logicalHeight` | `ExplicitLogicalRect?.Width` / `.Height`, **not** interpreted metadata |
   | `logicalOriginX`, `logicalOriginY` | `ExplicitLogicalRect?.X` / `.Y`, null for compatibility forms |

   The compiled asset is registered under `HandleSymbol`, not `DisplayName`;
   preserve the existing unambiguous display-only projection separately.

   Thus marker JSON continues down the legacy JSON path, not the PNG-only
   explicit-layout branch. A PNG source canvas of 24×32 with logical rectangle
   `(3, 5, 17, 19)` retains both geometries; 17×19 is legal and not rounded by
   the SDK. JSON compatibility forms continue ignoring optional frame sizes
   when deriving their geometry, just as the existing decoder does.

   Target decoding may remain in the first cut for physical pixels/palettes;
   it must agree with interpreted logical size/frame count before emission.
   Keep that consistency check at this slot, preserve incremental GB rebasing,
   and do not sweep resources by kind. Immutable metadata is keyed by canonical
   handle for subsequent width-query folding; it is not a VRAM address.

5. **Operation descriptors & coherent palette contract:**
   - `Sprite.Width`: `ReturnKind.I16`, `compileTimeOnly`, parameter `spriteId` (slot 0, role `SdkPluginOperandRole.AssetRef`). Folds the interpreted logical width (8) through `QueryWidth`; this port returns the validated logical fact, not padded target width.
   - `Sprite.Draw`: `ReturnKind.Void`, `frameLocal` on `spriteId`.
     - `RuntimeArity: 4` for `(x, y, frame, flipX)` (or 5 for `(x, y, frame, flipX, flipY)`).
     - Slot 0: compile-time operand with role `SdkPluginOperandRole.AssetRef` (`spriteId`).
     - Slot 5 (or 6 for transformed): compile-time operand with role `SdkPluginOperandRole.ConstPaletteSlot` (`paletteSlot`, default 0).
   - Target lowering hooks for `"gb"` and `"nes"`:
     ```csharp
     // Lowering hook routes through the typed port using runtime operand slots and compile-time palette slot
     private static void LowerSpriteDraw(SdkPluginTargetLoweringContext context)
     {
         var spriteId = context.CompileTimeOperands.Single(op => op.Role == SdkPluginOperandRole.AssetRef).Identifier!;
         var paletteSlot = context.CompileTimeOperands.FirstOrDefault(op => op.Role == SdkPluginOperandRole.ConstPaletteSlot)?.Constant ?? 0;
         var x = context.RuntimeOperands[0];
         var y = context.RuntimeOperands[1];
         var frame = context.RuntimeOperands[2];
         var flipX = context.RuntimeOperands.Count > 3 ? context.RuntimeOperands[3] : null;
         var flipY = context.RuntimeOperands.Count > 4 ? context.RuntimeOperands[4] : null;

         context.Sprite.EmitDraw(spriteId, x, y, frame, flipX, flipY, paletteSlot);
     }
     ```

6. **Distinction between lowering port and resource lifecycle:**
   `SdkPluginSpriteTargetPort` lives in `SdkPluginTargetLoweringContext`, scoped
   to Phase 17 runtime lowering (`EmitDraw`) and compile-time width queries.
   It is not available to resource lifecycle hooks. Binding is pure Phase 7;
   ordered interpretation, validation and materialization are Phase 16.

### 3. Target-owned policy

Each target adapter retains 100% of its physical hardware responsibilities:
- **Game Boy:** PNG/JSON file decoding, DMG 2bpp tile conversion, 8x16 hardware
  slicing, VRAM tile allocation, dynamic rebasing (`RebaseSpriteTiles`), shadow
  OAM layout (`$C600`, length 160 bytes, +16 Y offset, +8 X offset), and VBlank
  DMA (`$FF46`).
- **NES:** PNG/JSON file decoding, NES 2bpp bitplane conversion, 8x8 hardware
  slicing, CHR pattern table allocation (`$1000`), working set capacity checks
  (256 tiles), shadow OAM layout (`$0200`, length 256 bytes, -1 Y offset), and
  VBlank DMA (`$4014`).

The external plugin sees only canonical symbol strings, pixel dimensions, and
runtime operand slots. It has zero knowledge of physical VRAM or shadow OAM
addresses.

## What disappeared from the compiler and what remains

### Compiler ownership deleted by #786

#786 removed ownership of the selected typed Portable2D path; it does not claim
that all legacy or physical sprite knowledge has disappeared:

1. **`SpriteAssetDeclaration`:** The typed SDK-domain record was removed from
   `src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceFactoryContract.cs` after
   callers migrated to the plugin envelope / narrow Sprite contract.
   The generic `SdkResourceFactoryContract` itself remains; there is no existing
   `SdkResourceFactoryContract.SpriteAsset` member to delete.
2. **Built-in typed resource registration:** The `sprite_asset`
   entry in `SdkResourceDeclarationRegistry.BuiltInDescriptors`, located in
   `src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceDeclarationDescriptor.cs`,
   as authority for this typed declaration. The external plugin supplies it.
   Keep only explicitly tested legacy intrinsic compatibility paths, with no
   fallback that silently supplies the absent external typed registration.
3. **Hardcoded `case "sprite_asset"` in `SdkResourceBinder.cs`:** Deleted.
   `BindSpriteAsset` domain rules live in the external plugin. The compiler
   dispatches to the registered descriptor without testing `sprite_asset`.
4. **`PreparedTargetProgram.SpriteAssets` property:** Deleted from
   `src/RetroSharp.Sdk.Frontend/TargetFrontendPreparation.cs:91`. Replaced by
   typed resource plan query.
5. **Hardcoded `case SpriteAssetDeclaration` in target materializers:**
   Removed from `GameBoyStaticSetupMaterializer.cs` and
   `NesStaticSetupMaterializer.cs`.
   Replaced by dispatch to the target's typed `Sprite` setup handler.
6. **Display type fallback:** `"sprite_asset" => "SpriteAsset"` was removed from
   `SdkResourceHandleResolver.DeclarationType` in `SdkResourceFactoryContract.cs`
   for this path; registered declaration metadata supplies display names.
   Preserve `SdkResourcePresentation` as generic presentation, not a fictitious
   sprite switch to delete.

The narrow Sprite setup contract is intentionally known to the target adapter;
it is not a "generic" renamed union. The meaningful deletion is the compiler's
factory, binding and interpretation policy, replaced by SDK-owned executable
hooks. CompilerModel must not contain an alternate implementation of those hooks.

### Responsibilities that remain strictly compiler-owned

1. **Syntax and grammar:** Top-level initialized variable declarations and
   block-local declarations in `Main()` are parsed using generic language rules.
   No sprite-specific syntax is added to the language.
2. **Canonical handle allocation and scoping:** `SdkResourceSymbol.Create`
   generates deterministic symbols based on package, resource ID, owner path,
   and name. Scoping, lexical shadowing, and duplicate symbol detection remain
   compiler-owned.
3. **Handle erasure and use validation:** Erasing handles before code emission
   and rejecting runtime storage (locals, fields, returns, arrays) remains
   compiler-enforced to preserve the zero-cost invariant.
4. **Requirement-lifetime analysis:** Execution region derivation, structured
   exits, and scope containment proofs remain owned by `SdkRequirementLifetimeAnalyzer`.
5. **Static setup ordering:** The two-phase setup plan (`TypedResources` in
   binder order, followed by `LegacySteps`) remains compiler-owned to ensure
   deterministic materialization precedence.
6. **Physical target memory allocation:** Addresses, banks, VRAM indices, CHR
   slots, shadow OAM buffers, and hardware DMA scheduling remain backend-owned.
7. **Residual sprite consumers:** Actor Framework's existing handle checks,
   raw legacy intrinsics, target physical decoding and other resource kinds stay
   in their current layers. Adapt references mechanically where the deleted
   declaration requires it; do not extract Actor or add new lifetime semantics.

## Agent-ready production brief

This brief specifies the exact production successor issue for extracting the
`SpriteAsset` resource slice:

### Preserved source contract

- Authors write `SpriteAsset <PascalCase> = Sprite.Asset(<operands>);` at top
  level or `SpriteAsset <camelCase> = Sprite.Asset(<operands>);` in `Main()`.
- Facades `Sprite.Width(asset)` and `Sprite.Draw(asset, x, y, frame, ...)` accept
  the handle and runtime local variables / expressions.
- Zero runtime storage, zero heap allocation, zero boxing, zero runtime metadata.
- Preserve arities 1/3/4/8, named-argument roles, palette default 2, nullable
  compatibility dimensions, explicit source/logical separation and diagnostics
  as detailed above. The source forms are not new SDK features.

### Exact compiler phase ordering

1. Library source & descriptor merge (`SdkLibrarySource.Merge` + plugin registry).
2. Generic parsing (`RetroSharpParser.Parse`).
3. Requirement effect contract validation (`SdkRequirementEffectContractValidator.Validate`).
4. Target selection & viewport constant injection (`TargetProgramSelector`, `TargetViewportConstants`).
5. Import validation (`SdkImportResolver.ValidateImports`).
6. Language frontend authoring preparation (`LanguageFrontend.PrepareAuthoredProgram`).
7. Typed resource binding (`SdkResourceBinder` consumes registered forms and invokes pure plugin `Bind`; no file I/O). Preserve authored source dimensions and optional explicit rectangle in the descriptor.
8. Canonical resource guard (`SdkCanonicalResourceGuard.Validate`); no file interpretation or file-dependent validation.
9. Actor Framework analysis & lowering (`ActorFrameworkLowerer.Analyze` and `Lower`).
10. ROM tables merge (`ProjectImmutableDataPreparation.Merge`).
11. Source package facade lowering (`SdkSourcePackageFacadeLowerer.Lower`).
12. Language frontend finalization (`LanguageFrontend.FinalizeGeneratedProgram`).
13. Canonical resource guard post-facade validation (`SdkCanonicalResourceGuard.Validate`).
14. Requirement-lifetime analysis (`SdkRequirementLifetimeAnalyzer.Analyze` on finalized program).
15. Program indexing & static setup planning (`SdkProgramIndex.Create` and `SdkStaticSetupPlanner.Create`, placing `SdkPluginSpriteAssetDescriptor` in `SdkStaticSetupPlan.TypedResources`).
16. After target preflight, ordered static setup (`GameBoyStaticSetupMaterializer` / `NesStaticSetupMaterializer`). For each Sprite entry: resolve path, plugin `Interpret`, plugin `Validate`, target physical compilation using the exact parameter mapping above, then existing rebasing/registration. Finish each entry before the next; `LegacySteps` follow all typed entries.
17. Code generation and target emission (`GameBoyCodeGenerator` / `NesCodeGenerator`; runtime lowering dispatches `Sprite.Draw` to `SdkPluginSpriteTargetPort.EmitDraw`).

### Migration and compatibility plan (Expand -> Migrate -> Contract -> Guard)

1. **Expand:**
   - Expand `SdkPluginResourceDeclarationDescriptor` in `RetroSharp.Sdk.Plugin.Abstractions`
     to carry factory name, declaration type, form operand contracts, pure `Bind`,
     `Interpret`, and `Validate` hooks as a narrow Sprite registration.
   - Add `SdkPluginResourceInterpretationContext`, `SdkPluginSpriteAssetMetadata`,
     `SdkPluginResourceValidationContext`, binding constants/context and
     `SdkPluginSpriteAssetDescriptor` to `RetroSharp.Sdk.Plugin.Abstractions`.
     Authored dimensions/rectangle and interpreted metadata are separate records.
   - Add requirement effect kind and `RequirementBindings` to plugin operations;
     preserve source-package effect identity through facade erasure. Reject
     conflicting package/plugin registrations instead of picking one silently.
   - Add `SdkPluginSpriteTargetPort` to `SdkPluginTargetLoweringContext` (scoped to runtime
     drawing and compile-time queries).
   - Implement `GameBoySdkPluginTargetPorts.Sprite` and `NesSdkPluginTargetPorts.Sprite`
     supporting `SdkPluginRuntimeOperand` evaluation into target shadow OAM.

2. **Migrate:**
   - Add `SpriteAsset` resource declaration (with `InterpretSpriteAsset` and `ValidateSpriteAsset`),
     `Sprite.Width`, and `Sprite.Draw` (with compile-time `ConstPaletteSlot`) to `Portable2DPlugin.cs`.
   - Update `SdkResourceBinder` to bind `sprite_asset` through the plugin descriptor
     and invoke the plugin's pure `Bind` hook.
   - At the typed static-setup slot, invoke plugin `Interpret` and `Validate`
     before physical compilation; preserve canonical-guard/lifetime precedence.
   - Route Game Boy and NES sprite materialization through typed descriptor consumption and
     runtime draw lowering through the typed target port.
   - Execute the unchanged `portable2d-sprite-asset-v1` baseline tests on GB and NES.

3. **Contract:**
   - Delete `SpriteAssetDeclaration` from `RetroSharp.Sdk.CompilerModel`.
   - Remove the built-in typed registration and domain binding implementation
     enumerated in the deletion ledger; retain generic factory contracts.
   - Delete hardcoded `case "sprite_asset"` in `SdkResourceBinder.cs`.
   - Delete `PreparedTargetProgram.SpriteAssets` property from `TargetFrontendPreparation.cs`.
   - Delete hardcoded `case SpriteAssetDeclaration` from `GameBoyStaticSetupMaterializer.cs`
     and `NesStaticSetupMaterializer.cs`.

4. **Guard:**
   - **Architecture tests:** Verify `SpriteAsset` factory contract is declared only
     in the external plugin descriptor, and `SdkPluginSpriteTargetPort` contains no
     target memory addresses, VRAM indices, or raw byte emitters.
   - **Compatibility matrix:** JSON path-only (both target variants, GB alias and
     variant differences), JSON with legacy frame arguments, PNG 3/4-argument
     forms, and explicit PNG 8-argument form with source size different from
     logical size (including non-multiple-of-8 sizes). Preserve query results,
     frame counts, physical observations and every existing diagnostic.
     Add negatives for PNG without dimensions, unsupported explicit-layout
     JSON, invalid palette/rectangle, missing plugin/port and duplicate or
     conflicting registrations. Retain top-level/local identity, scope/erasure,
     wrong-kind and dynamic coordinate/frame/flip controls.
   - **Ordering controls:** An earlier typed target failure still wins over a
     later malformed Sprite file and over a deferred legacy error. Preserve GB
     incremental rebasing when mixed resources change tile placement.
   - **Frozen-compiler replacement gate:** Implement the repeatable consumer gate
     following `docs/SdkPluginBoundary.md`:
     1. Build the compiler once and copy into a sibling `frozen-compiler` directory
        with no SDK bundle and no concrete plugin assembly.
     2. Verify SHA-256 integrity of all files in `frozen-compiler` before and after
        every test run to guarantee binary immobility.
     3. Build the external `RetroSharp.Sdk.Plugins.Portable2D` assembly referencing
        only binary `RetroSharp.Sdk.Plugin.Abstractions.dll`.
     4. **Variant 1 (Production baseline):** Execute `dotnet RetroSharp.Cli.dll`
        with `--no-default-libraries`, `--lib-path`, and `--sdk-plugin-path`
        pointing to the external plugin. The baseline fixture compiles and boots
        cleanly on GB and NES, matching all physical OAM and VRAM/PPU observables.
     5. **Variant 2 (Causal consequence of author change):** Recompile the
        external Portable2D plugin with an author-owned semantic change (e.g.
        adding a custom validator rule in `Portable2DPlugin.ValidateSpriteAsset` that
        rejects sprite assets with logical width > 4).
        For `Sprite.Asset("assets/marker.json")`, which declares no dimensions in code,
        the plugin's `Interpret` hook reads `marker.json` and derives `LogicalWidth = 8`.
        The plugin's `ValidateSpriteAsset` checks `8 > 4` during Phase 16,
        at the marker's static-setup slot. This rule is experimental V2 only;
        the production V1 plugin has no added size restriction.
        Invoke the frozen compiler again without modifying or rebuilding any
        compiler binary.
        Observe the causal consequence: the build fails at Phase 16 with the exact author-owned
        diagnostic emitted by the plugin validator, producing no ROM.
     6. Verify post-test SHA-256 hashes of `frozen-compiler` match the pre-test
        manifest byte-for-byte, demonstrating true replacement decoupling.

### Measured physical budgets

- **Game Boy (DMG):** Observed total ~347,480 cycles including boot/waits until
  3 authored loop iterations; the test requires at most 400,000 cycles.
  VRAM writes: 1,152 writes during tile initialization, zero dropped writes.
  Shadow OAM: `$C600` (`SpriteOamShadow.Start`, 160 bytes). Resets: 0.
- **NES:** Observed total ~178,684 cycles including boot/waits until at least
  3 authored loop iterations; the test requires at most 300,000 cycles.
  VBlank margin (slack): 1,747 CPU cycles remaining (> 1,000 required).
  Unsafe PPU writes: 0. Unsafe OAM writes: 0.
  Shadow OAM: `$0200` (256 bytes). Resets: 1 (clean power-on reset only).

### Prerequisites and non-goals

- **Prerequisites:** None open. Integrated #776 (`Input.Poll` typed port)
  informs runtime-port discipline, not proof of a resource lifecycle seam.
  #777's independent compiler-only build is complementary; a filtered frozen
  binary inventory alone must not be reported as an independent build graph.
- **Non-goals:** Animation clips, music assets, sound effects, or worlds
  extraction; generic resource IR; runner gameplay changes; package publishing.

### Reproduction and completion boundary

Run serially from the worktree root (restore enabled on the first invocation):

```bash
dotnet test src/RetroSharp.GameBoy.Tests/RetroSharp.GameBoy.Tests.csproj -m:1 --filter FullyQualifiedName~Portable2DSpriteAssetBaselineTests
dotnet test src/RetroSharp.NES.Tests/RetroSharp.NES.Tests.csproj -m:1 --filter FullyQualifiedName~Portable2DSpriteAssetBaselineTests
dotnet test RetroSharp.sln -m:1 --verbosity minimal
dotnet format RetroSharp.sln --no-restore --verify-no-changes --include src/RetroSharp.GameBoy.Tests/Portable2DSpriteAssetBaselineTests.cs src/RetroSharp.NES.Tests/Portable2DSpriteAssetBaselineTests.cs
```

Validation performed on 2026-09-06 in `agent/781-sprite-asset-slice`, based on
`ab83d3da9a6597531eb2453a2a753c7b80454cf7`:

- Focused baseline: **2/2 GB + 2/2 NES passed**.
- Full solution: **2,677 passed, 0 failed, 0 skipped** (serial `-m:1`).
- Scoped `dotnet format --verify-no-changes`: passed, exit 0.
- Whitespace checks: no diagnostics for the tracked diff or new files checked
  against `/dev/null` with `git diff --no-index --check`.
- Read-only closure reviews: **Standards 0 / Spec 0**; the source/logical
  compatibility finding is closed. No production source or tracked ROM changed.

#781 delivered this qualification and executable **pre-migration** baseline.
#786 implements its bounded successor. The interface sketches and compatibility
matrix above remain acceptance requirements; the following limits remain
intentional:

- The extraction covers only `SpriteAsset`, `Sprite.Width`, `Sprite.Draw`, and
  `Sprite.DrawTransformed`. Animation, music, SFX, world and generic-resource-IR
  work remain out of scope.
- A plugin descriptor is immutable and parser-free. Its `Bind`, `Interpret` and
  `Validate` hooks are phase-specific compiler services; it does not receive a
  mutable compiler callback, target allocator, address, bank, or byte emitter.
- Existing source forms remain available through the imported Portable2D source
  package, including the raw static `Sprite.Asset(name, ...)` setup form. The
  legacy resolver alias is limited to existing `SpriteAsset` consumers and is
  not a general resource-id alias.
- The frozen replacement gate is the completion proof for this implementation:
  the V1 production plugin must compile and boot the fixture on both targets,
  while a separately rebuilt V2 plugin changes the same frozen compiler's
  observable Phase-16 validation result without changing compiler hashes.
