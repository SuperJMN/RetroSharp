# RetroSharp.Kinematics 1.1.0

Editable source library with a fixed 16×16 pixel body over Portable2D
`Scene.AabbTiles`, an inertial platformer profile over `Camera.AabbOverlaps`,
moving-support geometry, enemy behaviors and tile pieces for climbing, springs
and spikes. Import `RetroSharp.Kinematics` alongside
`RetroSharp.Portable2D`. No compiler plugin or runtime allocation is involved.

```csharp
body.Step(rules, axis, run, jumpPressed, jumpHeld, maxX, maxY);
```

Call once per gameplay tick. `axis` uses its sign (negative left, zero release,
positive right); the other inputs are explicit booleans sampled by the caller.
`maxX` and `maxY` are inclusive top-left limits: world pixel dimensions minus 16.
Each must be in 0..2032 and describe the currently active scene. X/Y are pixels;
velocities and remainders use eighths of a pixel. `x`, `y`, `velocityX/Y`,
`remainderX/Y`, `grounded`, `hitCeiling`, `hitLeft`, and `hitRight` are public
fixed state. `ICameraTarget` exposes position; Step does not move the camera.

Rules are editable at any time within these inclusive ranges:

| Field | Legal range |
| --- | --- |
| acceleration, braking, friction | 1..24 |
| walkSpeed, runSpeed | 0..24; walkSpeed <= runSpeed |
| jumpImpulse | 0..32 |
| heldGravity, releasedGravity | 1..32; heldGravity <= releasedGravity |
| terminalSpeed | 0..32 |

`velocityY` is -64..32: a jump starts at most at -32, and a faster rise, such
as a `SpringPiece` launch, still moves at most four pixels a tick; the speed
beyond that is dropped, not carried in the remainder.

The legal rules are a caller precondition, just like valid world bounds.
Step repairs edited state before arithmetic: clamps position into the bounds,
velocityX into -24..24 and velocityY into -64..32; remainders outside -7..7
become zero. A nonzero edited vertical velocity clears grounded. These guards
allow knockback and bounce edits, including full signed i16 values. Teleports
must target unoccupied space: the controller has no overlap depenetration.
When changing scenes, set bounds and state together before the next Step.

The step applies acceleration, opposing-direction braking, release friction,
a walking/running cap, variable jump gravity, and independent X then Y swept
edge probes. Side/head probes block on Solid=1; landing/support probes use
Solid|Platform=5. Platforms block only a downward crossing of their top tile face; reversing
inside a platform falls through. World limits stop the
body and report contacts; the bottom limit acts as ground. Contacts clear at
the beginning of each Step. Subpixel motion is retained until one pixel can
be advanced; collision discards the blocked axis remainder and velocity.

Work is bounded: at most three horizontal and four vertical pixel advances,
ten `Scene.AabbTiles` queries, and thirty tile samples in a contact-heavy
step. There is no catch-up loop. Camera, rendering, audio, input sampling and
frame timing belong to the game. Manual physics may use the same Scene calls.

The complete versioned consumer and build instructions are in
[the fixture](../../validation/fixtures/kinematic-controller-v1/README.md).
Build a NuGet source package with:

```sh
python3 tools/kinematics/package_source.py /tmp/kinematics-feed
```

The version is owned by `VERSION`; consumers pin `packageDependencies` to
`RetroSharp.Kinematics: 1.1.0` and separately select their Portable2D SDK
version with `sdkDependencies`. No checkout paths are embedded in the package.

## Inertial horizontal profile

`HorizontalMotion` owns the sixteenth-pixel speed/remainder, acceleration,
skidding, friction, wall blocking and bounded collision probes used by runner
and runner-lift. It is independent of input sampling and player state:

```csharp
i16 nextX = motion.Step(rules, x, desiredDirection, grounded, run, cameraX, wallProbeY, width, maxX);
x = nextX;
```

`desiredDirection` is `HorizontalDirection.None`, `.Right` or `.Left`.
`x` is a world position, `cameraX` is the camera position published for this
tick, `wallProbeY` is the world Y of the eight-pixel side probe, `width` is
the authored collision width (the two consumers use 18 and 16), and `maxX` is
the inclusive upper bound of the body's left edge (`Scene.Width() - width`,
at least 0). `Step` first clamps an out-of-range `x` into `0..maxX`. Each
one-pixel proposal checks that `x + delta` stays in `0..maxX` before querying
`Camera.AabbOverlaps(x + delta - cameraX, wallProbeY, width, 8, Solid)`; this
supports the existing wide game scenes while keeping the body inside the
active world. There are at most two proposals per call. While blocked and
holding into the wall or world edge, one more check retries one pixel ahead
first, so a call makes at most three queries. Call once per gameplay tick.

