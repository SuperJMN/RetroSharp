# Scenes and tiles

[Portable2D SDK reference](Portable2DSdk.md)

Loading a scene, drawing static tiles, asking what a pixel or a box touches, collecting and changing
tiles, and scenes that repeat.

## Static tile setup

These calls describe initial tilemap setup. They are not a per-frame mutable
scene API; ordinary scrolling games should load a Tiled scene and use the
camera and scene operations.

| Signature | Semantics |
| --- | --- |
| `Tilemap.Set(x, y, tile)` | Declare one initial tile when its arguments are constants and it stands in the setup, at the top level of Main or Start (reached through blocks, scopes, helper calls and the arm a constant condition takes, not inside a loop or another if). With an argument that is not a constant, anywhere else (inside a loop or such an if, in Update or Draw, in a helper called from there), or when a run-time `Tilemap.Set` that may set the same cell comes before it (setup cells are drawn when the program starts, so the later write in source order would lose), set the cell at run time, and every later write of that cell goes by the queue too, a `Text.Print` that writes it included, in source order: the write waits for the next frame boundary, which makes it inside the vertical blank, so the cell shows from the next frame, and the cells set between two frame boundaries are written whole, in one vertical blank, so they show together. The constant writes of a cell that come before the first of its writes that goes by the queue are drawn with the setup, each call of a helper on its own; a `Text.Print` goes by the queue whole when one of its cells does. A frame boundary whose vertical blank has no room left for the whole queue waits for the next one on the Master System and the Game Gear; on the Game Boy, whose scrolling camera must not stop for it, it keeps the queue whole for the next frame boundary or camera application, so those cells show a frame or more later; the NES boundary always has room. A write that finds the target's queue full waits for a vertical blank that empties it, and a program that never waits for a frame writes each cell in the next vertical blank. The same on every target but for that latency (#1806, #1714). In a scene with a tileset, `tile` is the number of a tile of the scene's tilesets, from 0, as Tiled shows it (the tile's gid less one, the tilesets counting on one after another), and the cell shows that tile on every target, whether the scene's map draws it or not; with scenes the program activates, the tile of the active scene. Each scene loads the tiles its map draws and those the program's `Tilemap.Set` and `Tilemap.Fill` name, or every tile of its tilesets when one names a tile that is not a constant; a scene with no room left for them fails the build, naming the tiles. A number past the scene's tilesets, up to 255, shows the target's tile 0; a constant number must lie from 0 to 255, and a number computed at run time is a byte, so a larger or negative one stands for its low byte. In a program of several scenes, the setup's constant `Tilemap.Set` and `Tilemap.Fill` fail the build: they draw when the program starts, before any scene is active to number their tiles, so write those cells with `Scene.SetTile`. A scene of 16x16 or 32x32 tiles takes `Tilemap.Set` and `Tilemap.Fill` on its tile grid, as Tiled counts it: `x` and `y` count tiles of the scene's tileset, a tile stays aligned to that grid, and `Tilemap.Set(1, 0, t)` puts the whole tile `t` in the second cell of the grid, every subtile of it (#2373), on every target for 16x16 and 32x32 tiles alike; the grid has `256 / size` columns (16 for 16x16 tiles, 8 for 32x32), `x` wrapping in them at run time, and its rows are the tilemap's rows (30 on the NES, 28 on the Master System and Game Gear, 32 on the Game Boy) over the size in cells, rounded up: a run-time `y` past the last row is dropped. A program of scenes of different tile sizes places by the active scene's grid. Each subtile of a tile counts as a tile the scene loads, so a scene of larger tiles has less room for the tiles the calls may place. A scene of tiles that are not square refuses the calls. Without a scene with a tileset, `tile` is the target's own tile. On the NES the cell keeps the palette of its 16x16 area. |
| `Tilemap.Fill(x, y, width, height, tile)` | Declare a rectangular initial tile fill. [Setup](Portable2DSdk.md#setup-calls) only, at the top level of Main or Start with constant arguments; anywhere else it fails the build. For a cell that changes at run time use `Tilemap.Set`. `tile` is numbered as `Tilemap.Set` numbers it. Setup cells are drawn when the program starts, so a cell of the rectangle that a run-time `Tilemap.Set` may write before this fill (one with an argument that is not a constant, or inside a loop or an if no constant decides) is set at run time, as `Tilemap.Set` says, at the fill's place in source order, and shows the last write; the same fill written before the run-time `Tilemap.Set` stays in the setup. The build warns once, from 48 such cells in all: it names the fill to move, as written, with the function that holds it, how many other fills share the total, the total of cells written at run time, since each is code of its own and the queue may take several frames to show them all, and the advice: put that `Tilemap.Fill` before the run-time `Tilemap.Set` to draw it with the setup. |
| `Tilemap.SetScroll(x, y)` | Raw hardware background scroll escape hatch (`tilemap.rcs` over the target's `vblank_scroll_set` hardware intrinsic, #4818), for dynamic boards drawn with `Tilemap.Set` without a `Scene`. Scrolling scenes should use `Camera` instead. Takes `u8` pixel coordinates `(x, y)`. In a program that waits for frames, the scroll is kept in the VBlank scroll shadow and published inside VBlank with the sprites at the next frame wait; in a program that never waits for frames, it is written safely at once (waiting for VBlank on the NES, under `DI`/`EI` on the Master System and Game Gear, and directly to `SCX`/`SCY` on the Game Boy). Hardware background surfaces differ by target: Game Boy wraps a 256×256 single map; Master System and Game Gear wrap a 256×224 name table (offset by the Game Gear LCD window); on the NES `y` wraps modulo 240 so `PPUSCROLL` never scrolls into the attribute table (`240..255`), while 2-screen vertical mirroring pairs nametable `$2000` horizontally with `$2400` (512×240, so `x > 0` reveals `$2400` rather than wrapping at 256 px while `y` wraps at 240 px). Shares the VBlank scroll shadow with `Camera.Apply()` so the last write before a frame wait wins. While `Scene.Cover()` shows a whole spare page, the hardware shows the page at `(0, 0)` without overwriting the shadow and `Scene.Uncover()` restores the last `Tilemap.SetScroll` scroll. A band cover `Scene.Cover(rows)` keeps the background scrolled above the hardware Window on Game Boy, and is rejected at compile time (`RS3100`) alongside `Tilemap.SetScroll` on NES, Master System, and Game Gear because those targets draw the box in the scrolled background nametable. |
| `Video.Present()` | Mark the end of static drawing. The machine installs it at boot, so this call emits no code. For a frame loop use `Video.WaitVBlank()`. |

Raw palette values and target-specific helper variants of this setup form are
not portable gameplay APIs.

## Scene data and collision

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
| `Scene.Cover(rows = 0, hud = false)` | Cover the scene with a blank page the game prints on, for a pause or inventory screen; the scene stays active and nothing in it changes. With `rows`, cover only the bottom `rows` rows of the playfield, above the HUD, for a dialogue box (see [Covering the scene](Portable2DText.md#covering-the-scene)). With `hud: true`, cover the HUD's rows too, below the box's (see [A box over the HUD](Portable2DText.md#a-box-over-the-hud)). |
| `Scene.Uncover()` | Show the covered scene again, as it was. |
| `Scene.IsCovered()` | Report whether the scene is covered. |
| `Scene.IsActive(scene)` | Report whether the named scene is the last committed active scene. |
| `Scene.Width()`, `Scene.Height()` | The active scene's size in pixels, from the map of each scene `Scene.Load` loads, which the build reads (see [Scene size](#scene-size)). |
| `Scene.TileFlagsAt(worldX, worldY)` | Game Boy only: return the collision flags for a world pixel, or `0` outside the active map. |
| `Scene.TileKindAt(worldX, worldY)` | Return the game-defined kind of the tile under a world pixel, its position in `enum TileKind`, or `0` (`TileKind.None`) for a tile without a kind and outside the scene (see [Tile kinds](#tile-kinds)). |
| `Scene.TouchTiles(x, y, width, height)` | Start a walk (`TileTouch`) over the tiles with a kind the world-pixel box covers, for the game's own dispatch (see [Tile kinds](#tile-kinds)). |
| `Scene.Collect(x, y, width, height, TileKind.Coin)` | Take the collectibles of a kind the world-pixel box covers, return how many it took, a `u8`; each turns into its replacement tile until the scene is activated again, or across activations in a cell the tileset marks `remembered` (see [Collectibles](#collectibles)). |
| `Scene.SetTile(x, y, "open-door")` | Change the tile under a world pixel to the tileset tile Tiled names so, return `false` when nothing changed; the cell shows, collides and reads as that tile until the scene is activated again, or across activations in a cell the tileset marks `remembered` (see [Changing tiles](#changing-tiles)). |
| `Scene.Forget()` | Forget what every scene remembers, changed and collected cells and defeated spawns alike: each comes back as Tiled drew it on its next activation, as a new game starts (see [Remembered cells](#remembered-cells) and [Remembered spawns](Portable2DActors.md#remembered-spawns)). |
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

### Tiled layers

A Tiled map draws every tile layer it has but `collision`, in Tiled's order:
the first is the back, and each next one covers it. The layer named `scene` is
the world: its tiles carry the collision flags and kinds, `Scene.SetTile` and
`Scene.Collect` change them, and object layers place their objects on it.
Layers before `scene` show behind it through its empty cells, and layers after
it cover it. Neither kind collides, has kinds or changes. A layer Tiled hides,
itself or through a group, is not drawn; image layers are not read.

| Tiled setting | Layer | Default | What the build reads |
| --- | --- | --- | --- |
| `id` | tile layer | its position among the map's tile layers, from 1 | The layer's identity, which stays when it is renamed or moved |
| `visible` | layer or group | shown | A group hides every layer inside it |
| `offsetx`, `offsety` | layer or group | 0 | Pixels from the map's corner; a group's offset is added to its layers' |
| `parallaxx`, `parallaxy` | layer or group | 1 | How far the layer moves for each pixel the camera does; a group's factor multiplies its layers' |
| `parallaxoriginx`, `parallaxoriginy` | map | 0 | The map pixel at which, at the centre of the view, every layer shows at its own place |

TMX and TMJ give the same layers. The scene is the anchor: it moves with the
camera and lies where the map does, and so do `collision` and the object
layers, whose objects are places of the world. An object layer's offset moves
its objects. The build stops at the layer otherwise:

| Rule | Build error |
| --- | --- |
| `scene` and `collision` have factor 1 and offset 0, their groups' included | `Tiled map 'level.tmj' layer 'scene' has parallax factor (0.5, 1), its groups' included, and the world's collisions, spawns and triggers lie on it; leave its factor at 1 and move the layers around it.`, `... layer 'collision' has offset (8, 0), its groups' included, ...; leave its offset at 0 and move its tiles.` |
| `scene` is shown (`collision` may be hidden) | `Tiled map 'level.tmj' layer 'scene' is hidden, and it is the scene the world is drawn from; show it and its groups.` |
| An object layer has factor 1 | `Tiled map 'level.tmj' object layer 'actors' has parallax factor (0.5, 1), its groups' included, and its objects are places of the world; leave its factor at 1.` |
| A drawn layer's offset is a whole number of map tiles | `Tiled map 'level.tmj' layer 'hills' has offset (4, 0), its groups' included; a layer is drawn on the map's grid of 8x8-pixel tiles, so give it an offset of whole tiles.` |

A target draws the layers that do not move on their own as one picture, which
moves with the scene: each 8x8 cell shows the front layer that has a tile there
which is not blank, and the backdrop where none has. The tiles of layers other
than `scene` take tiles and colors of the same budgets as the scene's. A cell that `Scene.SetTile` or `Scene.Collect`
redraws shows the scene's tile, also under a layer in front.

The build decides once per scene how its layers are shown, before any target
lowers it, and only for a map that draws a layer besides `scene`. A layer with
no tile takes no part. Neighbouring layers that move alike are one group. A group that moves as the scene is part
of its picture. Any other is asked of the target in two forms: a band of
scanlines of its own, legal when it shares no scanline with another layer of the
scene's plane wherever the camera can be, and a plane of its own behind the scene's, legal
when it covers no layer behind it. Both go by the rows and columns where the
map file holds tiles, a tile counting whole and the gap between two tiles of a
row as covered, and take a layer that may be drawn with the scene where the
scene's picture holds it. A tile the program sets at run time outside the rows
the scene holds in the file is not counted. Over a scene that repeats, a layer at
another speed would jump where the camera wraps, so it takes neither. A group
that gets no form is drawn with the scene, and the build warns at the layer:

```text
level.tmj:31:3: warning RS2006: Tiled layer 'hills' is drawn with the scene and moves as it does: its parallax factor (2.5, 1) shows as (1, 1), because it moves more than twice as fast as the scene, and the Mega Drive draws two columns of a band a frame, and the Mega Drive's plane B already shows layer 'background'. The build report's 'layers' section lists how every layer is shown.
```

The Mega Drive takes bands and one plane, and the Master System and the Game Gear take bands. The NES takes bands in
scenes of at most 64 columns under a camera that never moves down.
Game Boy takes no form yet, so every such layer has this warning there. The build report (`--build-report-out`) lists each
scene's groups under `layers`: the layers of each from the back, the `factor` the map gives them,
how they are `shown` (`merged`, `band` or `plane`), the `effectiveFactor` they
show at, the rows of their art in 8x8 cells (`firstRow`, `rows`), for a group
with a form of its own whether the target's tile map holds all the art the camera
can show (`resident`), so that it can be drawn once, what the form costs (`ramBytes`, `frameCycles`) and the `limits` that kept
another form from it.

A target that moves a layer places it from the camera alone, axis by axis, so the
place is the same whichever way the camera got there. With the camera at C, the
centre of the screen at V (C plus half the screen) and the map's origin at O, all
in pixels of the map, the first pixel of the layer on screen is

```text
C + (factor - 1) * (V - O) - offset
```

to the nearest pixel, halves to the right and down. C is the camera on screen,
which a target may still be moving towards the one the game asked for, and is
negative over a scene shorter than the screen, which shows centred. The screen is
the target's own, 160x144 on the Game Gear. Past the layer's edges there is
nothing: what lies behind shows, and the layer never repeats. A place must fit
`i16` over the whole scene. The factor counts in 65536ths rounded up, so a place
can be one pixel further on where the exact one falls just short of it: by less
than a 65536th for each pixel the scene scrolls, a hundredth in a scene of 600.

### Scene size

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

### Tile kinds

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

A walk over 16 tiles without a kind takes about 8 % of a frame on the Game Boy,
6 % on the Master System and the Game Gear and 13 % on the NES.

| Limit | Diagnostic |
| --- | --- |
| One `enum TileKind`, which starts with `None` | `the game declares more than one enum TileKind`, `enum TileKind starts with 'None'` |
| Kinds take their position as value | `enum TileKind lists its kinds by name only` |
| At most 31 kinds: a cell keeps its kind in bits 3..7 of its flags byte, in ROM | `enum TileKind declares N kinds besides None; ... at most 31` |
| A Tiled `kind` names a declared kind | `Tiled map 'level.tmj' tileset 'tiles' tile 3 names tile kind 'Lava', which enum TileKind does not declare; its kinds are ...` |

A kind costs no RAM.

### Collectibles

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

Only the bits a scene needs are used: the capacity report's `collectibles`
resource shows them, out of the 32 bytes. A program that never calls
`Scene.Collect` has none of this: no RAM, no tables, no routines, no hooks in
the camera or the frame wait, and builds as before.

### Changing tiles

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

One authored column or row holds any number of the 25 changes on every target,
whatever the camera streams.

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

### Remembered cells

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
member written in the call or passed down to it ...`. Remembered collectibles take
no entry of the change list. A program whose scenes mark no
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

The capacity report's `tile-changes` resource counts the tile names a
program uses, up to 32. Without `Scene.SetTile` the program needs no change
list.

### Tile pieces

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

### Repeating scenes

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

### Scene strips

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
