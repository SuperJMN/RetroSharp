# Actors, shots and Tiled objects

[Portable2D SDK reference](Portable2DSdk.md)

Pools of enemies, shots and effects, spawning them from Tiled, contact between them, triggers such as
doors and signs, and the optional kinematic library.

## Game-owned actors (`ActorSlots`)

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

### Sprites on a full line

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

### Spawning from Tiled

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
`S` spawns and `R` ranges, one for each layer and two for a layer whose
spawns span several bands of 256 rows on Game Boy and Game Gear: one byte per slot and one per spawn. A pool takes at
most 254 spawns. Each spawn call adds its own locals, about 40 bytes, plus for
a union pool one value of each case to place it. A slot is emptied in place,
each of its bytes stored zero, so emptying one takes no RAM of the union's
size (#1463). Each call is inlined with temporaries of its own, so a second
layer pays them again: the temporaries of a sample whose two
calls fill a union of three cases take about 115 bytes of `user-locals`, while
the pools and spawn state live in `user-storage` on every target. A
frame's cost follows the spawns near the camera, not the length of the level.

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

### Remembered spawns

A turret the hero destroyed, a boss beaten: a game marks the Tiled objects
whose spawns stay defeated when their scene is activated again (#3707), with the
bool property `remembered`, true, the word tiles use for the cells a scene
keeps (see [Remembered cells](Portable2DScenes.md#remembered-cells)). Once the game calls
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
with the cells (see [Saved progress](Portable2DInput.md#saved-progress)). Only `Game.Run` arms the spawns again
when a scene activates, so a mark counts only in a game `Game.Run` runs; the
pools of any other program keep their defeated spawns as they are. A program
marks at most 64 spawns, 8 bytes of the RAM its globals share; the 65th stops the
build (`Portable2D actor spawns: the scenes' maps mark 65 spawns 'remembered',
and a program remembers at most 64, ...`). Each pool type with marks adds a
ROM table of its marked spawns, a byte each when it has two or more, which
`pool.Defeat` searches to set the spawn's bit and `Game.Run`'s reset searches
to keep the spawn defeated: a few bytes of code and a loop over the pool type's
marks at each defeat and activation.

A pool of a two-case union fills this way on Game Boy, NES and Master System.

### Contact between actors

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

### Enemy behaviors as source pieces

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

### RAM per slot and how many slots fit

On the Game Boy, the Master System, the Game Gear and the NES, pools live in a
RAM region called `user-storage`, and the game's own variables in
`user-locals` while they fit. Mega Drive has 64 KiB of work RAM and
writes no capacity report, so this section does not apply to it.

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

`--capacity-report` shows, per pool, its `slots`, `bytesPerSlot` and `bytes`,
and what is left of each region in `freeBytes`. Each slot more takes
`bytesPerSlot`, plus 1 for a pool Tiled fills, up to `floor(255 / bytesPerSlot)`
slots.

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

When a program passes its user RAM, error `RS1801` names the exhausted region,
its need, its capacity, how many bytes to free and the largest pools first.

## Shots and effects

Shots and short-lived effects are `ActorSlots` pools of the game's own types:
`pool.FreeSlot()` finds a slot to fire or start one in, `pool.InWindow` and a
tile query decide when it leaves, and `pool.Retire` frees its slot.
Linear and arcing shots, a bounce off tiles and a muzzle flash in a pool of its
own all fit this shape.

## Triggers from Tiled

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

A scene takes at most 255 objects with handlers per player type; a larger one
stops the build. The frame cost grows with the number of objects: a few cost
nothing noticeable, but on Game Boy 64 of them take most of a frame, so keep
each scene's triggers to tens of objects there. A game whose triggers only act
on a button, as doors on Up, can make the call only on the frame it is pressed.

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
steps for them or for the game itself; see [Enemy behaviors as source pieces](#enemy-behaviors-as-source-pieces).

`ClimbPiece`, `SpringPiece` and `SpikesPiece` are climbing, springs and spikes
for a `KinematicBody` over the game's tile kinds; see [Tile pieces](Portable2DScenes.md#tile-pieces).
"Tile kinds".
