# Portable2D internals

For contributors: how the calls of the [Portable2D SDK reference](Portable2DSdk.md) are compiled and what
they cost. A game needs none of it.

## Composing Portable2D from C#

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

## Expression arguments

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

## The cost of tile kinds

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

## The cost of collectibles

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

## How a streamed column takes its changed cells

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

## The scenes' memory

Remembered collectibles put back their collectible, not a change, so they take
no entry of the change list, and both `Scene.SetTile` and `Scene.Collect` run
as without the memory: each scene request and `Save.Store` read each remembered
cell's current state from the active scene's change list and collectible bits,
since neither changes while an activation is pending (#4074). That recording
lives in one shared body per program rather than per request site: in a
four-scene game with saves, the scene memory's recording, save hooks, and
change-list read together take about 610 bytes on the Game Boy, 580 on the
Master System and Game Gear, and 690 on the NES.

## The cost of changing tiles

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

## The follow camera

Follow state is fixed storage sized by the program: the camera position, the
direction and frame flags, one reversal extreme per directional axis, plus scene
bounds with scene activation, a pending request when
`Camera.SetPosition` is used after registration, and the policy fields of the
dynamic runtime.

The follow is Portable2D's SDK source (`follow.rcs`), with its state in static
fields; the game analyzer writes only the literals it reads from the program:
the modes the program asks for, its static policy and its scenes' sizes. Static
interface specialization produces fixed storage and direct calls, not object
references or virtual dispatch. No camera-specific compiler stage, grammar,
operation, or backend implementation is added.

## The cost of spawning from Tiled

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

Each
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

## User RAM regions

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

## The capacity report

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

## Running out of user RAM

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

## The cost of Tiled triggers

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
