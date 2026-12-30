# Resource Declaration Source Contract

Status: current source contract. Top-level resources are the general form;
straight-line block-local `SpriteAsset` declarations are also supported where
call locality permits.

## Decision summary

Portable2D resources use a type-first RetroSharp declaration. The permanent
general form is top-level. Its ordering follows C# declaration conventions,
but it is not claimed to be a namespace-level declaration accepted by the C#
compiler. The resource symbol is introduced on the left-hand side and the
right-hand side is a compile-time factory owned by the imported source package:

```csharp
SpriteAsset PlayerRun =
    Sprite.Asset("assets/player.png", 18, 32);

void Main()
{
    Video.Init();
    Sprite.Draw(PlayerRun, 72, 80, 0);
}
```

`SpriteAsset` is a package-declared compile-time resource designator. It is not
a general nominal language type and never denotes a resource object. `PlayerRun`
is an immutable compile-time handle. The declaration, initializer, path, and
handle are removed before runtime storage is assigned.

The parser recognizes only the existing generic shape `type name = expression`.
It does not know about sprites, assets, paths, palettes, targets, or handles.
Portable2D metadata owns the factory name, declaration type, operand roles,
accepted forms, defaults, and portable validation. Shared frontend preparation
binds and erases the declaration. Game Boy and NES consume the same neutral
descriptor through target-owned adapters.

After binding and final generated-program normalization, the declarations enter
the first phase of `PreparedTargetProgram.StaticSetupPlan` in their existing
binder order. The remaining statement-form setup calls (Scene.Column, Tilemap,
palettes and video lifecycle) form a separate second phase; the two lists
are never merged by source position. This preserves the observable contract
that typed resources materialize before any of those setup calls.

The shared planner resolves host paths carried by setup calls and validates
only neutral call shape and compile-time operand forms. Typed declarations keep
their authored paths in the plan; the target materializer resolves them against
its `BaseDirectory` only after target preflight and collectors have succeeded.
`SdkStaticSetupWalk` walks the steps and checks the declared values once for
every target, composing the scene of `Scene.Column`, `Scene.Flags` and
`Scene.Map` with `SdkWorldColumns`, and the planner refuses a second scene
source for every target. Portable2D.GameBoy's
`Portable2DGameBoyBackgroundSetup`, Portable2D.NES's
`Portable2DNesBackgroundSetup` and Portable2D.MasterSystem's `Portable2DMasterSystemBackgroundSetup` remain
responsible for supported asset variants, file conversion, palettes, tile/world
addressing, capacity limits, physical placement, and target-specific
diagnostics. The argument counts of `Scene.Load`, `Scene.Column` and
`Scene.Flags` calls the program reaches are judged before the analyzers and
every other check that needs the program's scene. The planner reports any other
malformed setup call itself, on every target alike, before the targets run.
Any other plugin resource
call, one that is neither a typed declaration nor one of the setup calls above,
is rejected before any target runs; the plan does not add a plugin
materialization interface.

### SfxAsset boundary

`SfxAsset Name = Sfx.Asset("path")` is a top-level one-literal typed resource;
the `Sfx.Asset(name, "path")` statement form is rejected like the other
resource statements.  The handle uses the generic `sfx_asset` identity, the
canonical package/resource/top-level/name tuple.  The spelling and compile-time
identity do not create a portable SFX payload interpretation.  GB and NES retain variant
resolution, VGM/VGZ validation, trace conversion, channel policy, placement,
and audio runtime behavior. The #876 counterevidence is preserved in the historical
[`Portable2DSfxAssetSliceQualification.md`](history/portable2d-extraction/Portable2DSfxAssetSliceQualification.md);
`Sfx.Play` and `Sfx.Stop` are separate operation and lifetime boundaries.

### FontAsset boundary