The default `PlatformerRules` profile accelerates by 1 to walk speed 20 or run speed
32; opposing input brakes by 2. Ground release and run-to-walk decay lose 1
per tick. Air release preserves momentum, air input can accelerate, and
starting from rest in the air grants walk speed. A blocked step discards
horizontal speed and remaining subpixels, including in the air. Holding into a
wall stays stopped; turning away clears the block immediately.
While the direction remains held, the side probe retries each tick; clearing
the obstacle vertically releases the block and resumes acceleration. In the air,
motion resumes at the walk-speed start used for other airborne input from rest.
The game retains facing, jump selection, camera, controls and animation.

`Reset()` clears all motion state. `Stop()` clears speed and remainder while
retaining direction and the previous block, matching dynamic-support callers.
`moving` reports any successful pixel step this tick; `blocked`, `speed`,
`direction` and `movementRemainder` expose fixed state. Valid state has speed
0..32 and remainder 0..15; use Reset/Stop to change motion rather than injecting
out-of-range state. Positions and probe arithmetic must fit signed i16. World
limits `0..maxX` block motion just like a solid wall; this profile does not
resolve an initial tile overlap.

## Editable platformer rules and vertical motion

Create `PlatformerRules rules;`, call `rules.SetDefaults()` during Start, then
edit its scalar fields before stepping. Defaults retain the runner physics;
each consumer owns its rules and can tune them independently. Horizontal
`walkSpeed`/`runSpeed` are 0..32 with walk <= run; `acceleration`, `friction` and
`skidAcceleration` are 1..32. Acceleration and ground run-to-walk decay saturate
at the selected cap. The integration resolution remains 16 and horizontal
work remains at most two pixel proposals per tick.

`VerticalMotion` owns `y`, `velocityY`, `grounded`, `jumping`,
`verticalSubpixel`, and `hitCeiling`. Player presentation can contain this
state without copying it; its camera target Y returns `vertical.y`.

The step sequence preserves Y-before-X and permits dynamic support:

1. Save previous foot Y, then `vertical.Advance(rules, jumpHeld)`.
2. Compute current foot Y and resolve any dynamic support in the game.
3. Call `vertical.ResolveTiles(rules, screenX, previousFootY, footY, width,
   footOffset, resolveLanding)`. Disable tile landing while a dynamic support
   owns the contact. A ceiling contact always resolves and reports `hitCeiling`.
4. Call `vertical.JumpInput(rules, horizontalSpeed, pressed, released)`; its
   boolean result reports a started jump for sound or game interactions.
5. Step horizontal movement and update presentation.

Advance retains the normalized 0..15 vertical remainder, including upward
movement. Jump selection uses standing/walking/running/max-speed impulses;
held gravity applies only while jumping, held, and below the configured
threshold. Land clears velocity, jumping and remainder. Ceiling bounce and
stomp bounce are available as `BounceDown(rules)` and
`BounceAfterStomp(rules, held)`. `Land(y)` also supports platforms and respawn.

Vertical rules expose `standingJump`, `walkingJump`, `runningJump`,
`maxSpeedJump`, `heldGravityThreshold`, `heldGravity`, `releasedGravity`,
`terminalVelocity`, `ceilingBounce`, `shortStomp`, and `heldStomp`.
Impulses/threshold are -96..0, gravity 1..16, terminal/bounce 0..96;
held gravity <= released gravity. Valid state has velocity -96..96 and
remainder 0..15. Positions and intermediate probe arithmetic must fit i16.
No automatic repair of externally corrupted state is supplied by this profile.

This is the existing 32-pixel actor probe profile: landing scans 9 pixels
starting three above the foot, ceiling scans 4 pixels starting 28 above it,
and horizontal probes cover 8 pixels above the foot. Width and foot offset
are explicit compile-time geometry arguments (runner 18/31, lift 16/31).
These Camera query sizes must be constants in the current SDK. The scene
remains authoritative for Solid=1 and Landable=5 contacts.

## Moving supports

`SupportRules.SetDefaults()` describes a 16-pixel body and support, a 31-pixel
foot offset and an eight-pixel downward crossing tolerance. Its dimensions are
editable bytes: widths 1..255, foot offset and crossing tolerance 0..255. Probe
arithmetic must fit i16. These geometric support tests do not issue tile queries.

