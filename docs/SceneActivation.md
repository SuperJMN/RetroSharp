# Scene Activation

Status: active contract; shared tracer and Game Boy, NES, Master System, Game Gear and Mega Drive runtime adapters.

This document owns the target-neutral contract for independently declared scenes
and explicit stage activation. Target placement, banking, mapper state,
video-memory uploads, caches, and commit mechanics stay private to each target
adapter.

## Source Contract

```csharp
SceneAsset Stage1 = Scene.Load("maps/stage1.tmx");
SceneAsset Stage2 = Scene.Load("maps/stage2.tmx");

Scene.BeginActivate(Stage1);
while (!Scene.AdvanceActivation())
{
    Video.WaitVBlank(); // The game owns frame pacing, input, audio, fades, and pause policy.
}
```

`Scene.BeginActivate(...)` accepts only a declared compile-time `SceneAsset`
handle. Runtime values, paths, string ids, and handles for other resource kinds
are invalid. It starts a fresh activation of the authored scene; returning to a
previously used handle does not restore runtime simulation state.

`Scene.AdvanceActivation()` performs at most one target-bounded quantum. A
target may wait for its vertical blank before committing (Game Boy waits while
the LCD is on and LY < 144), so the portable loop is
`while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }`. It returns `true`
only after the target atomically commits the new active scene. Until that
commit, gameplay observes the previous scene consistently. The operation does
not poll input, advance gameplay or audio, restart music, or select a target
bank exposed to source.

