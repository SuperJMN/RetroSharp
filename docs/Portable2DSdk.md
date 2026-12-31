# Portable 2D SDK Reference

[Getting started](GettingStarted.md) ·
[Language reference](LanguageReference.md) · [Examples](GuideExamples.md)

This is the current public contract for game-facing concepts shared by the Game
Boy, NES, Master System, Game Gear and Mega Drive targets. Portability is
capability-based: a call is accepted only when the selected target can support
its mode, budget, and asset shape. Mega Drive is the newest target and lacks a
few of the calls below: [What Mega Drive does not support](#what-mega-drive-does-not-support)
lists them.

A game keeps its enemies, shots and effects in `ActorSlots` pools of its own
types ("Game-owned actors" below).

## Operation index

| Area | Common operations |
| --- | --- |
| Frame and input | `Video.Init`, `Video.WaitVBlank`, `Input.Poll`, `Input.IsDown`, `Input.WasPressed`, `Input.WasReleased`, `Input.HoldTicks` |
| Static tile setup | `Tilemap.Set`, `Tilemap.Fill`, `Tilemap.SetScroll`, `Video.Present` |
| Audio | `Audio.Init`, `Audio.Update`, `Music.Asset`, `Music.Play`, `Music.Stop`, `Sfx.Asset`, `Sfx.Play`, `Sfx.Stop` |
| Scenes and collision | `Scene.Load`, `Scene.RepeatVertically`, `Scene.RepeatHorizontally`, `Scene.Activate`, `ISceneLoaded.OnSceneLoaded`, `Scene.IsActivating`, `Scene.IsActive`, `Scene.Cover`, `Scene.Uncover`, `Scene.IsCovered`, `Scene.Width`, `Scene.Height`, `Scene.BeginActivate`, `Scene.AdvanceActivation`, `Scene.TileFlagsAt`, `Scene.TileKindAt`, `Scene.TouchTiles`, `Scene.Collect`, `Scene.SetTile`, `Scene.Forget`, `Scene.AabbTiles`, `Scene.AabbHitTop`, `Camera.AabbOverlaps`, `Camera.AabbHitTop` |
| Camera | `Camera.Follow`, `Camera.SetLookahead`, `Camera.SetFollowProfile`, `Camera.SetFollowWindow`, `Camera.SetFollowWindowX`, `Camera.SetFollowWindowY`, `Camera.SetFollowBottomLock`, `Camera.ScreenX`, `Camera.ScreenY`, `Camera.SetPosition`, `Camera.SetX`, `Camera.SetY`, `Camera.Apply`, `Camera.X`, `Camera.Y` |
| Sprites and animation | `Sprite.Asset`, `Sprite.Width`, `Sprite.Draw`, `Sprite.DrawTransformed`, `Sprite.Point`, `Animation.Clip`, `Animation.Frame`, `Animation.Over`, `Animation.Pose`, `Animation.Advance` |
| Actors, shots and effects | game-owned `ActorSlots` with `pool.FreeSlot`, `pool.InWindow`, `pool.Retire`, `pool.Draw`, `pool.SpawnLayer`/`pool.SpawnWindow` from Tiled, `pool.Defeat`, `Contact.SlotTouchesBox`, `Contact.SlotsTouch`, `Contact.BoxesOverlap` |
| Tiled triggers | game-defined `ITrigger` types with `OnEnter`, `OnExit` and `OnInteract`, run by `Triggers.Update` |
| HUD | `Hud.Print`; see [HUD](#hud) |
| Text, numbers, icons and background color | `Font.Asset`, `Icon.Asset`, `Text.Print`; see [Text and numbers on screen](#text-and-numbers-on-screen) and [Background color](#background-color) |
| Screen effects | `Screen.Play` with an `Effect` (`FadeOut`, `FadeIn`, `Flash`, `None`), `Screen.IsPlaying` |
| Sprite effects | `Effect.Blink`, `Flash` and `Glow` in the `effect` argument of `Sprite.Draw`, `DrawWorld` and `DrawTransformed` |
| Random numbers | `Random`, `rng.Seed`, `rng.Mix`, `rng.Advance`, `rng.NextByte`, `rng.NextWord`, `rng.Next` |
| Saved progress | `Save.Load`, `Save.Store`, `Save.Erase`; see [Saved progress](#saved-progress) |

## First frame loop

A game normally implements `IGame` and calls `Game.Run(ref game)` from `Main`,
as the templates do: the SDK then owns the loop below
([Getting started](GettingStarted.md#understand-the-managed-game-cycle)). Write
the loop yourself only when the game needs its own order of work.

Initialize systems once. In the loop, wait for the frame boundary, submit
visible/audio work, poll input once, and then query that snapshot while updating
game-owned state:

```csharp
void Main()
{
    Video.Init();
    Audio.Init();

    while (true)
    {
        Video.WaitVBlank();
        Sprite.Draw(PlayerSprite, playerX, playerY, frame);
        Audio.Update();

        Input.Poll();
        if (Input.WasPressed(Button.A))
        {
            Sfx.Play(JumpSfx);
        }
    }
}
```

Resources such as `PlayerSprite` and `JumpSfx` are compile-time declarations,
not runtime objects. The minimal template, created with
`retrosharp templates create minimal --name MyGame --output MyGame` (see
[Getting started](GettingStarted.md#create-and-build-a-game)), shows a complete
cross-target loop with a scene, sprite, and input.

## Loading The SDK

Generated and published projects declare an exact `RetroSharp.Portable2D`
version in `sdkDependencies`; the CLI restores and activates its paired source
and plugin package. Projects using the CLI's bundled checkout copy can instead
select `RetroSharp.Portable2D` in the manifest `libraries` list. Standalone
files may use `import RetroSharp.Portable2D;`.

The normal CLI composes its bundled Portable2D package by default, so the local
source and `libraries` forms continue to work. `--no-default-libraries`
disables both that bundle and its matching descriptor; replacement Portable2D
must then be supplied as an explicit SDK dependency or through the SDK authoring
workflow. Unknown imports and calls to an unloaded package fail before target
lowering.

Direct C# compiler/frontend consumers do not receive Portable2D implicitly:
`SdkLibraryRegistry.Default`, omitted registries, and omitted library inputs are
empty. Compose `SdkLibraryRegistry.FromDirectories(...)` (or an equivalent
registry) in the host and pass it to the compiler. Supplying both the CLI
default and a different package with the same import id is a deterministic
collision; use `--no-default-libraries` for an intentional replacement.

For example, a direct Game Boy host that wants Portable2D composes it at its
own boundary (the NES compiler accepts the same registry):

```csharp
var libraries = SdkLibraryRegistry.FromDirectories(["/opt/my-sdk/RetroSharp.Portable2D"]);
var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
var rom = GameBoyRomCompiler.CompileSource(
    Portable2DFrontend.Instance,
    "import RetroSharp.Portable2D; void Main() { Input.Poll(); }",
    sdkLibraryRegistry: libraries,
    sdkPluginRegistry: plugins,
    machineExtensions: Portable2DGameBoyLowering.ForPlugins(plugins));
```

The SDK is a source-only package, `RetroSharp.Portable2D`. It does not
provide a binary runtime or add semantics merely by being imported. External
source packages and compiler plugins are separate extension levels.

## SDK Surface

A game type of the same name as an SDK type hides it, as in C#, in plain and physical-namespace
games alike. Where the SDK needs its own type for a trigger field (`TriggerTarget`), the build
stops at the game's declaration and asks for another name. A game interface named `IGame` makes
`Game.Run` refuse the game at the call, naming `RetroSharp.Portable2D.IGame`, and a game type
named `Game` hides `Game.Run`: write `RetroSharp.Portable2D.Game.Run`.

### Expression arguments

Some operations read an operand where it is stored instead of evaluating it
first: the position, frame, flip and effect of `Sprite.Draw`, `Sprite.DrawWorld`
and `Sprite.DrawTransformed`; the position of `Camera.SetPosition`; the box
position of `Scene.AabbTiles`, `Scene.AabbHitTop`, `Camera.AabbTiles`,
`Camera.AabbOverlaps` and `Camera.AabbHitTop`; the pixel of
`Scene.TileFlagsAt`; and the flag of `BackgroundAnimation.SetEnabled`. They read
in place a constant, a variable, a field path or an element with a constant
index, or a cast of one; the vertical coordinate of a box, and both coordinates
of a scene box, also read that plus or minus a constant, such as `y + 8` or
`enemy.y - 1`.

Each of those arguments may be any expression. One these operations do not
read in place, such as `player.x - 80` or `frames > 3`, is evaluated once into
a compiler-owned local declared just before the statement that makes the call,
and the operation reads that local. Passed to an `i16` or `u16` parameter, the
local has its type and holds what the parameter would, computed at its width:
with a `u8 step`, `Scene.Collect(512 + step * 8, ...)` takes x 528, not its
low byte. Passed to an enum parameter, such as `effect`, the local is of that
enum, so `(Effect)(mode + 1)` and `effects[i]` are stored as the parameter
holds them. Passed to a helper's `u8` or `i8` parameter, it has the type `let`
would give it, an enum included, so the expression keeps its width as a
variable passed there does.
Captured arguments are evaluated before the statement, in source order; an
argument read in place is read where the operation reads it. That costs one
store, the local you would otherwise write by hand, and an argument already
read in place costs nothing more. The same holds for an expression passed to a
parameter of a helper that hands it on, alone, cast or combined with
constants, to such an operand, as in `DrawActor(actor.x + 4, actor.y)` or
`IsWall(x + 16)` with `inline bool IsWall(i16 x) => Scene.AabbTiles(x, ...)`:
the local is stored at the call of the helper. An `(i8)` or `(u8)` cast around
such an expression stays on the call and the local holds what it converts, of
the type `let` would give it, so `(i8)(v - 3)` reads as `(i8)` of a local and
keeps its sign; one `let` cannot type, such as `(u8)(a + b)` with an `i16 a`
and a `u16 b`, takes the parameter's type, as the cast reads only its low
byte. An `i8` variable,
field or element passed there keeps the sign its `i16` parameter gives it, as
if cast: `Sprite.Draw(Hero, 40, y, 0)` with an `i8` `y` of `-12` draws the
sprite 12 px above the top edge, as `(i8)y` would, and so does an element with
a runtime index, stored in a local that the call reads as its `(i8)` cast. A
box coordinate that is such a byte plus or minus a constant, as `b + 4` in
`Scene.AabbTiles(b + 4, ...)`, reads as `(i8)b + 4`, and with that `y`, `y - 8`
is stored in an `i16` local as -20.

Only a call its statement evaluates once, whenever the statement runs, stores
an argument this way: the call of a statement, the value of a declaration,
assignment or `return`, an `if` condition, a `switch` subject, the
initializer of a `for` loop or the start of a range, stored before the loop,
and a `while` or `for` condition, stored at the top of each pass. A call on the right of
`&&` or `||` or in a branch of `?:` or of a `switch` expression runs only
when a condition lets it, and its argument is stored under that condition:
the `&&`, `||`, `?:` or `switch` becomes a compiler-owned local, which an `if`
or a `switch` statement over the same condition or subject assigns in each
branch, after the argument's local, before the statement that reads it. A call in a
`do`-`while` condition, a `for`
increment or a range end runs on each pass after the body, and its argument is
stored in a scoped local in place, on each pass. These are reported at the argument: an
expression passed to a helper's byte parameter without a byte cast whose type
`let` cannot infer, such as one that mixes `i16` and `u16`; one that writes a
variable, such as `x = x + 30`; and one after an operand of its statement
that writes what it reads and has no value of its own to store first, as the
index in `hits[(i = i + 1)] = Scene.AabbTiles(i * 8, 0, 8, 8, 1);`. An
operand that does have one is stored first, whole, in its own local: an
assignment is held as its value, also under an operator, a cast or the
arguments of an earlier call, so `y = (b = 2) + Scene.AabbHitTop(x + b, 0, 8, 8, 1);`,
`y = (i16)(b = 2) * 3 + Scene.AabbHitTop(x + b, 0, 8, 8, 1);` and
`y = F(b = 2) + Scene.AabbHitTop(x + b, 0, 8, 8, 1);` read `x + 2`. The single
expression of a value helper (`=> expr`) cannot hold a local: an argument
there that reads none of the helper's parameters is reported, and one that
reads them is judged with the arguments of each call: with `inline bool
Twice(i16 x) => Scene.AabbTiles(x * 2, 0, 8, 8, 1)`, `Twice(3)` reads `6` in
place and `Twice(px)` is reported at `x * 2`. Cast it, make the write a
statement of its own, or compute the value before the call and pass it on. A
function `Main` never calls is not compiled and reports nothing.

### Target constants

| Name | Semantics |
| --- | --- |
| `Viewport.Width` | Compile-time visible width: `160` on Game Boy and Game Gear, `256` on NES, Master System and Mega Drive. |
| `Viewport.Height` | Compile-time height of the playfield, the screen less the [HUD](#hud)'s rows: `144` on Game Boy and Game Gear, `240` on NES, `224` on Mega Drive, `192` on Master System, 8 less for each HUD row, and on NES 8 less again under a HUD, for the row below it. |
| `Viewport.Left` | Compile-time first visible pixel while the camera scrolls: `8` on Master System, which blanks its leftmost column to stream into it, `0` elsewhere. |
| `Hud.UsesSprites` | Compile-time `bool`: whether the [HUD](#hud) is drawn with sprites, `true` on Master System and Game Gear under a camera that scrolls the map, `false` elsewhere. |
| `Hud.Rows` | Compile-time `u8`: the [HUD](#hud)'s rows, the highest row a `Hud.Print` names plus one, `0` without a HUD. |

These names fold to literals and reserve no runtime storage. `Viewport` is the
target's: a type of the program named `Viewport` is an error that asks to rename
it.

### Managed game cycle

`Game.Run(ref game)` runs a game that implements `IGame`: it calls `Start`
once and then `Draw` and `Update` every frame, and owns video, input, audio
and scene activation.
[Getting started](GettingStarted.md#understand-the-managed-game-cycle)
describes it.

### Setup calls

Setup calls (`Tilemap.Fill`, the `Palette` calls,
`Scene.RepeatVertically` and the other calls the program draws
once when it starts) belong to the setup: the top level of Main or Start,
reached through blocks, scopes and helper calls. An if whose condition is a
compile-time constant, a helper's argument included, is no if here: the arm it
takes is setup, drawn as if written in its place, and the arm it excludes
never runs, so it draws nothing (#2391). Inside any other if or a loop, in
Update or Draw, or in a helper called from there, they fail the build naming
the call, since they would never run there; only `Tilemap.Set` also writes at
run time. A palette call's error points at `Screen.Play`, which changes the
colors the screen shows while the game runs ([Screen effects](#screen-effects)),
and at `Sprite.Draw(..., effect: Effect.Blink)` for one sprite ([Sprite effects](#sprite-effects)).

### Frame and input

| Signature | Semantics |
| --- | --- |
| `Video.Init()` | Start the screen from the colors the setup loaded; the target sets its display up at boot. |
| `Video.WaitVBlank()` | Wait for the next frame boundary. |
| `Input.Poll()` | Snapshot controller state for the current tick: the previous snapshot, the buttons held now (the target's `pad_read`) and each button's hold count. Call it once before reading tick helpers. |
| `Input.IsDown(button)` | Whether the button is down in the current snapshot. It neither polls nor changes input state. |
| `Input.WasPressed(button)` | Up-to-down edge in the current snapshot. It neither polls nor changes input state. |
| `Input.WasReleased(button)` | Down-to-up edge in the current snapshot. It neither polls nor changes input state. |
| `Input.HoldTicks(button)` | Consecutive polls held, saturating at `255`, as a `u8`, without changing input state. |

Buttons are qualified `Button` members: `A`, `B`, `Select`, `Start`, `Right`,
`Left`, `Up`, and `Down`, as constants or values.
`Input` is source in the library (`input.rcs`) over the target's `pad_read`. The
Master System, Game Gear and Mega Drive pads have no `Select`, which reads there
as never held with a compile warning. The Master System maps `Start` to its
Pause button and reports a Pause press as `Start` held for one poll.

### Static tile setup

These calls describe initial tilemap setup. They are not a per-frame mutable
scene API; ordinary scrolling games should load a Tiled scene and use the
camera/scene operations below.

| Signature | Semantics |
| --- | --- |
| `Tilemap.Set(x, y, tile)` | Declare one initial tile when its arguments are constants and it stands in the setup, at the top level of Main or Start (reached through blocks, scopes, helper calls and the arm a constant condition takes, not inside a loop or another if). With an argument that is not a constant, anywhere else (inside a loop or such an if, in Update or Draw, in a helper called from there), or when a run-time `Tilemap.Set` that may set the same cell comes before it (setup cells are drawn when the program starts, so the later write in source order would lose), set the cell at run time, and every later write of that cell goes by the queue too, a `Text.Print` that writes it included, in source order: the write waits for the next frame boundary, which makes it inside the vertical blank, so the cell shows from the next frame, and the cells set between two frame boundaries are written whole, in one vertical blank, so they show together. The constant writes of a cell that come before the first of its writes that goes by the queue are drawn with the setup, each call of a helper on its own; a `Text.Print` goes by the queue whole when one of its cells does. A frame boundary whose vertical blank has no room left for the whole queue waits for the next one on the Master System and the Game Gear; on the Game Boy, whose scrolling camera must not stop for it, it keeps the queue whole for the next frame boundary or camera application, so those cells show a frame or more later; the NES boundary always has room. A write that finds the target's queue full waits for a vertical blank that empties it, and a program that never waits for a frame writes each cell in the next vertical blank. The same on every target but for that latency (#1806, #1714). In a scene with a tileset, `tile` is the number of a tile of the scene's tilesets, from 0, as Tiled shows it (the tile's gid less one, the tilesets counting on one after another), and the cell shows that tile on every target, whether the scene's map draws it or not; with scenes the program activates, the tile of the active scene. Each scene loads the tiles its map draws and those the program's `Tilemap.Set` and `Tilemap.Fill` name, or every tile of its tilesets when one names a tile that is not a constant; a scene with no room left for them fails the build, naming the tiles. A number past the scene's tilesets, up to 255, shows the target's tile 0; a constant number must lie from 0 to 255, and a number computed at run time is a byte, so a larger or negative one stands for its low byte. In a program of several scenes, the setup's constant `Tilemap.Set` and `Tilemap.Fill` fail the build: they draw when the program starts, before any scene is active to number their tiles, so write those cells with `Scene.SetTile`. A scene of 16x16 or 32x32 tiles takes `Tilemap.Set` and `Tilemap.Fill` on its tile grid, as Tiled counts it: `x` and `y` count tiles of the scene's tileset, a tile stays aligned to that grid, and `Tilemap.Set(1, 0, t)` puts the whole tile `t` in the second cell of the grid, every subtile of it (#2373), on every target for 16x16 and 32x32 tiles alike; the grid has `256 / size` columns (16 for 16x16 tiles, 8 for 32x32), `x` wrapping in them at run time, and its rows are the tilemap's rows (30 on the NES, 28 on the Master System and Game Gear, 32 on the Game Boy) over the size in cells, rounded up: a run-time `y` past the last row is dropped. A program of scenes of different tile sizes places by the active scene's grid. Each subtile of a tile counts as a tile the scene loads, so a scene of larger tiles has less room for the tiles the calls may place. A scene of tiles that are not square refuses the calls. Without a scene with a tileset, `tile` is the target's own tile. On the NES the cell keeps the palette of its 16x16 area. |
| `Tilemap.Fill(x, y, width, height, tile)` | Declare a rectangular initial tile fill. [Setup](#setup-calls) only, at the top level of Main or Start with constant arguments; anywhere else it fails the build. For a cell that changes at run time use `Tilemap.Set`. `tile` is numbered as `Tilemap.Set` numbers it. Setup cells are drawn when the program starts, so a cell of the rectangle that a run-time `Tilemap.Set` may write before this fill (one with an argument that is not a constant, or inside a loop or an if no constant decides) is set at run time, as `Tilemap.Set` says, at the fill's place in source order, and shows the last write; the same fill written before the run-time `Tilemap.Set` stays in the setup. The build warns once, from 48 such cells in all: it names the fill to move, as written, with the function that holds it, how many other fills share the total, the total of cells written at run time, since each is code of its own and the queue may take several frames to show them all, and the advice: put that `Tilemap.Fill` before the run-time `Tilemap.Set` to draw it with the setup. |
| `Tilemap.SetScroll(x, y)` | Raw hardware background scroll escape hatch (`tilemap.rcs` over the target's `vblank_scroll_set` hardware intrinsic, #4818), for dynamic boards drawn with `Tilemap.Set` without a `Scene`. Scrolling scenes should use `Camera` instead. Takes `u8` pixel coordinates `(x, y)`. In a program that waits for frames, the scroll is kept in the VBlank scroll shadow and published inside VBlank with the sprites at the next frame wait; in a program that never waits for frames, it is written safely at once (waiting for VBlank on the NES, under `DI`/`EI` on the Master System and Game Gear, and directly to `SCX`/`SCY` on the Game Boy). Hardware background surfaces differ by target: Game Boy wraps a 256×256 single map; Master System and Game Gear wrap a 256×224 name table (offset by the Game Gear LCD window); on the NES `y` wraps modulo 240 so `PPUSCROLL` never scrolls into the attribute table (`240..255`), while 2-screen vertical mirroring pairs nametable `$2000` horizontally with `$2400` (512×240, so `x > 0` reveals `$2400` rather than wrapping at 256 px while `y` wraps at 240 px). Shares the VBlank scroll shadow with `Camera.Apply()` so the last write before a frame wait wins. While `Scene.Cover()` shows a whole spare page, the hardware shows the page at `(0, 0)` without overwriting the shadow and `Scene.Uncover()` restores the last `Tilemap.SetScroll` scroll. A band cover `Scene.Cover(rows)` keeps the background scrolled above the hardware Window on Game Boy, and is rejected at compile time (`RS3100`) alongside `Tilemap.SetScroll` on NES, Master System, and Game Gear because those targets draw the box in the scrolled background nametable. |
| `Video.Present()` | Mark the end of static drawing. The machine installs it at boot, so this call emits no code. For a frame loop use `Video.WaitVBlank()`. |

Raw palette values and target-specific helper variants of this setup form are
not portable gameplay APIs.

### Audio

| Signature | Semantics |
| --- | --- |
| `Audio.Init()` | Initialize portable audio state. |
| `MusicAsset Name = Music.Asset(path)` | Declare compile-time BGM from a VGM/VGZ log, or from a music envelope. A target plays its own chip's variant of the log (`.gb.vgz`, `.nes.vgz`, `.sms.vgz`) or an unsuffixed log of its own chip natively; otherwise `SoulConverter` converts another supported variant on the fly (`gb` tries `.gb`, unsuffixed, `.nes`, `.sms`; `nes` tries `.nes`, unsuffixed, `.gb`, `.sms`; `sms`/`gg`/`md` try `.sms`, unsuffixed, `.nes`, `.gb`) and surfaces conversion losses and skipped silent logs as `RS2007` warnings. A build fails at the declaration only when none of those logs exists, naming the accepted files and any unplayed variants found. The envelope is a JSON file `{ "format": "retrosharp.music.v1", "platforms": { "gb": { "format": "vgm", "path": "theme.gb.vgz" }, ... } }` whose `gb`, `nes`, and `sms` entries are tried in the same per-target order. Every variant is checked on every target, and an error lies in the envelope's file. |
| `Music.Play(asset)` | Start declared BGM. |
| `Music.Stop()` | Stop BGM. |
| `SfxAsset Name = Sfx.Asset(path)` | Declare a top-level compile-time one-shot effect from one non-empty literal path. The handle and path erase before runtime storage; generic resource binding owns identity. Each target selects or converts its log among the `.gb`/`.nes`/`.sms`/unsuffixed VGM/VGZ variants through `SoulConverter` as `Music.Asset` does (keeping only the channels the effect actually sounds on so unaffected BGM channels keep playing) and compiles its physical trace, so this declaration defines no portable audio envelope. |
| `Sfx.Play(asset)` | Start or restart the effect through the canonical compile-time `SfxAsset` handle. The handle selects an already declared asset; it adds no portable audio envelope or runtime operand. |
| `Sfx.Stop()` | Explicitly end the current effect; stopping while inactive is a no-op. The Portable2D product supplies the parser-free `RetroSharp.Portable2D.SfxStop` statement contract and requires its `RetroSharp.Portable2D.AudioStop` target capability. |
| `Audio.Update()` | Advance the target audio runtime once per game tick. |

VGM/VGZ is the music and effect input on every target. A file a target cannot
play stops the build with a message saying why.

`Sfx.Play` plays one sound effect at a time. A later play replaces the current
effect; `Sfx.Stop` ends it and never resumes an earlier one.

On Master System, Game Gear and Mega Drive, an effect takes priority on
the PSG channels it uses. Music continues to advance on all channels.
When the effect stops, ends or releases a channel to a replacement, any
channel left free resumes the current music or falls silent if music stopped.

### Scene data and collision

| Signature | Semantics |
| --- | --- |
| `Scene.Column(index, tile0, tile1, ...)` | Define one source-authored scene column. |
| `Scene.Flags(index, flags0, flags1, ...)` | Define its collision flags. |
| `Scene.Map(width, streamY, height)` | Build a scene from authored columns and flags. |
| `SceneAsset Name = Scene.Load(path)` | Import a finite orthogonal `.tmx` or `.tmj` scene at compile time. |
| `Scene.RepeatVertically()` | Declare that the scene repeats every `height` rows, so the camera Y runs past its last row, or above its first, without end (see [Repeating scenes](#repeating-scenes)). |
| `Scene.RepeatHorizontally(scene = 0)` | Declare that `scene` (a declared `SceneAsset`), or, with `scene` left out, the single unnamed scene (`Scene.Map`, `Scene.Strip` or statement-form `Scene.Load`), repeats every `width` columns, so the camera X runs past its last column, or left of its first, without end; scenes that do not declare it show once, with the blank tile beside them (see [Repeating scenes](#repeating-scenes)). |
| `Scene.Strip(path, border, fill, end = 0)` | Compose the scene from one image for the screen it shows: the left `border` pixels, the next `fill` pixels repeated across the middle, and the right `end` pixels, or the left border mirrored when `end` is `0`. It repeats vertically (see [Scene strips](#scene-strips)). |
| `Scene.BeginActivate(scene)` | Begin replacing the active scene without blocking. |
| `Scene.AdvanceActivation()` | Perform one bounded activation step; return `true` after atomic commit. |
| `Scene.Activate(scene)` | Request a declared scene in a managed `Game.Run` game; the SDK advances it across frames. |
| `Scene.IsActivating()` | Report whether a scene request is pending. |
| `Scene.Cover(rows = 0, hud = false)` | Cover the scene with a blank page the game prints on, for a pause or inventory screen; the scene stays active and nothing in it changes. With `rows`, cover only the bottom `rows` rows of the playfield, above the HUD, for a dialogue box (see [Covering the scene](#covering-the-scene)). With `hud: true`, cover the HUD's rows too, below the box's (see [A box over the HUD](#a-box-over-the-hud)). |
| `Scene.Uncover()` | Show the covered scene again, as it was. |
| `Scene.IsCovered()` | Report whether the scene is covered. |
| `Scene.IsActive(scene)` | Report whether the named scene is the last committed active scene. |
| `Scene.Width()`, `Scene.Height()` | The active scene's size in pixels, from the map of each scene `Scene.Load` loads, which the build reads (see [Scene size](#scene-size)). |
| `Scene.TileFlagsAt(worldX, worldY)` | Game Boy only: return the collision flags for a world pixel, or `0` outside the active map. |
| `Scene.TileKindAt(worldX, worldY)` | Return the game-defined kind of the tile under a world pixel, its position in `enum TileKind`, or `0` (`TileKind.None`) for a tile without a kind and outside the scene (see [Tile kinds](#tile-kinds)). |
| `Scene.TouchTiles(x, y, width, height)` | Start a walk (`TileTouch`) over the tiles with a kind the world-pixel box covers, for the game's own dispatch (see [Tile kinds](#tile-kinds)). |
| `Scene.Collect(x, y, width, height, TileKind.Coin)` | Take the collectibles of a kind the world-pixel box covers, return how many it took, a `u8`; each turns into its replacement tile until the scene is activated again, or across activations in a cell the tileset marks `remembered` (see [Collectibles](#collectibles)). |
| `Scene.SetTile(x, y, "open-door")` | Change the tile under a world pixel to the tileset tile Tiled names so, return `false` when nothing changed; the cell shows, collides and reads as that tile until the scene is activated again, or across activations in a cell the tileset marks `remembered` (see [Changing tiles](#changing-tiles)). |
| `Scene.Forget()` | Forget what every scene remembers, changed and collected cells and defeated spawns alike: each comes back as Tiled drew it on its next activation, as a new game starts (see [Remembered cells](#remembered-cells) and [Remembered spawns](#remembered-spawns)). |
| `Camera.AabbOverlaps(screenX, worldY, width, height, flags)` | Camera-relative AABB overlap using word world Y, as `bool`; each GB/NES scene that does not repeat vertically must be no taller than 256 tiles. |
| `Camera.AabbTiles(screenX, worldY, width, height, flags)` | `u8` form of `Camera.AabbOverlaps`: `1` on overlap, otherwise `0`. |
| `Camera.AabbHitTop(screenX, worldY, width, height, flags)` | Scene tile top, or `-1` when no tile matches. |
| `Scene.AabbTiles(x, y, width, height, flags)` | Full-word world-pixel AABB overlap; each GB/NES scene must fit 256 tiles per axis. It answers the authored scene, and the build warns at it over a scene that repeats (see [Repeating scenes](#repeating-scenes)). |
| `Scene.AabbHitTop(x, y, width, height, flags)` | Full-word scene tile top, or signed `-1` when no tile matches; it warns as `Scene.AabbTiles` does over a scene that repeats. |
| `BackgroundAnimation.SetEnabled(enabled)` | Freeze or resume native background animation; safe when none exists. |

A program shows one scene: the one a `Scene.Map`, a statement-form
`Scene.Load` or a `Scene.Strip` gives it, or the `SceneAsset` scenes it
declares, which it activates. A second scene source fails the build at its
call, on every target. Mega Drive builds all of them but `Scene.Map`.

When a scene has more animated tiles than the target can refresh during its
shortest animation frame, that frame may never appear. Warning `RS2004` points
to the scene's `SceneAsset` declaration or its `Scene.Load` statement. It counts
each scene's animated tiles separately. Lengthen the shortest frames to the
number of ticks the warning recommends, or animate fewer or smaller tiles.

Scene flags are `0` empty, `1` solid, `2` hazard, and `4` platform, and may be
combined. The SDK declares them as `enum CollisionFlag` (`None`, `Solid`,
`Hazard`, `Platform`, and `Landable` for `Solid | Platform`), which a game passes
to the `i16` `flags` parameter of a query. Queries return facts; movement,
landing, one-way platform, damage, and physics policy remain source-owned.
Logical coordinates and scene hit-top results use complete little-endian `i16`
values. A managed A → B → A transition uses `Activate`, `IsActivating` and
`IsActive` without a game-owned loading loop. `Draw` and `Update` are suspended while a scene loads; buttons pressed
meanwhile are not replayed; a new request replaces a pending one.

#### Scene size

`Scene.Width()` and `Scene.Height()` answer the active scene's size in pixels,
so a game bounds its actors by the scene instead of copying the map's size into
constants:

```csharp
if (body.x > Scene.Width() - Enemy.Size) { body.facingLeft = true; }
```

The build reads the map of each declared `SceneAsset`, or of the scene a
`Scene.Load("level.tmj");` statement loads. When every declared scene has
the same size on an axis, the call is that constant, the same code a literal
gives; otherwise each call tests `Scene.IsActive` once per scene of another
size. Before the first activation completes, the scene the program starts in
answers: the one the game's `Start` leaves requested when it returns, wherever
the request is written (in `Start`, in a method or helper it calls, through a
`SceneAsset` parameter, under a condition), else the first declared (as in a
game that runs its own loop), so `Scene.Activate(Stage1);
width = Scene.Width();` in `Start` reads Stage1's width. When `Start` may leave
scenes of different sizes requested, on different paths or through a scene
known only at run time, a read before `Start` returns answers the first
declared scene's size, and the build warns at each request when the game makes
such a read. In a game `Game.Run`
runs, `Draw` and `Update` only run once the requested scene has committed. A
scene that repeats vertically answers its authored height. A scene must fit
`i16` world coordinates, at most 32767 pixels on each axis. The size comes from
a Tiled map `Scene.Load` loads: a program that builds its scene with
`Scene.Map` passes its size, one built with `Scene.Strip` is the screen's width
and the image's height, and calling `Scene.Width()` there is an error that says
to load the scene with `Scene.Load("level.tmj")`.

#### World limits per target

The limits a scene meets on each target, in one place; the sections linked
hold the details and the diagnostics. Mega Drive has other limits, listed in
[Mega Drive limits](#mega-drive-limits).

| Limit | Game Boy | NES | Master System | Game Gear |
| --- | --- | --- | --- | --- |
| Scene size | At most 32767 pixels each way on every target ([Scene size](#scene-size)); a scene smaller than the screen shows once, centred, on every target ([Repeating scenes](#repeating-scenes)) | Under a camera that moves vertically, or a packed one that moves horizontally, at most 60 rows of 8x8 ([Target Support](#target-support)) | No limit of its own | No limit of its own |
| Tile sizes | Any multiple of 8 pixels each way, square or not, 32x32 included since #1663, on every target; `Scene.Collect` and `Scene.SetTile` take tiles of 8, 16 or 32 pixels each way, the scenes whose tiles `Scene.SetTile` changes share one tile size, and a changed cell's tiles fit the vertical blank's queue: at most 16x32 or 32x16 ([Changing tiles](#changing-tiles)); here, an animated tile is at most 6 cells of 8x8 | A changed cell is at most 16x16; activated scenes the camera streams share one tile size | An animated tile is at most 4 cells of 8x8 | As on the Master System |
| Background tiles a scene draws | 255, fewer beside glyphs and the tiles `Tilemap.Set`, `Tilemap.Fill` and `Scene.SetTile` may place ([Static tile setup](#static-tile-setup)) | 256 less the target's built-in tiles, likewise | 250, below the sprite patterns, likewise | 250, likewise |
| Rows `Scene.Collect` and `Scene.SetTile` reach | 256 rows of 8x8 (128 tiles of 16 pixels, 64 of 32) and at most 255 authored tiles each way, on every target ([Collectibles](#collectibles), [Changing tiles](#changing-tiles)); here a scene taller than the 32-row tilemap under a camera that streams rows is wider than 32 tiles | The camera's 60 rows where it moves vertically | No limit of its own | No limit of its own |
| Scenes a program activates | 255, laid side by side in at most 65535 columns of 8x8 | 255, with at most 32 native background animations across them; scenes no camera scrolls share one shape of at most 64x30 tiles of 8x8, and scenes the camera streams share one stream row and one tile size, at most 60 rows below that row ([Target Support](#target-support)) | No count of their own: all start at one name table row and fit the cartridge's 512 KiB | As on the Master System |
| Repeating scenes ([Repeating scenes](#repeating-scenes)) | Vertically: the program's one scene, from row 0, at most 255 rows, on every target, and here on the raw camera path (at most 32 rows and 255 columns, no animated tiles); horizontally: each scene at least as wide as the screen, 20 tiles | Vertically: the height divides 60 rows, at most 64 columns (32 when the camera never moves vertically), unpacked; horizontally: 32 tiles wide or more | Vertically: no limit of its own; horizontally: 32 tiles wide or more | Vertically: no limit of its own; horizontally: 20 tiles wide or more |

#### Tile kinds

A game names its own kinds of tile, such as mud, a spring or a switch, and
says what touching each one does (#1442). It declares them as an enum named
`TileKind`, `None` first, then up to 31 kinds of its own, by name only:

```csharp
enum TileKind { None, Mud, Wind }
```

In Tiled, a tile of a tileset names its kind with a string custom property
`kind`, such as `Mud`. The SDK resolves the names when it compiles each scene
the game loads with `Scene.Load`: a scene cell takes the kind of its tile in the
`scene` layer, also when a `collision` layer gives its flags, and a tile may be
solid, a hazard or a platform as well. A name `TileKind` does not declare
stops the build with a message that names the map, the tileset, the tile, the
name and the kinds the game declares; so does any `kind` in a game that
declares no `TileKind`.

`Scene.TileKindAt(x, y)` reads the kind of the tile under a world pixel, with
the coordinates `Scene.AabbTiles` takes, and compares with the enum:
`Scene.TileKindAt(x, y) == TileKind.Mud`. It answers `TileKind.None` (0) for a
tile without a kind and outside the scene, and reads the active scene. It
works on every target. On the Game Boy and the NES it reads scenes of any
width, past the 256th column of 8x8 tiles too, in a scene at most 256 tiles
tall; a taller one stops the build.

`Scene.TouchTiles(x, y, width, height)` starts a walk over the tiles the box at
world pixel `x, y`, `width` by `height` pixels, covers that have a kind, a
`TileTouch`. The game steps it with `Next()` and calls its own code for each
kind, in any method and under any name:

```csharp
TileTouch touch = Scene.TouchTiles(runner.x, runner.y, 16, 17);
while (touch.Next())
{
    if (touch.kind == TileKind.Mud) { Wade(ref runner, touch.contact); }
    else if (touch.kind == TileKind.Wind) { runner.speed = 3; }
}

void Wade(ref Runner body, TileContact contact)
{
    if (contact.side == TileSide.Bottom)
    {
        body.speed = 1;
    }
}
```

`Next()` moves to the next tile of the box with a kind, row by row from the
top, skipping those without one, and answers `false` once the box has no more.
After it answers `true`, `touch.kind` is the tile's kind and `touch.contact` a
`TileContact`: the tile's `column` and `row` in the scene, and the `side` of the
box it lies on, `TileSide.Bottom` for a tile in the box's bottom row, then
`Top` for the top row, `Left` and `Right` for the first and last column, and
`Inside` for the rest. The walk's other fields are its own. Keep the walk in a
local, as above. A box reaches one pixel below a body's feet to touch the
ground it stands on. The side is the box's, not the body's: a box wider than
the body, which reaches the sides of solid tiles, also puts a tile beside the
feet in its bottom row as `Bottom`, and one beside the head in its top row as
`Top`; compare `contact.column` with the body's own columns where that matters,
as `BodyContact.SideOf` of `RetroSharp.Kinematics` does. A box that starts at
the body's top row never touches a solid tile above the head. A box of zero or
negative width or height touches nothing, as `Scene.AabbTiles` finds nothing
under it, and the walk counts the tiles it covers, so a box at the far end of
the world-pixel range ends too; it counts up to 255 tiles each way, so a width
and height of up to 2032 pixels walk every tile. The walk reads kinds through
`Scene.TileKindAt`, so code that changes a cell (`Scene.SetTile`,
`Scene.Collect`) between two calls to `Next()` is seen by the next one. Run it
on every frame the body should touch tiles: the SDK keeps no record of which
tiles a body entered or left.

`TouchTiles` is SDK source: the walk's setup is inline at the call, with a
literal size decided when the game compiles, and `Next()` one routine every
walk shares. At the start of a row, the walk asks the target which of the next
eight rows of the box hold a tile with a kind, and the first column from which
a tile of those rows may hold one, and passes the other rows without reading
their tiles (#3703); in a row that holds one, it reads the tiles from that
column on (#4773), one at a time, each at the cost of a `Scene.TileKindAt`, and
each tile with a kind costs a return to the game and the game's own compares,
for a kind it handles or not. So a box over tiles without a kind costs one
question, and a 16x17 box whose last column meets a wall of tiles with a kind
reads one tile for each of its rows the wall crosses. The Game Boy and the Master System and
Game Gear answer by reading the scene's flags in place, a row of the box after
another up to its first tile with a kind, whose column counts toward the first
column, and add the rows of the tiles `Scene.SetTile` changed, which may have a
kind where the scene has none, from column 0. The NES reads the rows too (#3925), through the
routine its `Scene.AabbTiles` and `Scene.AabbHitTop` also enter (#3753): a
scene's flag rows, the row's pointer taken once, or a packed scene's metatile
rows, each chunk's run placed once, or each tile of a pack it cannot read so
through the pack's cell lookup.

What a walk costs a frame, measured on the Emberwick sample with the hero on a
tile boundary, so that its 18x18 box covers 16 tiles, none with a kind:

| | Game Boy | Master System, Game Gear | NES |
| --- | --- | --- | --- |
| A walk over 16 tiles without a kind | 5,300 T-cycles | 3,700 T-states | 3,700 cycles |
| Share of a frame | 8 % | 6 % | 13 % |

| Limit | Diagnostic |
| --- | --- |
| One `enum TileKind`, which starts with `None` | `the game declares more than one enum TileKind`, `enum TileKind starts with 'None'` |
| Kinds take their position as value | `enum TileKind lists its kinds by name only` |
| At most 31 kinds: a cell keeps its kind in bits 3..7 of its flags byte, in ROM | `enum TileKind declares N kinds besides None; ... at most 31` |
| A Tiled `kind` names a declared kind | `Tiled map 'level.tmj' tileset 'tiles' tile 3 names tile kind 'Lava', which enum TileKind does not declare; its kinds are ...` |

A kind costs no RAM: it lives in the flags byte every scene cell already has
in ROM, and scenes and games that use no kinds compile as before. What kinds
do add to the ROM: a scene packed as a `WorldPack` may need more collision
profiles, one per combination of flags and kind its cells hold; a Master
System or Game Gear scene whose tiles carry kinds but no collision flag keeps
its flag rows, which it would otherwise leave out; `Scene.TileKindAt` adds a
short call of one shared routine on the Game Boy, the Master System and the
Game Gear (`touch_cell`) and its read at each call on the NES; and
`Scene.TouchTiles` adds its setup at each call, `TileTouch.Next` once, with the
target's read of a box's rows (`touch_rows`), and the game's own dispatch.

#### Collectibles

Coins, gems, keys: a game collects the tiles of a kind it declares, and the
scene remembers each one taken until the scene is activated again (#1444), or
for good in a cell the game marks to remember (see [Remembered cells](#remembered-cells)).

```csharp
enum TileKind { None, Coin }

coins += Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);
```

In Tiled, the collectible tile of a tileset names its kind with `kind`, as any
tile kind, and the tile its cell shows once collected with a string property
`collected`: the value of that tile's own string property `name`, a tile of the
same tileset. A `name` or `collected` value that is not a non-blank string
names no tile, so a game that does not collect may use these properties for
data of its own. A collectible is one authored Tiled cell of the kind, whatever
the tile size: a 16x16 coin is collected whole. A game also leaves one at run
time, as an enemy leaves a heart: a cell `Scene.SetTile` changes to a tile of a
kind the game collects is a collectible too (see [Changing tiles](#changing-tiles)).

`Scene.Collect(x, y, width, height, kind)` takes, from the active scene, every
collectible of `kind` that the box at world pixel `x, y`, `width` by `height`
pixels, covers, and returns how many it took, from 0. The box takes the
coordinates `Scene.AabbTiles` takes; its width and height are constants of 1 to
32 pixels, and `kind` a member of `TileKind`. A collectible already taken is
not taken again, and while a scene activation is pending the call takes
nothing, on every target, as for `Scene.SetTile` and spawn calls (#1694): the
game may call again once the activation completes. A taken cell then:

- shows the replacement tile, at once if the screen shows it and whenever the
  camera streams it in again, however far the camera scrolled away;
- reads as the replacement's kind, `None` for a tile without one, to
  `Scene.TileKindAt` and so to the walk of `Scene.TouchTiles`;
- keeps its collision flags: the replacement has the collectible's flags, which
  the build checks. Changing what a cell collides with is `Scene.SetTile` (see
  [Changing tiles](#changing-tiles)).

Activating a scene, also the active one again, brings every collectible back,
but those whose tile the tileset marks `remembered`, which stay taken (#3480).
Several kinds may be collectible, each through calls of its own, each with its
own replacement.

The redraw of a taken cell waits for the next vertical blank, in a queue of a
few tilemap writes; a collectible whose redraw does not fit this frame's queue
stays, and the box takes it on a later call: with 16x16 coins, at most two a
frame on the Game Boy, the Master System and the Game Gear, one on the NES; the
Master System and the Game Gear can defer the queue to a later frame under a
scrolling camera. Where the
tilemap holds a column of a scene at several places, as the Game Boy's does
for an activated scene as wide as its screen, the cell is redrawn at each, so
the queue takes one 16x16 cell a frame while such a scene is active (#3628), and
the build refuses a cell its queue cannot redraw at every place, naming a scene
wide enough or smaller cells (#2129); every target shows a scene narrower than
the screen once (#3330, #3522, #3523, #3596), centred (see `Scene.RepeatVertically` below). A cell the
screen does not show is drawn replaced when its column, or its row, streams in:
a scene under a camera that also scrolls vertically over it, whatever its
height on the Game Boy, keeps its collectibles taken as rows stream in when the
camera goes up or down and back, on the Game Boy, the Master System and the
Game Gear. A call that places the camera's Y scrolls it over every scene; the
follow, only over a scene taller than the playfield (#3654). No video memory is written outside the vertical blank.

A streamed column or row redraws its taken cells beside its own writes, in the
vertical blank that writes it, so the cells one column holds are
limited on the Game Boy and the NES, as the table below says; the build stops
on a scene past them, and spreading the collectibles over more columns is the
remedy. A row has no limit on any target, nor a column on the Master System
and the Game Gear, which stage it in RAM before the vertical blank, its taken
cells in it (#4715). Where the
camera streams rows, a row redraws the taken cells of the columns the
screen shows, and a column those of the rows it shows:

| Target | Collected 8x8 tiles one streamed column redraws | Collected 8x8 tiles one streamed row redraws |
| --- | --- | --- |
| Game Boy | 16, also in a program that sets tiles | every column the row holds, whatever mix of collected and changed tiles; the build has no limit to check |
| NES | 8 | none: the camera holds the scene whole and streams no row, and every streamed column redraws the rows the camera holds (#1520) |
| Master System and Game Gear, scene as tall as the screen | every row the column holds, whatever mix of collected and changed tiles; the build has no limit to check | no row streams |
| Master System and Game Gear, taller scene | every row the column holds, as above | every column of the row the camera holds: 32 (21 on the Game Gear), whatever mix of collected and changed tiles; the build has no limit to check |

On the Master System and the Game Gear, a camera step that streams a column
and a row together writes both in one vertical blank.

When a collectible conflicts with its map, the error points to the
`Scene.Collect` call for that kind. A conflict over a named tile points to
the tile argument of `Scene.SetTile`. A limit on the rows it can reach
points to the call. Notes identify the relevant map layer, tile size or
tileset properties, including properties in an external tileset. When two
scenes disagree about a tile, the notes show both definitions.

| Limit | Diagnostic |
| --- | --- |
| The game declares `TileKind` and names a kind other than `None` with a constant, such as `TileKind.Coin` | `Scene.Collect collects the tiles of one of the game's tile kinds, and the game declares none`, `Scene.Collect names the kind it collects as a member of the game's enum TileKind`, `Scene.Collect collects tiles of kind None, the kind of a tile without one`, `Scene.Collect collects tiles of kind 5, which enum TileKind does not declare` |
| The box is a constant of 1 to 32 pixels each way | `Scene.Collect takes the box's width and height as constants of 1 to 32 pixels`, `Scene.Collect takes a box of 1 to 32 pixels each way, and this one is 40x8.` |
| Each collectible tile names its replacement, the one tile of its tileset with that `name`, with the same collision flags and another kind, placed in the scene at least once (the collected cell shows it as the scene shows it) | `... names no tile to show once collected`, `... no tile of tileset 't' has that name`, `... names tiles 0 and 1 so`, `... whose collision flags (Solid) differ from its own (Empty)`, `... which is a 'Coin' tile too`, `... none of its scene cells uses that tile` |
| Every tile of a kind is collected into the same replacement | `... shows another tile once collected than the other 'Coin' tiles of the map` |
| At most 255 collectibles in a scene, each one bit of RAM | `Tiled map 'level.tmj' holds 256 collectibles; place at most 255 in a scene, each remembered with one bit of RAM (32 bytes in all).` |
| Tiles of 8, 16 or 32 pixels, at most 255 authored tiles each way | `... Scene.Collect takes tiles of 8, 16 or 32 pixels each way.`, `Tiled map 'level.tmj' is 4x256 tiles; split the scene with collectibles into maps of at most 255 tiles each way.` |
| Every scene with collectibles is at most 256 rows of 8x8 tall, on every target, with a camera or without, which binds scenes of larger tiles: 128 authored tiles of 16 pixels, 64 of 32 (one of 8 pixel tiles stays at 255). A collected cell's row is a byte, so the build stops instead of leaving the cells past the 256th row out of reach; a scene without collectibles has nothing to collect and may be taller | `Tiled map 'tower.tmj' is 300 tiles of 8x8 tall, and Scene.Collect finds a cell in the first 256 rows of a scene; make the scene at most 256 tiles of 8x8 tall.` |
| The program shows a scene | `Scene.Collect changes the tiles of a scene, and the program shows none; load one from a Tiled map.` |
| A scene that repeats vertically has no collectibles | `Scene.Collect collects tiles of a scene that repeats vertically ...` |
| A streamed column redraws at most the collectible tiles the table above gives | `Tiled map 'level.tmj' holds 9 collectibles of 2 tiles in column 3, 18 tiles a streamed column may redraw; a streamed Game Boy column redraws at most 16 ...` |
| Game Boy: a scene taller than the 32-row tilemap under a camera that streams rows streams columns too: it is wider than 32 tiles | `Scene.Collect collects tiles of a scene 40 tiles tall; the Game Boy camera redraws collected tiles in a scene at most 32 tiles tall or wider than 32 tiles, ...` |
| NES: a packed scene without a camera (background animation, or a program too large for mapper 0) keeps its collision flags resident, so it has at most 1024 cells of 8x8 | `Scene.Collect collects tiles of a scene the NES reads through its packed scene runtime without a camera ...; without a camera it reads a packed scene's collision flags only from a resident grid of at most 1024 cells of 8x8, and this scene is 64x18, 1152 cells. ...` |
| NES: a replacement is not animated by rewritten runs, and one drawn with another background palette than its collectible is a 16x16 cell on the attribute grid, whose palette the collect writes, in a scene the packed camera streams with a lead (#4002) | `A collectible of tile kind Gem is drawn with background palette 2, and its replacement tile with palette 0; a NES attribute gives one palette to each 16x16 quadrant of the screen, and the map's 8x8 cells lie off that grid, ... or draw the replacement with the collectible's colors.`, `Scene.Collect collects tile kind Coin into a tile that Tiled animates ...` |
| NES: the queue's drain, or under the plain camera the commit of the column it prepared, fits the vertical blank beside the frame's other work; both cameras write a column's collected tiles into the column they prepare, which costs the vertical blank nothing | `Collecting tiles in a scene whose camera streams a 30-row band takes up to ... CPU cycles of the NTSC video-safe window ...` |
| NES: under the packed camera, an animation that rewrites runs keeps at most 30 bytes of visibility flags and current tiles in a program that collects or sets tiles | `The NES animates the scene's background tiles by rewriting 90 runs of name-table cells ... A program that calls Scene.Collect, Scene.SetTile or Tilemap.Set at run time keeps their state in the last 226 of them, which leaves 30; animate fewer placements, at most 26 runs of 8x8 cells.` |

What collectibles cost:

| | Game Boy | NES | Master System and Game Gear |
| --- | --- | --- | --- |
| RAM | 87 bytes of WRAM: 32 bytes of bits, the queue of 8 writes and scratch, and 230 more, two edge lists of 37 writes (a column's 16 collected tiles and a changed tile in each of the 21 rows a column the packed camera stages holds); under a camera that streams rows 266 more: a queue whose writes also carry the camera's top row, two row lists of 32 writes and scratch | 136 bytes in Portable2D's `collectibles`, `tile_change_scratch` and `redraw_queue` blocks, in the tail of the Tiled animation's selected tiles, past the WorldPack staging: 32 bytes of bits, the queue of 4 writes and a palette, two edge lists of 8 writes and scratch; under the plain camera, in a program that collects or sets tiles, also the 76-byte column slot at `$0400`, where each streamed column is built before its vertical blank | 88 bytes in Portable2D's `collectibles`, `tile_change_scratch`, `column_list` and `redraw_queue` blocks: 32 bytes of bits, the queue of 8 writes and scratch |
| ROM per scene | one byte per authored column and one, one per collectible (two with several collectible kinds), and the replacement tiles; under a camera that streams the scene's rows, one byte per authored row and one and two per collectible more | the same | the same |
| ROM of the runtime | about 1,200 bytes | about 1,100 bytes | about 900 bytes |
| A 16x16 box over 16x16 tiles, nothing taken | about 5,000 T-cycles, four probes of about one `Scene.TileKindAt` each | about 1,000 cycles | about 3,500 T-states |
| Taking a 16x16 coin | about 4,100 T-cycles more | about 1,400 cycles more | about 4,300 T-states more |
| `Scene.TileKindAt` | about 50 T-cycles more, about 500 on a collectible's cell | about 60 cycles more, about 190 on a collectible's cell | about 40 T-states more, about 600 on a collectible's cell |
| Vertical blank | the queue's drain, at most about 1,200 T-cycles (1,700 under a camera that streams rows), behind the camera's LY guard; each streamed column, at most 280 T-cycles and 56 per collected tile; each streamed row, at most 220 T-cycles and 56 per tile its list holds, in the row's LY bound, which the build checks admits it from line 146; the packed camera writes a row's list into its staged bytes, outside the vertical blank | the queue's drain on a frame whose camera commits no edge, at most 320 cycles; nothing per column under either camera, whose column carries its collected tiles, patched in before the vertical blank (under the plain camera the commit copies the prepared column, 8 cycles a tile) | the queue's drain, about 150 T-states a write; nothing per collected tile of a streamed column or row, staged in RAM with its collected tiles before the vertical blank, which copies it |

Only the bits a scene needs are used: the capacity report's `collectibles`
resource shows them, out of the 32 bytes. A program that never calls
`Scene.Collect` has none of this: no RAM, no tables, no routines, no hooks in
the camera or the frame wait, and builds as before.

#### Changing tiles

A switch that opens a path, a block that breaks, a door that stays open: a game
changes a cell of the active scene to another tile of its tilesets, and the
scene remembers the change until the scene is activated again (#1502), or for
good in a cell the game marks to remember (see [Remembered cells](#remembered-cells)).

```csharp
if (Scene.SetTile(Gate.X, Gate.Y, "sky")) { gateOpen = true; }
```

In Tiled, the tile a game draws names itself with a string property `name`, as
a collectible's replacement does. `Scene.SetTile(x, y, tile)` names it with a
constant string, a literal or a named `const string`, which its `[tile_name]`
parameter marks: the SDK numbers the names a program uses, and the build stops
at the string that first writes a name no tile of its scenes holds, and at an
argument that is not a compile-time constant string, such as a variable. No map needs to place the tile: each
scene whose tilesets hold it loads it beside the tiles its map draws, and a
changed cell shows it as the tileset draws it, animated when Tiled animates it
(the NES animates such a scene through CHR banks) (#3332). The cell under scene
pixel `x, y`, which takes the coordinates `Scene.TileKindAt` takes, is one
authored Tiled cell, whatever the tile size: a 16x16 gate changes whole. The
changed cell then, until the scene is activated again:

- shows the new tile, at once if the screen shows it and whenever the camera
  streams it in again, however far the camera scrolled away;
- collides as the new tile, which brings its own `retrosharpCollision` flags,
  even in a scene whose `collision` layer gives no cell those flags,
  to `Scene.AabbTiles`, `Scene.AabbHitTop`, `Camera.AabbOverlaps`,
  `Camera.AabbTiles` and `Camera.AabbHitTop`, so `RetroSharp.Kinematics` bodies
  see it too, and, on the Game Boy, to `Scene.TileFlagsAt`;
- reads as the new tile's kind, `None` for a tile without one, to
  `Scene.TileKindAt` and so to the walk of `Scene.TouchTiles`.

`Scene.SetTile` returns `true` once the cell takes the tile, and `false`,
changing nothing, when:

- the change list is full: the SDK keeps 25 changes, and a cell already changed
  takes the new tile in its own entry, also when it is the cell's first tile
  again;
- the cell's redraw finds no room this frame: the queue of tilemap writes the
  next vertical blank makes, which `Scene.Collect` shares, holds at most two
  16x16 changes a frame on the Game Boy (one while the active scene is as wide
  as its screen, whose cells it redraws at two places), the Master System and
  the Game Gear, one on the NES, and the Master System and the Game Gear can defer it to a later frame under a
  scrolling camera;
- on the Game Boy, the cell changes a second time while its column or row,
  which the camera has queued, waits for its commit: a few frames, after which
  the call takes; on the NES, the Master System and the Game Gear the queued
  column or row takes the cell's latest tile;
- the pixel lies outside the active scene;
- the active scene has no tile of that name, as a title screen's scene may not;
- a scene activation is pending, on every target, as for spawn calls: the
  change would belong to the scene being replaced, which the activation
  undoes, so it is refused rather than lost or drawn into the new scene
  (#1694). `Scene.IsActivating()` answers whether one is; the game may ask
  again once the activation completes. A managed game is told at build time not
  to call `Scene.SetTile` (or `Scene.Collect`) after `Scene.Activate` in the
  same callback, as for the other operations that depend on the active scene;
- the scene is covered (`Scene.Cover`), as for `Scene.Collect`: the page
  stands where the change would be drawn.

A streamed column that redrew its changed cells in the vertical blank that
writes it, beside the column itself, its collected cells and the sprites, would
limit the changed cells one authored column holds. No target does: each builds
the column in RAM before the vertical blank and writes the changed cells into
it there, which costs the vertical blank nothing, so one authored column or row
holds any number of the 25 changes whatever the camera streams. The Game Boy
does so, for its columns and its rows, under its packed camera (which streams a
scene with animated tiles, and scenes that together pass 255 8x8 columns or
the tilemap's 32 rows) and, in a program that collects or changes tiles, under
its plain one: one authored column or row holds any number of the 25 changes
(#4712, #4716). The NES does for its columns, under its packed camera (which
streams a scene whose tiles animate, and the scenes of a program too large for
mapper 0) and, in a program that collects or changes tiles, under its plain one
(the NES streams no row): a column the camera has queued takes its changed
cells from the change list before each frame wait, so one authored column holds
any number of the 25 changes, and a column keeps its 8 collected tiles in a
program that also sets tiles (#4714, #4717). The Master System and the Game
Gear, in a program that collects or changes tiles, stage the column a camera
step brings into view when the step takes it, about 2,500 T-states of that
step, as they stage a row before the frame wait: the column's collected and changed
cells go into the staged tiles, as does a change to that column until the
frame wait, whose vertical blank only copies them, so a column with changed
cells costs it no more than one without and holds back neither the queue's
drain nor the animated tiles' upload (#4715).

Under a camera that also scrolls vertically, a streamed row shows its changed
cells too, on the Game Boy over a scene taller than its tilemap too (#1503, #3651).
A streamed column or row shows every changed cell it holds: those of an
authored column within the rows the column holds, and those of an authored row
within the columns the screen holds:

| Target | Changed cells one streamed column shows, where the camera streams rows too | Changed cells one streamed row shows |
| --- | --- | --- |
| Game Boy | every cell of the rows the column holds: 19, or 21 under the packed camera | every cell of the columns the row holds: 21, or 23 where a column may wait with it |
| NES | every cell of the rows the column holds | no row streams |
| Master System and Game Gear | every cell of the rows the column holds | every cell of the columns the camera holds, as many as its 32 columns (21 on the Game Gear) show |

A game calls it from anywhere: its dispatch over `Scene.TouchTiles` (#1442), a
trigger's handler (#1445) or its own `Update`. A call that returns `false`
changes nothing, so the game may call it again on a later frame; a handler that
runs every frame the body touches a switch does that by itself. A call that is
a statement of its own drops the answer.

A wrapper of your own keeps the change however it is written and called: a
function whose `=>` body is `Scene.SetTile(...)`, one that returns
`!Scene.SetTile(...)`, a chain of helpers, or a call of any of them that is a
statement of its own.

A changed cell is the tile it shows: a collectible's cell changed to another
tile is no collectible, so `Scene.Collect` no longer takes it, and a collected
cell that the game changes shows the new tile and its kind. A new tile of a kind
the game collects makes the cell a collectible, as an enemy leaves a heart
(#3710):

```csharp
Scene.SetTile(enemy.x, enemy.y, "heart");
hearts += Scene.Collect(hero.x, hero.y, 16, 16, TileKind.Heart);
```

The drawn tile names its `collected` tile in Tiled as a placed collectible
does, which has its collision flags and another kind; that tile then takes a
name of its own among the 32 a program names, and each scene collects a tile it
draws into the tile its own tileset names, as a field's heart into grass and a
cave's into its floor. `Scene.Collect` takes the cell
by changing it again, in its own entry of the change list, to that tile: it
shows it and reads as its kind, and the call counts it as any collectible, or
leaves it for a later call when the redraw finds no room this frame. In a
remembered cell, a drawn collectible stays as drawn while still there and stays
taken once `Scene.Collect` takes it, across activations and saves (#4074).
Activating a scene, also the active one again, undoes every change but those of
remembered cells.

#### Remembered cells

A chest that stays open, a door that stays unlocked, a heart container that
stays taken: a game marks the tiles whose cells keep what `Scene.SetTile` drew
in them, or stay taken once `Scene.Collect` took them, when their scene is
activated again (#3329, #3480). The mark is a bool property `remembered`, true,
on the tile in its Tiled tileset; every cell of the scene layer that shows that
tile is remembered. The rest come back as Tiled drew them, as a bush the sword
cut grows back, or a gem comes back, when the room is entered again.

```json
{ "id": 2, "properties": [
  { "name": "kind", "type": "string", "value": "Chest" },
  { "name": "remembered", "type": "bool", "value": true } ] }
```

The game writes nothing else: the scene remembers the tile its last accepted
`Scene.SetTile` drew in the cell, also when the game changes it again or back to
its authored tile, and draws it there whenever the scene is activated, with the
display held off while the activation commits, so the cell never shows its
authored tile first. It collides and reads as that tile from the first frame, as
any changed cell does. A collectible's tile marked so stays taken in the same
way: the scene remembers that `Scene.Collect` took the cell, draws its
replacement there whenever the scene is activated, and `Scene.Collect` does not
take it again; the cell reads as the replacement's kind, as any taken cell does.
`Scene.Forget()` forgets what every scene remembers, changed and collected cells
alike, as a new game starts; the active scene shows what it shows until its next
activation.

A remembered cell holds its change in the scene's change list, so it counts in
the list's 25 changes and in what a streamed column or row redraws (above), from
the scene's activation on, whether the game changed it or not. The build counts
them: a scene marks at most 25 remembered cells, any number of them in one
authored column or row. A program remembers at most 64 cells in all its
scenes, one byte each of the RAM its globals share (about 220 bytes on every
target), and two bytes of ROM each for its place. A program
that never calls `Scene.SetTile` remembers only its marked collectibles of the
kinds its `Scene.Collect` calls take, read from each call's kind: a member such
as `TileKind.Heart`, written in the call or passed down to it through a
parameter. A marked collectible of a kind the program never collects is not
remembered and costs nothing. A kind given as a number, such as a constant
(`const i16 HeartKind = 3;`) or a literal, which `Scene.Collect` takes, stops
the build when the scenes mark a collectible, since the build cannot tell its
member: `Portable2D scene memory: the scenes' maps mark collectibles
'remembered', and the kind this Scene.Collect takes is a number, not a TileKind
member written in the call or passed down to it ...`. Remembered collectibles put back their collectible, not a change, so they take
no entry of the change list, and both `Scene.SetTile` and `Scene.Collect` run
as without the memory: each scene request and `Save.Store` read each remembered
cell's current state from the active scene's change list and collectible bits,
since neither changes while an activation is pending (#4074). That recording
lives in one shared body per program rather than per request site: in a
four-scene game with saves, the scene memory's recording, save hooks, and
change-list read together take about 610 bytes on the Game Boy, 580 on the
Master System and Game Gear, and 690 on the NES. A program whose scenes mark no
cell, or that calls neither `Scene.SetTile` nor `Scene.Collect` of a marked
collectible's kind, has none of this.

| Limit | Diagnostic |
| --- | --- |
| The tile is named by a non-blank constant string, at most 32 different names a program, the tiles its drawn collectibles are collected into included | `Scene.SetTile argument 3 is not a compile-time constant string. Write the value directly as a literal or a constant expression.`, `Scene.SetTile names the tile it draws with an empty string`, `Scene.SetTile draws 33 different tiles; a program names at most 32.`, `Scene.SetTile draws 32 different tiles, and Scene.Collect turns those of a kind it collects into 1 tile more; a program names at most 32.` |
| Some scene holds the name, on one tile of its tilesets | `Scene.SetTile draws the tile named 'door', and no tile of the program's scenes has that name`, `... names tile 0 of tileset 't' and tile 1 of tileset 't' 'sky'` |
| Each scene whose tilesets name the tile has room for it beside the tiles its map draws: the scene loads the tile whether its map places it or not, and the changed cell shows it as the tileset draws it | `Scene 'hall.tmj' has no room for tile 3 ('chest-open') of tileset 'rooms', which Scene.SetTile draws: with the tiles its map draws it passes the 255 background tiles of the Game Boy.`; on the Game Boy, which keeps every scene's tiles loaded, the error for scenes whose tiles together pass its room names the tiles `Scene.SetTile` draws, as does the NES's for a scene animated through CHR banks |
| A tile of a kind the game collects names its `collected` tile as a placed collectible does | `... tile 3 ('heart') is a 'Heart' tile, which the game collects with Scene.Collect, but names no tile to show once collected; ...` |
| The tile collides and is of a kind alike in every scene, and the scenes whose tiles change have one tile size of 8, 16 or 32 pixels each way, at most 255 authored tiles each way | `Scene.SetTile draws the tile named 'wall', which collides as Solid in scene 'First' and as Empty in scene 'Second'`, `Scene.SetTile changes the tiles of scenes of different tile sizes`, `... for Scene.SetTile, use tiles of 8, 16 or 32 pixels each way.` |
| A scene whose tiles change is at most 256 rows of 8x8 tall, on every target, with a camera or without, which binds scenes of larger tiles: 128 authored tiles of 16 pixels, 64 of 32 (one of 8 pixel tiles stays at 255). A changed cell's row is a byte, so the build stops instead of refusing every change past the 256th row | `Tiled map 'tower.tmj' is 260 tiles of 8x8 tall, and Scene.SetTile finds a cell in the first 256 rows of a scene; make the scene at most 256 tiles of 8x8 tall.` |
| One cell's tiles fit one vertical blank's queue: 8 tiles of 8x8 on the Game Boy, the Master System and the Game Gear (16x32 or 32x16), 4 on the NES (16x16) | `Scene.SetTile draws tiles of 16x32 pixels, 8 NES tiles to redraw in one vertical blank; it redraws at most 4` |
| The scene does not repeat vertically; on the Game Boy a scene taller than the 32-row tilemap under a camera that streams rows is wider than 32 tiles | `Scene.SetTile changes tiles of a scene that repeats vertically ...`, `Scene.SetTile changes tiles of a scene 40 tiles tall; the Game Boy camera redraws changed tiles in a scene at most 32 tiles tall or wider than 32 tiles, ...` |
| NES: a packed scene without a camera has at most 1024 cells of 8x8, as for `Scene.Collect` | `Scene.SetTile changes tiles of a scene the NES reads through its packed scene runtime without a camera ...` |
| NES: a scene whose tiles change has no background tile animation that rewrites runs (one that switches CHR banks is fine); one drawn with more than one background palette changes 16x16 cells on the attribute grid (even `retrosharpStreamY`), whose palette the change writes over every kind of scene (#3709, #3996) | `... whose background tile animation the NES runs by rewriting the animated cells, which would draw over a changed cell ...`, `Scene.SetTile draws 'wall' in Tiled map 'level.tmj', which is drawn with background palettes 0 and 1; a NES attribute gives one palette to each 16x16 quadrant of the screen, and the map's 8x8 cells lie off that grid, ...` |
| NES: a scene where `Scene.SetTile` draws an animated tile animates through CHR banks, so its tiles animate through a power of two of frames each (2, 4, 8 ...), and the tiles it draws, those `Scene.SetTile` draws among them, fit the 186 it keeps beside the banked ones | `Tiled map 'level.tmj' animates tile 4 of tileset 'switches' through 3 frames; the NES animates a scene through CHR banks with a power of two of frames to a tile, so give the animation 2 or 4 frames.`, `Tiled map 'settile.tmj' needs more than the 186 background tiles the NES numbers for a scene that animates through CHR banks. Tiles 'lamp', ..., which Scene.SetTile draws, ...` |
| NES: the queue's drain, or under the plain camera the commit of the column it prepared, fits the vertical blank beside the frame's other work; a column takes its changed tiles in the column the camera prepares, which costs the vertical blank nothing | `Changing tiles with Scene.SetTile in a scene whose camera streams a 30-row band takes up to ... CPU cycles of the NTSC video-safe window ...` |
| `remembered` is a bool | `Tiled map 'field.tmj' tileset 'rooms' tile 2 has a 'remembered' property that is not a bool; make it a bool property, true on a tile whose cells keep what Scene.SetTile draws there, or stay taken once Scene.Collect takes them, when their scene is activated again.` |
| A scene marks at most 25 remembered cells, the change list's size | `Scene.SetTile puts a scene's remembered cells back into its change list, which holds 25 changes; Tiled map 'field.tmj' marks 26; mark at most 25 remembered cells in a scene.` |
| A program remembers at most 64 cells, one byte each of the RAM its globals share | `Portable2D scene memory: the scenes' maps mark 72 remembered cells (Field 8, ...), and a program remembers at most 64, one byte each of the RAM its globals share; mark fewer tiles 'remembered' in Tiled.` |

What changing tiles costs:

| | Game Boy | NES | Master System and Game Gear |
| --- | --- | --- | --- |
| RAM | 89 bytes of WRAM for the change list and scratch, plus the shared collectible queue and edge lists | 80 bytes in `tile_changes` plus 136 shared with collectibles | 76 bytes in `tile_changes`, 16 of shared scratch and the shared queue and edge lists |
| ROM per scene | one byte per tile the program names, and the 8x8 tiles of each | the same | the same |
| `Scene.TileKindAt` | about 500 T-cycles more while a change is kept | about 190 cycles more | about 750 T-states more |
| Vertical blank | the queue's drain as for `Scene.Collect`; a streamed column's LY bound counts 4 changed tiles more, 56 T-cycles each, and a streamed row's does too | nothing per changed tile: a column the camera queued takes its changed cells on the main thread, a walk of the change list, about 30 cycles a change and 50 a tile written, on each frame it waits | the queue's drain as for `Scene.Collect`; each streamed column, a scan of the list, about 50 T-states a change, and for a column with changes about 400 T-states and 550 per changed 16x16 cell |

The capacity report's `tile-changes` resource counts the tile names a
program uses, up to 32. The list stores one count byte and up to 25 triples
of authored column, row and tile number. Box queries use up to 12 bytes
of static storage for the bounds and their row test. Tile walks can reuse
two strips of candidate rows in 19 more bytes. Inserting a change or
restoring a scene refreshes the bounds and invalidates both strips.
Replacing an entry invalidates the strips and keeps the bounds.
Without `Scene.SetTile` the program needs no change list.
The build report includes generated helper code and compiler storage.

The changed-cell benchmark
measures a 16×16 box and a walk with a one-pixel border in the frozen
Emberwick map. These costs subtract an otherwise identical step without
the query. The change lies inside the box. Each pair shows the cost with
one entry and the largest mean across all 25 positions in a full list,
rounded to the nearest cycle. The walk repeats after 40 warm-up steps,
so its strip is already cached.

| Query | Game Boy T-cycles | NES CPU cycles | Master System and Game Gear T-states |
| --- | ---: | ---: | ---: |
| `Scene.AabbTiles` | 7,584 / 9,924 | 3,134 / 3,914 | 5,188 / 7,275 |
| `Scene.TouchTiles` | 3,028 / 3,036 | 905 / 909 | 2,540 / 2,548 |

A box with no change under it reads the original map after looking for one.
Beside those same changes, on the box's rows, `Scene.AabbTiles` costs
2,920 / 5,512 T-cycles, 1,607 / 2,451 cycles and 1,567 / 3,892 T-states,
against 2,464, 1,466 and 1,213 with no change kept. Changes whose columns all
lie to one side of the box are passed together, however many they are: a camera
query then costs up to about 360 T-cycles, 210 cycles or 580 T-states more than
with no change kept.

#### Tile pieces

Climbing, springs and spikes are example mechanics over the kinds a game
declares, source pieces of
`RetroSharp.Kinematics` (#1443) for a `KinematicBody`. The game keeps its kinds
and its dispatch over `Scene.TouchTiles`, and calls a piece from its code for a
kind (its handler below), or writes its own mechanic instead; the library never
names the game's `TileKind`.

| Piece | Called from | Does |
| --- | --- | --- |
| `ClimbPiece` | `climb.Touch(body, contact)` in the handler, or `climb.Probe(body, TileKind.Vine, reach)`; then `climb.Step(..., tiles)` with `SceneTiles` or `CameraTiles` over a body that implements `IClimbBody` (`KinematicBody`, `Pilot`) | Up grabs the climbable run within `reach` px of its middle (one to three columns) and snaps to it; Up and Down climb `speed` pixels a tick with no gravity; Left and Right slide off; it lets go on a jump, out through the top onto the top tile, off a side, and on the ground, a Solid tile or a one-way platform under the vine's foot. `Step` returns false when the body does not climb, and the game calls `KinematicBody.Step` instead. |
| `SpringPiece` | `SpringPiece.Launch(ref body, contact, impulse)` in the handler | Launches a body that is not rising from a spring under its feet with a speed of up to -64 eighths of a pixel a tick, twice a jump's. The body still moves at most four pixels a tick, so it keeps that top speed longer and rises higher. |
| `SpikesPiece` | `spikes.Touch(body, contact, sides, damage, cooldownTicks)` in the handler; `spikes.Step()` each tick | Returns the damage to apply when the contact lies on a side the `TileSides` mask names, once per cooldown; the game decides what damage does. |

Each piece is fixed state and inline statements, its tuning a constant passed
on each call, and an uncalled piece costs nothing. A climbing pixel costs about
one `Scene.AabbTiles` probe; a `Touch`, a `Launch` or a step off the vine costs
300 to 1,200 of the target's cycles.

#### Repeating scenes

`Scene.RepeatVertically()` declares that the program's one scene, from
`Scene.Map` or `Scene.Load`, repeats every `height` rows, and
`Scene.RepeatHorizontally(scene)` (or `Scene.RepeatHorizontally()` for a single
unnamed scene from `Scene.Map`, `Scene.Strip` or statement-form `Scene.Load`)
that that scene repeats every `width` columns (#3900, #4016). A scene repeats
only on the axis declared for it. On the other it shows once: the screen shows
the blank tile above its first row and past its last, left of its first column
and past its last, wherever `Camera.SetPosition` takes the camera, and
`Camera.AabbOverlaps` and the other camera boxes find nothing there.

`Scene.RepeatHorizontally` stands in the setup like `Scene.RepeatVertically()`,
and belongs to each scene (#4016): a program that activates several scenes may
repeat some of them and show others — including scenes narrower than the screen
— once. Past a repeating scene's last column the camera shows its first columns
again, and the camera boxes read them; `Scene.AabbTiles` and the
other scene queries, at world pixels, still answer the authored scene, on either
axis a scene repeats on, so past its width or height they find nothing where the
screen shows it again. The build warns at each `Scene.AabbTiles` and
`Scene.AabbHitTop` the game writes in a program whose scene repeats
(`Scene.RepeatHorizontally`, `Scene.RepeatVertically` or `Scene.Strip`, #4054),
naming the camera query that finds what the screen shows: `Camera.AabbOverlaps`
and `Camera.AabbHitTop`, which take the box's screen X. A query a library makes,
such as Kinematics' `SceneTiles`, does not warn: the library documents what to pass
instead. `Scene.TileKindAt`, `Scene.TouchTiles`, `Scene.Collect` and `Scene.SetTile`
have no camera form and do not warn: a game that reads tile kinds past the edge
passes a position inside the scene. `Camera.Follow` keeps the
camera X unbounded over scenes that declare horizontal repeat, and bounds it to
each scene that does not. Over a repeating scene with a column lead, the NES
camera wraps horizontally past both edges modulo width (#4035); over
a non-repeating scene, a free camera walks past either edge onto blank columns
(#3902).

| Limit | Diagnostic |
| --- | --- |
| Named scenes pass their `SceneAsset` | `Scene.RepeatHorizontally() without a scene applies only to an unnamed scene ...; name the scene to repeat, such as Scene.RepeatHorizontally(...).` |
| One declaration per scene | `Scene.RepeatHorizontally(...) is already declared.` |
| Each declaring scene is at least as wide as the target's screen (20 tiles on the Game Boy and the Game Gear, 32 on the NES and the Master System): a narrower scene shows once on every target and does not block other scenes from repeating | `Scene.RepeatHorizontally(...) repeats scenes at least as wide as the screen, ...` |

The Game Boy, the NES, the Master System and the Game Gear follow each scene's
declaration (#3900, #3901, #3902, #4016). Mega Drive repeats only a
`Scene.Strip`, vertically.

A scene narrower than the screen does not
repeat on any target: the screen shows it once, with the blank tile beside it (#3330, #3522,
#3523, #3596). The camera's start over such a scene is left of its first
column, by half the columns the scene leaves free, rounded down to a tile, so
the screen shows it centred (#3524): `Camera.X()` reads that negative start,
and `Sprite.DrawWorld`, the box queries and the follow camera agree with it.
Whether the image or the scroll shows that start is a fact of the program's
camera, the same on every target (`SdkCameraStreamingFeatures.ImageHoldsStartOn`,
#3631): the image, from the start, on an axis the camera starts off 0 on and no
call moves it on. The Master System and the Game Gear start the camera there at
boot, after `Camera.Init` and at each activation, whether it scrolls or not, and
under a camera no call moves horizontally, or none, the HUD, `Text.Print` and
`Tilemap.Set` keep writing at the screen columns they name (#3604, #3629). The NES starts it there too, at boot, after `Camera.Init` and at each
activation, under a camera that a call moves horizontally (#3602), beside a
scene 33 to 64 columns wide too (#3612), and under one that no call moves
horizontally or without a camera, where the HUD, `Text.Print` and `Tilemap.Set` keep
their screen columns (#3611); its start is the even column nearest the centre
under every camera, so that the scene's 16-pixel palette cells stay whole (a
22-column scene starts 4 columns left, not 5), and the follow camera holds it
there (#3666); a background HUD over a camera whose only horizontal
placement is a literal 0 still moves with its walk from the start to 0 on the NES,
the Master System and the Game Gear (#3617). The Game Boy starts it there at
boot, after `Camera.Init` and at each activation, whether the camera scrolls or
not (#3603), and a camera no call moves horizontally, or none, keeps the HUD,
`Text.Print` and `Tilemap.Set` at the screen columns they name (#3626). The
follow camera centres the program's one scene on every target. Under
activation the follow holds a narrow scene wherever the target starts the
camera. The follow keeps the camera within the scene, so on an axis where
every scene is no larger than the playfield (the screen less a HUD) it never
moves the camera, and the build streams no column or row there; a call that
sets that axis, or a scene that repeats vertically, still moves it (#3654).
A scene shorter than the playfield (the screen less a HUD's rows) is centred
vertically by the same rule on the Master System and the Game Gear (#3635),
on the Game Boy (#3636, #3662) and on the NES (#3637, #3666):
the camera starts above its first row by half the rows it leaves free, rounded
down to a tile (on the NES to the even row nearest that half, as its start
column), so the screen shows it once with the scene's screen colour
above and below it, at boot, after `Camera.Init` and at each activation
(on the NES, scenes of different heights
that a camera streams columns of and no call moves vertically all start at the
tallest one's row, #3670), whether a call moves the camera
vertically or not; under a camera no call
moves vertically, or none, the HUD, `Text.Print` and `Tilemap.Set` keep the
screen rows they name. `Camera.Y()` reads that negative start, and
`Sprite.DrawWorld`, the box queries, the triggers and the follow camera agree
with it. A scene that repeats vertically fills the playfield with its rows,
and one whose band starts at another background row (`Scene.Map`'s `streamY`,
`retrosharpStreamY`) keeps the place the program gives it: neither is
centred.
Camera positions are world positions, however a game writes them
(#3609): `Camera.SetPosition(x, y)` puts the screen's corner at world pixel
`x`, `y`, so `Camera.SetPosition(0, y)` shows a narrow scene from the screen's
left edge and `Camera.SetPosition(x, 0)` a short one from the playfield's top
row, and `Camera.SetX(x)` and `Camera.SetY(y)` set one axis and leave the
other where it is: at its start, centred over such a scene, while no call sets
it. `Camera.AabbOverlaps` and the other camera boxes
take a screen X, so a game that asks about a world X passes it less
`Camera.X()`. A vertical shooter scrolls a short strip
forever this way, with no period arithmetic in game code:

```csharp
Scene.Map(Strip.Width, 0, Strip.Height);
Scene.RepeatVertically();

i16 cameraY = 0;
while (true)
{
    Camera.SetY(cameraY);
    Video.WaitVBlank();
    Camera.Apply();
    cameraY -= 1;
}
```

- The camera Y is a word with no clamp. `Camera.SetPosition` walks the shorter
  way round, so a camera at `0` asked for `-1` steps one pixel up, and the word
  may wrap past `-32768` or `32767` without a seam.
- Each target streams the repeated rows from cursors that wrap at the height:
  the camera never pauses or redraws the screen at the wrap point.
- `Camera.AabbOverlaps` and `Camera.AabbHitTop` count their row from the
  camera's top row, so they answer on each period what the screen
  shows there, after any wrap of the camera word too. `Sprite.DrawWorld` and
  `Camera.ScreenY` subtract the camera word, so a world position and the same
  position a period away draw a period apart.
- `Scene.AabbTiles`, `Scene.AabbHitTop`, `Scene.TileFlagsAt` and
  `Scene.TileKindAt` still answer the authored scene, without repeating it.
- `Camera.Follow` keeps the camera Y unbounded.
- The camera shows every row of the scene from its top: a `Camera.Init` names
  the width it covers, and its stream row and height change nothing, so a
  program calls it only to start the camera over.

| Limit | Diagnostic |
| --- | --- |
| One declaration: `Scene.RepeatVertically()` once, and none beside `Scene.Strip`, which already repeats | `Scene.RepeatVertically() is already declared.`, `Scene.Strip already repeats the scene vertically; remove Scene.RepeatVertically().` |
| The scene starts at row 0 and is at most 255 rows tall | `repeats a scene vertically only when the scene starts at the top row`, `repeats a scene vertically only up to 255 rows tall` |
| No bottom to report or hold | `Camera.VerticalScrollMax()` and `Camera.SetFollowBottomLock` fail |
| One scene: no scene activation | `cannot repeat this scene vertically: it activates scenes` |
| Game Boy: the raw camera path (`Scene.Load` packs scenes taller than 32 rows, wider than 255 columns or with animated tiles); a camera that also scrolls horizontally keeps its map outside ROM banks | `cannot repeat this scene vertically: ...` |
| NES: the height divides the 60 four-screen rows (1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30 or 60), the scene is at most 64 columns wide (32 when the camera never moves vertically), and `Scene.Load` keeps it unpacked (at most 32 rows, no animated tiles), on mapper 0 or MMC3 | `cannot repeat this scene vertically: ...` |
| Master System and Game Gear: any height up to 255 rows | — |

#### Scene strips

Art drawn for one screen width, such as a corridor with a wall on each side,
fits no other screen as drawn. `Scene.Strip` composes it for each target instead
of scaling it, as another scene source beside `Scene.Map` and `Scene.Load`:

```csharp
Scene.Strip("corridor.png", border: 16, fill: 8);
```

Across the columns the screen shows, the target lays the image's left `border`
pixels, the `fill` pixels after them repeated over the middle, and the end
border: the left border mirrored, or the image's right `end` pixels when `end`
is given. A corridor drawn 208 pixels wide with 16-pixel walls and an 8-pixel
floor composes like this:

| Target | Columns shown | Composition |
| --- | --- | --- |
| Game Boy, Game Gear | 20 | 2 + 16 + 2 |
| NES, Mega Drive | 32 | 2 + 28 + 2 |
| Master System | 31 (column 0 is blanked while the camera scrolls) | 2 + 27 + 2 |

- The scene is `Viewport.Width / 8` columns wide and the image's height tall,
  and it repeats vertically as `Scene.RepeatVertically()` declares, with the
  same camera, queries and limits (see [Repeating scenes](#repeating-scenes)),
  without that declaration, which the build refuses beside a strip.
- The walls stand at the screen edges, so the game finds them at compile time:
  the left wall ends at `Viewport.Left + border` and the right one starts at
  `Viewport.Width - end`. Border cells are solid (flag `1`) for the camera
  queries; fill cells are empty.
- A fill that does not divide the columns between the borders is centred:
  whole copies sit in the middle and the leftover columns split between both
  sides.
- Mega Drive supports vertical
  scrolling of a strip with `Camera.SetPosition(0, y)` or `Camera.SetY(y)`.
  It uses hardware flips for the mirrored border. Tile queries are unavailable.
- The other targets store separate tiles for the mirrored border. Colors are
  quantized as for any image scene, with the usual warnings: on NES a border or
  fill edge that is not 16-pixel aligned and changes palette shares an
  attribute quadrant.

| Limit | Diagnostic |
| --- | --- |
| `border`, `fill` and `end` are multiples of 8 pixels, `fill` at least 8 | `Scene.Strip border of 'x.png' must be a multiple of 8 pixels, not 12.` |
| The PNG or a compatible variant exists | `Scene.Strip image 'x.png' does not exist. Correct the path or add a PNG there.` |
| The image is a multiple of 8 pixels wide and tall, at most 255 rows | `Scene.Strip image 'x.png' must be a multiple of 8 pixels wide, ...` |
| The slices fit the image | `Scene.Strip slices of 'x.png' take 224 pixels, but the image is 208 pixels wide.` |
| Both borders and one fill fit the screen | `Target 'gb' shows 20 columns, too few for the Scene.Strip borders of 'x.png' and one fill (21 columns).` |
| One scene, no activation, and each target's repeat limits (NES: the image height divides 480 pixels) | as for `Scene.RepeatVertically()` |

The slice, image and screen-fit errors point to the `Scene.Strip` call.
They name the target's variant file (such as `'x.gb.png'`) when one is read.
A note points to the PNG when the file is missing or its dimensions conflict.

### Palettes and camera

| Signature | Semantics |
| --- | --- |
| `BackgroundPalette Name = Palette.Background(slot, c0, c1, c2, c3)` | Declare four logical tones for a target-validated background slot. |
| `SpritePalette Name = Palette.Sprite(slot, c0, c1, c2, c3)` | Declare four logical tones for a target-validated sprite slot. |
| `Camera.Init(mapWidth, streamY, streamHeight)` | Set the camera up over the active scene as a band of `streamHeight` rows from background row `streamY`, `mapWidth` columns wide, at its start: (0, 0), or the centred start above over a scene narrower than the screen. A program needs it only to name a shorter band than the scene's, or to start the camera over: without it, the camera is the one over the scene, its whole width from the scene's stream row, with every row of the scene when the camera moves vertically or the target covers the scene (Master System, Game Gear), and otherwise the rows the background holds from that row (32 on the Game Boy, 30 on the NES) (#1717). `streamY` is the scene's stream row (`Level.StreamY`) on the Master System and the Game Gear, and on the NES over a scene kept whole in ROM, where the build refuses another row (#1608). A program has one camera: a camera call compiles wherever it stands against the program's first `Camera.Init`, and one that runs before it moves the camera from its start, where `Camera.Init` then puts it back (#1859). A later `Camera.Init` repeats the first one's arguments; one that names another band (width, stream row or height) is a build error on every target, at that call (#3686). A camera with no scene fails on every target with one text, which says to declare or load one. On the Game Boy, the NES, the Master System and the Game Gear a `Camera.Init` that runs after the first restarts the camera as the boot starts it: the display turns off in a vertical blank, the boot's screen of the scene is drawn again at the camera's start, with the cells `Scene.Collect` took and `Scene.SetTile` changed keeping their state, whatever the old camera was streaming is dropped, and the display comes back on showing the scene from the start (#2143, #2125). On the Master System and the Game Gear this applies to a camera that streams. A program that activates scenes keeps the old camera's screen there, since the boot's screen is not the active scene's. |
| `Camera.VerticalScrollMax()` | Return the target's current maximum camera Y in pixels, clamped to zero, as a `u8`; a scene whose answer does not fit a byte fails the call. The limit binds only the game's own call: `Camera.Follow` reads its own vertical limit and follows a target to the bottom of a taller Game Boy, Master System or Game Gear scene (#2270, #2277). A scene that repeats vertically has none, and the call fails. |
| `Camera.SetPosition(x, y)` | Request a complete word position in world pixels, the same whether written or computed; a constant X or Y may be negative, left of or above the scene (#3637). |
| `Camera.SetX(x)`, `Camera.SetY(y)` | Request one axis as `Camera.SetPosition` does and leave the other where it is: at its start while no call sets it, centred over a scene narrower than the screen. A vertical scroller over a narrow strip calls `Camera.SetY` (#3609). |
| `Camera.Apply()` | Commit available camera state at the target frame boundary. On every target the next frame wait shows its scroll together with the sprites drawn after it, so `Sprite.DrawWorld` stays on its scene place while the view moves (#1566, #1571); a loop that draws before `Camera.Apply()` still shows its sprites a step behind, so draw after it. A loop that waits for frames may also call it later, such as after setting the position at the end of its update: on the NES, the Master System and the Game Gear it then writes nothing while the picture is drawn, and the next frame wait applies it (#1575, #1582); on the Master System and the Game Gear it only steps the camera wherever it runs, once between two frame waits, and the next frame wait writes the step's edges with its scroll (#1571). A program that never waits for a frame applies the camera in the next vertical blank, which `Camera.Apply()` waits for, together with the drain of the `Scene.Collect` and `Scene.SetTile` queue, so its loop applies the camera at most once a frame on every target (#1807). |
| `Camera.Follow(target)` | Register one stable `ICameraTarget` game field in the `Start` of the game `Game.Run` runs; automatically initialize and follow both axes every frame. |
| `Camera.SetLookahead(horizontal, vertical)` | Set independent directional lead distances in pixels for the registered follow camera. Each value is clamped to zero through one quarter of that axis's viewport size; both default to zero. |
| `Camera.SetFollowProfile(horizontalLead, verticalLead, horizontalThreshold, verticalThreshold, centerHorizontal, centerVertical)` | Configure each axis's directional lead and reversal threshold in pixels, and optionally keep the target centered on an axis. |
| `Camera.SetFollowWindow(left, right, top, bottom)` | Keep the target inside independently configured horizontal and vertical screen-pixel windows. |
| `Camera.SetFollowWindowX(left, right)`, `Camera.SetFollowWindowY(top, bottom)` | Configure one fixed screen window while retaining the other axis's follow policy. |
| `Camera.SetFollowBottomLock(enabled)` | Hold the camera at the current scene's lowest vertical scroll position when enabled. |
| `Camera.ScreenX(worldX)`, `Camera.ScreenY(worldY)` | Project world pixels into the current follow camera's screen space. |
| `Camera.X()`, `Camera.Y()` | Read the actual world-local camera position, including bounded native streaming progress, whoever moves the camera (`Camera.Follow`, `Camera.SetPosition`, `Camera.SetX`, `Camera.SetY`), and its start on an axis no call sets: (0, 0), a negative Y over a scene shorter than the playfield on the Master System and the Game Gear (#3635), on the Game Boy over the program's one scene (#3636), and on the NES (#3637, #3666), or a negative X over a scene narrower than the screen, which shows it centred, on the Master System and the Game Gear, whether the camera scrolls or not (#3604), on the Game Boy, whether the camera scrolls or not (#3603, #3626), on the NES under a camera a call moves horizontally (#3602, #3612), one no call moves horizontally, or none (#3611), or under `Camera.Follow`. |
| `Camera.StopFollow()`, `Camera.ResumeFollow()` | Pause or resume following the registered target without registering again. |

Camera and scene calls take named arguments with the parameter names above, in
any order, exactly like helper calls: positional arguments come first and each
parameter is supplied once. `Camera.SetFollowProfile(horizontalLead: 0,
verticalLead: 40, horizontalThreshold: 1, verticalThreshold: 40,
centerHorizontal: true, centerVertical: false)` compiles to the same program as
`Camera.SetFollowProfile(0, 40, 1, 40, true, false)`.

#### Camera speed

The camera guarantees a smooth picture up to 4 px per frame on each axis on
every target. Above that it stays safe and shows the scene correctly, but its
picture may stutter; it is not slowed to 4 px, and walks up to the walk cap.
On Mega Drive, animated tiles and both
edges share the blank. An explicit jump across several tile boundaries
refills the view with the display off.
On the Game Boy the animated tiles of the scene keep running up to that speed
and may stand still above it; the compiler cannot warn about the camera's speed.
What shows at a cell that `Scene.Collect` or `Scene.SetTile` and `Tilemap.Set`
touch in the same frame is undefined. The Master System and the Game Gear
do not yet promise that animated tiles keep running up to 4 px; their
guaranteed camera speed is pending with the owner.
The sustained speeds in the table below are what the targets do today above
the guarantee, not a promise of smoothness.

`Camera.SetPosition` walks the camera toward its target by at most the
build target's walk cap per call, horizontally as below, and keeps walking on later
calls; a farther target is reached a frame at a time. How fast the camera can
keep moving, its sustained speed, depends on how many background columns the
target writes per vertical blank, so a camera whose target runs faster than
that trails it and catches up once the target slows down. The walk goes by the
order of the target and the position read as signed numbers, so a target past
the scene's end, or a negative one, takes the camera there as the program
asked. On the NES a camera X kept in one byte, where the scene scrolls at most
255 pixels and does not repeat, keeps its target from 0 to 255; a camera Y over a
scene that does not repeat keeps it from the scene's height less the 60 rows of
the four-screen name tables, in pixels, the active scene's among packed scenes
(#3637), to those rows less the ones the screen shows (-336 to 248 for an
18-row scene, short of a HUD's rows), so the rows above a scene shorter than the
screen show the blank tile, as on the Master System and the Game Gear (#3601); on the Game Boy a camera Y takes any position over
every scene, whose rows it streams, with the blank tile above and below a scene
that does not repeat (#3651); and a
camera that streams no columns over a scene narrower than the screen keeps its
X from the width of the program's widest such scene less
64 columns, in pixels, to 256 (-352 to 256 for a 20-column scene), every
position from which some of the scene is on screen (#3522); over a scene 32 to
64 columns wide that the program shows beside a narrower one, which repeats, it
keeps its X from 0 (#3612); and under a still ring where every scene repeats
horizontally, a width that divides 64 (32 or 64 columns) keeps an unbounded
signed word while one that does not stays in 0 to 256 (#2297, #4207). A camera
that keeps a lead walks past a narrow
scene's ends as asked, over blank columns (#3540).

| Target | Scene kind | Walk cap | Sustained speed |
| --- | --- | --- | --- |
| Game Boy | Unpacked maps in the fixed bank | 16 px | 16 px a frame: two columns a vertical blank |
| Game Boy | Unpacked maps in a switchable bank, a scene that repeats vertically, or a program that collects or sets tiles | 16 px | 8 px a frame: one column a vertical blank |
| Game Boy | Packed scene | 8 px | 8 px a frame: one column a vertical blank; moving on both axes, a column and a row share it, 8 px a frame on each (#1714) |
| Mega Drive | Active Tiled scene from stream row zero | Direct placement | One row and one column together, up to 8 px per axis |
| Master System, Game Gear | Any streamed scene | 8 px | 8 px a frame: one column a frame wait |
| NES | Scene kept whole in ROM (mapper 0), or a scene of at most 64 columns | 8 px | 8 px a frame |
| NES | Packed scene whose camera streams columns: it keeps a lead of written columns (runner, runner-lift) | 16 px | 16 px a frame where two columns fit a vertical blank and nothing else takes it; each vertical blank the Tiled animation commit or the collectible queue's drain takes costs about two columns, 16 px, which the lead's 16 columns absorb first; 8 px a frame where one column fits |

Vertically the walk cap is 16 px on the Game Boy's unpacked maps and 8 px on
its packed scenes and the other targets. Over runner's level on the NES, whose
question blocks animate every 100 ms for most of each second, a target that
runs at 16 px a frame keeps the camera on it for about 80 frames, about
1,300 px, and then trails it by up to about 60 px going right and 130 px going
left (`NesColumnLeadTests`). The NES
refuses a camera that moves vertically over a scene taller than 60 rows, and a packed one the program
moves horizontally over a scene taller than 60 rows or over a band that is not static in a scene taller than the
screen.

Targets own register writes, buffering, streaming cadence, and palette
projection. Palette declarations are four logical tones on every target, and
each target declares its color capabilities. Raw palette and
scroll-register helpers are target intrinsics, not portable API.
PNG assets use the target's palette derivation in both `Game.Run(ref game)` and
manual programs. The selected `.gb.png`, `.nes.png`, `.sms.png` or `.md.png` replaces the
generic PNG when present. Game Boy maps opaque RGB deterministically to monochrome tones;
its default BGP register uses the identity mapping `(0,1,2,3)`, and each object
palette the draws use takes the shades its sprites ask for, white included,
each color on the shade nearest its lightness. NES maps
opaque RGB to hardware colors and assigns compatible sprite palettes to shared
physical slots across the drawn assets, regardless of draw order. NES sprites
with four to six opaque colors use an extra palette and overlay OAM pieces; the
build warns about the additional sprites. More than six opaque colors with the
default two-slot composition is an error; an explicit one-slot asset retains
its intentional color compaction. Transparent pixels keep tone 0.

PNG-backed Tiled scenes use the same target variant resolution. NES derives
background palettes from their selected tileset PNGs; Game Boy quantizes them
to DMG shades. A sprite asset is an Aseprite file, whose frames and animations
the game names, or a PNG of one still picture.
Explicit logical
palette declarations and raw target writes remain available as overrides;
they take precedence over inferred sprite colors in the affected slots. Two
explicit declarations for the same kind and slot are rejected in managed games.
NES scenes share compatible native-color groups across four background slots.
An impossible set of otherwise representable tile palettes is rejected with
the scene and tileset names. If individual rich tiles already need color
quantization, the compiler keeps the best four palettes and emits a warning;
use a `.nes.png` tileset variant for exact NES art.

#### Automatic follow

Follow runs under `Game.Run`, which moves the camera each frame. Its target can
be a player, enemy, or any fixed struct explicitly implementing the static
coordinate contract, held in a field of the game:

```csharp
struct Enemy : ICameraTarget
{
    i16 x;
    i16 y;
    inline pure i16 X() => x;
    inline pure i16 Y() => y;
    inline pure i16 Width() => 16;
    inline pure i16 Height() => 16;
}

struct Chase : IGame
{
    Enemy enemy;

    void Start()
    {
        // Initialize the target position, then register once.
        Camera.Follow(enemy);
    }

    void Update() { /* Move the enemy. */ }

    void Draw() { /* Draw at Camera.ScreenX(enemy.x), Camera.ScreenY(enemy.y). */ }
}

void Main() { Chase game; Game.Run(ref game); }
```

A `Camera.Follow` in a program that `Game.Run` does not run stops the build at
that call, saying to register it in `Start` and run the game with
`Game.Run(ref game)`. The follow steps a field of the game, so a game that is a
union of game states holds it in a struct that `Game.Run` runs.

Declare a named `SceneAsset` from a finite Tiled map in the same source. The
SDK derives bounds from that scene and target viewport. Initial registration
centers the target (clamped to bounds), completing bounded streaming before
returning. The camera follows the target's centre: `X()` and `Y()` are its
top-left corner, and `Width()` and `Height()`, which default to zero, its size,
so a target that does not give them is a point at `X()`, `Y()`. Ordinary
tracking keeps that centre in a stable dead zone a quarter of each viewport
axis wide, centred on the screen (from three eighths to five eighths of it), so
the margins between the target and the screen's edges are equal left and right,
and above and below: 52 and 46 pixels for a 16x16 target on a 160x144
playfield. A target the camera should keep centred gives its size. The camera
moves at most two pixels a frame. This is bounded follow, not a promise to keep
arbitrary teleports or arbitrarily fast targets on screen.

Call `Camera.SetLookahead(horizontal, vertical)` in setup to show more scene in the
direction the target moves. A right-moving target settles left of center; a
left-moving target settles right of center, provided the scene has room for the
camera to scroll. Each axis establishes direction after one quarter of its
viewport size from its initial position, and reverses only after the same
distance from the last extreme in the opposite direction (NES: 64 px X, 60 px
Y; Game Boy: 40 px X, 36 px Y). Smaller back-and-forth movement leaves the
camera still. The last accepted direction persists while that coordinate is
stationary. The first follow frame, a scene change,
and a return from manual positioning start with neutral direction. Reversing
direction moves the dead zone to the other side, while the existing two-pixel
per-frame camera limit and world-edge clamp still apply. Zero on an axis keeps
its original follow behavior. Values below zero become zero; values above one
quarter of the viewport become that quarter. The setting persists across
`Camera.StopFollow()`, `Camera.ResumeFollow()`, and scene activation.

Use `Camera.SetFollowProfile` when the axes need different policies. Lead is
clamped to `0..(viewport / 2 - 1)` per axis; a threshold is clamped to
`1..127` pixels. With `centerHorizontal` or `centerVertical`, that axis follows the target
at the screen center (subject to the two-pixel movement limit and world bounds),
so its lead and threshold do not affect placement. For example,
`Camera.SetFollowProfile(0, 40, 1, 40, true, false)` centers X and gives Y a
40-pixel directional lead and reversal threshold on NES. The Game Boy version
can use 36 for the two Y values. `Camera.SetLookahead` retains its original
quarter-viewport threshold and lead limits for existing games.

For a fixed screen window, configure `Camera.SetFollowWindow(left, right, top,
bottom)` in setup; initial placement uses it. The coordinates are inclusive
screen pixels for the target's centre, measured from the viewport's top-left
corner. The target may move freely inside the window; the camera advances only
when it crosses an edge. The SDK clamps each coordinate to the viewport and
collapses a reversed pair to the first coordinate. Scene edges and the existing
two-pixel follow limit still apply, so a fast target may temporarily leave the
window. `SetFollowWindowX` and `SetFollowWindowY` configure either axis alone;
the other axis can keep its directional profile. `SetLookahead` or
`SetFollowProfile` restores directional behavior on both axes. A later window
call replaces the selected axis's directional behavior.

`Camera.SetFollowBottomLock(true)` keeps Y at the scene's maximum vertical
scroll position, including after a scene activation. It takes precedence over
the Y window while enabled; `false` restores the configured Y policy. This is
useful for stages that scroll horizontally along a lower floor. The setting
persists through pause and resume. For example,
`Camera.SetFollowWindow(112, 128, 48, 88)` gives a narrow NES horizontal
window and lets the camera follow climbs between the vertical limits.

The importer preserves Tiled's native optional `backgroundcolor` field in
`#RRGGBB` or opaque `#FFRRGGBB` form. Targets own its physical projection;
translucent values are rejected because the supported tile machines do not
provide a partially transparent universal backdrop.

`Camera.SetPosition(x, y)`, `Camera.SetX(x)` and `Camera.SetY(y)` take precedence and pause follow. In a registered
game it clamps the destination and approaches it at frame boundaries;
`Camera.ResumeFollow()` resumes the same target. Games without `Follow` retain
the existing manual API unchanged. `Game.Run` applies the followed camera at
each frame. Actor Framework entities use
the same native camera position; pass projected player coordinates to its
screen-space collision/draw methods.

Registration is an unconditional statement of `Start` that names a stable game
field path (not a local, a call, an indexed expression, or a shadowed name).
Projection and camera control occur in the game's methods; helpers can receive
projected coordinates. An activation names a declared scene, or a `SceneAsset`
field, local or parameter, and `Scene.Activate` may be anywhere the game runs:
its methods, a trigger handler, an actor's method or a helper function; the
camera starts in the scene the program starts in (see "Scene size"). Follow pauses
during activation, adopts the new scene's bounds after commit, and recenters
before the next gameplay frame. Once `Camera.Follow` is registered, a commit
leaves the display off, and the camera moves to the target unseen before the
display comes back on: the first picture of the new scene already has the
camera on the target, and no pan shows (#1507). The camera does not walk the
whole way there (#1509): the Master System and the Game Gear place it on the
target, on both axes, and write the name table it holds there at once (#3331);
the Game Boy and the NES jump it
to a column short of the target, from which the rest of the walk writes every
column the first picture shows, and the NES then waits, still unseen, until the
columns its camera keeps written ahead of the screen are written too. The dark time from the request
to the first picture is therefore about the same wherever the entry lies: for
runner-lift's 320-column level, entered about 2,200 pixels in, about 15 frames
on the Master System and the Game Gear, 33 on the Game Boy and 46 on the NES,
whose activation writes the nametables from the program while rendering is off
(the walk took 280, 277 and 403). A door within one room-width of its entry
shows the new room a frame or two after the commit on the Game Boy, and a few
frames after it on the other targets. Music ticks with every frame the settle
waits, except on the Game Boy, where no frame passes while the LCD is off: its
commit routes no channel to the speakers until the scene shows, so no note
hangs, and the music goes on from where it stopped. With the follow stopped (`Camera.StopFollow()`), the display comes on
where the commit placed the camera. A game with one scene and no activation
starts the same way (#2370): the display stays off from power-on while the
camera settles on the follow target, and comes on once the game's first `Draw`
is presented, so the first picture already has the camera on the player and
the player's sprites. The platformer template shows its first picture within
a few frames of power-on on the Game Boy and within about half a second on the
other targets, where the camera used to walk down from the scene's top for
about a second and a half. A second `Camera.Init` before `Camera.Follow`, which
restarts the camera, leaves the display off too. A camera placed before
`Camera.Follow` with `Camera.SetPosition`, `Camera.SetX` or `Camera.SetY` (with
no `Camera.Init` after it and no scene activation) settles unseen to that
placement before the first picture, shows that place on the first frame with the
first `Draw`'s sprites, and then walks from there to the target while the game
runs (#3013). Existing native world-activation and
streaming capability limits still apply.
The camera calls are ordinary SDK calls, followed or not, so one may stand in
the argument of another. Without `Camera.Follow`, `Camera.X` and `Camera.Y` read
the native camera, where `Camera.SetPosition` placed it.

#### Static and dynamic follow policy

Follow configuration (`SetLookahead`, `SetFollowProfile`, the window calls, and
`SetFollowBottomLock`) is static when each of its calls is a statement of the game's
`Start` that constant folding keeps, with constant arguments, and there are at
most four. A static call may sit directly in setup or inside `if`/`else` arms
whose condition the build decides, such as one over `Viewport.Width`,
`Viewport.Height`, literals and named constants, a `const` declared in `Start`
included. A condition on a runtime value (a local, a parameter or a field,
even one named like a constant it hides), a call in a loop, a `switch` or a
function that `Start` calls, an argument known only at run time or a fifth call
keeps the dynamic policy, and the build warns at each such place: at the
condition, the call or the argument, naming the setter and the static form to
write instead. Its position relative to
`Camera.Follow` does not matter; later calls override earlier ones exactly as
they would at runtime. Portable2D turns the result into generated constants, so
`Viewport.Height == 144 ? 12 : 36`, a named `const`, or an `if`/`else` per
target all produce the same program. Constant branch pruning then keeps only
the code the chosen policy uses, and the policy takes no RAM. The generated
runtime contains only the policies that the program's configuration calls can
select, such as windows only when a window call appears.

Configuration anywhere else, such as `Update` or after the first frame boundary,
selects the dynamic follow runtime, and the build warns there too. It keeps the
policy in follow state and applies each call in order when it runs, so a call
made before registration also shapes the initial placement. It costs RAM and
often several KB of code. Choose this form only when the policy really changes
during play.

Follow state is fixed storage sized by the program: the camera position, the
direction and frame flags, one reversal extreme per directional axis, plus scene
bounds with scene activation, a pending request when
`Camera.SetPosition` is used after registration, and the policy fields of the
dynamic runtime. `Camera.SetPosition`, `Camera.SetX` or `Camera.SetY` before
registration (unless a `Camera.Init` after it puts the camera back at its start,
or the program activates scenes) settles the camera unseen to that placement at
registration, shows that place on the first picture, and lets gameplay start
while the camera walks from there to the target within its own per-frame
streaming budget. Without such a placement, registration centers the target
before returning, moving at most two pixels per frame on each axis like ordinary
follow.

The follow is Portable2D's SDK source (`follow.rcs`), with its state in static
fields; the game analyzer writes only the literals it reads from the program:
the modes the program asks for, its static policy and its scenes' sizes. Static
interface specialization produces fixed storage and direct calls, not object
references or virtual dispatch. No camera-specific compiler stage, grammar,
operation, or backend implementation is added.

### Background color

With a scene, the background color is the Tiled map's `backgroundcolor`
(`#RRGGBB`), which the importer reads and each target projects onto its own
backdrop (see [Automatic follow](#automatic-follow) for the field's rules). The
Game Boy projects it onto one of its four shades by luminance, as it does its
art, and gives that shade to the screen's backdrop.

Every game has a scene. A program that declares none behaves as if it had an
empty one, whose backdrop is white on every target (Game Boy shade 0, NES
`$30`, Master System CRAM entry 0 = `$3F`, `$FFF` on the Game Gear), so dark
sprite outlines show. To choose another color, load a scene that declares it. A title screen needs
no art: an empty map with a `backgroundcolor`, the integer property
`retrosharpStreamY` and a `scene` layer of zeros, one per cell, sets the color
on every target:

```json
{
  "type": "map", "orientation": "orthogonal", "infinite": false,
  "width": 20, "height": 18, "tilewidth": 8, "tileheight": 8,
  "backgroundcolor": "#3070d0",
  "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
  "tilesets": [],
  "layers": [ { "type": "tilelayer", "name": "scene", "width": 20, "height": 18, "data": [0, 0, 0, "... 360 zeros in all"] } ]
}
```

Load it with `Scene.Load("title.tmj")`. A map without `backgroundcolor` keeps
deriving the backdrop from its art.

`BackgroundPalette Name = Palette.Background(0, c0, c1, c2, c3)` sets the logical tones of background
slot 0: on the Master System/Game Gear, tone 0 changes the backdrop (CRAM
entry 0) among the target's own colors; on the Game Boy, the tone of the
scene's `backgroundcolor` does, tone 0 when the map has none; the NES build
leaves its backdrop unchanged. The non-portable `Palette.Set` writes a palette
entry in the target's own values (see [Failure Modes](#failure-modes)).

On a Mega Drive board without a scene, background slot zero supplies the
backdrop and the three built-in shades. Logical background and sprite
slots select groups of four entries in CRAM banks zero and one
respectively. Imported art keeps its planned colors. The board wraps at
256×256 pixels.

For a board that places sprite art from tile 6, `TileLayout.SpriteColumnsFirst`
is 1 when the cells of a 16×16 sprite are ordered down each column
(Game Boy and Mega Drive) and 0 when ordered across each row. The top
right cell has offset 2 or 1 respectively. `TileLayout.HasBuiltinTiles`
is 1 where tiles 1–5 are available and 0 on Game Boy. Both are compile-time
constants.

### Screen effects

`Screen.Play(effect, frames)` plays an effect over the whole screen for
`frames` frames (1 to 255; 0 counts as 1), from the next frame, while Start,
Update and their helpers keep running. `effect` is an `Effect`:

| Effect | On the screen |
| --- | --- |
| `FadeOut` | darkens from the game's colors to black over the frames, then stays black, scene changes included, until the next effect |
| `FadeIn` | starts black and returns to the game's colors over the frames |
| `Flash` | shows white for the frames, then the game's colors |
| `None` | ends the effect playing and shows the game's colors |

A new `Screen.Play` replaces the effect playing. `Screen.IsPlaying()` is true
until the effect's last frame, and false after `Effect.None`. The effect
changes only the colors the screen shows, never those of the game's art, so
after `FadeIn` and `Flash` the game shows its own colors again. A scene
activated while the screen is faded out stays black until a `FadeIn`:

```csharp
void Update()
{
    if (Screen.IsPlaying()) { return; }
    if (leaving) { Screen.Play(Effect.FadeOut, 16); leaving = false; entering = true; return; }
    if (entering) { Scene.Activate(NextRoom); Screen.Play(Effect.FadeIn, 16); entering = false; }
}
```

`Screen.Play` works in Update, inside an if or a loop, and in a helper, in a
game run by `Game.Run`, whose loop steps the effect once a frame (frames spent loading a scene do
not count, so an effect started with `Scene.Activate` plays whole on the new
scene); a program
with its own frame loop fails the build naming `Screen.Play`. `Effect.Blink`
and `Effect.Glow` are sprite effects: written in `Screen.Play` they fail the
build (the message points to drawing one sprite with that effect), and an
effect computed at run time that is one of them acts as `Effect.None`.

### Sprite effects

`Sprite.Draw`, `Sprite.DrawWorld` and `Sprite.DrawTransformed` take a last
parameter `Effect effect = Effect.None`, usually written by name (`effect:`), which may be computed
at run time:

```csharp
Sprite.Draw(Pilot, sx, sy, frame, effect: star > 0 ? Effect.Glow : hurt > 0 ? Effect.Blink : Effect.None);
```

| Effect | The sprite |
| --- | --- |
| `None` | drawn as usual |
| `Blink` | not drawn on the off frames: 4 frames shown, 4 hidden, on every target |
| `Flash` | shown white on every frame; a `Flash` drawn in a frame makes every glowing sprite white too |
| `Glow` | shown on every frame in its colors lightened by 0, 1, 2 and 1 shades, 4 frames each |
| `Flash`, `Glow` without their colors | drawn as `Blink` when the target has no colors left for them: on the Game Boy and the NES when the program's draws use every sprite palette (both on the Game Boy, all four on the NES), on the Master System and the Game Gear when the sprite palette has too few entries left for the colors of the sprites drawn with them, or the sprite pattern table no room for a copy of their tiles; the build warns at each draw that can ask for one, a draw whose effect has a value that is `Flash` or `Glow` (a constant, or a branch of a `?:` or an arm of a `switch` expression whose branches are all constants), or one not known before the game runs (a stored or computed value, which can hold any member), and says why and what to write instead (`Screen.Play(Effect.Flash, frames)` for the whole screen). `hurt > 0 ? Effect.Blink : Effect.None` asks for neither. A library's draws are judged like the game's |
| `FadeOut`, `FadeIn` | screen effects: written as a constant (`Effect.FadeOut`, or a constant number) they fail the build at the effect, naming `Screen.Play(Effect.FadeOut, frames)`; computed at run time they draw as `None` |

On Mega Drive, `None` and `Blink` use the resident sprite art. The compiler
copies the patterns for `Flash` and `Glow` with their own colors in one
palette. If the colors do not fit in the entries free across all rooms
or the pattern copies do not fit in video memory,
the draw uses `Blink` and the compiler warns.

`Flash` and `Glow` need a color change on one sprite. The Game Boy and the NES give it the
sprite palette no draw uses: a draw that asks for one of them draws in that
palette, whose colors the frame boundary changes, so the other sprites keep
theirs. `Glow` starts from the colors of the lowest base palette the draws
that can glow are placed in, and a glowing sprite of another palette glows in
those colors too. On the NES a sprite whose art needs two palettes shows its
base layer in one and the rest in the next: `Flash` makes every piece white,
while `Glow` lightens the base layer and the other layer keeps its palette and
colors. The free palette is one that no sprite shows in while it keeps its
colors: a program whose sprites use every palette that way leaves none for them
(on the NES, a sprite whose colors need two palettes takes its slot and the
next, a glowing one the next), and its build warns that they blink: leave one
`paletteSlot` unused to show them. The Master System and the Game Gear share one
16-color sprite palette for every sprite, so a draw that asks for one of them
shows a copy of its sprite's tiles in entries of that palette no other sprite
shows, which start with the sprite's colors and which the frame boundary
changes; every other draw, of the same sprite too, keeps its tiles and colors.
A program whose sprites leave too few entries for those colors, or too few
sprite tiles for the copies, gets the warning, which says which. Under
`Screen.Play` the effect's colors fade with the screen, and a screen `Flash`
makes them white.
An effect never changes the colors of other sprites or of the game's art.

Portable2D keeps a one-byte clock for sprite effects. `Video.WaitVBlank()`
increments it once after each completed wait, wrapping after 255, in both
`Game.Run` and a game's own loop. Waiting for hardware alone with
`vblank_wait` does not advance it. The clock also stands still when the
Game Boy camera settles with the LCD held off. A program whose draws use
no effects needs no clock byte or increment.
Sprite tinting starts from the original palette in ROM, including when a
custom loop omits `Video.Init`. On Mega Drive, sprite copies use spare entries
in one palette shared across rooms. The frame wait selects their tint after
applying the screen level.

The fade spreads its levels evenly over the requested duration. Game Boy
and Master System have three steps to black, NES four luminance rows,
Mega Drive seven steps per component and Game Gear fifteen.

Static setup supplies the boot and scene palettes in ROM. Where supported,
`Palette.Set` is a setup declaration and its overrides are already in these
colors. Runtime changes through the low-level `vblank_palette_write` affect
the displayed palette only. The next screen repaint or scene load restores
the planned colors at the current effect level.

When a scene is requested, the old picture keeps its colors until the
transfer starts. The SDK pauses the effect clock during loading and stages
the new palette at the current level before the first transfer. The target
publishes it before showing the new picture. A completed fade out therefore
stays black through the change, including the first frame of the new scene.

### Logical sprites and animation

| Signature | Semantics |
| --- | --- |
| `SpriteAsset Name = Sprite.Asset(path[, maxPaletteSlots])` | Declare a sprite. An Aseprite file, `"hero.aseprite"`, gives its frames, box and animations ([Sprites from Aseprite files](#sprites-from-aseprite-files)); a PNG, `"gem.png"`, is one still picture. `maxPaletteSlots` defaults to 2 and may not exceed the target's palette slots per sprite. Each hardware sprite of a frame, the mirrored copies any draw of the asset shows included, lies at most 255 pixels from the corner of the box on each axis, or -128 to 127 once one lies above or left of it, as a drawing that reaches past its box puts one, or a flipped draw of a box that is not a whole number of hardware sprites wide or tall; a larger frame of an asset the program draws is rejected when the program is built, with the same diagnostic naming the asset on every target. One exception: the Game Boy's 8x16 pieces put the last piece of a box whose height is 8 more than a multiple of 16 above the corner when it is flipped on Y, so such art 136 pixels tall or more drawn flipped on Y is rejected on the Game Boy alone (#1799). |
| `AnimationClip Name = Animation.Clip(Hero, "walk")` | Declare the animation a tag of the sprite's Aseprite file names, with its drawings, durations and way of repeating. `Hero` is a `SpriteAsset` declared at top level. |
| `Sprite.Width(asset)` | Return logical width, a `u8`, at compile time. |
| `Sprite.Draw(asset, x, y, frame[, flipX[, paletteSlot[, effect]]])` | Draw one logical frame at a screen position with horizontal transform and logical palette slot. A 16-bit (`i16`, `u16`, `Pixel`) coordinate, an `i8` variable, field or element, a constant from -32768 to 32767 or an explicit `(i8)` cast is a signed screen position: each hardware piece past a screen edge, or whose top starts at or below the playfield's bottom (`Viewport.Height`, the [HUD](#hud)'s rows), is hidden, never wrapped to the other side; a piece that starts above `Viewport.Height` and straddles the playfield's last line may show its lower lines over the HUD's first lines. A constant outside that range is rejected. Any other byte coordinate, such as a `u8`, an explicit `(u8)` cast or a byte expression stored in a `u8` local, is 0-255, and a piece that its offset carries past 255, or whose top starts at or below `Viewport.Height`, is hidden on every target, on both axes, never shown at the opposite edge. A frame computed at run time past the sprite's last shows nothing on every target; a constant one is rejected. |
| `Sprite.DrawWorld(asset, worldX, worldY, frame[, flipX[, paletteSlot[, effect]]])` | Project a full-word world position against the published camera before drawing, both in the active scene's pixels in any activated scene; offscreen pieces are clipped without coordinate wrap, as `Sprite.Draw` clips a 16-bit screen position. |
| `Sprite.DrawTransformed(asset, x, y, frame, flipX, flipY[, paletteSlot[, effect]])` | Draw with horizontal and vertical transforms. `effect` (default `Effect.None`) is the sprite effect of all three draws ([Sprite effects](#sprite-effects)). |
| `Sprite.Point(asset, "name", frame[, flipX[, flipY]])` | The place of a point of the sprite's Aseprite file in that frame, with those flips ([Points of the art](#points-of-the-art)): a `SpritePoint`, whose `i16` fields `x` and `y` count from the corner `Sprite.Draw` places. The name is a constant string. |
| `Animation.Frame(clip, tick)` | Resolve a clip frame, a [`SpriteFrame`](#the-frame-of-a-sprite), for the supplied tick. A looping clip wraps around its total duration; a one-pass clip shows its held frame from its end on. Constant ticks fold. On Mega Drive, a clip queried at run time uses one 256-byte table indexed by the byte counter. |
| `Animation.Over(over, overTick, under, tick)` | The frame, a `SpriteFrame`, of two animations of a sprite played together, each at its own tick: `over` moves the parts of the character it draws and `under` the rest ([Animations by parts](#animations-by-parts)). |
| `Animation.Pose(clip, index)` | The frame of the drawing at position `index` of the clip, a `SpriteFrame`, counted from 0 ([Drawings picked by a number](#drawings-picked-by-a-number)). A constant position folds, and one past the last is rejected, saying how many the clip has. One computed at run time is read as a byte, as a tick is, and past the last `Sprite.Draw` shows nothing. |
| `Animation.Advance(clip, tick)` | The tick after `tick`, a `u8`, for a counter the game keeps in a byte: `tick + 1`, except at the clip's last tick, where a looping clip starts over at 0 and a one-pass clip stays. A constant tick folds; a runtime one costs a compare and an increment, with no table and no extra storage. |

A draw's position, frame and flip may be any expression, such as `x + 4` or
`facing < 0`; one that is not read in place is stored once in a local before
the call ([Expression arguments](#expression-arguments)). The local's type
decides signedness as it does for any coordinate: `px + 4` with an `i16` `px`
is a signed position, and a sum of `u8` values wraps at 256 as a `u8` local
would.

Typed resource handles are compile-time values and allocate no runtime object,
path string, or identity. The statement forms `Sprite.Asset(name, path, ...)`,
`Music.Asset`, `Sfx.Asset` and `Animation.Clip(name, ...)` are rejected with the
declaration to write.

A sprite's box stays the same in every frame, whatever each one draws, and
transforms mirror around it. The selected backend owns hardware tiles, palettes
and OAM pieces, and hides those a frame leaves unused. A generic path may resolve
a target variant beside it, such as `.gb.png`, `.nes.png`, `.sms.aseprite` or `.md.aseprite`.

Every target reads a sprite's file alike. A pixel shows when its alpha is 128 or
more and is transparent otherwise, and a color looks the same in every frame.

An empty part of a frame takes no hardware sprite: the build looks at the pixels,
whether the art is a PNG or an Aseprite file. A draw whose frame is chosen at run
time reserves those of the frame that needs most, which is what the target's
budgets count. On the NES those draws have code for each frame when the frames
fill different parts, so drawing a sprite of many frames from one place keeps the
program small. Mega Drive instead covers the whole canvas with rectangles of up to
32x32, the same ones in every frame.

A drawing that only moves down or up between frames, such as an idle bob or a
flame that jumps a pixel, stores its tiles once (#348): each frame is cut into
hardware sprites from the row that needs the fewest tiles, never with more
hardware sprites than cut from its first row, in the frame or on a line. It shows
in the build report, whose `sprites` section gives each asset's tiles. A drawing
that moves sideways is stored again, unless it moves by whole tiles: a piece that
starts left of the screen is hidden whole on the NES and the Master System, so
cutting it elsewhere would change what shows there. Mega Drive stores every frame.

#### The frame of a sprite

A frame has a type of its own, `SpriteFrame`. `Animation.Frame`, `Animation.Over`
and `Animation.Pose` return one, and `Sprite.Draw`, `Sprite.DrawWorld`,
`Sprite.DrawTransformed` and `Sprite.Point` take one. A game keeps it in a
variable, a field, an array or a parameter, chooses between two and draws it
later:

```csharp
SpriteFrame frame = Animation.Frame(HeroWalk, tick);
if (hurt > 0) { frame = 2; }
Sprite.Draw(Hero, x, y, frame, facingLeft);
```

A number names a frame of the file, counted from 0, with no cast: `frame = 2`,
`Sprite.Draw(Hero, x, y, 0)`, `frame = hurt ? 2 : Animation.Frame(HeroWalk, tick)`
or a `u8` the game counts itself. The number must fit the type as in any other
assignment: 300, or an `i16` that no check bounds, is an error at that place, in
a draw too.

A frame is no number, so `frame + 1`, `frame < 4` and `u8 n = frame;` are errors:
which frame comes next is the animation's to say, and what the build numbers a
frame of `Animation.Over` is its own. Compare two frames with `==`, and count in
a `u8` what the game counts: `Sprite.Draw(Coin, x, y, first + step)`. Where the
number itself is wanted, a cast says so: `(u8)frame`.

A frame takes one byte. The type is an `[opaque]` enum of the language
(see "Structs, enums, and memory layout" in the language reference), which costs nothing over that byte.

#### Sprites from Aseprite files

One Aseprite file holds a character: its drawings, how long each one shows, its
box and its animations, which the game asks for by name:

```csharp
SpriteAsset Hero = Sprite.Asset("hero.aseprite");
AnimationClip HeroWalk = Animation.Clip(Hero, "walk");

Sprite.Draw(Hero, x, y, Animation.Frame(HeroWalk, tick));
tick = Animation.Advance(HeroWalk, tick);
```

- **Frames.** The visible layers, flattened as Aseprite shows them. RGB,
  grayscale and indexed files, groups, linked cels, the order of cels and the
  background layer are read; hidden and reference layers are left out.
- **Box.** The canvas is the sprite's logical box and its corner the origin. A
  slice named `box` marks a smaller one, for a character whose drawings reach
  past its body: `Sprite.Draw` places the slice's corner at `x`, `y`, and
  `Sprite.Width` is the slice's width.
- **Animations.** Each tag is one, named as in the file, letter case included.
  Its direction counts, forward, reverse or ping-pong, and so does its repeat
  count: none goes on without end, one plays it once and holds its last
  drawing, and two in a ping-pong tag, which Aseprite counts one for each
  direction, go there and back once and hold the first.
- **Durations.** Milliseconds become ticks of 60 Hz: each drawing starts at the
  tick nearest to its time in the animation, so rounding does not add up and an
  animation of 400 ms lasts 24 ticks whichever drawings share them. A clip
  lasts 255 ticks at most, about 4.2 seconds, and a drawing one tick at least.
- **Points.** A top-level group named `points` marks places of the drawing, such
  as a hand, and is never drawn ([Points of the art](#points-of-the-art)).
- **Parts.** Each top-level layer or group is a part of the character, which an
  animation may move on its own ([Animations by parts](#animations-by-parts)).
- **A file for one console.** `hero.nes.aseprite` beside `hero.aseprite`
  replaces it on the NES, as with any image. It may have other colors, sizes
  and numbers of drawings. The game stays the same, so every build checks that
  the character's files have the same tags, that each tag repeats alike and
  that it lasts the same milliseconds in all of them. A tag the game takes
  poses of also needs the same number of drawings in all of them.

What the build cannot show is an error in the file that says what to change in
Aseprite: a visible layer with a blend mode other than Normal or an opacity
below 255, a cel with an opacity below 255, a visible tilemap layer, two tags of
one name, a tag with any other repeat count, or a `box` slice that changes
between frames or leaves the canvas. A pixel that is itself translucent shows
from half opaque on, as in a PNG. A tag the file does not have is an error at
the declaration, which lists the ones it has. The `named-animations` sample
plays one character on the five targets, with a file of its own for Mega Drive.

`retrosharp-art`, a tool of its own, checks such a file, lists what it holds and
draws it without building a game.

#### Points of the art

A game places things on a character: a sword in its hand, a hat on its head, the
flash of a shot. The art says where, frame by frame, and the game asks for it by
name:

```csharp
SpritePoint hand = Sprite.Point(Hero, "hand", frame, facingLeft);
Sprite.Draw(Sword, x + hand.x, y + hand.y, 0, facingLeft);
```

Give it the frame and the flips of the draw, whichever animation they come from.
When the pixel moves in the art, the sword moves and the game stays the same.

In Aseprite, a top-level group named `points` holds a layer for each point, and
that layer has **one visible pixel in each frame**: the point. The build never
draws the group, whether it is visible or not. A point inside another group is
named by its path there, such as `feet/left`. A place may lie outside the box.

**What is held has a place of its own to be held by.** A flip turns a drawing
around its box, so there are two ways to keep it in the hand on both sides:

- Its `box` slice is the single pixel it is held by, as in the call above. A
  sprite wider than its box appears and disappears by its box in
  `Sprite.DrawWorld`: near a side of the screen, use `Sprite.Draw`.
- It has a point too, and the game subtracts it. This also places a part of a
  character over another, such as a head that nods by its own animation:

```csharp
SpritePoint at = Sprite.Point(Body, "neck", bodyFrame, facingLeft);
SpritePoint neck = Sprite.Point(Head, "neck", headFrame, facingLeft);
Sprite.Draw(Head, x + at.x - neck.x, y + at.y - neck.y, headFrame, facingLeft);
```

Which of two overlapping sprites is in front depends on the console
([Sprites on a full line](#sprites-on-a-full-line)).

**The build checks the points the game reads.** A name the file does not have is
an error at the call, which lists the ones it has. A point the game reads needs
its pixel in every frame of every file of the character, since the frame may be
any when the game runs: a frame without it, or with two pixels, is an error that
names the file and the frame. A constant frame past the last is an error too; one
computed at run time gives a place that means nothing, for a frame whose draw
shows nothing. Points the game does not read are not checked and take nothing.

**Cost.** A coordinate that changes between frames is a table with a byte for
each frame, or two when it reaches above or left of the box, and one that never
changes is a constant. Reading a point is a lookup for each table and, with a flip
chosen at run time, a subtraction. The sprite is one declared at top level. One
chosen at run time may be any that has a point of that name: the call compares
it with each, and gives 0, 0 for a sprite that has none.

`retrosharp-art`, a tool of its own, lists the points of a file with their place
in each frame, marks them over the drawing and reports the frames that lack one.
The `held-item` sample carries a lamp through a walk on the five targets.

#### Animations by parts

A character blinks while it walks, or strikes with one arm while its legs go on.
Each part has its own animation and its own time, and the game asks for the
frame of the two together:

```csharp
AnimationClip HeroWalk = Animation.Clip(Hero, "walk");
AnimationClip HeroBlink = Animation.Clip(Hero, "blink");

Sprite.Draw(Hero, x, y, Animation.Over(HeroBlink, blinkTick, HeroWalk, tick), facingLeft);
```

The first animation moves the parts it draws and the second keeps the rest. Each
follows its own tick, length and repeat, and the character is still one sprite:
one draw, one flip, one effect.

In Aseprite:

- **A part is a top-level layer or group**, such as `body`, `head` and `shield`,
  named alike in every frame.
- **A tag moves the parts it draws.** In the frames of `blink`, draw the head and
  leave the other layers empty. A part drawn in some frames of a tag and not in
  others is hidden in the others. The files of one character must draw the same
  parts in a tag that plays over another.
- **A point with the name of the part places it.** The layer `points/head` marks
  the same spot of the head in every frame, such as the neck
  ([Points of the art](#points-of-the-art)). When the walk lowers the head a
  pixel, the blink goes down with it. A part without a point stays where its tag
  draws it, which is enough for one that the other animation does not move.
- **The order of the parts is the one of the animation below**, frame by frame:
  a shield that passes behind the body stays behind. A part that it does not
  draw comes in where the frame on top has it.

Mind the direction: a blink drawn from the front goes over the walk from the
front, and the one from the side over the walk from the side. A tag that draws
every part leaves nothing of the animation below, and the build warns about it.

`Sprite.Point` takes the frame of `Animation.Over` as any other. It gives the
points of the animation below, and those of a part that the one on top moves,
such as `points/arm/hand`, go with that part.

**Cost.** The build draws every combination of the two animations: a blink of 2
drawings over a walk of 4 makes 8 frames more, which take tiles as any frame does
where they differ, and a sprite has 256 frames at most, combinations included.
Prefer a few short animations over others: when they do not fit, the error says
how many frames each pair takes. At run time a call costs the two animations, a
lookup and an addition. Name both clips in the call: one chosen while the game
runs may be any animation of the sprite, so the build draws them all. It must
name a tag of the same sprite as the other: with one of another sprite, the call
gives frame 0. A game that
does not call `Animation.Over` pays nothing for its parts.

What cannot be combined is an error at the call that says what to change: a part
with another between its layers, a part that the canvas would cut where the other
animation has it, or a point without its pixel in some frame. `retrosharp-art
info --only tags` lists the parts of each tag, and `check` hints at these errors
and at a part that needs a point.

The `character-parts` sample walks in four directions and blinks at its own pace
on the five targets.

#### Drawings picked by a number

A tag can hold drawings that a number picks instead of the time, such as a
battery's level or the direction a turret points:

```csharp
SpriteAsset Battery = Sprite.Asset("battery.aseprite");
AnimationClip BatteryLevel = Animation.Clip(Battery, "level");

Sprite.Draw(Battery, 12, 18, Animation.Pose(BatteryLevel, health));
```

`Animation.Pose` counts the tag's drawings from 0, in the order the tag plays
them: a reverse tag starts at its last frame, and the way back of a ping-pong
one is not counted. Their durations do not matter, but the limits of a clip
still hold.

The number means the same on every console, so every file of the character must
have as many drawings in that tag. When they differ, the build of any target
reports it at the call with each file's count. A tag the game only animates may
differ.

A number computed at run time is compared with the positions one by one, as
`Animation.Frame` does with its ticks, and Mega Drive reads a 256-byte table for
each clip. It needs a sprite of 255 frames at most, those of
`Animation.Over` included.

#### Hardware pieces

Mega Drive draws screen sprites in rectangles up to
32×32. Its 256×224 viewport clips all four edges. The first wait can span
several blanks while loading patterns. The sprite table appears with the
palette once the whole upload has finished.

### Sprite residency and scene draw guards

In a multi-scene program, the compiler classifies every drawn `SpriteAsset` as
either `resident` (always loaded) or `scene` (scoped to a strict subset of
declared scenes) from two SDK-owned facts alone:

1. **Tiled spawn pools (`pool.SpawnLayer` / `pool.SpawnWindow`)**: every actor
   type that Tiled spawns into a pool is scoped to the scenes whose layers
   spawn that type. A union case that no Tiled layer spawns, or any pool never
   filled by `SpawnLayer` or `SpawnWindow`, stays `resident`.
2. **`Scene.IsActive(S)` dominance**: draws dominated by `Scene.IsActive(S)`
   (through `if`/`else`, `!`, `&&`, `||`, early `return`, or pure boolean
   helpers) are scoped to the scenes in which the draw can run.

Everything else — draws outside scene-scoped actors, HUD art, code-spawned
pools, assets used in every declared scene, and draws guarded only by user
variables such as `if (room == 1)` — stays `resident`. At `Scene.Activate`,
each target loads the active scene's `scene`-resident sprite tile set and
per-scene sprite palette alongside the scene's background tiles and palettes
(Game Boy display-off VRAM copy to `$8000` and per-scene `OBP0`/`OBP1`, NES
MMC3 `R1` 2 KiB bank switch and 32-byte PPU palette upload, Master System and
Game Gear display-off VRAM copy to `$2000` from per-scene ROM blobs and CRAM
16–31), so scene-scoped assets overlap in the sprite pattern window and sprite
palette instead of counting against a single whole-program budget. An asset
whose draws are scoped to a subset of scenes draws only while one of those
scenes is active: when a draw is not already statically dominated by
`Scene.IsActive`, the backend checks the active scene at run time and skips the
draw otherwise, so an actor left active across a scene switch draws nothing
instead of corrupting sprites with another scene's tiles. Resident draws and
`Scene.IsActive`-dominated draws pay no guard overhead.

`--build-report-out` includes a `sprites` section on every target but Mega
Drive, which keeps every drawn sprite in video memory, with `windowTiles`, `residentTiles`, `pagedBufferTiles` (the largest paged slot on
banked-CHR targets such as NES; the sum of both double-buffer slots across all
paged instances on VBlank-paged targets such as Game Boy, Master System, and
Game Gear), `totalTiles`, per-asset
`assets` (`name`, `residency` — `"resident"`, `"scene"`, or `"paged"` —
`tiles`, `scenes` for scene-scoped assets, and
`keptResidentBy` draw sites for resident assets), and per-scene `scenes`
(`scene`, `residentTiles`, `sceneTiles`, `pagedBufferTiles`, `roomLeft`,
`paletteEntries`, `paletteCapacity`, and `sceneAssets`). When a large
actor asset is automatically promoted to VBlank double-buffered paging
(single-owner assets on Game Boy, or single-owner and bounded multi-instance
assets on Master System and Game Gear), each instance is hidden on its very
first draw until its initial frame finishes loading; after that it keeps
showing its previous coherent frame while a new frame streams across VBlanks
(with zero tearing) and swaps immediately with zero VRAM writes when
ping-ponging back to the frame still in the other buffer, while static resident
and scene sprites incur zero VBlank tile uploads. When sprite tiles
overflow a target's pattern window, the diagnostic names the largest resident
assets, the draw site keeping each resident, and (in multi-scene programs)
hints `if (Scene.IsActive(...))` or `pool.SpawnLayer(...)`.

Sprite draws are immediate-mode per publication: each sprite publication shows
the latest pose of every draw call executed since the previous publication. A
`Sprite.Draw` call that has not run since then, such as a blink frame, a branch
not taken, or a despawned actor, is hidden; it never republishes a pose that
was already published. Draw every sprite that should stay visible on every
tick. A target may skip publication at a frame boundary whose VBlank is already
spent; its draws then join the next publication. The arms of an if/else share
their hardware sprites, since a frame runs one of them; a loop that goes round
before its frame wait can run both arms in one frame. On NES and Mega Drive
the later draw replaces the earlier one when both use the same unbanded slot.
A counted group in its own bands stays separate. On Game Boy, Master System
and Game Gear the later draw replaces the earlier one only where the arm
written first draws as many pieces or more, both arms showing otherwise.

Each draw in the source keeps hardware sprites of its own, as many as the
widest frame it may show takes, only the named frame's when the frame is a
constant, and every call of a helper that draws, `inline` or not, gets its own
copy of the helper's draws on every target, so a helper called once per enemy
shows every enemy. The build stops, with the same message on every target, on
a constant frame past the sprite's last and on draws that keep more hardware
sprites than the target has (40 on the Game Boy, 64 on the NES, Master
System, Game Gear and Mega Drive).

A draw inside a `for` loop that runs a constant number of times, such as
`for (u8 i in 0..3)`, keeps one band of hardware sprites per pass, so every
pass shows. The loop must step by one and its body must not write
the loop variable. Since each pass runs one arm of an `if`/`else` inside the loop, mutually
exclusive arms share bands sized to the largest arm regardless of arm order,
and smaller arms hide their spare pieces. When two passes of
a loop draw into the same frame without separate bands, changing arms
replaces a whole sprite even if the new one is smaller. This includes a
draw after a wait in one pass and a draw before the wait in the next. Mutually exclusive `if`/`else` arms
outside a loop never run in the same frame, so their draws share hardware
sprites across different pass counts, band sizes and unbanded draws on every
target. Each pass writes its pieces straight
into its band, so a draw in a loop is limited only by the target's sprites.
A loop that waits for a frame on every pass draws each pass in a frame of its
own, so its draws keep the single reservation of their sites, and a counted
loop inside it bands its own draws:
`for (u8 t in 0..60) { for (u8 i in 0..3) { ... } Video.WaitVBlank(); }`
shows every `i` on every frame. A wait on only some paths of a pass, such as
one a helper skips with an early `return`, does not count. A loop of one pass
adds no level, and a draw in a loop that never runs is never drawn. Any other
`for` loop must give its draws a band per pass, or only their last pass would
show, so the build stops on a draw inside two loops that run in the same frame
(the nesting can come through a called function: a loop inside an actor's
`Draw` that `pool.Draw` calls, or `pool.Draw` called from a loop), and on a
draw in a loop that cannot band it, such as one with a run-time bound or a
step other than one. Write the inner loop's draws as separate draws, draw them as one larger
sprite asset, wait for a frame on each pass of the outer loop, or draw from one
loop over every pass, such as `for (u8 p in 0..rows * columns)` with the row
and column computed from `p`, with a constant bound and an `if` inside to skip
passes. A loop with a run-time bound that draws and then always breaks, so
that it draws once, is rejected too; a constant bound with an `if` inside fixes
it. The message names the sprite, not the line of the draw.
The bands follow each other in pass order in the sprite table, so on a line
holding more sprites than the target draws the last passes drop;
`ActorSlots.Draw` rotates which slot takes the first band to share that
loss (see "Sprites on a full line"), while other loops keep their order. When
a pass draws through a method of an array element whose index is not the loop
variable, as `things[k].Draw()`, what the band shows belongs to that element:
the position follows the pass, and a target with multi-instance VBlank paged
sprite slots (Master System and Game Gear, #4587) keeps each paged actor's
double buffer with the element, so it follows it as `ActorSlots.Draw` rotates
bands. Each pass claims a paged slot at run time: the element's own when in
range and unclaimed in that frame, or else the first unclaimed slot, so passes
that name the same element, or an index past the loop's passes, never share a
double buffer.

### Game-owned actors (`ActorSlots`)

`ActorSlots<T, const N> where T : IActor` keeps `N` slots of a game's own
actor type, or of a closed union of several, inline as `T slots[N]`.
`IActor` asks the type for `IsActive()`, `X()`, `Y()` and
`Draw(screenX, screenY)`; the state, its layout and the behavior stay the
game's. Beside the slots, the pool keeps only its `start` byte (see "RAM per
slot and how many slots fit"); it adds no handle or dispatch.

| Member | Semantics |
| --- | --- |
| `pool.slots[i]` | The game's actor in slot `i`; the game steps active slots itself, with the context they need. |
| `pool.FreeSlot()` | The first slot whose actor is not active, or -1. |
| `pool.InWindow(slot, Camera.X(), margin)` | Whether the actor in `slot` lies in the camera window widened by `margin` pixels on each side: its `X()` from `cameraX - margin` to `cameraX + Viewport.Width + margin`, both included, whatever the slot holds. |
| `pool.NextSlot(slot)` | The slot after `slot`, wrapping to 0 after the last: one mask when `N` is a power of two. For a game that walks the pool from a starting slot. |
| `pool.Retire(slot)` | Frees `slot`: it takes the zero value of the pool's type, which must not be active. The pool calls none of the game's methods. |
| `pool.Draw(Camera.X(), Camera.Y())` | Calls `Draw` on every active slot at its position less the camera's; each pass keeps its own band of sprites, the passes start one slot later on each call (see "Sprites on a full line"), and a slot it skips is hidden. |

The game passes the camera because camera queries belong to its own code.
(`Start`, `SpawnPage`, `SpawnOffset`, `SpawnY` and `SpawnRow` of the spawn layer belong to the
generated spawn lifecycle; a game does not call them.)
A game keeps its enemies, lasers, explosions and shots this way.

#### Sprites on a full line

A line of the picture shows at most 10 sprites on Game Boy and 8 on NES,
Master System and Game Gear. Mega Drive allows 16 sprites or 256 sprite
pixels, whichever limit comes first. The hardware takes the first sprites in table
order whose rows cover the line, wherever they lie in X, and drops the rest.
`pool.Draw` therefore rotates its slots through its bands, always: pass `p`
draws slot `(start + p) mod N` into band `p`, and `start` steps one slot per
call. When a line is full, a different actor drops on each frame, so over `N`
frames every actor shows (the usual flicker of these consoles) instead of the
same one vanishing. Draws outside the pool, such as a player drawn on its own,
keep their place in the table and never flicker; draw them before the pool so
that they come first: on Game Boy, Master System and Game Gear the table
holds the draws in the order they run in each frame, and on NES and Mega Drive in the order
of their call sites in the program. Other loops keep their pass order. Because rotation only
shares a line across multiple instances, a single draw whose busiest scanline
exceeds that limit on its own fails the build, naming the actor (when it runs
inside an `ActorSlots` actor's `Draw`), the sprite and the target's limit.

| Target | Which sprites a full line keeps | Which overlapping sprite is in front |
| --- | --- | --- |
| Game Boy | The first 10 in OAM order; a sprite at X 0 or past the right edge counts too. | The smaller X, then the first in OAM order: actors of the pool swap only when their X is equal. |
| NES | The first 8 in OAM order. | The first in OAM order: overlapping actors of the pool swap on every frame. |
| Master System | The first 8 in SAT order. | The first in SAT order, as on NES. |
| Game Gear | As the Master System; sprites outside the LCD window count too. | As the Master System. |
| Mega Drive | The first 16 sprites or 256 sprite pixels in SAT order, whichever comes first. | The first in SAT order. |

The rotation costs 2 bytes of RAM per pool, its `start` field and the `slot`
local of its `Draw`, a temporary of each call of `pool.Draw` (see "RAM per slot
and how many slots fit"). Its CPU cost grows with the pool's size: a fixed part
per call and a step per pass, which for a pool of a power-of-two size, wrapped
with a mask, is about 80 T-cycles per call and 48 per pass on Game Boy, 18 and
12 CPU cycles on NES, and 66 and 40 T-states on Master System and Game Gear
(176, 42 and 146 for a two-slot pool, as measured). Any other size wraps with a
compare and a branch, a few cycles more per pass. A game that draws no pool pays
nothing. For a multi-instance paged sprite asset on Master System and Game Gear
(#4587), each actor's double-buffered VRAM slot stays bound to its pool index
via `paged_sprite_claim_slot`, so rotating bands never forces VRAM re-uploads;
static resident and per-scene pool assets pay zero paging overhead.

The pool steps nothing itself: the game decides what an actor does outside the
window. A platformer can step its enemies only inside a window 32 px wider than the
screen on each side, keep the walkers that leave it where they are, and retire
a thrown one once it leaves; in outline:

```c
for (i8 slot in 0..countof(enemies.slots))
{
    if (enemies.InWindow((u8)slot, cameraX, Enemy.SimulationMargin)) { enemies.slots[slot].Update(cameraX); }
    else if (enemies.slots[slot].IsFlying()) { enemies.Retire((u8)slot); }
}
```

`InWindow` is one unsigned compare of the actor's distance from the window's
left edge, so it holds near the ends of the `i16` range while the actor is
within 32,767 px of the camera and the margin is 0 or more. `Retire` stores
zero in every field of a single type, through nested structs, union
fields and library structs such as a `RetroSharp.Kinematics` piece; a union
slot takes the union's zero value. The pool is a field, local or parameter declared
as `ActorSlots<T, N>` with a struct or union of the game's own source, named by
itself or by a field path such as `game.enemies`, and the call takes one
argument. The SDK finds these calls by the pool's name, so every pool of one
name must have the same type, and a field, local or parameter of another type
whose own `Retire` takes one argument must not share it; either is reported. A
`Retire` with another number of arguments, or on a name that declares no pool,
such as an actor's own `pool.slots[i].Retire()`, stays the game's. A slot of a
pool filled from Tiled that the game retires frees its spawn without defeating
it, as one the game made inactive does (below).

`Draw` draws every active slot, however far from the screen: a piece off the
screen is hidden on every target, so the actor's own `Draw` needs no screen
test, as long as it draws from its 16-bit position; one that draws from a byte,
such as a `(u8)` cast of its position, cuts a far position back onto the
screen. An earlier skip of actors more than 48 px outside the screen cost more
than the draws it saved on every target (#1685), and was removed (#1718).

#### Spawning from Tiled

A pool can be filled from a Tiled object layer. The SDK
owns each spawn's lifecycle; the game only says when an actor was defeated.

| Call | Semantics |
| --- | --- |
| `pool.SpawnLayer(scene, "layer", cameraX, cameraY)` | Run the layer's lifecycle for the camera window, `Viewport.Width` pixels wide from `cameraX` and `Viewport.Height` tall from `cameraY`. Call it once per frame with `Camera.X()` and `Camera.Y()`. |
| `pool.SpawnWindow(scene, "layer", cameraX, cameraY, left, width)` | The same, for a window `width` pixels wide from `cameraX + left`. |
| `pool.Defeat(slot)` | The actor in `slot` was defeated: its spawn does not come in again until its scene is activated again, nor then when Tiled marks it `remembered` (see [Remembered spawns](#remembered-spawns)). |

`pool` is an `ActorSlots<T, N>` field, local or static field, named by itself
or by a field path such as `game.enemies`, or a `ref` parameter that the calls
of its function pass one of those. The SDK keeps one lifecycle per pool type,
`T` and `N`, so the calls of one type fill one pool: a second pool of the type,
an element of an array of pools, or a pool passed by value stops the build at
the call. `scene` is a `SceneAsset` the game declares and `"layer"` a string
literal: the SDK reads them when it compiles. A pool filled from Tiled
holds only Tiled spawns: the game steps,
defeats and deactivates them, but does not fill its slots itself, since a slot
it fills could still belong to a spawn whose actor it just made inactive. An
actor type spawned by Tiled into such a pool draws only while one of the scenes
whose layers spawn its type is active; a union case that no Tiled layer spawns
stays resident and draws normally when placed by code.

The SDK reads the layer when it compiles, from the game's own types:

- Each object's `kind` (its `kind` property, otherwise its type, class or
  name) names a case of the pool's union, or the pool's single type. A kind
  that is neither stops the build.
- The object's bool property `remembered` marks a spawn that stays defeated
  when its scene is activated again (see [Remembered spawns](#remembered-spawns));
  it sets no field.
- The object's other properties set the case fields of the same name. Integer
  and `bool` fields can be set, through type aliases too; a property that names
  no field, or a value the field cannot hold, stops the build with the map,
  layer and object id. Fields the object leaves out keep the type's zero value.
- The case's `Spawn(i16 x, i16 y)` runs last, with the object's world position,
  so it can set defaults of its own. It is the `Spawn` a call through the case
  runs: written in the case, or a body the case takes from an interface it
  conforms to. A case with neither stops the build. The authored values become constants when
  every spawn of a case agrees, or ROM tables otherwise.
- A union slot takes the case built in a local. A slot of a single type is
  cleared and written in place, field by field, through nested structs, union fields and library structs such as a `RetroSharp.Kinematics`
  piece.

```c
struct Walker : IActor
{
    i16 x; i16 y; i8 speed; bool live;
    pure bool IsActive() => live;
    pure i16 X() => x;
    pure i16 Y() => y;
    void Spawn(i16 spawnX, i16 spawnY) { x = spawnX; y = spawnY; live = true; }
    void Stomp() { live = false; }
    void Draw(i16 screenX, i16 screenY) { Sprite.Draw(Marker, screenX, screenY, 0); }
}

union Enemy(Walker, Bat) : IActor;

struct Level : IGame
{
    ActorSlots<Enemy, 4> enemies;

    void Update()
    {
        enemies.SpawnLayer(Stage, "enemies", Camera.X(), Camera.Y());
        // ... step the active slots; when one is stomped:
        enemies.Defeat(slot);
        enemies.slots[slot].Stomp();
    }
}
```

A spawn comes in, into a free slot, when the window reaches it: its X lies in
the window's columns and its Y in the window's rows. While the window shows its
spawn, its actor keeps its slot wherever it walks or is knocked, so it walks
back instead of vanishing; one the game defeated with `pool.Defeat` and keeps
active, such as a squashed enemy, is not kept so. An actor whose `X()` lies
more than the layer's margin outside the window's columns, or its `Y()` more
than that outside its rows, leaves its slot at the next call of `SpawnLayer` or
`SpawnWindow` if it still lies there and the window did not show its spawn, and
the SDK empties the slot, so the zero value of the game's type must not be
active. An actor that leaves the scene, such as one that falls out of
it, keeps its slot while its spawn is in view: retire it with `pool.Retire`. A
layer's margin is, on each axis, the width or the height of its largest Tiled
object, and at least 16 px: give a spawn's object the size of its actor's art,
drawn from `X()` and `Y()` at its top left corner, so that the actor leaves only
once none of it shows. In a scene no taller than the playfield
(`Viewport.Height`) every row lies in the window, so only X decides there, and
the build leaves the tests of Y out. A spawn whose actor left comes in again
when the window next reaches it. One that the game made inactive or retired
with `pool.Retire` without `pool.Defeat` comes in again once the window has
left it, on either axis, and come back to it; it does not come in while its
origin stays in view. A spawn the scrolling window reaches comes in at the
window's edge, so an actor that starts moving away from the window soon leaves
it; to keep it, give it the direction toward `Camera.X() + Viewport.Width / 2`
in the game's update, since `Spawn` cannot read the camera. A defeated spawn
does not come in again, also after the game made its actor
inactive, until its scene is activated again. When the window reaches more armed spawns than the pool has free
slots, the rest come in as slots free while they are still in the window.

A call runs only while its scene is active and no scene activation is pending.
A call for another scene does nothing and costs its arguments and the test of
its scene, so a game with several scenes calls each scene's layers without
guarding them with `Scene.IsActive`: Emberwick's sixteen calls over nine scenes cost
what the one its guards let through cost, within 0.2 % of its mean step on
every target (#4600).

Cost: the SDK keeps `N + S + 2 * R + 2` bytes for the pool type for `N` slots,
`S` spawns and `R` ranges, one for each layer and two for a layer the scan
reads by bands (below): one byte per slot and one per spawn. A pool takes at
most 254 spawns. Each spawn call adds its own locals, about 40 bytes, plus for
a union pool one value of each case to place it. A slot is emptied in place,
each of its bytes stored zero, so emptying one takes no RAM of the union's
size (#1463). Each call is inlined with temporaries of its own, so a second
layer pays them again: the temporaries of a sample whose two
calls fill a union of three cases take about 115 bytes of `user-locals`, while
the pools and spawn state live in `user-storage` on every target. Each
frame scans from the first spawn of the window's 256 px page up to the first
one past its right edge, so its cost follows the spawns near the camera, not
the length of the level. On a screen 144 rows tall (Game Boy, Game Gear), the
SDK orders the spawns of a layer that lie in more than one band of 256 rows
(Y / 256) by band and then by X, and the scan reads only the bands the window's
rows reach (one or two); on the taller screens of the Master System and the
NES, whose window reaches two bands at most of its positions, it orders them
by X and reads them in one pass. Over the walk of
that sample's scenario (the camera right to 200 and back), its two
spawn calls and its pool's draw, for two slots and three spawns over two
layers, take about 9,000 T-cycles a frame on Game Boy, about 3,000 CPU cycles
on NES and about 8,400 T-states on Master System. The whole frame's mean work
of the sample is about 17,200 T-cycles on Game Boy, 5,700 cycles on NES and
12,000 T-states on Master System, under a third of a frame on every target.
In a scene taller than the playfield the window's rows add, each frame, about
240 T-cycles on Game Boy, 95 cycles on NES and 215 T-states on Master System for
each actor the layer's slots hold. A spawn in the window's columns but above or
below its rows costs the scan about 1,280 T-cycles, 310 cycles and 1,070
T-states a frame, about what a spawn in the window costs it, and nothing on Game
Boy and Game Gear when it lies in a band the scan does not read. A scene no
taller than the playfield compiles to the code it had before the rows were
read, and pays none of it.
On Game Boy the call takes 4,300 to 5,500 T-cycles for the four slots and eight
spawns of a sample's two-case union pool. Most of it is the access to slots by
a runtime index and the union's tag dispatch on each `IsActive()` and `X()`
(#1374, CPU per actor).

Activating a scene returns every pool filled from Tiled to the map (#1404):
its slots are emptied, as the release empties one, and every spawn is armed
again, defeated and waiting ones too, but the defeated ones Tiled marks
`remembered`. While an activation is pending, spawn
calls do nothing. With two or more scenes, each spawn call runs only while the
scene it names is active, so a pool can be filled from the layers of several
scenes. `Game.Run` resets the pools when the activation completes, before the
scene's first picture (in a game that follows a target, before the camera
settles; otherwise first on the first frame drawn after it), so no frame draws
the old actors, and a game that implements `ISceneLoaded` is told after the
reset, in its `OnSceneLoaded`. Game.Run reaches each pool through the fields
of the game it runs, also through structs those fields hold
(`game.level.enemies`), but not through a union case, also when the game itself is a union; a pool it cannot
reach, such as a local, is reported. A
game that runs its own loop, activates a scene (`Scene.BeginActivate` or
`Scene.Activate`) and fills a pool from Tiled is reported at the activation's
line: run the game with `Game.Run(ref game)`, hold the pools in fields of the
game and request the scene with `Scene.Activate` (#2704). A game's own loop
therefore fills pools from Tiled only from a single scene that it never
activates.

#### Remembered spawns

A turret the hero destroyed, a boss beaten: a game marks the Tiled objects
whose spawns stay defeated when their scene is activated again (#3707), with the
bool property `remembered`, true, the word tiles use for the cells a scene
keeps (see [Remembered cells](#remembered-cells)). Once the game calls
`pool.Defeat(slot)` on such a spawn's actor, the spawn does not come in again,
however often the hero comes back to its scene; an unmarked spawn comes back
with its scene, as the bats of a room do when the hero enters it again.

```json
{ "id": 200, "type": "Turret", "x": 224, "y": 32, "properties": [
  { "name": "dir", "type": "int", "value": 0 },
  { "name": "remembered", "type": "bool", "value": true } ] }
```

The game writes nothing else: the mark is the SDK's, not a field of the case,
and a value that is not a bool stops the build at the spawn call (`Tiled map
'hall.tmj' layer 'foes' object 200 has a 'remembered' property that is not a
bool; ...`). The scenes' memory keeps one bit for each marked spawn, beside the
remembered cells' bytes, so `Scene.Forget()` brings every marked spawn back on
its scene's next activation, as a new game starts, and `Save.Store` holds them
with the cells (see [Saved progress](#saved-progress)). Only `Game.Run` arms the spawns again
when a scene activates, so a mark counts only in a game `Game.Run` runs; the
pools of any other program keep their defeated spawns as they are. A program
marks at most 64 spawns, 8 bytes of the RAM its globals share; the 65th stops the
build (`Portable2D actor spawns: the scenes' maps mark 65 spawns 'remembered',
and a program remembers at most 64, ...`). Each pool type with marks adds a
ROM table of its marked spawns, a byte each when it has two or more, which
`pool.Defeat` searches to set the spawn's bit and `Game.Run`'s reset searches
to keep the spawn defeated: a few bytes of code and a loop over the pool type's
marks at each defeat and activation.


Cost, only in a source that activates scenes. Each spawn call first checks
`Scene.IsActivating()`, 56 T-cycles a frame on Game Boy; with two or more
scenes it also checks `Scene.IsActive`, about 144 T-cycles for both. Game.Run's
reset, one site beside a byte that marks loading, carries the code that empties
every pool it resets, inline, since a helper
that takes the pool by reference is substituted at each call. It stores zero
over each byte of a pool of one or two slots, and over each byte of a spawn
state of at most 16 bytes, directly; a larger pool or state is cleared in a
loop, whose code does not grow with it (#1463). On Game Boy a two-slot pool
filled from one layer of two spawns costs about 80 bytes for a union
whose larger case takes 8 bytes, and about 70 for a struct of 7 bytes, with no
locals; a third slot, cleared in a loop, adds about 20 bytes and one byte of
locals. A reset runs once per activation:
about 500 T-cycles for the two-slot union pool and 450 for the struct one, the
request included, and about 1,300 and 1,100 with three slots.

A pool of a two-case union fills this way on Game Boy, NES and Master System.

#### Contact between actors

The SDK detects contact and the game decides what it does. An actor
type that takes part in contacts also implements `IHitBox`, its collision box
apart from the drawing origin that `IActor`'s `X()` and `Y()` give, since the
art can sit at another offset from the box. `Triggers.Update` reads a player's
box through it too ("Triggers from Tiled"):

```c
interface IHitBox
{
    pure i16 HitLeft();
    pure i16 HitTop();
    pure i16 HitWidth();
    pure i16 HitHeight();
}
```

`Contact` answers about one slot or one pair at a time, so the game keeps its
loops, their order and early exits, and the consequence is a call it makes on
its own types. Two boxes touch when they overlap by at least one pixel on both
axes; boxes that only meet at an edge do not. Positions are signed.

| Member | Semantics |
| --- | --- |
| `Contact.SlotTouchesBox(pool, slot, left, top, width, height)` | Whether `slot` holds an active actor whose hit box overlaps the given box: a player, a ship, anything outside the pool. |
| `Contact.SlotsTouch(pool, slot, other, otherSlot)` | Whether both slots hold active actors whose hit boxes overlap: shots against enemies. The same pool twice tests a pair within it; a slot always touches itself, so the game skips equal slots. |
| `Contact.BoxesOverlap(left, top, width, height, otherLeft, otherTop, otherWidth, otherHeight)` | Whether two boxes overlap, for boxes that are not slots. |

They are inline conditions: a slot named by a constant costs a constant address
and a trivial accessor such as `pure i16 HitLeft() => x;` costs what reading `x`
costs. They are static helpers of `Contact` rather
than members of the pool because the box requirements are not part of `IActor`:
a pool member cannot constrain `T` further, so the call names the pool as its
first argument; a receiver function of the pool, as `SpawnLayer` is, could.

```c
for (u8 e in 0..countof(enemies.slots))
{
    if (Contact.SlotsTouch(shots, 0, enemies, e))
    {
        enemies.slots[e].HitByShot();
        shots.slots[0].active = false;
    }
}
```

A shooter tests its lasers against the ships with `SlotTouchesBox` and the
ships against each other with `BoxesOverlap`; a platformer tests its
shots against its enemies and its enemies against each other with `SlotsTouch`,
and a pushed snowball's next position against the other enemies with
`SlotTouchesBox`.

#### Enemy behaviors as source pieces

The enemy behaviors (walk, fly, patrol, shoot, chase) are source pieces of
`RetroSharp.Kinematics`. A game's actor embeds a piece as
a field, forwards `X()` and `Y()` to it, and calls its `Step` from the step the
game runs for each active slot. A piece holds fixed state and inlines a few
statements; it touches neither the scene, the camera nor the sprites.
Positions are `i16` world pixels, and a speed is a signed whole-pixel count that
the caller passes on each step, so a constant speed costs no RAM.

| Behavior | Piece | Per step |
| --- | --- | --- |
| `Walker` | `WalkerMotion` (`x`, `y`) | `Step(speed)`: `x += speed`. |
| `Flyer` | `FlyerMotion` (`x`, `y`) | `Step(speed)`: `y += speed`. |
| `Patrol` | `PatrolMotion` (`x`, `y`, `steps`, `facingLeft`) | `Step(speed, turnSteps)`: moves `speed` the way it faces, then turns round on the `turnSteps`-th step since the last turn (1..255). |
| `Shooter` | `Cadence` (`phase`) | `Step(period)` (1..255) wraps `phase` to 0 at the end of the period; `Due()` is true at phase 0, after `Reset()` and after every `period`-th step, and `Every(steps)` on every `steps`-th phase. The game keeps the position and fills a free slot of its shot pool. |
| `Chaser` | `ChaserMotion` (`x`, `y`, `facingLeft`) | `FaceToward(targetX)` faces the target, keeping the facing when the target is at `x`; `Step(speed)` moves `speed` the way it faces. |
| `Hazard` | none | An actor that implements `IHitBox` and holds a constant contact damage. |

Each piece has a `Reset` that places it (`Reset()` for `Cadence`).
`ChaserMotion.FaceToward` turns a chaser toward a target; positions are `i16`
and a signed speed goes either way.

Hazard needs no piece: the contact is the SDK's and the damage is the game's.

```c
struct Spikes : IActor, IHitBox
{
    i16 x;
    i16 y;
    bool live;
    pure bool IsActive() => live;
    pure i16 X() => x;
    pure i16 Y() => y;
    pure i16 HitLeft() => x;
    pure i16 HitTop() => y;
    pure i16 HitWidth() => 16;
    pure i16 HitHeight() => 8;
    pure u8 ContactDamage() => 1;
    void Draw(i16 screenX, i16 screenY) { Sprite.Draw(SpikesSprite, screenX, screenY, 0); }
}
```

The game applies the damage after
`Contact.SlotTouchesBox(spikes, slot, player.x, player.y, 16, 16)`.

Defeat timing has no piece either: a defeated pose and how long it shows are
the game's own code. On a stomp that
`Contact.SlotTouchesBox` reports, the game calls `pool.Defeat(slot)`
when Tiled placed the actor, so that it never comes back, and changes the
actor's own state. To show a defeated
pose for a while, the actor keeps the pose and a countdown in its own fields;
its step counts down instead of moving, and it makes itself inactive at zero.
The animation tick is the game's as well.

A step through a runtime slot costs, on Game Boy, NES and Master System, about
70-125 T-cycles, 50 CPU cycles and 70-120 T-states for a `WalkerMotion` or
`FlyerMotion`; 195, 90 and 175 for a `PatrolMotion`; and 415, 175 and 345
for a `ChaserMotion`'s `FaceToward` and `Step`. Most of this is the element's address arithmetic, which a constant
slot avoids.

An actor that embeds a piece can be the single type of its pool or a case of
the pool's union (#1449), as in `union Foe(Pacer, Hunter)` whose `Pacer`
holds a `PatrolMotion` and whose `Hunter` holds a `ChaserMotion` and a
`Cadence`. A case lays its pieces' fields out in place, so a slot of
such a pool costs the tag and the largest case's fields, as the capacity report
shows, and one pool of several kinds of enemy needs no pool per kind. Inside a
`switch` on a slot, a designation reaches its pieces as the struct itself does:
`pacer.motion.Step(2, 3)`, `pacer.motion.x`. Either pool can be filled from
Tiled, retired with `pool.Retire` and reset when a scene activates: each clears
the piece's fields with the rest of the slot.

A sample keeps Sentries (`PatrolMotion` and
`Cadence`), Hounds (`ChaserMotion`) and the Sentries' Drops
(`FlyerMotion`) in three pools.

#### RAM per slot and how many slots fit

User RAM is split into up to two regions on the Game Boy, the Master System, the
Game Gear and the NES, governed by one placement rule. Mega Drive has 64 KiB of
work RAM and writes no capacity report, so this section does not apply to it:

| Target | `user-locals` (region 1) | `user-storage` (region 2) |
| --- | --- | --- |
| Game Boy | `$C000-$C0DF` (224 bytes of WRAM) | `$C337-$DEFF` (7,113 bytes of WRAM), less the blocks Portable2D reserves for the families the program uses, first the 296 bytes from `$C340` of a program that draws sprites |
| Master System, Game Gear | `$C000-$C0FF` (256 bytes of RAM) | `$C237-$DEFF` (7,369 bytes of RAM), less target and Portable2D blocks for the features used, first the 320 bytes from `$C240` of a program that draws sprites |
| NES | `$0000-$00F7` (248 bytes of zero page, less the zero-page blocks a library reserves from its top: 240 bytes beside a camera or audio, 232 beside both) | `$0107-$01BF` (185 bytes in page 1; stack keeps `$01C0-$01FF`), promoting automatically to MMC3 8 KiB cartridge PRG-RAM (`$6000-$7FFF`, up to 8,192 bytes volatile or 6,144 bytes beside `Save`) when user storage or a library's RAM block overflows internal RAM (#4234) |

- **Whole-program arrays, `ActorSlots` pools, and SDK/library state** (`ActorSpawns`,
  `Input`, `CameraFollow`, `Triggers`, `SceneMemory`, runtime text sinks) go to
  `user-storage` while they fit, and fall back to `user-locals` when a target has
  no second region or it is full.
- **Whole-program game scalars** (fields, top-level globals, shared-body
  parameter/result slots) go to `user-locals` while they fit, and spill to
  `user-storage` when `user-locals` is full.
- **Temporaries** (block-scoped locals, locals of inlined calls, compiler
  temporaries, and unnamed runtime scratch) stay in `user-locals` only, where
  non-overlapping lifetimes reuse the same bytes across sibling blocks, calls,
  and within a function body (#1433, #1485). On Game Boy they take the high
  RAM Portable2D leaves of `$FF94-$FFFE` (34 to 107 bytes) first, which every access reaches
  a machine cycle sooner, and the WRAM `user-locals` once those are taken
  (#4505); the capacity report shows those bytes as `fastLocals`.

Each pool slot costs:

- the size of `T`: 2 bytes for each `i16` or `u16` field and 1 for each other
  field or array element, through nested structs; a union's slot
  holds a tag byte and its largest case;
- 1 more byte when Tiled layers fill the pool: the slot's entry in the spawn
  state (`N + S + 2 * R + 2` bytes, above), whose `S + 2 * R + 2` bytes are paid
  once per pool.

Each pool also pays 2 bytes once: its `start` field, the slot its `Draw` starts
with (in `user-storage` beside the pool), and that `Draw`'s `slot` local, a
temporary of each call of `pool.Draw` in `user-locals` (see "Sprites on a full
line"). The spawn calls' own locals are paid once per pool too, not per slot,
and calls that do not run at the same time share their temporaries' bytes. A
single struct array — including one `ActorSlots<T, N>` pool's slots — still
holds at most 255 bytes because element offsets are one byte, while multiple
pools and arrays share the full `user-storage` region. In a
sample, a slot of the `Enemy` union costs 11 bytes: a tag and the 9 bytes of a
`Bat`, the larger case, and its spawn byte. In one larger game a slot of
its enemies costs 17 bytes (a tag and the 16 of a Hopper, the larger case), a slot of
another game's Crawlers 11 (a `PatrolMotion`, four bytes and its spawn byte), and an enemy of a
snowball game costs 15 and a shot 10.

`--capacity-report` shows where every user RAM region goes on those targets:
`locals` covers `user-locals`, and `userStorage` covers `user-storage` (on NES,
`stack` also reports the build-time static upper bound against the 64-byte
hardware stack `$01C0-$01FF`). Each region's `breakdown` lists each pool in `pools` with its `group`
(`ActorSlots pool`), `slots`, `bytesPerSlot`, `bytes` and `fieldBytes` (its own
fields, the `start` byte), the spawn state of each pool type Tiled fills in
`states` (group `Tiled spawn state`), the scenes' memory of remembered cells
and spawns in `states` too (group `scene memory`, a byte a cell and a bit a
spawn), and other static fields owned by a library under `SDK state`.
These include input, camera follow and the enter/exit flags of Tiled triggers.
The game's own static fields count towards `variableBytes` with its other
named variables. The remaining groups are temporaries of inlined calls
(`temporaryBytes`) and unnamed scratch. The groups add up to `usedBytes`,
the high-water mark of that region. Locals whose lifetimes do not overlap
share bytes. Each byte counts once, for a pool or state first, then a
variable, then a temporary. The remaining capacity is `freeBytes`.

For the `actor-slots-spawn` sample on Game Boy, in bytes:

| Region | Pool including its own fields | Tiled spawn state | SDK state | Named variables | Temporaries | Used | Free |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `locals` | 0 | 0 | 0 | 8 | 0 | 8 | 216 |
| `userStorage` | 41 | 16 | 18 | 4 | 0 | 79 | 6690 |
| `fastLocals` | 0 | 0 | 0 | 0 | 20 | 20 | 37 |

The 18 bytes of `SDK state` cover input (10), camera follow (6) and the
spawn window's Y coordinate (2). The pool's four slots take 10 bytes each
and its start index takes one more.

Each slot more takes `bytesPerSlot`, plus 1 of spawn state for a pool Tiled
fills, from `userStorage.breakdown.freeBytes` (falling back to `locals.breakdown.freeBytes`
when a pool or state outgrows `user-storage`, as happens on NES past 185 bytes), up to the 255-byte single
struct-array cap per pool (`floor(255 / bytesPerSlot)` slots). The compiler finds a pool by its type, `ActorSlots<T, N>`, as a field
or a local, so a game's own array that happens to be called `slots` is not one,
and the spawn state by its type, the `ActorSpawns` the SDK declares in a static
field. The report keeps individual field names in `states`. A build error
adds up the bytes of each group under its display name.

The largest `N` that fits for one pool, each game as it is today:

| Pool | Game Boy | NES (internal RAM only) | Master System | Game Gear |
| --- | --- | --- | --- | --- |
| Sample enemies, 10 bytes + 1 spawn byte | 25 | 17 | 25 | 25 |
| Hopper enemies, 17 bytes + 1 spawn byte | 15 | 10 | 15 | 15 |
| Crawlers, 10 bytes + 1 spawn byte | 25 | 17 | 25 | 25 |
| Snowball-game enemies, 15 bytes a slot (hardware sprites bind) | 4 | 4 | 4 | 4 |

These maximums are indicative: on Game Boy, Master System and Game Gear a single
pool reaches the 255-byte struct-array cap long before `user-storage` fills, and
several pools share the remaining kilobytes. On NES the two internal regions total up to 433
bytes (up to 248 bytes of zero page plus 185 bytes in page 1, behind the build-time
64-byte stack bound), so a single pool past 185 bytes spills into zero page while
spawn state and smaller arrays stay in page 1. The build can move user storage
to cartridge PRG-RAM when internal RAM runs out. Another
budget can bind first: a fifth enemy of the snowball game needs more hardware
sprites in one frame than any of these targets has, though RAM would hold it.

When a program passes its user RAM, the compiler keeps allocating past the end
of the region without emitting a ROM and fails with an error that names the
exhausted region (`user-storage` for a pool, array or SDK state; `user-locals`
for temporaries or scalars), its whole need, its capacity, how many bytes to
free, both regions' figures, the whole-program breakdown (largest pools and
library states first), the first request past the limit and the remedy. Because
the failure belongs to the whole program, it is reported as a coded diagnostic
(`RS1801`) at the program's file path, with no line or column. For example,
a library with 31 static arrays of 255 bytes each yields this diagnostic on Game Boy.

```text
oversize.retrosharp.json: error RS1801: Game Boy user-storage is exhausted:
the program needs 7,905 bytes, but its capacity is 7,113 bytes (792 bytes to
free; user-locals holds 0 bytes of 224 bytes, 224 bytes left; 7,905 bytes
across both regions). In all, 7,905 bytes are needed: SDK state 7,905 bytes.
The first request past the limit, 255 bytes for 255 elements of 1 byte of
the SDK state, did not fit. ...
```

On a two-region target with multiple pools past `user-storage`, every pool and
variable declared after the crossing is counted too, with the largest pools and
library states listed first: `Game Boy user-storage is exhausted: the program
needs 6,075 bytes, but its capacity is 4,423 bytes (1,652 bytes to free;
user-locals holds 1 byte of 224 bytes, 223 bytes left; 6,076 bytes across both
regions). In all, 6,076 bytes are needed: ActorSlots pool 'pool0' 22 slots × 11
bytes = 242 bytes plus 1 byte of its own fields; ... The first request past the
limit, 242 bytes for the 22 slots of 11 bytes of the ActorSlots pool 'pool19',
did not fit.` If both regions run out, the error reports the whole need and
bytes to free for each region together with the combined total.

### Shots and effects

Shots and short-lived effects are `ActorSlots` pools of the game's own types:
`pool.FreeSlot()` finds a slot to fire or start one in, `pool.InWindow` and a
tile query decide when it leaves, and `pool.Retire` frees its slot.
Linear and arcing shots, a bounce off tiles and a muzzle flash in a pool of its
own all fit this shape.

### Triggers from Tiled

Doors, goals, signs, traps and any other object the player walks into are
placed in a Tiled object layer and programmed by the game (#1445). The SDK
brings no list of kinds: the game declares one struct per kind,
conforming to the empty interface `ITrigger`, with the fields Tiled sets and
any of three handlers. In Tiled, an object is a trigger of that type when its
struct (its type in older Tiled) names it, in any object layer of any scene the
game declares.

| Member | Semantics |
| --- | --- |
| `void OnEnter(ref P player)` | Runs on the frame the player's box starts overlapping the object. |
| `void OnExit(ref P player)` | Runs on the frame it stops overlapping it. |
| `void OnInteract(ref P player)` | Runs on each frame the box overlaps the object and the call's `interact` holds. |
| `Triggers.Update(ref player, body, interact: ...)` | Runs the active scene's triggers for the player, whose box `body` gives, once per frame. |

`P` is the type of the player the call passes by `ref`, any struct of
the game: the handlers of one trigger type take one `P`, and a call runs the
objects whose type's handlers take the `P` it passes, so a game with two kinds
of player calls once for each. A trigger type with objects whose `P` no call
passes stops the build. A handler is the one a call through a value of the
type runs: written in the type, or a body the type takes from an interface it
conforms to (#3057). `body` is anything that implements `IHitBox`
(`HitLeft`, `HitTop`, `HitWidth`, `HitHeight`, in world pixels), often the
player itself. `interact` is any `bool` the game computes, such as
`Input.WasPressed(Button.Up)`, so the button stays the game's choice; it has
no default, since a call that left it out would never run an `OnInteract`.

```c
struct Door : ITrigger
{
    SceneAsset target;
    u8 entry;
    MusicAsset music;

    void OnInteract(ref Player player)
    {
        player.x = (i16)entry * 16;
        Scene.Activate(target);
        Music.Play(music);
    }
}

struct Sign : ITrigger
{
    u8 message;
    void OnEnter(ref Player player) { player.message = message; }
    void OnExit(ref Player player) { player.message = 0; }
}

struct Player : IHitBox
{
    i16 x;
    i16 y;
    u8 message;
    pure i16 HitLeft() => x;
    pure i16 HitTop() => y;
    pure i16 HitWidth() => 16;
    pure i16 HitHeight() => 16;
}

// In the game's Update:
Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
```

The SDK reads the maps when the game compiles:

- Each object is a rectangle, whose box is the trigger's; a point or an object
  of no size stops the build, and so does a rotated one. A tile object (one
  drawn with a tile, which has a `gid`) works too: Tiled writes its y at its
  bottom edge, and the SDK takes its box from y minus its height. The
  player's box and the rectangle together say how far in the player walks
  before `OnEnter` runs. Emberwick's hero gives the 2x2 at his centre as his
  box and each door is the 6x6 middle of its doorway, so he enters once 13 of
  his 16 pixels are in it, from any side, a doorway on open ground included;
  its signs are drawn 7 pixels wider on each side, so that his centre reaches
  them where his whole body touches them.
- Its class (its type in older Tiled) names a trigger type of the game by its
  name or by its name with its whole namespace (`MyGame.Level.Door`); a class
  that names two stops the build. Its `kind` property and its Name play no
  part, so a place a door names is never a trigger. An object with no class is
  no trigger, and neither is one whose class names no struct
  conforming to `ITrigger`; a union is none, since no object says which of its
  cases it is. When such an object lies in a layer no
  `SpawnLayer` or `SpawnWindow` call reads, in any scene that loads its map,
  the build warns about it at the first call: a typo, or a type that forgets
  `: ITrigger`.
- The objects of a scene run in Tiled object id order. Two object layers of
  one name in a map stop the build.
- Its properties set the fields of the same name, and it must set every field
  of its type. Integer and `bool` fields take numbers and booleans, through type
  aliases too. A field of a resource declaration type, such as `SceneAsset` or
  `MusicAsset`, takes the name of one of the game's top-level declarations of
  that type, such as `RoomB`; the field is an asset selector. A property that names no
  field, a field left out, a value its field cannot hold, and a name the game does not declare, or
  declares with another type, stop the build with the map, the layer and the
  object id.

A door names the door it leads to (#2323). A field of the SDK's type
`TriggerTarget` (`SceneAsset scene; i16 x; i16 y;`) takes a string property of
the same name written `<map>/<object>`: `<map>` is the file name, without
`.tmx` or `.tmj`, of a map that a `SceneAsset` of the game loads with
`Scene.Load`, and `<object>` is the Name field of an object in any of that
map's object layers.
An object of the trigger's own map may be named by its Name alone. A point
object is a fine target: it marks a place.

```c
struct Door : ITrigger
{
    TriggerTarget target;   // "cave/arriba" in Tiled
    void OnInteract(ref Player player)
    {
        player.x = target.x;
        Scene.Activate(target.scene);
    }
}
```

`target.scene` is the `SceneAsset` that loads the map and `target.x`, `target.y`
the object's top-left corner in world pixels (a tile object's y less its
height, as for trigger boxes). The game places the player itself. The SDK
resolves it when the game compiles, so moving a door in Tiled needs no number
changed in another map, and the cost is that of any other asset and integer
field: one ROM column for each part whose value differs among the scene's
objects, a literal otherwise. A malformed value (an empty part, more than one
`/`), a map no `SceneAsset` loads or that two load, an object no Name matches
or two share in the target map, and a position outside 0 to 32767 stop the
build with the map, the layer and the id of the object that wrote the
reference, and what to write.
The coordinate form, integer fields set by the object's own properties, still
works.

A trigger's fields are read-only constants: the SDK builds the object from its
Tiled properties each time it calls a handler, so a method of a trigger type,
or a function a handler reaches, a struct's receiver function included, that
assigns one of the type's own fields through its receiver stops the build. A handler keeps what
it changes in the player, which it takes by `ref`, or in the game.

Each scene's triggers for a player type become data, as spawns do: ROM columns
of the objects' left, right, top and bottom edges, their type and each field,
one byte per object for each column whose values differ (two when a value
passes 255), and a literal for a column every object agrees on. One loop per
scene over its objects tests the player's box against each object's edges and,
by a compare on its type, calls the one generated helper of that type and
handler, which reads the object's fields from the columns into a local of the
type and calls the handler; the call runs the loop of the active scene. An
asset field's column holds which of the handles the scene names for it, and the
helper compares it with each of them. No dispatch table, delegate or object
identity is generated; an object whose type declares no handler takes no data,
a handler the type does not declare is never called, and a call for a player
with no such object is removed. A scene takes at most 255 objects with handlers
per player type, since each column is a ROM table of at most 255 bytes; a
larger one stops the build.

Cost, measured on a two-room sample scaled to many objects a room
(#1445, #3756): an object costs a byte of ROM for each of its values that
differs between the objects of its scene, a value the same for all of them
costing none: each edge is two bytes, its high and low, its type one, and its
fields theirs. Doors and signs in turn cost about 8 bytes an object on NES.
Each scene costs its loop and box test, its inside bits and the helper of each
of its types' handlers, the handler's body included, which the build report's
program bytes show, as it depends on what the handlers do. Building two scenes of
128 objects takes as long as two of two.

Time: the loop visits every trigger of the active scene on every call and
tests the player's box against its edges, one byte at a time, read in place,
stopping at the first edge that leaves the player out, so the frame cost grows
with the number of objects. Measured on the Emberwick sample (#3756), an object
the player is away from costs up to about 800 T-cycles on Game Boy, 560
T-states on Master System and Game Gear and 120 cycles on NES, and the call
over the three objects of its world about 2,900, 2,400 and 1,000, its setup
included. A scene of a few triggers costs nothing noticeable; on Game Boy 64 of
them take most of a frame, so keep each scene's triggers to tens of objects
there. A game whose triggers only act on a button, as doors on Up, can make the
call only on the frame it is pressed.

RAM: when a type of the scene declares `OnEnter` or `OnExit`, one bit per
object of the scene, eight to a byte, which the SDK keeps in a static array of
its own for each scene and player type and which says whether the player was
inside; nothing otherwise, and nothing in the game's types. Two calls with the same player
type share the bits, so an object's `OnEnter` and `OnExit` run once, however
many of those calls a frame makes. The loop takes a few bytes of locals. The
bits clear while their scene is not the active one or an activation is pending,
so a player who comes back starts outside every object.

Each call runs only the active scene's triggers. Once a handler requests a
scene activation, the objects after it, and the calls after it, wait for the
next frame. Under
`Game.Run`, what the game's `Update` does after the call follows the managed
scene rule: return, or guard scene-dependent work with
`!Scene.IsActivating()`. Automatic camera follow changes none of this: a
handler activates a scene itself, and the camera moves to the player in the
new scene before the game resumes.

A trigger sample joins two rooms wider than the screen with doors that
switch the scene and its music, with the camera following the player, and
shows a sign's message while the player stands by it, on the five targets.

### Covering the scene

A pause or inventory screen shows over the running scene and returns to the
same moment. `Scene.Activate` cannot do that: an activation starts a scene
afresh. `Scene.Cover()` leaves the scene active and untouched and shows a
blank page of the background colour in its place, above the HUD, which stays:

```c
void OpenBag()
{
    choice = 0;
    Scene.Cover();                       // the scene stops showing; nothing in it changes
    Text.Print(Ui, 2, 2, "ITEMS");      // on the page, at screen cells
    Text.Print(Ui, 4, 5, "POTION");
}

void Update()
{
    if (Scene.IsCovered())
    {
        if (Input.WasPressed(Button.Down)) { choice = 1 - choice; }
        if (Input.WasPressed(Button.Start)) { Scene.Uncover(); }   // the scene shows again, the same moment
        return;
    }
    // the game's own update
}

void Draw()
{
    if (Scene.IsCovered()) { Sprite.Draw(Cursor, 16, 40 + choice * 16, 0); return; }
    // the world's draws
}
```

- The page shows with the first sprites the game draws for it, and the scene
  likewise after `Scene.Uncover()`: under `Game.Run`, which draws a frame
  before it updates the game, on the second frame after the `Update` that
  asks; in a program with its own loop, at its next frame wait. The game
  decides what stops while the page is open: it skips its own update and its
  world draws while `Scene.IsCovered()`. The SDK stops nothing of the scene:
  a camera whose target the game moves follows it, and animated tiles go on,
  unseen. On the Master System, the Game Gear and the NES, whose page takes
  the scene's own name table, the camera stays where it was while the page
  shows and walks to its target once the scene is back; on the NES the tile
  animation holds its frame too.
- A run-time `Text.Print` made while the scene is covered writes on the page,
  at the screen cells it names, whatever the scene's scroll; so does one made
  earlier in the step that covers. `Hud.Print` writes the HUD as always.
  `Scene.Uncover()` drops what the page shows and any print still pending, and
  the next `Scene.Cover()` starts from a blank page. `Scene.Uncover()` and
  `Scene.Cover()` in the same step turn the page, from an inventory to a map:
  it stays on screen, and its text goes for what the game prints next.
- While the scene is covered, `Scene.SetTile` and `Scene.Collect` change
  nothing and answer false and 0. Everything else of the scene answers as
  always: collision queries, sizes, `Scene.IsActive`.
- `Scene.Activate` uncovers: the request closes the page. While an activation
  is pending `Scene.Cover()` does nothing, and `Scene.IsCovered()` stays
  false.
- A program that covers waits for frames (`Game.Run`, or a frame wait in its
  own loop): the frame wait is what shows the page. One that never waits is a
  compile error at the cover.

#### A dialogue box

A sign, a villager or "you found the wand" needs a line or two at a fixed
place of the screen while the scene keeps showing. That is the same cover
over a band of rows: `Scene.Cover(rows)` covers only the bottom `rows` rows of
8 pixels of the playfield, the rows right above the HUD, and the scene shows
above them as it stood. The game prints the box's lines at those rows of the
screen, whatever the scene's scroll, and `Scene.Uncover()` gives the map back:

```c
const u8 BoxRows = 2;
const i16 BoxTop = Viewport.Height / 8 - BoxRows;   // the box's first row of the screen

void Say()
{
    Scene.Cover(rows: BoxRows);
    Text.Print(Ui, 2, BoxTop, "THE CAVE IS NORTH.");
    Text.Print(Ui, 2, BoxTop + 1, "BEWARE THE SLIME!");
}

void Update()
{
    if (Scene.IsCovered())
    {
        if (Input.WasPressed(Button.A)) { Scene.Uncover(); }   // the map is back under the box
        return;
    }
    // the game's own update
}
```

- Everything said of the page above holds for the box: it is blank, of the
  background colour, when it opens; a run-time `Text.Print` made while the
  scene is covered writes on it at the screen cells it names; `Hud.Print`
  writes the HUD; `Scene.IsCovered()` is true; `Scene.SetTile` and
  `Scene.Collect` change nothing; `Scene.Activate` uncovers; and
  `Scene.Uncover()` drops its text. The game decides what waits meanwhile.
- `rows` counts from 1 and may be computed at run time. `Scene.Cover()`,
  `Scene.Cover(0)` and a `rows` of the playfield's rows
  (`Viewport.Height / 8`) or more cover the whole playfield. A print above the box's rows writes on the part of the
  page that does not show. Sprites show over the box as over the scene: a
  game that draws its world while the box is open keeps its actors off those
  rows or skips them.
- Its lines are run-time prints, and show as fast as the target writes text:
  the build's RS2012 warning says over how many frames.
- The Mega Drive extends the HUD window upwards. The box holds 32 cells
  per row and stays on the screen grid while both camera axes keep moving.
  The window replaces the visible part of plane A without changing its cells.
  Page text and the HUD share up to 64 updates per blank, or 48 when the
  program edits tiles or collects items.
- The Game Boy builds it (#3704): the box opens and closes at a frame wait,
  no frame is without a picture, and the map under it is never written, so
  it comes back as it was. The box holds the screen's 20 characters a row.
- The Master System and the Game Gear build it over a scene a camera scrolls
  (#4012), with no frame without a picture. Their video chip has one
  background, so the box's cells are the scene's own under the camera:
  - **Where it sits.** The box takes the cells the screen shows at its rows,
    those of the scene's grid, and its text the cells the screen shows at the
    columns and rows the game names. A camera that stands a part of a cell
    into the scene shows them up to 7 pixels left of and above the screen
    cells named, with as many lines of the scene between the box and the HUD.
    The camera stands while the box shows, so the box does not move. A line
    that must show whole leaves a column free on each side, so a row holds 30
    characters on the Master System and 18 on the Game Gear: start it at
    column 2, since the Master System hides the screen's first column under a
    camera.
  - **Opening.** From the frame the page would show, the box's rows turn
    blank one each frame, top to bottom, and its text shows from the frame
    after the last: a box of two rows is blank after 2 frames and holds two
    lines of 18 characters after 4.
  - **Closing.** The scene's cells are written into the box's rows again one
    row each frame, with the cells the game collected and changed and the
    lines the scene printed: the map is back after as many frames as the box
    has rows. The game's update goes on from the `Scene.Uncover()`, and the
    camera stands until the last row.
  - A print above the box's rows writes nothing: those cells are the scene's.
  - Works over every kind of scene (#4012, #3996): row-streaming cameras,
    column-only cameras, and fixed or activated scenes with no camera (each
    staged row uses one 32-byte staging buffer and writes one name-table row
    per vertical blank).
- The NES builds it over every kind of scene (#4013, #3996: packed camera with
  a lead, plain camera, and fixed or activated scenes with no camera), with no
  frame without a picture. As on the Master System, the box's cells are the
  scene's own under the camera (or fixed screen), in the name tables' ring:
  - **Where it sits.** As on the Master System, on the scene's grid. The NES
    colours blocks of two rows, so where the box's first row is the lower of
    its block the row above it goes blank too, and under a camera that scrolls
    vertically the part of a row the screen shows under the playfield goes
    blank with the box. The box's cells take the first palette, the fonts'.
  - **Opening.** From the frame the page would show, the box's rows turn
    blank one column each frame (33 columns with a horizontal camera, 32
    without), left to right, and its text shows from the frames after the last:
    the box is blank some 32-33 frames after the call and holds its lines a few
    frames later. The camera stands from the call.
  - **Closing.** The scene's cells come back into the box's rows the same
    way, a column each frame, with the cells the game collected and changed,
    their palettes, and the lines the scene printed: the map is back some 32-33
    frames after the `Scene.Uncover()`. The game's update goes on, and the
    camera stands until the last column.
  - `Scene.Uncover(); Scene.Cover(rows)` of the same rows blanks the box
    again the same way before the new text shows; a box of other rows first
    gives the scene's rows back, then opens.
  - Its lines are kept cells, as the page's text: beside a one-row HUD a
    packed scene leaves 39 of them for the box (or more in cartridge PRG-RAM),
    while a plain-camera or fixed scene stages columns through one 76-byte slot
    (`574 + 17 * rows` cycles, or `601 + 22 * rows` with a non-zero stream row,
    plus `46` cycles per overlapping attribute group per column in vertical
    blank).
- `Scene.Cover()` builds on every target. The dialogue box sample shows the
  box on every target.

#### A box over the HUD

A conversation wants more lines than a box above the HUD leaves room for.
`Scene.Cover(rows, hud: true)` covers the HUD's rows too, below the box's
`rows` playfield rows, so the box reaches the screen's last row; the HUD
comes back when the box closes. `Hud.Rows`, the HUD's rows as a constant,
lets a box count its rows the same on every target:

```c
const u8 BoxRows = 6;                                   // the box's rows, the HUD's among them
const i16 BoxTop = Viewport.Height / 8 + Hud.Rows - BoxRows;

void Say()
{
    Scene.Cover(rows: BoxRows - Hud.Rows, hud: true);
    Text.Print(Ui, 1, BoxTop, "LYRA:");
    Text.Print(Ui, 1, BoxTop + BoxRows - 1, "SEE YOU AT THE GATE.");   // a HUD row
}
```

- Everything said of the box above holds, and `rows: 0` covers the whole
  screen, the HUD's rows included.
- A run-time `Text.Print` at a HUD row, `Viewport.Height / 8 + y`, writes on
  the page while it shows so; `Hud.Print` goes on writing the HUD, unseen,
  and the HUD shows again at `Scene.Uncover()` with what it last wrote, in the
  frame the page goes. Over an uncovered scene, or a box that leaves the HUD,
  a `Text.Print` at a HUD row writes the HUD, as always.
- In a program without a HUD, `hud` changes nothing.
- The Game Boy builds it (#4281): the page goes on below the HUD's rows of the
  window's map, and the window is off while the page shows so, with no frame
  without a picture. The kept cells hold the page's at the HUD's rows beside
  the HUD's: 2 bytes a cell, 80 for a HUD of 2 rows. The Master System and
  the Game Gear build it too. Under a camera that scrolls the map their HUD
  is sprites (#4282), which hide while the page covers their rows. Over a
  scene no camera streams it is the name table's last rows (#4290), which
  the page takes and which are written again from the HUD's kept cells,
  whole, when it leaves them. Either way a box takes the HUD's rows last and
  gives them back last, a row a frame, as its own, and the whole page with
  the display off, as it takes the playfield. There a cover over a cover
  that changes only `hud` takes or gives back the HUD's rows of the whole
  page and leaves its text; a box so changed is blank again, as one of
  other rows. The NES builds it both for a HUD in the first name table's last
  rows (#4283) and for one shown through the MMC3 split under a camera that
  scrolls the map (#4293): the page takes the screen down to its last row (with
  the split off while it does), a box's band runs to the screen's last row, and
  the HUD comes back unchanged with what `Hud.Print` last wrote when the cover
  ends; the kept cells' copy of a HUD of two rows and the cropped row takes 96
  additional kept cells (spilling automatically into cartridge PRG-RAM when the
  kept cells exceed internal staging, with no 256-cell ceiling, #4298).

A program that never calls `Scene.Cover` pays nothing for it: its ROM is the
same byte for byte. The cover is the library's source over one operation of
its own, `RetroSharp.Portable2D.ScenePage`, which sets the page the background shows and
takes the prints on. The Game Boy has it, with no frame without a picture
either way. The Master System and the Game Gear have one name table, so there
the page is written over the scene's picture and the scene's is written again
when the page closes (#3746): the screen has no picture for at most 4 frames as
the page opens and at most 10 as it closes (1 and 4 in the pause screen
sample), no frame mixes the two screens, and the game's loop, its music
included, waits those frames. Over a scene that fits the screen, or without a
camera, the page there is the rows above the HUD's, which keep showing (#3942).
On both targets, over either kind of scene, a `Text.Print` the scene showed
outside the HUD comes back with it, as its collected and changed cells do
(#3971), unless something wrote over its cells since (the camera's columns or
rows, a changed or collected cell, a `Tilemap.Set`); a run-time `Tilemap.Set`
made before the cover does not come back, and a Master System program that
prints outside the HUD over the uncovered scene and whose prints sit at columns
and rows that are not constants gets a build warning that its scene's prints do
not either. On the NES no name table is spare, so the page is written over the
first one, above the HUD, and the scene is written again when it closes,
whatever brings it to the screen (#3747, #3974): the columns the camera
streams, or the image of a scene no camera streams. It comes back with its
collected and changed cells, its camera where it stood and, as on the Master
System, the lines it printed outside the HUD, unless a build warning says the
program prints outside the HUD over the uncovered scene and keeps too many
cells for that. One frame goes without a picture as the page opens, and as it
closes 2 or 3 over a scene no camera streams and 6 in the pause screen sample,
whose camera streams it, bounded at 4 and 15; the camera stays where it was
while the page shows, and beside a HUD of one row the page holds 39 cells of
text. The pause screen sample shows it.

### HUD

| Signature | Semantics |
| --- | --- |
| `Hud.Print(font, x, y, text)` | Write `text` with the glyphs of a declared font from column `x` of row `y` of the HUD, rows at the bottom of the screen that stay whole over every scene, taking what `Text.Print` takes (see [Text and numbers on screen](#text-and-numbers-on-screen)). |
| `Hud.UsesSprites` | Compile-time `bool`: `true` where the HUD is drawn with sprites, 8 to a line, the Master System and the Game Gear under a camera that scrolls the map; `false` elsewhere. |
| `Hud.Rows` | Compile-time `u8`: the HUD's rows, `0` in a program without one. A box that covers the HUD's rows too, `Scene.Cover(rows, hud: true)`, counts its rows by it (see [A box over the HUD](#a-box-over-the-hud)). |

The HUD has as many rows as the highest row a `Hud.Print` names, plus one, and
takes the screen's last rows: a program whose prints name rows 0 and 1 has a
HUD of two rows, the screen's last two, and its row 0 is the upper one. On the
NES the HUD ends one row higher, on row 28, since row 29 may fall in the
overscan a television crops: a HUD of two rows takes rows 27 and 28, and row
29 below it shows the HUD's blank background. A row is a constant written at
the call or a `const` generic parameter resolved at each reached
specialization. Every author `Hud.Print` counts, including one in an uncalled
author function (such as a handler only a generated document calls), so the
HUD's rows do not change with the code that runs; uncalled library functions
and prints reached only through branches a constant leaves out do not, as that
code runs on no build, so a HUD written under `if (Hud.UsesSprites)`, there or
in a function only that branch calls, has that branch's rows where it holds and
the other's elsewhere. A program without a live `Hud.Print` has no HUD and
builds as it would without the call.

On Mega Drive the VDP window covers the bottom `Hud.Rows` rows, including
the parts of sprites that cross into them. Even a blank cell hides sprites.
`Hud.UsesSprites` is false. Fonts and icons are resident across scenes.
`Text.Print` writes to the background above the HUD and to the window in
the HUD rows. It shares a limit with `Hud.Print` of 64 cells per blank,
48 when pickups or edits reserve the other 16.

The HUD's rows are not playfield: `Viewport.Height` is the screen's height
less 8 pixels for each HUD row and for the NES's row below the HUD, the
camera's vertical limit
(`Camera.VerticalScrollMax()`, and the one `Camera.Follow` reads) stops the
camera with the scene's last row right above the HUD, and every sprite draw
hides each hardware piece whose top starts at or below `Viewport.Height` (a
piece starting above `Viewport.Height` that straddles the playfield's last line
may show its lower lines over the HUD's first lines). The playfield keeps its
origin at the screen's top. A HUD row written over `Viewport.Height`, whose
value the HUD's rows decide, builds when some playfield height gives the rows
that leave it: the build tries the screen's height, then the height each HUD
leaves. It stops at the print when the heights it tries come back without
holding, such as `Viewport.Height / 64` on the Game Boy (rows 0 to 2 leave 120
pixels, which give rows 0 to 1, which leave 128, which give rows 0 to 2 again).

A HUD is icons and numbers: a face and the lives, a coin and the coins. The
icon is a hole of the text, as a number is (see [Icons in text](#icons-in-text)):

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789");
IconAsset Face = Icon.Asset("face.png");

void Main()
{
    Video.Init();
    u8 lives = 3;
    Hud.Print(Ui, 1, 0, $"{Face} {lives}");
    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        if (Input.WasPressed(Button.A) && lives > 0)
        {
            lives -= 1;
            Hud.Print(Ui, 1, 0, $"{Face} {lives}");
        }
    }
}
```

The row is a constant written at the call, a number or a named constant,
since the HUD's height is fixed when the game is built: a row a local or a
parameter holds stops the build at the row, which says to write one
`Hud.Print` for each row a value can take, and so does a negative row. A HUD
as tall as the screen stops the build at the print that names its last row.
The column, the font and the text are those of a `Text.Print` at run time,
numbers included.

A HUD print, in setup too, is a print at run time (see
[Text and numbers on screen](#text-and-numbers-on-screen)): it keeps its cells
in RAM and shows at the next frame boundaries. The build keeps the HUD's rows
whole, two bytes a cell, and draws them whole from the first frames, with what
was last printed in them and the blank background elsewhere; a scene
activation leaves them as they are, so the HUD shows the same over every
scene from its first picture (#4097, #4121), and a HUD print made as the
activation begins shows once it ends. A scene's own tiles under the HUD's rows
do not show. A `Text.Print` in the HUD's rows, in setup too, prints at run
time and stays there as a HUD print does. A `Tilemap.Set` or `Tilemap.Fill`
there also writes at run time: where the HUD is the background's last rows it
shows until a print or another write covers it, over later scenes too; on the
Game Boy, whose HUD is the window, it writes the background behind the HUD,
which keeps showing what was printed.

On the Game Boy the HUD is the window layer, which stays still whether or not
the camera scrolls the map. On the NES the HUD is the screen's last
background rows under a camera that does not scroll the map, and a split of
the screen under one that does: from the HUD's first line the picture shows
name-table rows the scenes leave, which takes the MMC3 cartridge. On the
Master System and the Game Gear the
HUD is the screen's last background rows under a camera that does not scroll
the map, and sprites under one that does, since their background scrolls
whole: the first of the sprite table, so a full line drops an actor, never a
glyph, and at most 8 a row, since a line shows 8, so a row of more glyphs
rotates which it shows and flickers. Only the glyphs the HUD can show take
sprite tiles: those of each print that may write a cell of the HUD's rows, its
text, its numbers' digits and the ASCII glyphs of a `u8[N]` array it shows;
glyphs only the playfield prints take none. Under a camera that scrolls vertically
that limit is the machines' own: their vertical scroll is latched once a
frame, so no background row stays still. On the Master System a camera that
scrolls also blanks the screen's leftmost column, the HUD's sprites included,
so the build warns at a HUD print that shows a glyph in column 0 (RS2011).

A HUD written as icons and numbers, a face and `3`, fits every target as it
is: an icon is one glyph, a sprite where the HUD is sprites. Where a row needs more, `Hud.UsesSprites` tells the game its HUD is
sprites, so it can write another row there; the arm the constant leaves out
costs no code:

```csharp
if (Hud.UsesSprites) { Hud.Print(Ui, 1, 0, $"L{score}"); }
else                 { Hud.Print(Ui, 1, 0, $"SCORE {score}"); }
```

The compiler decides it from the target and the program's camera, with or
without a HUD: a camera that scrolls the map only where `Hud.UsesSprites` is
false would make it true only where the game says it is false, an error at
that camera's call. Where the HUD is
sprites, the build warns at the first print of each HUD row that may show more
glyphs than a line shows, with the row and its count: the glyphs of its
constant text, not its blanks, one for each icon, and each number at its widest
form — the digit count of its proven value range (such as `hp % 10` for 1 digit,
`gems % 100:D2` for 2, a constant, a mask, an enclosing `if` range check or a
counted loop variable), plus 1 for `-` when the range can be negative, or its
type's full width when no tighter range is proved (3 digits for a `u8`, 4 for an
`i8`, 5 for a `u16` and 6 for an `i16`), or its alignment or padding when wider;
any cell of the row for a print at a column that is not a constant. The SDK never shortens or
rearranges the HUD: the screen shows what the game wrote.
The build report's `hud` gives the HUD's `rows`, the screen rows that show it
(`shown`) and why (`why`). On the NES the HUD's last row is the screen's row
29, which a television may crop.

### Text and numbers on screen

| Signature | Semantics |
| --- | --- |
| `FontAsset Name = Font.Asset(path, characters)` | Declare a top-level compile-time font: a PNG of 8x8 glyphs, read left to right and top to bottom, and the string of their characters in the same order. A field, local or parameter of type `FontAsset` holds one of the declared fonts, as other asset selectors do. |
| `IconAsset Name = Icon.Asset(path)` | Declare a top-level compile-time icon: a PNG of one 8x8 picture, which text shows in one cell as a hole, `$"{Name} {lives}"` (see [Icons in text](#icons-in-text)). A field, local or parameter of type `IconAsset` holds one of the declared icons, as other asset selectors do. |
| `Text.Print(font, x, y, text)` | Write `text`, constant or interpolated with numbers, icons, and fixed `u8[N]` ASCII byte arrays (`$"STAGE {stage}"`, `$"{cursor}{option0}"`), with the glyphs of a declared font from column `x` of row `y` of the screen, one 8x8 cell for each character: constant text in setup, drawn with the screen; anywhere else, and text with numbers or dynamic byte arrays, at the next frame boundaries; over a scene too, but for one a program builds with `Scene.Map`; over a scene the camera scrolls, outside the HUD and a cover, the text moves with the scene instead, and the build warns (RS2014, see [Text and numbers on screen](#text-and-numbers-on-screen)). |

The image is a grid of 8x8 cells, each cell one glyph, and `characters` names
one character for each cell: `Font.Asset("assets/font.png", "0123456789ABC")`
needs an image of 13 cells, such as 104x8 pixels. Each character appears once
and is a Latin-1 character (U+0000 to U+00FF), one byte for each when text is
printed. A target variant beside the file, ending in `.gb.png`, `.nes.png`,
`.sms.png` or `.md.png`, replaces it on that target, and the Master System and Game Gear
fall back to other targets' art as for sprites. Each target checks the art it
would load: a glyph count that differs from the number of characters, an image
whose width or height is not a multiple of 8, a repeated character, a
character outside Latin-1 and a missing file stop the build at the
declaration, saying what to write. A font loads nothing by itself: a font no
call prints costs no ROM.

`Text.Print` writes constant text on the background, as the screen is set up
or while the game runs:

```csharp
FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!");

void Main()
{
    Video.Init();
    Text.Print(Ui, 4, 7, "HELLO WORLD!");
    while (true) { Video.WaitVBlank(); }
}
```

At the top level of `Main` or `Start`, or in a helper called there, it is
setup, as `Tilemap.Fill` is (see [Static tile setup](#static-tile-setup)), with
a declared font, constant coordinates and constant text: a string literal or a
named `const string`, which a helper's `string` parameter may pass on. A
helper's `FontAsset` parameter passes the font each call names, and a
`FontAsset` local assigned only where it is declared passes its font. The cells
are drawn with the screen, so they show on its first frame.

Anywhere else, inside an `if` or a loop or in a helper called there, it prints
at run time. A print at run time never waits and never writes video memory
itself: it copies its glyphs into cells the build keeps in RAM for the
program's run-time prints, from the first to the last cell each row's prints
write, two bytes a cell and ten more (two more on the NES up to 256 cells,
three past it), which the build
report lists among the compiler's storage, and each frame boundary writes the
cells changed since, as many as one vertical blank takes: 18 on the Game Boy,
the Master System and the Game Gear, 8 on the NES and 64 on Mega Drive, or 48
there when the program collects or changes tiles. A print of up to that many
cells shows on the next frame, and a longer one over the frames after, while
the game keeps its step on every frame; the build warns at a print of more
cells than one frame writes, naming the frames it takes. A frame boundary
that runs out of room goes on from the cell it stopped at, so a longer print
made on every frame shows whole too. On the Game Boy, the Master System and
the Game Gear the frame boundary looks only at the cells from the first to
the last that changed, the playfield's apart from the HUD's, so a short print
costs it the same however many cells the program keeps (#4730). On the NES, up to 256 kept cells use
direct 8-bit indexing and larger stores switch automatically to 16-bit slot
indexing with no 256-cell ceiling (#4298): they share internal RAM with the
staging of scenes the program loads or activates that its camera streams
(leaving 103 internal cells beside a packed scene's 408-byte staging), and
spill automatically into 8 KiB cartridge PRG-RAM when they exceed internal
staging (#4234). A later print to the
same cells replaces what is still waiting there, and so does a later run-time
`Tilemap.Set` or `Tilemap.Fill` of one of them. In a program that never waits
for a frame, the print writes each cell in a vertical blank of its own before
the program goes on. A print at run time takes constant text or text with
numbers (see [Numbers in text](#numbers-in-text)), and a font
chosen at run time, such as a field's, prints with the font it holds. Its
column and row may be any integer expressions: a print whose row is not a
constant keeps the cells of its columns in every row, one whose column is not
a constant every cell of its row, and one whose column and row are both not
constants every cell of the screen (720 bytes on the Game Boy and the Game
Gear, 1,536 on the Master System, 1,920 on the NES, 1,792 on Mega Drive
without a HUD). Mega Drive keeps two bytes per background cell and four per
fixed HUD cell, whose displayed value it also keeps. A variable position
costs no extra RAM in the fixed rows. Elsewhere the
build warns at such a print, naming the cells and bytes it keeps and the
cheaper form, a constant position. On the NES a row that is not a constant
keeps 30 cells for each character; past 256 kept cells the NES switches to
16-bit indexing, which costs more per cell (spilling to cartridge PRG-RAM when
overflowing internal staging). Such a print takes at most 255 characters, which it
places at run time counting them in a byte; a longer text fails at the text.
Its cells past an edge of the screen do not show, whatever the values. A setup print of a cell that
a run-time write may set before it prints at run time too, so the cell shows
what the program wrote last.

`x` and `y` count
8x8 cells from the top-left corner of the screen: 20 by 18 on the Game Boy and
the Game Gear, 32 by 30 on the NES, 32 by 28 on Mega Drive and 32 by 24 on the
Master System. Cells past an edge of the screen
do not show, and the build warns, naming how many. A character the
font lacks stops the build at the text, saying which; a space the font lacks
draws the blank background. Only the glyphs the program's texts use load, and
the build report's `fonts` lists each font's loaded glyphs in the font's
order, their bytes and the background tile of the first (`firstTile`); the
glyphs take tiles from there in the font's order, except that under a HUD
drawn with sprites (Master System and Game Gear) the glyphs the HUD can show
take the first, since only those are copied into sprite tiles, and the build
report's `hud` says which sprite tiles they take. In a
program without a scene they follow the sprites' tiles. In a program whose
scene numbers its own tiles (a `SceneAsset`, `Scene.Load` or `Scene.Strip`)
they take the first background tiles a scene numbers, the same in every scene,
and each scene numbers its own tiles after them; a scene with no room left
beside them stops the build, naming the font, its glyphs and the scene. A
setup print draws over the scene the program shows when it starts; an
activation replaces the screen, text included, so print a screen's text after
activating its scene. A print at run time belongs to the screen it is made on:
what a print left waiting when `Scene.BeginActivate` begins goes with the
scene it replaces, and a print made while the activation is pending shows once
the new scene does, the same on every target (#3293).

A glyph shows the font's colors through the background palette its cell shows:
on the NES the palette of the cell's 16x16 attribute area, as a tile
`Tilemap.Set` writes does, by the numbers the font's colors take in palette 0;
the 16 background colors on the Master System and the Game Gear; the four
shades on the Game Boy, where a color shows as the shade of its lightness, as
the backdrop of the scene the program starts with leaves the shades, or, when
no scene shows at boot, the backdrop most of its scenes share. A transparent
pixel shows the screen's background color, entry 0.
A print at run time shows over every scene the program activates, and each
font's glyphs are painted once, for the palette most of those scenes show under
the cells its prints reach, the first declared scene's on a tie (#3324): on the
Game Boy the shades of the backdrop most scenes share, on the NES the palette
most scenes' attributes give those cells, and of one scene's several the one
under the first cell. Over a scene whose palette holds other colors
at the glyphs' entries (on the Game Boy a map whose `backgroundcolor` is another
shade, which exchanges white and that shade; on the NES another palette under
the cells) the print shows those colors, and the build warns at the font,
naming the colors and the scenes. On the Master System and the Game Gear the
glyphs' entries are the same in every scene, so the colors stay.
A color the palette already holds in an entry the program set (a
`BackgroundPalette` declaration, `Palette.Set`) takes that entry; the others
take the entries the program leaves, three on the NES and fifteen on the
Master System and the Game Gear, chosen as for a scene's tileset, so the built-in
tiles, which show the palette's colors by their numbers, show them too. A color
the palette has no room for shows as the nearest color it holds, and the build
warns at the font, naming those colors. On the Master System and the Game Gear,
in a program whose scenes number their own tiles, each scene's art takes the
first entries of the background palette and the glyphs the last entries the
program does not set, one for each color of the fonts that no entry it sets
shows, from entry 2 on, the same in every scene, so an activation keeps them;
a transparent pixel shows each scene's own entry 0, which is never the one
color of a font drawn in a single color while the scene's art offers another; a
scene whose declared `backgroundcolor` is that color warns, naming the scene and
the font. On the NES, in a program
whose scenes number their own tiles, each scene colors its palettes with its own
art and the glyphs take no entry of them: each color of a font shows as the color
of the palette painted for that matches it or, failing one, the nearest, with
the warning, so the scenes' tiles keep their colors. The exception is a font the
HUD prints under a camera that scrolls the map, whose split shows palette 0
(#3478): every scene keeps that font's colors in the first entries of its
palette 0, up to the three it has, before its own art, so the HUD's text always
reads. When the scene's colors no longer fit beside them, it merges the shades
that cost it least, and the build names each shade it merged for the HUD and the
color it shows as.
`Text.Print` does not draw in a program that builds a scene with `Scene.Map`,
whose tile numbers leave its glyphs no place, and the build says so at the
print. Text writes the background, so a scrolling scene carries it along: a
`Text.Print` outside the HUD's rows, under a camera that a call moves, drawn
with the setup or at run time, does not stay at the screen cell it names on any target. It moves with the
scene, may show cut, off the screen or not at all, and the columns and rows
the camera writes next cover it, so the build warns at the print (RS2014) and
names what to write instead (#4014). In a program that covers the scene
(`Scene.Cover`), a print made while the scene is covered writes the page at
the screen cells it names; whether a print runs covered is known only at run
time, so the build does not warn there, and a print it makes uncovered shows as
above. Over a scrolling scene, show text in a box, `Scene.Cover(rows)` (see
[A dialogue box](#a-dialogue-box)), in the HUD with `Hud.Print`, or with sprites.
Beside it, what exists is tiles and sprites:

- `Tilemap.Set(x, y, tile)` at run time (a non-constant argument, or a call outside the setup) writes a background cell
  at the next frame boundary (see [Static tile setup](#static-tile-setup));
  `Tilemap.Fill` is setup-only with constant arguments, so write a run of cells
  with `Tilemap.Set`. In a scene, the tile is the number of a tile of the active
  scene's tileset, from 0, as Tiled shows it, so the glyphs are tiles you draw in
  it, which need not appear in the map. `Set` writes the background plane and
  leaves the scene's own tiles as they are: a scrolling background carries the
  cells with it.
- `Sprite.Draw(asset, x, y, frame)` draws a frame chosen at run time, so an
  Aseprite file of ten 8x8 frames, one digit each, shows one digit per draw. Sprites
  stay put while the camera moves, and are the way to place a score over a
  scrolling scene. Draw it every tick (see
  [Logical sprites and animation](#logical-sprites-and-animation)).

To show a score over a scrolling scene, keep it as digits in `u8` variables that count
0-9 with a carry, not as one number split with `/` and `% 10` each frame, and
draw one sprite per digit. Letters work the same way with a larger sheet. Text
and numbers in a game whose screen stays still are `Text.Print`.

#### Numbers in text

Interpolated text prints numbers between its constant parts, in the language's
formats (see "Interpolated text" in the language reference):
`{score}`, a width `{score,5}` (right-aligned) or `{score,-5}` (left-aligned),
padding zeros `{score:D6}` and hex digits `{flags:X2}`:

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789LV");

void Main()
{
    Video.Init();
    u8 level = 1;
    Text.Print(Ui, 1, 1, $"LV {level}");
    while (true)
    {
        Input.Poll();
        if (Input.WasPressed(Button.A))
        {
            level += 1;
            Text.Print(Ui, 1, 1, $"LV {level}");
        }

        Video.WaitVBlank();
    }
}
```

A hole of a `u8`, `u16`, `i8` or `i16` takes the cells of its widest form:
the digit count of its proven value range (a constant, a mask, a modulo by a
positive constant such as `hp % 10`, an enclosing `if` range check, or a counted
loop variable) in the hole's base, plus 1 for `-` when a signed decimal range
can be negative — falling back to its type's full width when no tighter range is
proved (3 for a `u8`, 4 for an `i8`, 5 for a `u16` and 6 for an `i16`, 2 and 4
in hex) — or its alignment or padding when wider, and blanks the cells
its value does not fill. The hole itself must be the proven expression (such as
`{hp % 10}` or a local narrowed by an enclosing `if`): a `let` bound to a
masked or modulo value falls back to its type's width unless an `if` narrows it.
So `$"LV {level}"` shows `LV 10` and then `LV 9`
with no digit of 10 left over, and the text after a number keeps its place.
Text with numbers always prints at run time, in setup too, as constant text
does inside a loop, and its digits are worked out on the CPU by subtracting
powers of ten, with no division. The font needs the characters the hole can
show: the digits of its radix, `-` for a signed number and `A` to `F` in hex.
A font that lacks one stops the build at the hole, naming the character; a
space the font lacks draws the blank background, as in constant text. Only the
glyphs of those characters load.

Print a number when it changes, not on every frame: a print writes its cells
at the frame boundaries, at most a vertical blank's writes a frame, and the
CPU time of the digits counts against the game's step. The heaviest
six-cell print, `$"{score:D6}"` of 59999, which subtracts the most (an `i16`
such as `$"{depth}"` of -29999 takes a little less), costs the step, measured
on each target's test machine:

| Target | A six-cell print | Of a frame |
| --- | --- | --- |
| Game Boy | about 20,400 T-cycles | 29% |
| NES | about 4,800 CPU cycles | 16% |
| Master System, Game Gear | about 17,700 T-states | 30% |

A program that prints keeps, beside the cells, the text sink's one instance:
11 bytes for the digits of the number it prints, which the build report lists
among the compiler's storage.

#### Dynamic character buffers in text

Any fixed-size byte array `u8 buf[N]` (RAM or `const` ROM, `N` from 1 to 255,
zero extra storage bytes) prints directly inside `Text.Print` and `Hud.Print`
interpolated strings, with no width or format:

```csharp
u8 row0[18];
u8 bark[16];
u8 cursor[2];
u8 option0[16];

Text.Print(Ui, 1, 14, $"{row0}");
Hud.Print(Ui, 0, 1, $"> {bark}");
Text.Print(Ui, 1, 14, $"{cursor}{option0}");
```

The whole array of `N` bytes is printed in order, one screen cell per byte, so
a print at constant coordinates reserves only its exact cells in kept-cell RAM
(with no whole-screen kept-cell warning) and overwrites any stale glyphs from
earlier prints. Encoding is ASCII: bytes of `0`, bytes outside the font's
trimmed ASCII span `[min..max]`, and ASCII codes absent from the font clamp
uniformly to the blank tile (tile `0`, or the font's `' '` glyph when declared)
before indexing the font's compact ROM lookup table.

Printing a `u8[N]` loads every declared ASCII glyph of the font into
pattern memory, as the build report's `fonts` lists: those glyphs take tiles
in every scene, and, when a print of it can write the HUD's rows, in the
sprite pattern table for a HUD drawn with sprites. While they fit, the build
says nothing more; when a scene's own tiles find no room beside them, or the
sprite pattern table none, the build fails naming the scene and the font, and
says to trim the font to the characters its dynamic text prints need. Under a
scrolling camera on Master System and
Game Gear (`Hud.UsesSprites`), each cell of a `u8[N]` in `Hud.Print`
counts toward the 8-sprites-per-scanline HUD row warning (RS2013), while blank
cells (`0` or space when space is omitted) consume no hardware sprites at run
time.

Because run-time prints drain through each target's VBlank tilemap queue, a
54-cell burst (such as three 18-cell dialogue lines printed together) does not
finish in one frame; measured on each target's emulator, it drains cleanly
while the game keeps stepping on every frame:

| Target | Queue per VBlank | 54-cell text drain (after cover blanking) |
| --- | --- | --- |
| Game Boy | 18 cells | 3 VBlank frames (`18 -> 36 -> 54`, ~50 ms at 60 Hz) |
| Master System, Game Gear | 18 cells | 3 VBlank frames (`18 -> 36 -> 54`, ~50 ms at 60 Hz) |
| NES | 8 cells | 7 VBlank frames (`8 -> 16 -> 24 -> 32 -> 40 -> 48 -> 54`, ~117 ms at 60 Hz) |

On Mega Drive the queue takes 64 cells, or 48 in a program that collects or
changes tiles, so the same text needs one or two.

#### Icons in text

An icon is a picture that text shows in one cell, beside its characters and
numbers: a face beside the lives, a coin beside the coins. Declare it with
`Icon.Asset` and write it as a hole, with no width or format:

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789");
IconAsset Face = Icon.Asset("face.png");
IconAsset Coin = Icon.Asset("coin.png");

void ShowStatus(u8 lives, u8 coins)
{
    Hud.Print(Ui, 1, 0, $"{Face} {lives}");
    Hud.Print(Ui, 1, 1, $"{Coin} {coins:D3}");
}
```

The image is one 8x8 picture; a target variant beside it, such as
`face.nes.png`, replaces it on that target, as for a font, and an image of
another size or a missing one stops the build at the declaration. The icon
shows as a glyph of the font that prints it: it loads beside the font's
glyphs, only when a print shows it, and its colors go through the palette as
the font's do. A font prints any declared icon, and an icon two fonts print
loads with each. A field, local or parameter of type `IconAsset` holds one of
the declared icons, so a face can change with the game: assign it in an `if`
(`if (lives == 0) { face = Sad; }`), since an icon chosen with `?:` is an error,
as for every asset. The build report's `fonts` lists, for each font, the icons
it loads (`icons`) among its glyphs.

### Random numbers

`Random` is a source struct over two bytes of state that the game owns, like any
other fixed local or field. It draws the 16-bit xorshift
`x ^= x << 7; x ^= x >> 9; x ^= x << 8`, which visits every non-zero state once
in 65,535 draws. The same seed and the same mixed bytes draw the same sequence
on the Game Boy, NES and Master System, so a functional test can replay a game
from its seed. There is no hidden global generator: declare one `Random` per
independent stream and pass it by `ref` to helpers that draw from it.

```csharp
void Main()
{
    Random rng;
    rng.Seed(0x2A5D);
    u8 frames = 0;

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        frames++;
        if (Input.WasPressed(Button.Start)) { rng.Mix(frames); }

        u8 column = rng.Next(10);
        // ...
    }
}
```

| Signature | Semantics |
| --- | --- |
| `Random rng;` | Two bytes of fixed state. Seed it before drawing; a zero state, such as zero-initialized storage never seeded, draws the default sequence of `Seed(0)` instead of getting stuck. |
| `rng.Seed(u16 seed)` | Restarts the sequence. Zero selects the default sequence, because the xorshift cannot leave a zero state. |
| `rng.Mix(u8 entropy)` | XORs a byte the game already has into both bytes of the state: a frame counter, the frame a button was pressed on, or a value derived from input timing. The game decides when and what to mix, so a replay that mixes the same bytes draws the same values. |
| `rng.Advance()` | Advances one draw without reading it. |
| `rng.NextByte()` | The next value in `0..256`. |
| `rng.NextWord()` | The next value in `0..65536`; never 0 after a draw. |
| `rng.Next(u8 bound)` | A value in `0..bound`, bound excluded; `0` when `bound` is `0`. |

`Next(bound)` scales a byte draw, `(value * bound) >> 8`, instead of reducing it
modulo `bound`. Each result is reached by either the floor or the ceiling of
`256 / bound` of the 256 byte values, and the values that get the extra share
are spread across the range instead of piling up at its start, as they would
with `% bound`. A power-of-two bound is exact; for any other bound below 16 each
value's share stays within one part in 16 of an even split.

The draws are statement-bodied `inline` helpers, so a draw runs before the
statement that uses it: `enemyX = Enemy.MinX + rng.Next(10);` or
`walkers[i].y = rng.NextByte();` hold the draw in a compiler-owned local, as a
local declared by hand would, and `while (rng.Next(4) != 0)` draws at the top
of each pass. A draw on the right of `&&` or `||` or in a branch runs only
when its condition lets it. A draw that a statement evaluates on each pass of
a `do`-`while` condition is reported: draw it into a local first.

Each call expands inline to byte shifts, XORs and stores over the state, with
no call, table or heap; `Next` adds one multiplication. A literal bound
multiplies by shifts and adds, and a runtime bound runs the 16-bit
multiplication loop. The cost is bounded and varies only slightly with the
state. Upper bounds per call, measured on each target's test machine with the
slowest inputs (the first draw after a zero seed, a bound of 255) and including
one byte store, are:

| Call | Game Boy (T-cycles) | Master System (T-states) | NES (CPU cycles) |
| --- | ---: | ---: | ---: |
| `Seed` | 90 | 80 | 25 |
| `Mix` | 120 | 100 | 30 |
| `NextByte` | 560 | 480 | 130 |
| `NextWord` | 880 | 760 | 210 |
| `Next(literal)` | 900 | 840 | 440 |
| `Next(runtime)` | 1,800 | 1,760 | 950 |

A `NextByte` costs under 1% of a frame on every target (70,224 T-cycles on the
Game Boy, 59,736 T-states on an NTSC Master System, 29,780 cycles on the NES);
a `Next` with a runtime bound costs about 3%. Each expansion adds roughly 80 to
160 bytes of code, depending on the call and the target. The generator keeps
two bytes of state. On NES, the sequence of byte, word and bounded draws in
the storage test also uses six bytes of reusable expression slots, whether
it runs once or is repeated four times. The build report lists fixed slots
under `compilerStorage`. Its CPU estimate charges only work whose multiplicity
the compiler owns, and a source
helper is ordinary user code once it expands. The `GameBoyRandomTests`,
`NesRandomTests` and `MasterSystemRandomTests` suites keep every call within
this table.

### Saved progress

`Save` keeps one value of the game's own, a struct it declares, in
the cartridge's battery-backed RAM, where it stays while the console is off.
The game never names a cartridge, a mapper or an address: because it calls
`Save`, the build selects a cartridge that has the RAM, and the build report
says which and why (`batteryRam`); a program that never calls `Save` builds
the cartridge it built before.

```csharp
struct Progress
{
    u8 hearts;
    u16 gems;
    bool cleared[4];
    Item item;
}

void Main()
{
    Video.Init();
    Progress progress;
    if (!Save.Load(ref progress))
    {
        progress.hearts = 3;        // no save, or a damaged one: a new game
    }

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        if (Input.WasPressed(Button.Start))
        {
            Save.Store(progress);
        }
    }
}
```

| Call | Result |
| --- | --- |
| `Save.Load(ref value)` | Copies the last value stored into `value`, puts back what the scenes remembered when it was stored, and answers `true`. With no save it leaves both as they are and answers `false`. |
| `Save.Store(value)` | Stores `value` and what the scenes remember, which the next `Save.Load` gives back, on this run or after the console was off. The game chooses the moment. |
| `Save.Erase()` | Forgets what was stored: the next `Save.Load` answers `false`. |

The value is a variable, a field or an element at a constant index of a struct type, with any fields the language stores: integers, bools, enums,
nested structs, unions and fixed arrays of them. The save is its bytes, so a
build whose value has another size reads an older save as no save; a build
that keeps the size and changes what a field means reads the old bytes.

A save also holds what the scenes remember (see
[Remembered cells](#remembered-cells)): the chest the game opened and the gem
it took are in the same store as the gems it counts, with no line of the
game's, so a save never holds a count from one moment beside a world from
another. A store holds the cells as they are at that moment, the collectibles
taken in the scene the game is in included. A load puts the scenes' memory
back, not the picture: the scene on screen stays as it was drawn, so the game
activates the scene it continues in after a load, and that activation shows
the saved cells. A game that loads before its first `Scene.Activate`, as one
that continues at power-on does, needs nothing else. `Scene.Forget()` after a
load starts the world new and keeps the value. The scenes' memory adds one
byte to the save for each remembered cell the build keeps, at most 64, and one
for each 8 remembered spawns ([Remembered spawns](#remembered-spawns)), after
the value's bytes, which costs a store and a load what a byte of the value
costs; a program whose scenes remember nothing stores the value alone. A
build whose maps mark another number of remembered cells, or of bytes of remembered spawns, reads an older save
as no save, as a build whose value has another size does, also when the value
grew by the bytes the cells shrank by; a build that moves a remembered cell
and keeps their number reads the old bytes.

A load never gives a value that was not stored whole. The RAM holds two copies
of the value, each with a mark, the value's size and a checksum. A store
writes the copy that is not the newest and sets its mark last, so a console
switched off in the middle of a store keeps the save before it. A cartridge
never saved to, whatever its RAM holds, and a save with a damaged byte load as
no save. The cartridge RAM is closed outside a `Save` call except on Mega
Drive, where it has its own address range, and on
a NES build whose volatile work storage shares the cartridge's 8 KiB PRG-RAM
(`$6800-$7FFF`), where `$A001` stays enabled from bootstrap (#4234).

A store reads back every byte it writes to compute the checksum, in library
source. On Game Boy a store of 41 bytes takes up to 27,550 T-cycles, under half a frame. Allow more than a frame for 120 bytes. Save at a moment that can lose a frame, such as a door or a
menu, not every frame. The program's first `Save.Load` or `Save.Store` also
checks both copies, twice that; a load after it only copies the value.
`GameBoySaveTests` keeps a store within this bound; on the Master System, the
Game Gear and the NES a store of 41 bytes keeps the game's step on every frame
(`MasterSystemSaveTests`, `NesSaveTests`). `Save` adds about 1.1 KiB
of code and 6 bytes of RAM to a program that calls it.

A value that does not fit a copy is an error at the value the game stores,
with its size: each copy takes half of the cartridge RAM less 6 bytes — 4,090
bytes on Game Boy, Master System, Game Gear, Mega Drive and Save-only NES builds (8 KiB
cartridge RAM), or 1,018 bytes on a NES build whose volatile work storage
shares the 8 KiB PRG-RAM (2 KiB `Save` partition at `$6000-$67FF`, #4234). The scenes' memory takes its bytes of the
copy after the value, one for each remembered cell and one for each 8
remembered spawns, so in a program whose scenes remember cells or spawns a value that leaves no room for them is an error at the
`Save` call, which names the bytes that pass the RAM's end.

`Save` is source in the library (`save.rcs`) over the target's cartridge RAM
hardware work (`battery_ram_out`, `battery_ram_in`, `battery_ram_read`,
`battery_ram_write`, `battery_ram_bytes`). On Mega Drive
the cartridge maps 8 KiB of SRAM at odd addresses starting at `$200001`.
The Game Boy has it, with an MBC1 cartridge of 8 KiB of battery-backed RAM,
and so do the Master System and the Game Gear, whose program that saves gets
the Sega mapper whatever its size and uses 8 KiB of its cartridge RAM
as its build report says, and the NES, whose program that saves gets the MMC3
with 8 KiB of battery-backed PRG-RAM whatever its size: with the target's
four-screen nametables that is no stock Nintendo board, though emulators and
flash cartridges run it.

The value's place must be known when the game is compiled: an element chosen
by an index that is not a constant (`Save.Store(bolts[i])`) is an error that
says to copy the element to a local first. `Save.Erase` clears the first copy
and then the second, so a console switched off between the two writes can
leave the save stored before the last one.

## Capability Requirements

Validation happens before target emission and covers both individual calls and
aggregate frame budgets. Control-flow alternatives are not charged as if every
branch ran together.

| Area | Required capability |
| --- | --- |
| Scene/camera | Supported axes, map shape, resident/streamed world limits, and tile/attribute write budgets. |
| Sprites | Size mode, transforms, palettes, total OAM pieces, and known scanline pressure. |
| Animation | Valid frame indexes/durations and target video-safe update budget. |
| Audio | Supported resource format and channel policy. |
| Actors | Fixed `ActorSlots` capacities in user RAM (`user-storage`, falling back to `user-locals` when full); the sprites an actor's `Draw` submits count as draws in the pool's bands. |
| Collision | Active scene data and the requested target query capability. |
| HUD | Fewer HUD rows than the screen has; on the Master System and the Game Gear, at most 8 rows under a camera that scrolls the map, where the HUD is sprites. |

## Target Support

The table gives the Game Boy and the NES. The
Master System and the Game Gear support every area in it but
`Scene.TileFlagsAt`, with four palette slots as the NES;
[World limits per target](#world-limits-per-target) gives their figures.

| Area | Game Boy | NES |
| --- | --- | --- |
| Frame/input/audio | Supported. | Supported. |
| Word camera X/Y and streamed Tiled scenes | Supported. | Supported through two- or four-screen buffering and automatic mapper selection, within the limits of the NES (no scene taller than 60 rows under a camera that moves vertically or a packed one that moves horizontally, and a band that is not static only in a scene at most 30 rows tall or one the camera never moves horizontally over). |
| Typed logical sprites | Supported. | Supported, with NES palette overlays. |
| Logical palette slots | Background `0`; sprite `0..1`. | Background and sprite `0..3`. |
| Native Tiled animation | Supported. | Supported. |
| `ActorSlots`, Tiled spawns and contact queries | Supported. | Supported. |
| Tiled triggers (`Triggers.Update`) | Supported. | Supported; a door's scene switch keeps the NES limits on activated scenes, such as a background of at most 256 tiles per scene and at most 255 scenes. |
| Collectibles (`Scene.Collect`) | Supported, plain or packed, also in scenes whose rows the camera streams, and in scenes wider than 256 columns of 8x8 cells; a scene at most 256 tiles tall, as on every target (#2294, #1691). | Supported in scenes the camera scrolls sideways, plain or packed, wider than 256 columns of 8x8 cells too; also in a scene the camera scrolls vertically, within the camera's own limit on the scene's height (#1520). |
| Changing tiles (`Scene.SetTile`) | Supported, plain or packed, also in scenes whose rows the camera streams; a scene at most 256 tiles tall, as on every target (#1691). | Supported in scenes the camera scrolls sideways, plain or packed, or fixed scenes, without an animation that rewrites runs, and with several background palettes on 16x16 cells on the attribute grid over every kind of scene (#3709, #3996); also in a scene the camera scrolls vertically, within the camera's own limit on the scene's height (#1520). |
| Scene AABB (`Scene.AabbTiles`, `Scene.AabbHitTop`) | Supported. | Supported. |
| Generic `Scene.TileFlagsAt` | Supported. | Not supported. |
| Covering the scene (`Scene.Cover`) | Supported, with no frame without a picture. | Supported over every kind of scene, with at most 4 and 15 frames without a picture (#3747, #3974). The Master System and Game Gear cover a scene, with at most 4 and 10 frames without a picture (#3746, #3942). |
| A dialogue box (`Scene.Cover(rows)`) | Supported, above the HUD, with no frame without a picture (#3704). | Supported over every kind of scene, on the scene's cell grid, a column a frame, with no frame without a picture (#4013, #3996). The Master System and Game Gear build it over every kind of scene, on the scene's cell grid, a row a frame, with no frame without a picture (#4012, #3996). |
| Camera-relative collision | Supported. | Supported. |
| Vertical repeat (`Scene.RepeatVertically`) | Supported on the raw camera path. | Supported when the height divides 60 rows, through the four-screen nametables. |
| HUD (`Hud.Print`) | The window layer, under any camera. | The screen's last background rows, under a camera that does not scroll the map; a split of the screen, on an MMC3 cartridge, under one that does. |
| Screen effects (`Screen.Play`) | Supported, three levels to black. | Supported, four levels to black. |
| Sprite effects (`effect:` of `Sprite.Draw`) | `Blink`, `Flash` and `Glow`, in the sprite palette no draw uses; without one, `Flash` and `Glow` draw as `Blink`. | `Blink`, `Flash` and `Glow`, in the sprite palette the placed draws leave unused; without one, `Flash` and `Glow` draw as `Blink`. |
| `Random` | Supported. | Supported. |
| Saved progress (`Save`) | Supported: an MBC1 cartridge with 8 KiB of battery-backed RAM. | Supported: the MMC3 with 8 KiB of battery-backed PRG-RAM and four-screen nametables, which emulators and flash cartridges run and no stock board is. |

### What Mega Drive does not support

The build stops at these calls:

- `Scene.Column`, `Scene.Flags` and `Scene.Map`: load a Tiled map with
  `Scene.Load`, or use `Scene.Strip`;
- `Scene.RepeatVertically` and `Scene.RepeatHorizontally`;
- `Scene.TileFlagsAt`, which only the Game Boy has;
- `Palette.Set`: use `Palette.Background` or `Palette.Sprite`;
- `Camera.SetLookahead`, `Camera.SetFollowWindowX`, `Camera.SetFollowWindowY`
  and `Camera.SetFollowBottomLock`: use `Camera.SetFollowProfile` or
  `Camera.SetFollowWindow`.

Its build report has no `sprites`, `fonts` or `hud` section, and it writes no
capacity report.

### Mega Drive limits

- Sprites, map and window share 1,535 patterns of 8x8 and four palettes of 15
  colors plus the transparent one.
- An animated tile is at most 4 cells of 8x8.
- `Scene.Collect` and `Scene.SetTile` redraw up to 16 cells of 8x8 in a vertical
  blank between them, such as four 16x16 coins. As on the other targets, what
  finds no room stays for a later call, and a scene keeps at most 25 changes.
- `Tilemap.Set`, `Tilemap.Fill` and `Tilemap.SetScroll` draw a board on a plane
  of 256x256 pixels, in a program without a scene.
- `Scene.Strip` scrolls vertically only, and has no tile queries, `Camera.Y` or
  `Camera.ScreenY`.

## Failure Modes

Unsupported combinations fail with target diagnostics before emission. Typical
causes are an unavailable collision query, a sprite/palette budget
overflow, a Tiled spawn or trigger object that
does not fit the game's type, a collectible tile without a replacement or in a scene
its target cannot redraw, a `Scene.SetTile` name no scene holds, an asset selector used other than as a handle,
or an asset form not implemented by the selected target. Diagnostic wording is tested with the owning compiler
behavior; this reference does not duplicate every message.

Raw calls such as `Scroll.Set` and direct palette writes
(`Palette.Set`) are target-intrinsic escape hatches. Their existence is not
portable SDK support. `Tilemap.Set` and `Tilemap.Fill` are Portable2D
declarative descriptors lowered through target ports, but remain static setup
rather than a runtime world-mutation API (a run-time `Tilemap.Set` writes the
background plane at the frame boundary on every target, numbering its tile by
the active scene's tilesets, but leaves the scene's own tiles as they are);
`Scene.Collect` and `Scene.SetTile` are the portable runtime changes of a
scene's tiles.

## Minimal Game Boy/NES Example

```csharp
SpriteAsset Marker = Sprite.Asset("marker.png");

void Main()
{
    Video.Init();
    Scene.Column(0, 1, 2, 3, 4);
    Scene.Column(1, 2, 3, 4, 5);
    Scene.Flags(0, 0, 0, 1, 1);
    Scene.Flags(1, 0, 0, 1, 1);
    Scene.Map(2, 10, 4);

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        Camera.SetPosition(Input.HoldTicks(Button.Right), 0);
        Camera.Apply();
        Sprite.Draw(Marker, 72, 72, 0, false, 0);
    }
}
```

Build the same project with `--target gb` or `--target nes`.

## Managed audio

With `Game.Run`, reachable Music/Sfx Play or Stop operations select audio
initialization before Start and maintenance after Draw, before input and Update.
Imports and unreachable helpers do not select this service. Extra managed follow
waits keep audio moving without additional gameplay callbacks; existing target
streaming/audio ownership remains. Explicit manual Audio.Init/Update are
incompatible with the managed cycle.

## Optional kinematic source library

RetroSharp.Kinematics 1.1.0 composes
`Scene.AabbTiles` into an editable fixed 16×16 controller with explicit input,
world limits, signed velocity, inertia and variable jump. It is independently
versioned source; camera, frame timing, drawing and audio stay with the caller.

The source library also supplies `HorizontalMotion.Step` for an inertial
running profile. It uses camera-relative X probes with the
caller's sprite width, scene probe Y and explicit input/ground state; no game
input, camera update, animation or target runtime is moved into the library.

`PlatformerRules` supplies editable horizontal and vertical tuning for that
profile. `VerticalMotion` owns sixteenth-pixel Y state, gravity, tile landing,
ceiling response and jump/bounce selection. Advance and tile resolution are
separate so dynamic support can resolve between them without duplicating the
vertical integration algorithm.

`WalkerMotion`, `FlyerMotion`, `PatrolMotion` and `ChaserMotion` are enemy
behaviors as pieces an `ActorSlots` actor embeds, and `Cadence` acts every N
steps for them or for the game itself; see "Enemy behaviors as source pieces".

`ClimbPiece`, `SpringPiece` and `SpikesPiece` are climbing, springs and spikes
for a `KinematicBody` over the game's tile kinds; see "Tile pieces" below
"Tile kinds".