`VerticalMotion.ResolveSupport(rules, x, previousFootY, footY, supportX,
supportY, stepX, attached, carry)` returns the resolved X and reports the last
query through `supportContact`. It tests horizontal overlap, lands only during
a downward top crossing, maintains Y/ground state for an existing attachment,
and adds the support's horizontal step when `attached && carry`. A new landing
clears vertical speed/jump/remainder; maintaining an attachment retains the
existing remainder, matching the lifted-enemy interaction.

The caller chooses an eligible support and owns its identity. Detach that
identity on a jump or when the support becomes ineligible. Call support
resolution after Advance and before ResolveTiles; skip tile landing when the
support owns the contact. `NearSupport` applies the same overlap geometry with
explicit top/bottom margins for game interaction selection. `PlaceOnSupport`
sets Y, grounded and vertical velocity without clearing jump/remainder, for
an interaction that already owns the attachment. Input buttons, carrying/lift
poses, enemy selection and throw policy remain in the game.

## Returning to spawn

`RespawnMotion` holds one byte of recovery phase for platformers that return
an actor to a spawn point after a fall. `BeginIfFallen(grounded, y, fallLimit,
ref horizontal)` starts recovery at the chosen limit and resets horizontal
momentum. While `IsActive()`, call `Approach` for X and Y, assign the returned
positions, then call `Advance(x, y, spawnX, spawnY, finishPhase)`. A frame at
the spawn advances the phase; reaching `finishPhase` clears it. Runner and
runner-lift use a two-pixel step and finish phase four.

`AdvanceReturn(x, ref vertical, spawnX, spawnY, step, finishPhase)` does that
whole step: it approaches both axes, advances the phase and, on the step that
clears it, lands `vertical` on the spawn. It returns the new X (a scalar cannot
be a `ref` parameter), and the caller resets its presentation when `IsActive()`
is false. The runner HUD benchmark calls it from `Pilot`.

The caller pauses ordinary physics during recovery and chooses the final
grounded state and presentation when the phase clears. Call `Advance` only
while active. The step must be positive, `finishPhase` at least two, and
target plus or minus step must fit signed i16. The module does not move the
camera.

## Discrete 16-pixel actor motion

`DiscreteMotion` provides the pixel-step profile used by Frost Arena. It owns
`x`, `y`, `velocityY`, `gravityTick`, and `grounded`. The game calls `StartJump(-3)`
on A press, `StepHorizontal` with a signed input direction, then refreshes tile
and selected ball support, advances Y, resolves the ceiling and ball landing,
and calls `FinishTiles`. The game owns input, the identity of the selected ball,
animations, damage, and actor AI.

The horizontal step moves at most one pixel and probes an eight-pixel Solid
wall at the proposed screen X. The vertical step moves by its current whole
pixel velocity. Tile support and landing use a 16-pixel body and Landable
(Solid|Platform) probe; ceiling contact uses Solid, stops the rise and restarts
the gravity count, so the fall begins on the apex cadence as at the top of an
unobstructed jump. `CanLandSupport` checks a
resting ball's top crossing and horizontal overlap, while `RefreshBallSupport`
loses attachment when that ball stops supporting or moves away. `FinishTiles`
advances gravity at caller supplied cadences, capped by terminal velocity.
Frost Arena uses 7 ticks normally, 6 at speed two, 5 at the apex and terminal
velocity 3. The caller supplies screen X after its camera update.

## Shared actor and shot physics

`PixelPhysics16` is a stateless profile for whole-pixel 16-pixel actors. It
computes vertical advance and capped gravity, checks downward top crossings,
and queries the 16-by-9 Landable support region three pixels above the foot.
`LandingTop` returns a contacted top or -1; the caller assigns its own surface
identity and chooses whether to bounce, stop, or switch modes. Frost Arena
uses it for falling balls and uncovered enemies. Runner-lift uses the same
advance, gravity, and crossing predicate for thrown enemies. Both games keep
actor AI, patrol decisions, support identity, bounce strength, and presentation.