There are deliberately no progress values, completion or cancellation calls,
transition tokens, runtime paths or heap objects. On Mega Drive, one advance
waits for vertical blank, disables the display and loads the requested
room in full. It waits for a new blank to show the completed picture
unless the SDK holds the display for restoration or camera placement.
See [Mega Drive rooms](MegaDriveTarget.md#tiled-rooms).

## Startup Rule

- Exactly one declared `SceneAsset` retains the existing startup behavior and is automatically active before `Main`.
- With two or more declared scenes, declaration order does not choose an active scene. Source must begin the initial activation before using scene-dependent gameplay operations.
- Audio is cartridge/game state, not scene-owned state.

## Shared Tracer

`TargetFrontendPreparation` preserves all typed scene declarations in source
order as `WorldAssetDeclaration` values backed by their existing
`SdkResourceHandle`. It also collects `BeginActivate` and `AdvanceActivation`
into its own `SdkWorldActivationProgram`.

Portable2D declares the scene-activation operations on its plugin
(`RetroSharp.Portable2D.WorldBeginActivate`, `WorldAdvanceActivation`,
`WorldIsActive`, `WorldIsActivating`, `WorldPrepared`, `WorldCommit`,
`WorldHold`, `WorldShow`, `WorldPlace` and `WorldDisplayFrames`) rather than in the target intrinsic catalogs:
`WorldBeginActivate`, `WorldAdvanceActivation`, and the compiler-internal
`WorldIsActive` query that guards the Tiled spawn calls of `ActorSlots` pools,
plus four that only the follow camera calls (#1507): `WorldHold`, at
registration, from which on each commit leaves the display off, and which
answers whether the display is off now for the follow's first settle;
`WorldShow`, which turns it back on; `WorldDisplayFrames`, which says whether
frames come while it is off (not on the Game Boy, whose LCD is then off); and
`WorldPlace` (#1509), which moves the target's camera toward the position
`Camera.SetPosition` last asked for without walking the whole way and answers
whether the picture around it is complete. Game Boy lowers them in
`RetroSharp.Sdk.Portable2D.GameBoy` through `GameBoyMachineExtension`,
Master System / Game Gear lower them in `RetroSharp.Sdk.Portable2D.MasterSystem`
through `MasterSystemMachineExtension`, Mega Drive lowers them in
`RetroSharp.Sdk.Portable2D.MegaDrive` through `MegaDriveMachineExtension`, and NES lowers them in
`RetroSharp.Sdk.Portable2D.NES` through `Portable2DNesExtension` over
`NesMachineExtension`, leaving no scene-activation types or lowering switches in
`RetroSharp.GameBoy`, `RetroSharp.MasterSystem`, or `RetroSharp.NES`. The
activation collector records `WorldShow` as
`SdkWorldActivationProgram.HoldsDisplay`: only such a program emits the hold
byte's tests. Such a program that needs no activation adapter (one scene, no
activation call: `HoldsBootDisplay`) boots with the display off, for the follow
to show its one scene (#2370): the hold byte then says the boot holds it, the
first frame wait outside the follow's settle shows the display and releases that
hold, a camera restart leaves the display off while the boot holds it, and
`WorldHold` claims it, turning the display off safely whatever turned it on
before, and answers true, so no frame wait shows it before the follow's show.
Elsewhere `WorldHold` answers false, except on the NES in a program that
activates scenes (see the NES adapter below). Scene operands are `AssetRef` values,
never a scene name string; Portable2D binds them to its `world_load` resource (its
manifest's requirement-effect bindings), not the target's catalog. A target
without a runtime adapter fails multiple typed scenes or activation operations
with an explicit missing-adapter diagnostic before target scene materialization
or emission.

All five targets lower these operations, except `WorldPrepared` and
`WorldCommit`, which only NES needs and lowers: it publishes a finished transfer
at the next NMI.

## Actor Ownership

A game-owned `ActorSlots` pool filled by `pool.SpawnLayer` or
`pool.SpawnWindow` (`Portable2DActors.md`, "Spawning from Tiled") is reset
by the document Portable2D's game analyzer generates, not by the target adapters,
which reset no actor state at their commit. Only `Game.Run` resets it: the
pool resets when the activation completes, where `Game.Run` first sees the
commit: in a game that follows a target, in the follow's frame before the
camera settles; otherwise at the start of the first frame Game.Run draws after
it. Either is after the commit and before any `Draw` sees the new scene, and a
game that implements `ISceneLoaded` is told right after the reset
(`ManagedGameCycle.md`, "Managed scene changes"). The pool's slots therefore
hold their old actors until then; no `Draw` or `Update` runs in between. A game that runs its own loop, activates a
scene and fills a pool from Tiled is a compile error that names the
activation's line and says to run the game with `Game.Run`, hold the pools in
fields of the game and request the scene with `Scene.Activate` (#2704).

A pause or inventory screen that returns to the same moment is therefore not a
scene: `Scene.Cover()` shows a page over the active scene and activates
nothing (`Portable2DText.md`, "Covering the scene", #3705). A scene request
made while the scene is covered uncovers it.

Spawn calls do nothing while an activation is pending. With
multiple scenes each spawn call names its scene by its `SceneAsset`, a map
path is a compile error, and the call runs only while `Scene.IsActive` holds
for that scene.

## Activation Behind A Selector Or A Trigger

`Scene.Activate(scene)` and `Scene.BeginActivate(scene)` take a `SceneAsset`
parameter, so they also take a `SceneAsset` field, local or parameter, an
asset selector (`RetroSharp.Language.md`, "Asset selectors"). The language
lowers the scene's request inside them, the one call that names the scene, to
a chain of compares over the declared scenes before anything else reads the
program, each branch an ordinary request of one declared scene, so the
activation collectors, the managed-scene policy and every target adapter see
only activations that name a scene; what the activation does before the
request, such as the scenes' memory's hold, is compiled once for the call, not
once per declared scene (#3750). A call that names a scene decides the chain,
as any constant does.

A Tiled trigger handler (`Portable2DActors.md`, "Triggers from Tiled"), such as
a door's `OnInteract`, may request an activation: under `Game.Run` it runs from
the `Update` that calls `Triggers.Update`, as an activation written there would,
and what that `Update` does after the call follows the same rule
(`ManagedGameCycle.md`): return, or guard scene-dependent work with
`!Scene.IsActivating()`. The code the SDK generates for the triggers checks
`Scene.IsActivating()` before each object, so once a handler
asks for a scene the remaining triggers wait for the next frame, and the
triggers of the other scenes, each of which runs only while its scene is
active, do nothing. The inside state that `OnEnter` and `OnExit` keep clears
while an activation is pending or its scene is not active.

Automatic camera follow, which runs under `Game.Run`, does not change where an activation
may be: the game's methods, a trigger handler, an actor's method or a helper
function request it alike, as `samples/tiled-triggers` does from its door's
`OnInteract`. `Scene.Activate` only records the request; Game.Run's frame tick,
which runs before Game.Run loads the requested scene, sees it pending, so no
request is missed wherever it was made. When the new scene commits, the tick
sets the camera bounds to the now active scene's `Scene.Width()` (one constant
when every scene is as wide, else one `Scene.IsActive` test per scene of
another width, once per commit) and
centres the camera on the follow target before `Draw` and `Update` run again.
A program with automatic follow shows each scene itself (#1507): once
`Camera.Follow` is registered (it calls the internal `WorldHold`, which sets a
byte of the target's activation state), a commit leaves the display off, the camera moves to the follow target unseen,
and only then does the display come back
on, at the top of a vertical blank on the Master System, the Game Gear and the
NES, with the scroll the last camera frame set. The settle requests the target
and calls `WorldPlace` (#1509), so the camera does not walk from the scene's
start to a far entry: the Master System and the Game Gear place their camera on
the target, on both axes, and write the name table it holds there (#3331); the
Game Boy's packed camera jumps
to a column short of the target, from which the rest of the walk writes every
column the picture shows there; the NES repeats its camera's walk several times
a frame, and a camera that keeps a lead goes to the target's column and writes
its screen from the program (#3429); and the settle presents frames, unseen,
until `WorldPlace` answers that the picture is complete. The Game Boy walks with the LCD
off and waits for no frame, since none comes while it is off: every frame wait
of such a program, and the packed camera's wait for a vertical blank, return at
once while the LCD is off. No frame ticks its music then either, so a commit
the follow holds routes no channel to the speakers (NR51) from its start until
the show restores them, and no note hangs through the change. The first picture of the new scene therefore already
has the camera on the target, and the sprites appear with the next frame.
A follow program without activation starts the same way (#2370): its boot
leaves the display off, its first settle places the camera on the target
unseen, and the follow's tick shows the scene once it has presented the
game's first `Draw`, so the first picture has the camera on the player and
the player's sprites. A camera placed with `Camera.SetPosition`, `Camera.SetX`
or `Camera.SetY` before `Camera.Follow` settles unseen to that placement instead
of the target, shows that place in its first picture with the first `Draw`'s
sprites, and then walks from there to the target while the game runs (#3013).
Programs without follow keep the commit that turns the display back on itself.
On NES the scenes behind a selector meet the same limits as any activated scene
(below).

## Game Boy Runtime Adapter

Game Boy compiles every declared `SceneAsset` independently, then gives it a
target-private runtime id, an aligned coordinate origin in the combined
`WorldPack`, and a distinct 32x32 tilemap blob. A ROM-only cartridge keeps those
blobs inline. For MBC1, each resolved, non-empty, full 1,024-byte world-tilemap
entry with exactly one matching activation transfer is placed in deterministic
plan/runtime-id order by bounded next-fit: a contiguous eligible run starts on a
fresh bank, adjacent maps share that window while they fit, and the next map
rolls to a fresh bank. An entry that is partial, multiply consumed, unmatched,
oversized, or otherwise ineligible retains the historical exclusive bank
placement. The policy changes only ROM placement; source still sees neither bank
numbers nor combined-pack coordinates. The camera X the runtime keeps is in
combined-pack pixels, so the camera word that `Sprite.DrawWorld` and
`Camera.Follow` read takes the active scene's origin off it when a scene starts
past the pack's first column (#1527), as `Camera.SetPosition` adds it. The
camera walks the active scene's columns: past either of its edges the screen
shows, and the box queries read, that scene's columns again, never those of the
scene beside it in the pack, and a camera set up after a scene activates, as
`Camera.Follow` sets up its own, starts at that scene's origin (#1786, #1510). A
scene narrower than the screen, or than the 32 tilemap columns a camera that
writes columns ahead holds, shows a column at more than one place: a tile
`Scene.Collect` or `Scene.SetTile` changes is redrawn at each, in the columns
and the rows the camera streams, and `Camera.AabbTiles` past the active scene's
edge reads the changed tile there, as `Scene.AabbTiles` does. The build refuses
a cell whose places would overflow the redraw queue or a streamed row, and says
how to make it fit; a streamed row's list holds every cell its own span fills,
also one that crosses a wide scene's edge (#1915), and every write that joins it
from a column the camera's cursors hold or from a column's list beyond that
span, because the packed camera's list holds one write for each of the 32
columns of the tilemap row it fills and so cannot fill (#2102). The unpacked
camera's list holds at most 16 writes, the most its vertical-blank budget
admits, and takes the writes of its span's window (21 columns, 23 while the
camera streams diagonally); the build's limit on a window's collected and
changed tiles bounds those. A write that a cursor or a crossing column joins
from outside that window is not bounded by the build: a runtime probe at 1, 2
and 4 px a frame, diagonal and in the four directions, over active and inactive
scenes 28 to 40 columns wide, never dropped a write (the most entries seen was
6, against the 8 the build allowed for that configuration), but a window at its
exact limit with one more such write is not excluded, so a dropped redraw stays
possible in principle (#2104). Every scene numbers its own background tiles
from the same first tile, after the glyphs of the program's fonts, and its
activation loads them over those of the scene it replaces (#3702;
`GameBoyTarget.md`, "The tiles of each scene").

`Scene.BeginActivate(handle)` replaces any pending request, including one for
the same scene, so the next successful advance starts the authored scene again.
`Scene.AdvanceActivation()` returns `false` without changing the active scene
only when no scene is ready to commit. With the LCD on and outside VBlank it
waits until VBlank (LY >= 144) before committing; with the LCD off it commits at
once. In the safe window, one fixed-size commit quantum temporarily disables the
LCD, uploads the selected scene's own tiles and its 32x32 tilemap, resets camera
origin/bounds/stream cursors, packed-world and collision caches, palette/tileset
provenance, then writes the active scene id and restarts that scene's animated
tiles, whose timers the restart selects by it. While the LCD is off it also empties the OAM and, when the program
draws sprites, the OAM shadow: no
frame after the display comes back shows a sprite of the previous scene, however
long the game's first step takes before its next frame wait, and that wait
publishes no draw made before the commit. It restores the prior MBC1 bank and
LCD state before returning `true`; once automatic follow is registered it leaves
the LCD off, silences the speakers (NR51) from the commit's start, and the
follow's settle restores the saved LCDC and NR51 once the camera is on the
target; music or an effect that routes the channels meanwhile sets the routing
the settle restores instead of NR51. It never calls input, audio, gameplay, or
VBlank helpers.

Game Boy has one activation helper for every cartridge layout: a pointer table
in the fixed bank (the only bank of a ROM-only cartridge) leads to one immutable
descriptor per scene (its state, then its transfers as length, source bank on
MBC1, source and destination, ended by a zero length), and one shared routine
copies the transfers and resets the target state. It keeps the entry labels and
call ABI, adds no RAM, frame work, lifecycle state, or source-visible banking,
and its code does not grow with the number of scenes; each scene adds one
descriptor. A helper that does not fit the fixed bank is the fixed-bank capacity
error (#2425).

The MBC1 completion fixture measures the LCD-off core from its LCDC disable
write through active-world publication and enforces a conservative bound of
150,000 DMG T-cycles. The 700,000-cycle figure is obsolete: it was measured
while the compact descriptor parser incorrectly treated SM83 `LD E,(HL)` and
`LD C,(HL)` as post-incrementing, which skipped descriptor fields and did not
perform the complete tilemap upload. With the corrected parser and the sprite
clear, the 2-bank packing candidate measured 111,864 T-cycles for both the
co-packed and the rollover activation, 8,680 of them emptying the OAM, its
shadow and the draw marks that #1684 later removed (so the clear is now a little
shorter); the full-map 17-bank control runs the same helper. The fixture fills
an `ActorSlots` pool from Tiled spawns in all 17 scenes and verifies the target
reset-before-publication order, descriptor/camera/palette/tileset/animation
state, bank and LCD restoration, and safe VRAM/OAM writes. The 17-bank versus
2-bank same-helper placement A/B belongs to the separately resumed #753 packing
work; it is not a #754 selector or placement claim.

Reactivating a scene is authored-fresh: its camera starts at the scene's start (centred over a scene narrower than the
screen on the Master System, the Game Gear and the Game Boy, #3524, #3604, #3603, #3626, and on the NES, #3602, #3611),
its native animations restart at their first authored frame and run, even if the
game had switched them off, `ActorSlots` pools filled from its Tiled layers
respawn from authored data, but for the defeated spawns Tiled marks `remembered` (#3707), every collectible `Scene.Collect` took is back
(#1444), and every cell `Scene.SetTile` changed shows its authored tile again
(#1502), but for the cells whose tile the tileset marks `remembered` (#3329,
#3480): the scene keeps what the game last drew in each, or that it took the
collectible there, and puts it back into the change list or the taken
collectibles, and onto the screen, at the commit, while the display is held
off, so the cell never shows its authored tile first. Each target
clears the collectible bits, the change list, the queue of redraws and the
camera's edge lists where its activation commits or begins: the Game Boy with
its other reset ranges in the LCD-off commit, the NES in
`Scene.BeginActivate`, the Master System and the Game Gear
in the commit beside the camera reset. While an activation is pending,
`Scene.SetTile` answers `false` and `Scene.Collect` takes nothing on every
target, as spawn calls do nothing (#1515, #1694): a change or a collected tile
made in between would belong to the scene being replaced, and would be lost
where the activation clears it, or drawn into the new scene where the Master
System and the Game Gear copy it over several frames. The new scene starts with
every collectible and no change but its remembered cells; a game asks again once the activation
completes. A managed game is told at build time not to call `Scene.SetTile` or
`Scene.Collect` after `Scene.Activate` in the same callback, as for the other
operations that depend on the active scene.

A save holds what the scenes remember with the game's value (#3744):
`Save.Store` first records the active scene's remembered cells from its change
list and collectible bits and stores the memory after the value; `Save.Load`
reads it back, and the activation the game asks for next skips recording the
pre-load scene and restores the saved cells as any activation does, so the game
activates the scene it continues in after a load.

A run-time `Text.Print` belongs to the screen it is made on (#3293). Where
`Scene.BeginActivate` empties the queue of run-time tilemap writes, on every
target, it also drops the printed cells still waiting to be written; while the
activation is pending, the frame boundary writes no printed cell, reading the
same pending state `Scene.IsActivating` answers from, so a print made then
shows once the commit has written the new scene's tilemap.

The current Game Boy adapter has explicit bounded limits:

- at most 255 declared scenes, each with up to 255 background tiles of its own less the fonts' glyphs, or 127 when sprites and background tiles pass 256 together;
- at most 32 native animated roots a scene, each at most 96 pattern bytes; the frame wait uploads them one root per vertical blank when they do not fit it together (#1707);
- a combined private horizontal `WorldPack` coordinate envelope of 65,535 hardware tiles;
- scenes no taller than 49 hardware rows when source calls
  `Camera.VerticalScrollMax()`, because that public Game Boy result remains
  8-bit; the limit binds only the game's own call: `Camera.Follow` reads its
  vertical limit as a word and follows a target down a taller scene (#2270);
- the existing low-five-bit MBC1 profile, at most 31 switchable banks.

The adapter retains the old automatic startup behavior for exactly one declared scene. Multiple scenes have no implicit active selection.

### How long a change of scene takes

In a program that follows a target the LCD is off for the commit and for the
camera's walk to the target, which waits for no frame. In
samples/top-down-rooms the changes take 3 to 11 frames without a picture: 3
into the hall, where the camera stays at its start, 7 into the field 240 pixels
down, 10 into its far right and 11 into the tower 400 pixels down (#3331).

## NES Runtime Adapter

NES materializes every declared scene as a separate target-private descriptor: its
background CHR working set, its background palette, and the compile-time image of both
nametables, which holds the whole scene. The cartridge must fit all CHR
and descriptor payload; each working set fits 256 tiles, and on MMC3 a descriptor
stays inside one 8 KiB R6 bank. At most 255 scenes and 32 native background-animation
definitions across those scenes are accepted.

A NES program whose scenes all fit the two nametables with one shape (at most 64
columns of 8x8 tiles wide and 30 rows high, starting inside them, and all of one
width, height and stream origin), or whose camera never scrolls them, holds every
scene whole in the nametables: activation uploads that image and the scene never
streams. A program whose camera scrolls scenes that do not fit that way, wider or
taller ones or scenes of different shapes, streams them (#2267): the build pads
each scene's `WorldPack` with empty cells to the widest and tallest scene's
shape (the packs share their tables) and gives each its own PRG banks, which the activation
selects, so the camera and the box queries read the active scene. The activation
uploads the columns the camera starts on, and the follow then places the camera on
its target unseen, as it does in one wide scene. A wide scene and a tall one, such
as 256x30 and 96x40 or 96x60 tiles, switch back and forth this way, with the camera on the
player and the active scene's tiles and collision from the first frame shown
(`NesWorldActivationTests`). "How long a change of scene takes" below gives the
frames the screen stays dark. Past the active scene's right edge,
the screen and the camera boxes count round to that scene's own columns,
as on the other targets: the camera and the box queries wrap at the active scene's
own width (a constant when the scenes share one, a value the activation sets
otherwise), and the activation writes all 64 columns of the camera's ring counted
round at that width. A scene narrower than the screen's 32 columns shows once
instead (#3522): its activation writes the blank tile in the ring's other columns,
the camera's column does not count round at its width, and the camera's boxes find
nothing outside it; in a program whose scenes are of both kinds the activation
keeps in RAM whether the active one shows once. Each activation shows such a scene
centred: under a camera a call moves horizontally from the camera's start, and
otherwise from the image it writes, which holds the start (#3602, #3611). The camera that keeps a lead
walks past such a scene's ends wherever the program asks, over blank columns its
fill prepares outside every scene (#3540). `Scene.Aabb` boxes stop at the active scene's own edge.
As in any NES scene under 64 columns wide, the camera's X stays within one byte,
so it takes 0 to 255, except that a camera that streams no columns in a program
with a scene narrower than the screen keeps it a signed word, from the widest
scene's width less 64 columns, in pixels, to 255 (`docs/NesTarget.md`).

Besides the 255 scenes above, the limits are each scene's, each a compile error that
names the scene and its size:

- a scene kept whole starts inside the screen's 30 rows (stream row at least 0, and
  stream row plus height at most 30), and those scenes share one width, height and
  stream row;
- streamed scenes start at one stream row and keep the limits of a scene the camera
  scrolls alone, over their common shape: the nametables' rows below that row, and
  at most 60 rows (#2289); they have one tile size, and a scene smaller
  than the others has no background layer, which its padding would cover. They animate
  their background through CHR pages or, when few cells animate, by rewriting nametable
  tiles (next item), each scene's own (#2292, #2310). They collect and change tiles as
  one streamed scene does (#3328), and a
  changed or collected cell stays so while the camera scrolls it away and back; a
  `Scene.SetTile` past the active scene's own edges, in its padding, changes nothing and
  answers `false`;
- it animates its background by swapping CHR pages, as runner-lift's grass and
  waterfall do, or, when few enough tiles animate, by rewriting nametable tiles.
  Every scene that animates through CHR pages counts them against the 256 1 KiB CHR
  pages MMC3 addresses, one page for each combination of frames its timers show
  (docs/NesTarget.md).

`BeginActivate` starts or restarts the selected descriptor and asks the next NMI to
blank rendering, at the top of the vertical blank, so a partial nametable is never
shown and the PPU is not turned off while it draws the picture (#3454);
`AdvanceActivation` writes nothing to the PPU until that NMI has blanked it, and the
old scene stays on screen meanwhile. Such a program boots with rendering off, as a
follow program does (#2370): its first frame wait turns rendering on, unless
`BeginActivate` or a follow's `WorldHold` claimed the boot's hold first, so an
activation at start shows no picture before its scene. Its `WorldHold` answers
true: the follow registers in the game's `Start`, before the first frame wait,
while the boot's hold or an activation keeps rendering off. Each incomplete `AdvanceActivation` queues at most
one 32-byte nametable upload; the `NesPhysicalFrameScheduler` admits at most one such
upload in a hardware NMI. Mapper-0 images need 64 upload quanta and the internal
four-screen TVROM profile needs 128. An activation that a registered follow holds
the display for writes 32 chunks a call from the program instead, each straight from
the ROM to the PPU (#1509, #3429): rendering
stays off from the blank until the follow shows the scene, and the NMI owns no
quantum meanwhile, so the four-screen image takes 4 calls, and the call that writes
the last chunk goes on to prepare the commit. While that activation is pending, NES
suppresses `Sprite.Draw` shadow writes and the normal frame-boundary OAM
publication: rendering is blank, so nothing drawn then would show, and an OAM DMA
would take VBlank time from the nametable upload quanta. Gameplay state still executes normally behind the
blank display. The `AdvanceActivation` call that prepares the final commit empties the OAM shadow, and the
final NMI, when it turns rendering on, publishes that shadow by sprite DMA in its own vertical blank: the OAM,
which the PPU does not refresh while rendering is off, is written afresh for the first picture. So no frame
after rendering resumes shows a sprite of the previous scene, however long the game's first step takes before
its next frame wait, and that wait publishes no draw made before the request. One later NMI performs the final commit. The call itself does not wait, poll input, update audio, or
advance gameplay.

On NES the animation of the scene on screen neither advances nor commits from
`BeginActivate` until that final NMI, also when `BeginActivate` names the scene
already on screen: `BeginActivate` sets a pending flag that the final NMI clears.

The final NMI publishes the background palette, resets camera origin and pending
stream state, restarts the selected scene's native background animation, and then
changes collision, runtime-streaming payload, and active-world identity before rendering resumes. That NMI
spends its vertical blank: a frame wait waiting on it returns at the next one. Once automatic follow is
registered it leaves rendering off, and the sprites and rendering to the frame wait and the follow's settle,
which turns rendering on right after a later NMI, once the camera is on the target. Gameplay and audio tick state are
preserved. The compiler bounds that commit, by the scenes and their
animation state, and rejects one that cannot fit the 2,273-cycle NTSC VBlank window. This transition is intentionally blanked rather than
seamless.

### How long a change of scene takes

In a program that follows a target, the frames without a picture from
`Scene.Activate` to the scene's first frame are (#3429):

- 1 for the NMI that blanks rendering, at the top of a vertical blank;
- 4 for the four-screen image, 4,096 bytes written 32 chunks a call, about 21,000
  CPU cycles of a frame's 29,780, so that each frame still ticks the music and
  polls the input (2 for the 2,048 bytes of two nametables);
- 1 for the NMI that commits;
- the follow's settle: the frame it presents before it places the camera, then one
  frame for each call of `WorldPlace` that has work left. A call walks the camera
  up to 128 pixels vertically, which writes nothing, since the nametables hold all
  the scene's rows, or writes 4 columns of 60 rows, at 4,500 to 5,700 cycles each
  (prepared one at a time or in pairs, as the program's frames commit them). It
  stops at about 23,000 cycles, and only the first call of a frame works;
- the show's own wait for the top of a vertical blank, which is the first frame
  with a picture.

A change that leaves the camera where the image has it takes 7 frames. In
samples/top-down-rooms the changes take 7 to 11: 8 into the field 120 pixels
down, 9 into the tower 240 pixels down, and 11 into the field's far right, whose
screen needs 16 columns the image does not hold. A far place in a scene wider than
the nametables needs the 33 columns of its screen and takes up to 14, where
walking there took about 60. `SceneChangeLengthTests` guards the sample at 15
frames, a quarter of a second, and `NesWorldActivationTests` a 256-column scene
at the same.

The commit does not forget that the `WorldPack` was checked at boot: checking it
again took 11 frames after every change, dark when a column was prepared first
and with the game standing still otherwise.

## Master System Runtime Adapter

The Master System and Game Gear activate scenes of any size that start at one
name table row (`MasterSystemTarget.md`); scenes that start at different rows
are a compile error there. When the sizes differ, the activation leaves the
active scene's size in RAM, and the camera and the box queries read it from
there.

### How long a change of scene takes

With the display off the VDP takes writes on every cycle, so a change is as long
as its bytes, not its vertical blanks. In a program that follows a target, the
frames without a picture from `Scene.Activate` to the scene's first frame are
(#3331):

- the activation's copy of the scene's patterns, its name table at the scene's
  start and its colors, 1,024 bytes a call and a call a frame, so that each frame
  still ticks the music and polls the input: a frame for each kilobyte;
- 1 for the commit;
- the follow's settle: the frame it presents before it places the camera, whose
  vertical blank writes the cells the scene remembers, then `WorldPlace`, which
  puts the camera on the target on both axes and writes the name table it holds
  there once, with interrupts off: the 25 rows a camera that streams rows holds
  (19 on the Game Gear), each over its 32 columns, which adds 3 to 4 frames, or
  the columns of a camera that streams only columns, about 2.4. A camera already
  on the target writes nothing;
- the show's own wait for the top of a vertical blank, which is the first frame
  with a picture.

A change that leaves the camera at the scene's start takes 6 frames. In
samples/top-down-rooms the others take 10 on the Master System and 9 on the Game
Gear wherever the player arrives: 240 pixels down the field, 400 down the tower,
at the field's far right. The camera walked down there before, 8 pixels a frame,
and they took 23 to 46. In the original runner-lift game the door into the cave takes 10
and 9, and the door back, about 2,000 pixels into the level, 12 and 11. `SceneChangeLengthTests` guards the sample at 15 frames,
a quarter of a second, on both machines, and `MasterSystemFarEntryTests` checks
the picture against the scene at the entry and in the rows and columns streamed
from it.

## Target Commit Contract

A target adapter may take several calls to `AdvanceActivation()`, but each call
must remain bounded. The final commit must switch visuals, collision, camera
bounds/origin, streaming metadata and caches, native background-animation state,
palette/tileset provenance, and active scene identity together. Before the
display shows the new scene, every target empties its hardware sprite table and
the sprites drawn but not yet published, so no displayed frame shows a sprite of
the previous scene, whenever the game's next frame wait comes. Game-owned actor
pools are reset by Portable2D's generated document, not by the commit (see "Actor
Ownership"). The integration does not introduce heap allocation, object
identity, virtual dispatch, delegates, closures, or function pointers.