`FontAsset Name = Font.Asset("path", "characters")` is a top-level typed
resource with one form: an `AssetPath` operand and a `Text` operand, each a
compile-time constant string; the binder reads both with one reader, which takes
any constant expression of the language, and reports an operand that has no
constant value at that operand. Portable2D's font binder (`Portable2DResources`), which
`SdkResourceBinder.Bind` runs by the resource's id, reads the declared path and
the characters, and the art the build's target would load, the variant
`PlatformAssetPathResolver.ResolveImageVariant` picks as for every PNG resource,
whose own name a missing file's message gives.
The binder checks, for that target, that the characters are not empty, that each
appears once and lies in Latin-1 (U+0000 to U+00FF), and that the image exists,
is a PNG whose width and height are multiples of 8, and holds one 8x8 glyph,
read left to right and top to bottom, for each character. Its errors are placed
at the factory call. The bound `SdkPluginFontAssetResourceDeclaration` keeps the
handle, the descriptor (the handle's symbol, its name and the characters) and
the resolved path, and joins the typed resources in binder order; a font loads
nothing by itself, so a font no call prints costs no ROM. A field, local or
parameter of type `FontAsset` is an asset selector, as for every declaration
type the registry holds.

`Text.Print(font, x, y, text)` is a setup resource call
(`RetroSharp.Portable2D.TextPrint`) whose descriptor names `font` among its
`ConsumedResources`, so a font's name is accepted there, directly or through a
helper's parameter, as at an operation's requirement binding. Calling a custom
resource function that omits a required resource parameter or declares the
wrong number of parameters for a text part reports RS1400 at its declaration.
The static setup planner reads the font, the constant cell and the constant text and calls
Portable2D's `Portable2DResources.Glyphs`, which returns each character's glyph index, null
for a space the font lacks, and refuses a character it lacks at the text.
The plan loads, for each font its prints use, those glyphs from the resolved
art, painting each pixel through the target's `TargetColorPalette` and shared
perceptual rule in `PalettePlan`; each
target places them after its sprite tiles and writes the cells of each print
(`SdkStaticSetupStep.PrintText`), and the build report lists the loaded glyphs
and their bytes. A print outside setup position, or over a cell a run-time
write may set before it, runs at run time (#3233): `SdkRuntimeTilemapSets`
finds it with the run-time tilemap writes, the plan parses it into the same
step (`RuntimePrints`) and loads its glyphs with the others, and the Z80
family's `Z80FamilyTextCells` and the NES's `Portable2DNesTextCells`
(#3263) keep its cells in RAM for the frame boundary to queue. A print in a
program with a scene is refused for now.

## Straight-line block-local Sprite tracer

#751 additionally accepts exactly one local public tracer: a `SpriteAsset`
factory declaration in the straight-line body of `Main` or an ordinary nested
block in that body.

```csharp
void Main()
{
    SpriteAsset player = Sprite.Asset("assets/player.sprite.png");
    Sprite.Draw(player, 8, 16, 0);
}
```

The declaration is truly lexical but exclusively compile-time. Its visible
camelCase name enters scope only after the declaration and leaves scope at the
end of its ordinary block. Entering, iterating, or leaving that block performs
no creation, load, destruction, unload, stop, cleanup, dispatch, or other
runtime work. The declaration, initializer, authored path, and visible name are
fully erased before runtime storage and target lowering.

The canonical identity is
`(canonicalPackageImportPath, resourceId, lexicalOwnerPath, localName)`. Binding
encodes that tuple as an internal symbol before erasure. Resolvers, requirement
IDs and edges, neutral snapshots, static setup, and both target consumers key
the resource by that symbol; visible `Name` is display-only and is never a
fallback lookup key. This also keeps same-named declarations in sibling blocks
distinct.

Targets may expose an explicitly named display-only projection for diagnostics
and tests. It contains only unambiguous visible names, omits homonyms, and is
never consumed by lowering, placement, linking, or runtime emission.

Local forward references, same-owner duplicates, out-of-scope references, and
non-camelCase names fail in shared preparation. Declarations in a branch, a
loop, a switch, a helper, or any function other than `Main` remain unsupported.
Resource parameters (including `inline` helpers), returns, fields, arrays,
captures, aliases, mutable storage, and runtime selection remain forbidden.
Package-facade `AssetRef` parameters are the existing compile-time consumer
exception, not user-visible resource parameters.

A guard runs immediately after binding and again after generated-program
finalization. It rejects a reintroduced factory, a non-canonical or unknown
resource reference, a resource-valued transient capture, and an arbitrary
runtime value placed in a target `AssetRef` operand before either target runs.
Top-level behavior, authored lifecycle, and target-owned physical placement are
unchanged.

### Sample adoption, incremental rebasing, and binder-order precedence

The frozen platformers declare shared sprite assets at top level. For
example, `benchmarks/frost-arena` shares five sprites across the game loop,
and `benchmarks/runner` uses `PilotPlayer` and `CrawlerSprite` in helper
functions, other modules and the `Crawler` struct.

In static setup planning and target materialization:
- `plan.TypedResources` preserves original binder order. Because top-level
  declarations bind before statements in `Main()`, `SceneAsset` declarations
  appear before block-local `SpriteAsset` declarations. Precedence strictly
  follows binder order rather than declaration order independence: typed
  resources materialize in binder sequence before any legacy static setup steps
  (`LegacySteps`) are evaluated.
- Target lowering performs incremental rebasing rather than delaying all
  rebasing to the end of materialization. On Game Boy and NES the sprite
  assets and the animation clips are not the target's: the Portable2D library
  compiles them, all before the walk, as the tenant of the object patterns
  (`GameBoyMachineExtension.CreateObjectPatterns`, `IGameBoyObjectPatterns`;
  `NesMachineExtension.CreateObjectPatterns`, `INesObjectPatterns`), so a
  sprite asset's physical failure comes before those of the other typed
  resources. The Game Boy then moves the tenant's patterns (`RebaseSpriteTiles`)
  immediately upon each mutation of background pattern data
  (`AppendGeneratedBackgroundTileData`, alongside `ApplyCompositeWorld`).
  On the Master System and the Game Gear the sprite assets and the animation
  clips are the library's too (`MasterSystemMachineExtension.CreateObjectPatterns`,
  `IMasterSystemObjectPatterns`): the static setup skips their declarations and,
  after the palette writes and before the scenes, offers the tenant the sprite
  pattern table and the sprite palette (`MasterSystemObjectPatternWindow`), so
  a sprite asset's physical failure comes after the palettes' and before those
  of the other typed resources.
- `RebaseSpriteTiles` evaluates combined background and sprite tile counts. In
  a program that activates scenes the background's count is the glyphs' and
  the largest scene's, since an activation loads each scene's own tiles
  (#3702):
  * When the combined tile counts exceed 256, split video tile regions are
    activated (`UsesSplitVideoTileRegions = true`) with sprites rebased
    starting at `GameBoyObjectPatternWindow.FirstPatternTile` (6), while background patterns start at
    `GameBoyBackgroundImage.FirstTile` (1, after the blank tile 0).
  * In the shared region, sprites start at `GameBoyObjectPatternWindow.FirstPatternTile` (6) or, when the generated background patterns reach past it, at the first even tile after them.
  * The glyphs of a setup `Text.Print` in a program with scenes (#3234) take
    the generated background tiles 1 to G, before every scene's patterns, so
    the scenes' patterns start at tile G + 1, and the glyphs count in the
    split decision and the 128-tile check. Where such a program passes one of those limits, the
    error is the glyphs' own, at the first print, naming the fonts and the
    scenes.
  * Error precedence follows binder and materialization order: if split regions
    are forced and background tiles exceed 128, the signed background limit
    error
    (`"Generated Game Boy background tiles exceed the 128 directly addressable tiles in the signed background region."`)
    takes precedence over sprite tile range checks.
  * When background tiles fit (<= 128) but sprite tiles exceed 256, the VRAM
    index range error RS3302
    (`"Game Boy sprite asset '{name}' exceeds the 256 tile VRAM index range together with the tiles placed before it."`)
    is raised in the file of the first sprite asset that crosses tile 256, with
    a note at its declaration.
- Placement and rebasing correctness is validated through observable hardware
  effects: cycle-accurate emulation of shadow OAM, OAM DMA transfers
  (`OamDmaTransfers` with `SourceSnapshot`), and physical hardware OAM state
  (`0xFE00..0xFE9F` and `OamWrites`), rather than relying solely on internal
  compiler data structures.

## Canonical Sprite interface

The one accepted declaration type and factory for the tracer are:

```text
SpriteAsset <PascalCaseSymbol> = Sprite.Asset(<compile-time operands>);
```

The factory has these forms (and the one with a logical box, in
`docs/Portable2DSdk.md`):

```text
SpriteAsset Sprite.Asset(AssetPath path)
SpriteAsset Sprite.Asset(AssetPath path,
                         PaletteLimit maxPaletteSlots)
SpriteAsset Sprite.Asset(AssetPath path,
                         PositiveConstant frameWidth,
                         PositiveConstant frameHeight)
SpriteAsset Sprite.Asset(AssetPath path,
                         PositiveConstant frameWidth,
                         PositiveConstant frameHeight,
                         PaletteLimit maxPaletteSlots)
```

The accepted right-hand-side arities are `1`, `2`, `3`, `4` and `8`. Frame width
and height are one logical option and must be present together, so a second
argument alone is the palette limit. An Aseprite file gives its own sizes, so
only the first two forms take one.

Positional arguments follow the forms above. Named arguments may reorder roles,
but they do not create extra forms: `frameWidth` and `frameHeight` must still be
present together. For example, `Sprite.Asset(path: "player.png", frameWidth: 8)`
is invalid.

The operand contract is:

| Operand | Role | Default and validation |
| --- | --- | --- |
| `path` | Non-empty compile-time constant string, resolved relative to the project base directory | Required. Any constant expression of the language, such as a literal or a named `const string`; a variable or a runtime string expression is not accepted. |
| `frameWidth` | Compile-time integer constant | Omitted together with `frameHeight`, or positive when present. Game Boy and NES retain their target limits. |
| `frameHeight` | Compile-time integer constant | Omitted together with `frameWidth`, or positive when present. Game Boy and NES retain their target limits. |
| `maxPaletteSlots` | Compile-time integer constant | Defaults to `2`; accepted values are `1` and `2`. |

Without sizes, a PNG is one frame the size of the image, and a sheet of several
needs explicit frame width and height; an Aseprite file gives its frames. The
library picks the file's variant for the target, reads it, checks its frames and
makes the clips of its tags once for every target (`SpriteArt.Read`). Targets
receive the frames' pixels and the clips' timelines, not the file's kind, and own
tile and palette materialization and hardware budgets. `AsepriteReader` alone
knows the Aseprite format, for a build and for `retrosharp-art` alike.

The resource name is not a factory operand. It always comes from the left-hand
side, so a declaration cannot introduce a second hidden symbol.

## Package metadata contract

The Portable2D plugin publishes a generic resource-factory contract under the
resource id `RetroSharp.Portable2D.SpriteAsset`. The
parser-free contract records live in the non-packable
`RetroSharp.Sdk.CompilerModel` assembly and namespace. The contract has this
target-neutral shape:

```text
SdkResourceFactoryContract
  ResourceId: RetroSharp.Portable2D.SpriteAsset
  Factory: Sprite.Asset
  DeclarationType: SpriteAsset
  Forms:
    - Path(path)
    - Path(path), PaletteLimit(maxPaletteSlots, default: 2, range: 1..2)
    - Path(path), PositiveConstant(frameWidth), PositiveConstant(frameHeight)
    - Path(path), PositiveConstant(frameWidth), PositiveConstant(frameHeight),
      PaletteLimit(maxPaletteSlots, default: 2, range: 1..2)
```

This metadata is the source of truth for binding, tooling, arity, defaults, and
portable diagnostics. It must be registered by the Portable2D package contract,
not inferred from target switches or from public method names. The parser only
preserves attributes, types, declarations, and expressions.

The concrete carrier is the source-package loading path:

```text
SdkLibrarySourceSet
  Files (each library file, read as its own tree)
  Physical (root namespace and source root of a physical library)
  ResourceFactoryContracts
  RequirementEffects

SdkLibraryMergeResult
  Program (the trees of the library files, the author's text and the
           generated code, joined by the parser)
  ResourceFactoryContracts from the effective imported packages
  RequirementEffects
```

`SdkLibrarySource.Merge(...)` returns the merge result instead of losing the
metadata after reading the sources. `TargetFrontendPreparation` takes
`SdkLibraryMergeResult.Program` and adds its contracts to the effective
`SdkResourceDeclarationRegistry` before binding. A package contributes a
factory contract only when that package is selected by the current import and
target rules. External source-only libraries and plugins gain no new public
resource kind from #727. A manifest may reuse only a resource kind a loaded
plugin declares and its library's compile-time assembly binds; its contract and produced handle retain the
package's full `importPath`, while an unknown resource kind is rejected during
manifest loading rather than failing later in target materialization.

The annotated factory functions declare what a declaration writes, such as
`void Asset(string path, i16 frameWidth = 0, ...)`, so the language types a
declaration's arguments as it types any call's (#2978). The effective interface is
the three forms above, which the binder reads by `SdkResourceFactoryContract`, the
canonical interface for tooling. The physical metadata encoding may reuse the
existing resource descriptor registry, but it must remain package-owned and be
available before either target adapter runs.

Later resource consumers also expose the handle role honestly:

```text
u8 Sprite.Width(SpriteAsset asset)
void Sprite.Draw(SpriteAsset asset,
                 i16 x,
                 i16 y,
                 i16 frame,
                 bool flipX = false,
                 i16 paletteSlot = 0)
```

These package-facade parameters are compile-time `AssetRef` positions. They do
not create runtime `SpriteAsset` parameters; only the remaining operands are
runtime values.

`SpriteAsset` and `AssetPath` are contract roles within a resource factory. They
do not become legal runtime storage types. Apart from the erased straight-line
local Sprite declaration above, a resource factory used as a normal call, or a
resource designator stored in a local, field, user-function parameter, return
value, array element, capture, arithmetic value, address, or mutable assignment,
is rejected before target lowering. Package-facade parameters explicitly marked
as compile-time `AssetRef` are the consumer exception.

## Binding and neutral representation

Shared frontend preparation adds one deep Module at the package/frontend seam:

```text
SdkResourceBinder.Bind(
    ProgramSyntax,
    SdkResourceDeclarationRegistry,
    Binders,            // the library's SdkResourceDeclarationBinder per resource id
    BaseDirectory,
    TargetId)
    -> ResourceBoundProgram
```

For the first tracer, the result contains:

```text
ResourceBoundProgram
  RuntimeProgram
  Handles
  SpriteAssets

SdkResourceHandle
  Name
  ResourceId
  DeclarationType
  PackageImportPath
  LexicalOwnerPath
  Symbol

SpriteAssetDeclaration
  Handle
  DeclaredPath
  FrameWidth?
  FrameHeight?
  MaxPaletteSlots
```

`ProgramSyntax` gains a generic `TopLevelDeclarations` collection populated
from `program.variableDeclaration()`. `RetroSharpParser` and every frontend/parser
transformation before resource binding must preserve that collection and
rewrite its initializer expressions without dropping the resource factory
identity. The binder may resolve the original qualified factory call or its
equivalent lowered function plus `[resource]` metadata; the observable rule is
that `Sprite.Asset` remains resolvable to the effective package contract.
Top-level declarations that do not resolve to a supported compile-time package
contract fail explicitly rather than becoming runtime globals or disappearing.

`TargetFrontendPreparation` binds resources after target selection and import
validation, and before facade lowering, type
inference, or runtime storage allocation. `PreparedTargetProgram` carries the
bound handles and neutral declarations in addition to the effective resource
contract registry.

Binding of the top-level form is whole-program and case-sensitive. Later
references and forward references are allowed because all top-level resource
declarations are bound before function bodies are lowered. A block-local Sprite
is instead bound in source order and has no forward reference. Declaration order
is retained only for stable materialization order; it is not resource identity.
The canonical package `importPath`, factory `resourceId`, structural lexical
owner, and validated declaration name form the neutral requirement identity. A
directory, manifest filename, asset-path basename, public facade name, visible
local name alone, or target-emitted blob cannot merge declarations.
`SdkResourceFactoryContract`, `SdkRequirementEffectMetadata`, and the resulting
`SdkResourceHandle` preserve that identity and package provenance through shared
preparation.

Requirement-effect consumers are a separate manifest role from factory operand
forms. Each effect operation declares a mandatory `bindings` array whose entries
name an `extern` parameter and a compatible package `resourceId`. The binder maps
package-facade call arguments through the source-declared parameter name,
including named or reordered calls; it never uses a target intrinsic catalog or
a fixed operand index to decide which argument is the resource. Authored helper
forwarding is rejected, including for `inline` helpers.

The SDK frontend carries those bindings through each admitted package-facade
call so the wrapper and direct intrinsic retain the same resource identity.
These rules never reclassify mutable locals, fields, arrays, actor pools, or
other gameplay RAM as resources.

Before selector lowering and type inference, `SdkResourceBinder`
checks that a factory for a named resource is the whole initializer of an
explicitly typed declaration. A factory in a statement, arithmetic expression,
`let` initializer or call argument gets RS1402 at the call, with the declaration
to write. For example, replace `Music.Play(Music.Asset("theme.vgm"));` with
`MusicAsset Theme = Music.Asset("theme.vgm");` at top level and
`Music.Play(Theme);` in the function. Factories that also support setup
statements, such as `Scene.Load`, keep that form. A static field holds a
selector and never declares a handle. Only the selected overload counts.
When generic or interface arguments can change that choice, the binder checks
the implementation that specialization selects. Inferring a type for a
`let` does not turn it into a resource declaration.

The binder removes every accepted resource declaration from `RuntimeProgram`.
The stable requirement-effect contract checks every declared consumer against
the package-qualified bound handle before facade erasure. Target intrinsic
operand descriptors may still validate target lowering shape, but they do not
discover or reconstruct requirement bindings.

Both target adapters receive the same `SpriteAssetDeclaration`:

```text
GameBoy adapter -> variant selection, DMG conversion, 8x16 pieces, VRAM budgets
NES adapter      -> variant selection, layers/palettes, 8x8 pieces, PPU budgets
```

The descriptor contains no target id, bank, address, pointer, physical tile id,
runtime string, or storage location.

## Naming and symbol rules

Globally visible compile-time resource symbols use PascalCase and match
`^[A-Z][A-Za-z0-9]*$`. Block-local resource symbols and runtime values use
camelCase and match `^[a-z][A-Za-z0-9]*$`. The canonical resource form contains
no public `snake_case` identifier.

Top-level resource handles share one global compile-time value namespace with
other top-level resource handles and constants. A repeated exact top-level name
is a duplicate even when the declarations use different resource kinds. Local resources use ordinary lexical
shadowing; an exact duplicate in one lexical owner is rejected, while
same-named declarations in distinct ordinary sibling blocks have distinct
canonical identities. Type and function names remain in their existing
namespaces.

The #602 tracer enforces PascalCase for new resource declarations. Repository-
wide camelCase enforcement is not part of #601 or #602.

## Deterministic diagnostics

Shared diagnostics run in source order and use this precedence within one
declaration: declaration shape, casing, duplicate symbol, factory/type match,
arity, then operands. Target materialization errors run only after the shared
contract is valid.

The implementation uses these message shapes:

| Condition | Diagnostic |
| --- | --- |
| Factory in a branch, loop, helper, or another unsupported site | `Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main.` |
| Invalid local casing | `Block-local resource symbol 'Player' must use camelCase and contain no underscores.` |
| Resource runtime storage | `Resource type 'SpriteAsset' is compile-time only and cannot be stored in local 'player'.` |
| Factory/type mismatch | `Resource declaration 'PlayerRun' must use type 'SpriteAsset' for factory 'Sprite.Asset'.` |
| Invalid casing | `Resource symbol 'player_run' must use PascalCase and contain no underscores.` |
| Duplicate | `Resource symbol 'PlayerRun' is declared more than once.` |
| Invalid arity | `Sprite.Asset for 'PlayerRun' expects 1, 2, 3, 4, or 8 arguments; got 5.` |
| Non-constant path | `Sprite asset 'PlayerRun' path is not a compile-time constant string. Write the value directly as a literal or a constant expression.` |
| Empty path | `Sprite asset 'PlayerRun' path must not be empty.` |
| Missing dimension partner | `Sprite asset 'PlayerRun' must specify frameWidth and frameHeight together.` |
| Non-constant or non-positive dimension | `Sprite asset 'PlayerRun' frameWidth must be a positive compile-time integer constant.` |
| Invalid palette limit | `Sprite asset 'PlayerRun' maxPaletteSlots must be 1 or 2; got 3.` |
| Sizes for an Aseprite file | `Sprite asset 'PlayerRun' takes its sizes from 'player.aseprite': leave them out here. The canvas is the box; mark a smaller one in Aseprite with a slice named 'box'.` |
| Another kind of file | `Game Boy sprite asset 'player.gif' must be an .aseprite or a .png file.` |
| Broken Aseprite file (in the file) | `'player.aseprite' is not a whole Aseprite file: save it again from Aseprite.` |
| Unsupported Aseprite feature (in the file) | `'player.aseprite': layer 'glow' has a blend mode other than Normal; set it to Normal, or merge the layer down.` |
| Files of one character that disagree (in the console's file) | `'player.md.aseprite' and 'player.aseprite' are files of one character, and tag 'walk' lasts 480 ms in the first and 400 ms in the second: change the durations of its frames until both last the same.` |
| Unknown reference | `Unknown SpriteAsset resource 'PlayerRun'.` |
| Runtime use of a handle | `Resource symbol 'PlayerRun' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one.` |
| Tag the sprite's file does not have | `Animation clip 'Run': 'player.aseprite' has no tag 'rnu'; its tags are 'run', 'rest'.` |
| Tag form without a sprite or a tag | `Animation clip 'Run' takes a SpriteAsset declared at top level and the name of a tag of its file: Animation.Clip(Hero, "walk").` |
| Tag too long for a clip | `Animation clip 'Run': tag 'run' of 'player.aseprite' lasts 300 ticks of 60 Hz (5000 ms), and a clip lasts 255 at most; shorten its frames, or split it into two tags.` |
| Pose a clip does not have | `'Animation.Pose' argument 2 asks for drawing 4 of animation clip 'BatteryLevel', which has 4 drawings. Choose one from 0 to 3.` |
| Pose of a tag whose files differ in drawings | `'Animation.Pose' argument 1 needs a tag with as many drawings in every file of the character, and tag 'level' has 4 in 'battery.aseprite' and 8 in 'battery.md.aseprite'. Give them the same number.` |
| Run-time pose of a file with more than 255 frames | `'Animation.Pose' argument 2 is computed at run time, and 'battery.aseprite' has 300 frames, any of Animation.Over included: with more than 255, no number is left for a position the tag does not have. Move some frames to another sprite, or use a constant.` |
| Point the sprite's file does not have (at the call) | `Sprite.Point: 'player.aseprite' has no point 'hnad'; it has 'hand', 'neck'.` |
| Point read by the game that a frame lacks (at the call) | `Sprite.Point: 'player.aseprite': point 'hand' is missing in frame 3; draw its pixel there in layer 'points/hand'.` |
| Animation played over one of another sprite (at the call) | `Animation.Over: HeroBlink is an animation of Hero and CatWalk of Cat; an animation plays over another of its own sprite.` |
| Animations whose combinations do not fit (at the call) | `Animation.Over: Hero would have 363 frames, and a sprite has at most 256: 123 of 'hero.aseprite' and 60 of 'blink' over 'walk', 180 of 'blink' over 'creep'. Give the animations fewer drawings.` |
| Animation clip without durations | `Animation.Clip for 'Run' requires at least one frame duration.` |
| Invalid animation frame range | `Animation clip 'Run' frame indices must fit in one byte.` |
| Invalid animation duration | `Animation clip 'Run' frame durations must be compile-time integer constants from 1 to 255.` |
| Invalid animation total | `Animation clip 'Run' total duration must be 255 ticks or less.` |
| Non-constant operand | `Animation clip 'Run' first frame is not a compile-time constant integer. Write the value directly as a literal or a constant expression.` |
| Invalid ping-pong total | `Animation clip 'Run' total duration must be 255 ticks or less, the way back included.` |

Target-specific limits keep target-specific diagnostics after the shared checks;
for example, Game Boy and NES may report different maximum frame dimensions.

## Animation forms

An animation is the tag of a sprite asset's Aseprite file:

```csharp
AnimationClip Run = Animation.Clip(Player, "run");
```

```text
AnimationClip Animation.Clip(Resource sprite, Text tag)
```

The binder tells this form by an argument that is a resource or a string, and the
declaration holds the sprite's handle and the tag's name
(`SdkPluginTagClipResourceDeclaration`). `SpriteArt.Read` finds the tag in the
file the target loads and makes the same `SpriteAnimationClip` a list of
durations makes. `docs/Portable2DSdk.md`, "Sprites from Aseprite files", says how
its milliseconds become ticks. The order of the two declarations does not matter.

The form for a strip of frames lists their durations:

```csharp
AnimationClip Run = Animation.Clip(1, 48, 48, 48);
```

Its package contract is variadic and honest:

```text
AnimationClip Animation.Clip(
    CompileTimeConstant firstFrame,
    params DurationTicks[] frameDurations)
```

Its accepted right-hand-side arity is `2+`: one `firstFrame` followed by at
least one duration. The package metadata marks `frameDurations` as a variadic
compile-time constant tail. Each duration is `1..255`, and `firstFrame` is
`0..255`. The portable invariants are
`firstFrame + frameDurations.Count - 1 <= 255` and a total of at most 255 ticks
over the expanded timeline (the ping-pong way back and the `PingPongOnce` hold
tick included); they are validated once in shared binding before either target
adapter runs, with one message for all targets.

A leading `AnimationRepeat` member (`Loop`, `PingPong`, `Once` or
`PingPongOnce`) may precede `firstFrame`;
the binder knows it by its type and expands it into the clip's timeline, and
any other first argument is the first frame. The limits above apply to the expanded
timeline, the way back of a ping-pong clip included. Without a mode the clip
loops.

The consumer contract is also typed honestly:

```text
u8 Animation.Frame(AnimationClip clip, i16 tick)
u8 Animation.Advance(AnimationClip clip, i16 tick)
u8 Animation.Pose(AnimationClip clip, i16 index)
u8 Animation.Over(AnimationClip over, i16 overTick, AnimationClip under, i16 tick)
```

`clip` is a compile-time `AssetRef`; `tick`, `index` and the returned frame or
next tick are runtime values. `Advance` returns `tick + 1`, then 0 at the end of
a looping clip or the same tick at the end of a one-pass clip. `Pose` returns the
frame of the clip's drawing at `index`, and 255 past the last. `Over` returns the
frame of two clips of one sprite played together; its clips may also be chosen at
run time.

`params` describes the public contract instead of claiming a fixed arity. It
does not allocate an array because a `[resource]` factory is valid only as a
top-level resource initializer and is erased by `SdkResourceBinder`. General
runtime `params` calls and managed arrays are outside this decision.

## Expand, migrate, contract

The statement form `Sprite.Asset(PlayerRun, "assets/player.png", 18, 32);`, and
likewise `Music.Asset`, `Sfx.Asset` and `Animation.Clip` with a name as the first
argument, was the form before the typed declaration. The contract step (#2194)
retired it, and no source in the repository uses it: `Sprite.Asset`, `Music.Asset`
and `Sfx.Asset` take no name, so a name passed first is an argument error, and
`Animation.Clip` used as a statement is rejected with the declaration to write. The declaration
is

```csharp
SpriteAsset PlayerRun = Sprite.Asset("assets/player.png", 18, 32);
```

and `Sprite.Asset` remains the right-hand-side compile-time factory.

## Cross-target regression evidence

The highest practical canary belongs with
`CrossTargetFrontendPreparationTests` and uses a PNG asset:

```csharp
import RetroSharp.Portable2D;

SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");

void Main()
{
    Video.Init();
    Video.WaitVBlank();
    Sprite.Draw(PlayerRun, 8, 16, 0);
}
```

The canary must prove:

1. The parser preserves the generic top-level initialized declaration without
   Sprite-specific grammar.
2. Game Boy and NES preparation produce equivalent neutral
   `SpriteAssetDeclaration` values and one `SdkResourceHandle` named
   `PlayerRun`.
3. `Sprite.Draw` resolves `PlayerRun` as a compile-time `AssetRef`, never as a
   runtime operand.
4. The prepared runtime program contains no `PlayerRun` declaration, storage
   slot, resource object, path string, or initializer.
5. Both target adapters materialize the asset and both fresh ROM compilations
   succeed.

#751 adds a paired canary whose only authored difference is top-level PascalCase
versus block-local camelCase declaration placement. After normalizing only the
canonical identity fields, it must have equal neutral declarations, SDK
operations, static setup, and physical plans, plus byte-identical ROMs
independently for Game Boy and NES. Runtime ABI, persistent or per-resource RAM,
emitted instructions, lifecycle, cleanup, dispatch, and per-frame work remain
unchanged.

Separate focused diagnostics cover duplicate names, casing, non-literal paths,
invalid constants, invalid arities, factory/type mismatch, unsupported scopes,
the rejected statement form, and invalid handle use.

## Alternatives rejected

- Keep `Sprite.Asset(name, path, ...)`: the symbol remains hidden in an
  argument and the package interface remains false.
- Add Sprite grammar or a `resource` keyword: this puts SDK meaning in the
  language layer and reduces leverage for other packages.
- Use `Sprite PlayerRun`: this conflates the static facade with the compile-time
  handle designator and makes invalid runtime uses harder to explain.
- Use `const SpriteAsset PlayerRun`: resource handles are immutable already,
  and C# does not permit arbitrary resource types as `const` values.
- Put declarations in `static class Assets`: it adds ceremony and requires
  initialized static-field support before the first tracer. It can be considered
  later without changing the neutral descriptor.
- Encode animation durations as an undeclared extra-argument convention: it
  repeats the mismatch this issue is intended to remove.