The helper is stateless, so an enemy keeps its own scalar storage and the
bounded WRAM layout it already has; an array element can hold a motion struct
as a field (#1311), but Snow's enemies step differently from `DiscreteMotion`. Camera
queries use fixed 16-pixel geometry and Landable=5. Runner-lift retains its
existing wall and floor probe placement where an extra helper local would
exceed the GB user-local allocation; the crossing result comes from the
shared predicate.

`SubpixelShot8` owns a projectile's x/y, horizontal speed, vertical speed and
sixteenth-pixel remainder, as the Frost Arena shot flies: that game keeps the
same fields and step in its own `ProjectileState`. A slot of an `ActorSlots`
pool that holds a `SubpixelShot8` lays it out as if its fields were the slot's own. `Step(gravity)` integrates one
shot frame, then adds `gravity` sixteenths of a pixel per frame to the vertical
speed (Frost Arena passes 1). Initialize
`verticalSubpixel` within 0..15 before stepping; `CrossedFloor` checks the downward tile-top
crossing. The game owns shot activation, age/lifetime, targets, damage, and
visual effects. The motion struct has fixed storage and no allocation.

## Enemy behaviors

`src/enemy-motion.rcs` holds enemy behaviors (walk, fly, patrol, shoot, chase) as pieces that a
game's `ActorSlots` actor embeds as a field (ADR 0014, decision 6). The actor
forwards `X()` and `Y()` to the piece and calls its `Step` from the step the
game runs for each active slot:

```csharp
struct Hound : IActor
{
    ChaserMotion motion;
    bool live;
    pure bool IsActive() => live;
    pure i16 X() => motion.x;
    pure i16 Y() => motion.y;
    void Step(i16 targetX) { motion.FaceToward(targetX); motion.Step(1); }
    void Draw(i16 screenX, i16 screenY) { ... }
}
```

| Piece | State | Step |
| --- | --- | --- |
| `WalkerMotion` | `x`, `y` | `Step(speed)` adds `speed` to `x`. |
| `FlyerMotion` | `x`, `y` | `Step(speed)` adds `speed` to `y`. |
| `PatrolMotion` | `x`, `y`, `steps`, `facingLeft` | `Step(speed, turnSteps)` moves `speed` the way it faces, then turns round on the `turnSteps`-th step since the last turn. |
| `Cadence` | `phase` | `Step(period)` counts one step of a period (1..255) and wraps `phase` to 0 at its end; `Due()` is true at phase 0 (after `Reset()` and right after every `period`-th step), and `Every(steps)` on every `steps`-th phase. |
| `ChaserMotion` | `x`, `y`, `facingLeft` | `FaceToward(targetX)` faces the target and keeps the facing when the target is at `x`; `Step(speed)` moves `speed` the way it faces. |

Positions are `i16` world pixels. A speed is a signed `i8` in whole pixels per
step: the patrol and chaser speeds are 0..127, and `turnSteps`, `period` and `steps`
are 1..255. The caller passes them on each step, so a constant costs no RAM.
`PatrolMotion` and `ChaserMotion` start walking right, and the patrol and
cadence start with no steps counted; `Reset(x, y)` (or `Reset()` for
`Cadence`) restores that. `WalkerMotion` and `FlyerMotion` have no
facing: the sign of the speed sets their direction. A `Cadence` does any
"every N steps" in a game, such as a shooter that keeps no position: the game
keeps it, and after a step that left `Due()` true it fills a free slot of its
shot pool.

The pieces do not touch the scene, the camera or the sprites. Tile contact,
damage, defeat timing, animation and drawing stay with the game. A hazard is
not a piece: it is an actor that implements `IHitBox` and holds a
constant contact damage. See "Enemy behaviors as source pieces" in
[the Portable2D reference](../../docs/Portable2DActors.md) for defeat timing,
costs and the current limits. `samples/actor-slots-behaviors` uses every
piece except `WalkerMotion`.

## Tile pieces

`src/tile-pieces.rcs` holds climbing, springs and spikes for a `KinematicBody`,
built on the tile kinds a game declares (`enum TileKind`, "Tile kinds" in
[the Portable2D reference](../../docs/Portable2DScenes.md#tile-kinds)). The game
names its kinds and programs what touching each one does; a piece is an example
mechanic it may call for a kind from its dispatch over `Scene.TouchTiles`, or
replace with its own. The library never names the game's enum: a piece takes the
`TileContact` of the walk's tile, or the kind as a number (`TileKind.Vine`). Each piece is
fixed state and inline statements, its tuning is passed on each call so that a
constant costs no RAM, and a piece the game does not call costs nothing.

```csharp
void OnTouchSpring(TileContact contact)
{
    bool launched = SpringPiece.Launch(ref player, contact, 64);
    if (launched) { launches += 1; }
}

void OnTouchSpikes(TileContact contact)
{
    u8 damage = spikes.Touch(player, contact, TileSides.Bottom, 1, 60);
    hearts -= damage;
}

void Update()
{
    spikes.Step();
    TileTouch touch = Scene.TouchTiles(player.x - 1, player.y, 18, 17);
    while (touch.Next())
    {
        if (touch.kind == TileKind.Vine) { climb.Touch(player, touch.contact); }
        else if (touch.kind == TileKind.Spring) { OnTouchSpring(touch.contact); }
        else if (touch.kind == TileKind.Spikes) { OnTouchSpikes(touch.contact); }
    }
    SceneTiles tiles;
    bool climbed = climb.Step(ref player, axis, vertical, jumpPressed, 1, rules.jumpImpulse, maxX, maxY, tiles);
    if (!climbed) { player.Step(rules, axis, run, jumpPressed, jumpHeld, maxX, maxY); }
}
```

Call them in that order each tick: `spikes.Step()`, then the walk of
`Scene.TouchTiles`, whose dispatch calls `Touch` and `Launch`, then `climb.Step`, and
`KinematicBody.Step` only when `climb.Step` returns false. A helper that returns
a value is called as the right-hand side of a local declaration, as above.

| Piece | State | Call |
| --- | --- | --- |
| `SpringPiece` | none | `SpringPiece.Launch(ref body, contact, impulse)` launches the body when the spring lies under its feet (side `Bottom`, in the body's columns) and the body is not rising: it sets `velocityY` to `-impulse` (1..64), clears the vertical remainder and `grounded`, and returns true. `Step` still moves the body at most four pixels a tick, so a launch faster than a jump keeps that top speed longer and rises higher. |
| `SpikesPiece` | `cooldown`, `hurtThisTick` | `Touch(body, contact, sides, damage, cooldownTicks)` returns `damage` when the contact's side is one the `TileSides` mask names, no cooldown runs and the spikes have not hurt in this tick, and starts `cooldownTicks` (0..255) of safety; 0 otherwise. Several spike tiles touched in one tick hurt once, also with a cooldown of 0. `Step()` starts the next tick and counts the cooldown down; `IsCoolingDown()` tells the game to blink the body. |
| `ClimbPiece` | `touching`, `below`, `topY`, `grabbable`, `centering`, `climbing`, `sliding` | `Touch(body, contact)` or `Probe(body, kind, reach)` records the climbable tiles of the tick; `Step(ref body, axis, vertical, jumpPressed, speed, jumpImpulse, maxX, maxY, tiles)` climbs a body that implements `IClimbBody` (`KinematicBody`, `Pilot`) and returns true, or returns false when the body does not climb this tick. |

`TileSides` names the bits of the mask: `Inside`, `Top`, `Bottom`, `Left`,
`Right` and `Any`. Spikes that hurt only from above pass `TileSides.Bottom`.
Spikes that hurt from below, such as spikes in a ceiling, pass `TileSides.Top`
and need a box that reaches one pixel above the head, such as
`(x - 1, y - 1, 18, 18)`: the box `(x - 1, y, 18, 17)` starts at the body's top
row and never touches a solid tile above it.

`Scene.TouchTiles` names a contact's side by the row and column of the box the
tile lies in. A box one pixel wider than the body on each side touches the
sides of solid tiles, but it also puts a tile beside the feet in its bottom
row. `BodyContact.SideOf` fixes that for the pieces: a tile wholly left or right
of the body's 16 columns counts as `Left` or `Right`, so spikes beside the feet
do not hurt as if stood on, and the spring and the climb ignore tiles beside
the body (`BodyContact.UnderBody`).

The climb starts, when the body is not rising, on Up (`vertical` negative)
while a climbable tile overlaps the body, or on Down while one lies under its
feet. While climbing, Up and Down move it `speed` pixels a tick (1..4), with no
gravity. A press of Left or Right commits it to slide off the vine that way,
`speed` pixels a tick (1..4) and no longer up or down, until no climbable tile
touches it any more, when it lets go, or until a Solid tile stops it. It also lets go:

- on `jumpPressed`, with a jump of `jumpImpulse`;
- out through the top, where it stops with its feet on the top edge of the
  highest climbable tile it touches, standing;
- off a side, when no climbable tile touches it any more;
- on the ground, climbing down: a Solid tile, or a one-way Platform top under
  the foot of the vine. Climbing down stops at each tile edge the feet reach in a
  tick, where the tile under them decides: the body goes on through a climbable
  tile, such as the Platform top of a ladder, and stands on a Platform that is
  not one.

Give the top tile of a ladder or a vine the `Platform` flag as well as its
kind: the body then stands on it after climbing out, and climbs down through
it. Without it the body falls back after climbing out and catches the vine
again while Up is held. The contacts last one tick: `Step` forgets them, so
call `Touch` or `Probe` every tick before it. `Probe` reads the climbable
kind with `Scene.TileKindAt` at the body's middle and at its feet line, for an
actor the game does not pass to `Scene.TouchTiles`. It finds the middle of the
run of climbable columns that holds the body's centre column, whatever its
width (it reads the columns on both sides of it), and allows the grab when the
body's centre lies within `reach` pixels of that middle; the grab then moves
the body so its centre sits on the middle. `reach` is the game's tuning. `Touch` always allows the grab and does not centre.

The climb moves the body through the static interface `IClimbBody`
(`X`, `Y`, `FootOffset`, `IsRising`, `Moved`, `Ground`, `StartJump`), so one
`ClimbPiece` serves the 16x16 `KinematicBody` and the taller Pilot. Both move with
`GravityFreeMove.AlongX` and `AlongY`: `dx` whole pixels along X (-4..4), then `dy`
along Y (-4..4), one pixel at a time, stopping an axis at a Solid tile or a scene
limit; the body's `Moved` then sets its hit flags (and `grounded` when moving
down) and clears velocity and remainders. Each body keeps its own collision
source: the move reads its tiles through the static interface `ITileBoxes`, and
`Step` takes the one the game passes. `SceneTiles` reads `Scene.AabbTiles` in
world coordinates and has no state (the samples pass it). `CameraTiles` reads `Camera.AabbOverlaps`,
which works on scenes wider than 256 tiles but only sees the visible window: the
game sets its `cameraX` field (`Camera.X()`, a library cannot read `Camera.*`
itself) and the body must be on screen. Over a
scene that repeats (`Scene.RepeatHorizontally`, `Scene.RepeatVertically`),
`SceneTiles` finds nothing past the authored scene's edges, where the screen
shows it again: a body that walks past them passes `CameraTiles`, and
`KinematicBody.Step`, which reads `Scene.AabbTiles`, keeps its body inside the
scene through `maxX` and `maxY`. With
`landOnPlatforms` a Platform top stops downward motion where the feet reach it, as
in `Step`; without it the body moves down through a Platform. The climb lands on
Platforms only when no climbable tile lies under the feet. Each pixel moved or
blocked costs one tile query.

A call costs, on Game Boy (T-cycles), NES (CPU cycles) and Master System
(T-states), as `TilePieceRulesTests` measure it beside its budget:

| Call | Game Boy | NES | Master System |
| --- | --- | --- | --- |
| `ClimbPiece.Touch` | 900 | 325 | 790 |
| `ClimbPiece.Step`, climbing a pixel | 7,400 | 7,000 | 4,000 |
| `ClimbPiece.Step`, not on a vine | 500 | 175 | 420 |
| `SpikesPiece.Touch`, hurting | 940 | 320 | 820 |
| `SpikesPiece.Step` | 120 | 30 | 100 |
| `SpringPiece.Launch`, launching | 890 | 310 | 780 |
| `KinematicBody.Step`, walking, for comparison | 5,250 | 2,800 | 3,970 |

Most of a climbing pixel is its `Scene.AabbTiles` probe, which on the Game Boy
and the NES grows with the scene row: 2,000 to 5,000 T-cycles and 2,000 to
6,300 CPU cycles over `samples/tile-pieces`' rows. A `Touch` or `Launch` runs
once per contact the dispatch passes, and `Scene.TouchTiles` adds its own walk
(see "Tile kinds"). The whole `samples/tile-pieces` frame, with the pieces,
the tile walk, the body, the camera and the drawing, measured with
`python3 tools/perf/frame_budget.py tile-pieces --script
samples/tile-pieces/budget-script.json`:

| Target | Mean step | Heaviest step | Margin left at the heaviest |
| --- | --- | --- | --- |
| Game Boy | 44,900 T-cycles | 62,000 | 18 lines |
| NES | 10,000 CPU cycles | 12,800 | 149 lines |
| Master System | 28,100 T-states | 38,000 | 95 lines |
| Game Gear | 28,500 T-states | 40,500 | 84 lines |

No step overran its frame, and none reset or wrote video memory unsafely.
`samples/tile-pieces` uses every piece.
