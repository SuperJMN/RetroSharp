# Camera, palettes and background color

[Portable2D SDK reference](Portable2DSdk.md)

Moving the camera, following a player, and the colors of the background.

## Palettes and camera

| Signature | Semantics |
| --- | --- |
| `BackgroundPalette Name = Palette.Background(slot, c0, c1, c2, c3)` | Declare four logical tones for a target-validated background slot. |
| `SpritePalette Name = Palette.Sprite(slot, c0, c1, c2, c3)` | Declare four logical tones for a target-validated sprite slot. |
| `Camera.Init(mapWidth, streamY, streamHeight)` | Set the camera up over the active scene as a band of `streamHeight` rows from background row `streamY`, `mapWidth` columns wide, at its start: (0, 0), or the centred start over a scene narrower than the screen ([Repeating scenes](Portable2DScenes.md#repeating-scenes)). A program needs it only to name a shorter band than the scene's, or to start the camera over: without it, the camera is the one over the scene, its whole width from the scene's stream row, with every row of the scene when the camera moves vertically or the target covers the scene (Master System, Game Gear), and otherwise the rows the background holds from that row (32 on the Game Boy, 30 on the NES) (#1717). `streamY` is the scene's stream row (`Level.StreamY`) on the Master System and the Game Gear, and on the NES over a scene kept whole in ROM, where the build refuses another row (#1608). A program has one camera: a camera call compiles wherever it stands against the program's first `Camera.Init`, and one that runs before it moves the camera from its start, where `Camera.Init` then puts it back (#1859). A later `Camera.Init` repeats the first one's arguments; one that names another band (width, stream row or height) is a build error on every target, at that call (#3686). A camera with no scene fails on every target with one text, which says to declare or load one. On the Game Boy, the NES, the Master System and the Game Gear a `Camera.Init` that runs after the first restarts the camera as the boot starts it: the display turns off in a vertical blank, the boot's screen of the scene is drawn again at the camera's start, with the cells `Scene.Collect` took and `Scene.SetTile` changed keeping their state, whatever the old camera was streaming is dropped, and the display comes back on showing the scene from the start (#2143, #2125). On the Master System and the Game Gear this applies to a camera that streams. A program that activates scenes keeps the old camera's screen there, since the boot's screen is not the active scene's. |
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

### Camera speed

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

### Automatic follow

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
camera starts in the scene the program starts in (see [Scene size](Portable2DScenes.md#scene-size)). Follow pauses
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

### Static and dynamic follow policy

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

`Camera.SetPosition`, `Camera.SetX` or `Camera.SetY` before
registration (unless a `Camera.Init` after it puts the camera back at its start,
or the program activates scenes) settles the camera unseen to that placement at
registration, shows that place on the first picture, and lets gameplay start
while the camera walks from there to the target within its own per-frame
streaming budget. Without such a placement, registration centers the target
before returning, moving at most two pixels per frame on each axis like ordinary
follow.

## Background color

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
entry in the target's own values (see [Failure Modes](Portable2DLimits.md#failure-modes)).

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
