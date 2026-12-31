# ADR 0014: Games own actor behavior; the SDK owns its lifecycle

- Status: Accepted
- Date: 2026-10-07

## Context

The Portable2D actor framework, the V1 actor pool (removed by #1438, decision 9),
simulates only the six `EnemyBehavior` values (Walker, Flyer, Patrol, Shooter,
Chaser, Hazard) with SDK-private state. A pool that the game fills with
`Place`/`Despawn` may draw, but it cannot use `Update`, Tiled spawns, collision
or capture. Projectiles and effects are closed in the same way: `Linear` or
`GravityArc` flight and `None`, `Expire` or `Bounce` on tiles.

Every real game has left the model (#1262):

- `runner-lift` keeps its enemies in `EnemyState enemies[2]`, with a
  Walking/Carried/Thrown/Bouncing state machine, hand-written tile probes and
  one `PresentEnemy` call per enemy.
- `frost-arena` keeps `EnemyState enemies[2]` (14 bytes, several meanings
  packed into single fields), numbered `shot0`/`shot1`, and uses an
  `ActorPool` only to draw, with a `behavior` it never runs.
- `ship` writes its enemy, bolts and explosions as numbered fields.
- All three rewrite AABB overlap by hand.

Two facts constrain any design:

1. **Sprites belong to the draw site.** Each `Sprite.Draw` reserves its
   hardware sprites at compile time (`docs/GameBoyTarget.md`,
   `docs/MasterSystemTarget.md`), so a draw inside a loop shows only its last
   pass. `pool.Draw()` works around this by unrolling one draw per slot in the
   PRODUCT plugin. A helper that draws gets its own copy of its draws at each
   call (#1293), but a loop still repeats one copy.
2. **Generics take types, not values.** A closed generic class can hold
   `T slots[4]`, but the capacity cannot be a parameter of the class.

The language already has the zero-cost pieces: static interfaces, closed
constrained generics and nominal fixed unions with projected calls (#709),
and method calls on runtime-indexed array elements (#1258, #1259, #1272).

## Decision

1. **A static interface is the contract.** Portable2D declares `IActor` with
   bodyless requirements:

   ```c
   interface IActor
   {
       pure bool IsActive();
       pure i16 X();
       pure i16 Y();
       void Draw(i16 screenX, i16 screenY);
   }
   ```

   The game's type owns every byte of its state, including how it encodes
   "active". The SDK adds no field to the slot; a requirement that returns a
   constant folds away. Contact queries read a hit box from a separate
   interface, `IHitBox` (`HitLeft()`, `HitTop()`, `HitWidth()`,
   `HitHeight()`), which a type that takes part in contacts implements beside
   `IActor` (see Limits).

2. **One pool per role, one closed union per pool.** Enemies, shots and
   effects are separate pools. When one role has several kinds, the game
   declares `union EnemySlot(Crawler, Snowman, Bat) : IActor` and the pool
   stores the union; a pool of a single kind stores that type directly.
   The pool is `ActorSlots`, since V1 already names its pool handle
   `ActorPool`. The
   cost is the union's: one tag byte per slot plus the largest case. A game
   may keep a tag-plus-index handle instead; the compiler never chooses
   between the two.

3. **The capacity is a constant generic parameter.** The language gains
   constant type parameters, so the pool is `ActorSlots<EnemySlot, 4>` with
   `T slots[N]`. Like a type parameter, a constant parameter closes before
   layout and is erased; distinct values specialize distinct layouts.

4. **A draw in a loop with a constant trip count reserves one band per
   pass.** A `Sprite.Draw` whose enclosing `for` runs a compile-time number of
   times reserves trip count × pieces. Each pass writes the band its loop
   index selects, computed at run time from the band's base. The portable
   rule that a draw not executed since the previous publication is hidden
   applies per band. On Master System with sprite tile streaming, each band
   keeps its own buffers, as a separate draw site does today. Every target
   implements this before the pool depends on it.
   - A loop that waits for a frame does not band: each pass is a frame of its
     own.
   - Each pass runs one arm of an if/else, so a later arm whose draw has the
     same passes and fits an earlier arm's bands shares them and hides their
     spare pieces. An explosion that picks one of three same-sized frame
     assets per pass reserves one band, not three.
   - *Update (#1316, 2026-10-11):* a draw that no band can serve, in nested
     `for` loops or in a `for` without a constant trip count, kept one
     reservation and silently showed only its last pass. A loop that waits
     for a frame on every pass, or runs once, no longer counts as a level, so
     a counted loop inside a frame loop bands by the inner loop; any other
     such draw now stops the build. No game needed nested bands, which would need a mixed band index
     on every target.

5. **The SDK owns storage, drawing and lifecycle; the game owns behavior.**
   - The game steps its actors itself, with whatever context they need:
     `for (u8 i in 0..countof(pool.slots)) { if (pool.slots[i].IsActive())
     { pool.slots[i].Step(player); } }`. The pool cannot call a behavior
     method for it: interfaces cannot be generic and the SDK cannot name the
     game's types, so a requirement could pass only what the SDK knows (the
     camera), which `runner-lift` (the carried enemy follows the player) and
     `ship` (the enemy dives at the player) both outgrow.
   - `pool.Draw(Camera.X(), Camera.Y())` subtracts the camera from each
     active slot's position and calls its `Draw`, through the loop rule
     above. The game passes the camera because Portable2D allows camera
     queries only in the game's own code. `Draw` gets no other context either,
     so an actor's presentation (frame, flips) lives in its own state, set
     while the game steps it.
   - `pool.FreeSlot()` returns the first slot without a live actor, or -1.
     Shots and effects are emitted this way: an actor records the request in
     its own state and the game fills a free slot after stepping it, since
     an actor has no reference to another pool.
   - *Update (#1314, 2026-10-11):* `pool.InWindow(slot, Camera.X(), margin)`
     tells whether an actor lies in the camera window widened by a margin,
     and `pool.Retire(slot)` frees a slot to its type's zero value without
     calling the game; the game still decides what an actor does outside
     the window. `runner-lift` uses both instead of its own test. Since a
     generic method cannot clear a class field by field, the Portable2D
     source stage writes `Retire` for the pool's type, as it empties a slot
     of Tiled spawns. `pool.Draw` also skips a slot whose origin lies more
     than 48 px outside the screen, where a Game Boy sprite would wrap onto
     it, so an actor's `Draw` need not test the screen.
   - *Update (#1373, 2026-10-11):* `pool.Draw` rotates its slots through the
     bands, always: pass `p` draws slot `(start + p) mod N` into band `p`, and
     `start`, one byte of the pool, steps once per call. On a line holding
     more sprites than the hardware draws, which drops the last in table
     order on every target, a different actor drops on each frame (flicker)
     instead of the same one vanishing. The band is still the pass, so the
     compiler's banding is unchanged; draws outside the pool and other loops
     keep their order. Overlapping actors of the pool swap which one is in
     front each frame, except on Game Boy, where X decides it. A band's
     position and what it shows are then apart: a draw made by a method of an
     array element whose index is not the loop variable records that index as
     the band's owner, and per-band resources for what the band shows (Master
     System streamed tiles) are keyed by the owner, so they follow the actor
     and no band reloads tiles because of the rotation. Nothing proves that the
     passes name distinct elements (`things[k].Draw()` with `k` fixed is valid),
     so each pass claims a band at run time: its owner's when free in that
     frame, or else one no pass claimed. The cost is measured
     in `docs/Portable2DActors.md` ("Sprites on a full line").

6. **The six behaviors become source pieces.** Walker, Patrol and the rest
   move to RetroSharp source next to `RetroSharp.Kinematics`, as helpers a
   game's `Update` calls, instead of an `enum` the PRODUCT interprets.
   - *Update (#1315, 2026-10-11):* `RetroSharp.Kinematics` has
     `WalkerMotion`, `FlyerMotion`, `PatrolMotion`, `ShooterCadence` and
     `ChaserMotion` (`src/enemy-motion.rcs`), which an `ActorSlots` actor
     embeds as a field, and `samples/actor-slots-behaviors` uses them. They
     keep V1's step, with `i16` world positions and signed speeds, and a
     Chaser now turns toward a target (`FaceToward`). Hazard is not a piece:
     it is an actor that implements `IHitBox` with a constant contact damage.
     Defeat timing (`defeatedTicks`, `DefeatCaptured`) is the game's code, as
     the `ActorSlots` samples already write it. Two limits remain: a union
     case holds only scalar fields, so it cannot embed a piece; and
     `pool.Retire` and Tiled spawns cannot clear a library class in a pool of
     a single type, since the source stage that writes them sees only the
     game's source.
   - *Update (#1448, 2026-10-11):* `pool.Retire`, Tiled spawns and the
     world-activation reset clear a slot of a single type with the compiler's
     internal zero form, `__rs_zero(pool.slots[slot]);`, which the language
     frontend lowers to one store per field once the libraries are composed.
     A pool whose actor embeds a library piece uses all three; only the union
     case limit (#1449) remains.
   - *Update (#1449, 2026-10-12):* a union case can hold library pieces, laid
     out in place at the cost of their fields, so one pool of a union can mix
     kinds of actor that embed pieces.
   - *Update (#1463, 2026-10-12):* a union slot is emptied with the zero form
     too, in place, rather than given a zero value built in a local, so
     emptying takes no RAM of the union's size; and the world-activation
     reset stores zero directly over a pool of one or two slots and over a
     spawn state of at most 16 bytes, keeping its loops for larger ones. Two
     spawn calls still do not share their temporaries; that needs the
     compiler to share the storage of locals whose lifetimes do not overlap
     (#1433).
   - *Update (#1433, 2026-10-12):* the compilers share the storage of locals
     whose lifetimes do not overlap, so spawn calls that do not run at the
     same time share their temporaries.
   - *Update (#1718, 2026-10-15):* `pool.Draw` no longer skips a slot whose
     origin lies more than 48 px outside the screen (#1314): it draws every
     active slot. Since #1685 a piece off the screen is hidden on every
     target and never wraps, so the skip saved no wrong picture and cost
     more than the draws it saved. An actor's `Draw` still needs no screen
     test as long as it draws from its 16-bit position.

7. **Tiled selects a case and fills its fields.** An object's `kind` names a
   case of the pool's union (or its single type). Its other properties set
   the case fields of the same name; the rest keep the type's zero
   initialization, and the case's `Spawn(x, y)` runs last. Defaults therefore
   come from the game's type, not from per-field publication tables.

8. **The SDK detects contact; the game decides.** The SDK provides AABB
   queries: a pool against a box, a pool against another pool, and pairs
   within a pool. Each reports the slots involved; the consequence is a call
   the game makes on its own types.

9. **V1 goes once `ActorSlots` covers it.** `Actors.Pool`, `Enemies.Def`,
   `Projectiles` and `Effects`, with `Actors.SpawnLayer` and
   `Actors.SpawnWindow` on an `ActorPool`, keep working only until
   `ActorSlots` and the source pieces cover what they do. Then `runner`, the
   template and the samples move to `ActorSlots`, and V1's code,
   documentation and samples are removed, with no compatibility layer. The
   external test-only V2 PRODUCT exercises the plugin storage boundary and is
   unaffected.
   - *Update (2026-10-11, owner's decision in #1315):* V1 is removed without
     compatibility once nothing uses it. The order is in "Removing V1" below.
   - *Update (2026-10-12, #1438):* V1 is gone. A Portable2D source stage
     (`Portable2DRemovedApis`) holds the table of its removed names, so the
     compiler learns none of them: a program that names `ActorPool`,
     `EnemyDefinition`, `EnemyBehavior`, `Actors.Pool`, an `Enemies.*` call,
     `Projectiles.Pool`/`Def` or `Effects.Pool`/`Def` stops with an error that
     quotes the name, gives its line and says it no longer exists. A name the
     game declares itself is left alone. `Actors.SpawnLayer`,
     `Actors.SpawnWindow` and `Actors.Defeat` on anything but an `ActorSlots`
     field or local are reported too. The plugin descriptor lost its three
     pool transformations, so the plugin ABI is `sdk-plugin-static-v2`
     (ADR 0003).
   - *Update (2026-11-02, #2615):* the `Portable2DRemovedApis` stage is
     retired.
   - *Update (2026-11-02, #2668):* the removed names are not declared at all:
     RetroSharp keeps no compatibility with its earlier versions, so a use of
     one is an unknown name like any other.

## Removing V1

Each step migrates its users to `ActorSlots` and the pieces of decision 6,
keeping what a player sees, and rewrites its tests over the new symbols. V1's
code goes only in the last step.

1. #1439 (done): the `platformer` template. It removes its Patrol enemies,
   `DrawAndCapturePlayerTop`, `DefeatCaptured` and `SpawnLayer` on an
   `ActorPool`. Its walkers write out the patrol of `PatrolMotion`, because
   a generated game depends only on `RetroSharp.Portable2D` and
   `RetroSharp.Kinematics` is not a release package.
2. #1440: the enemy samples `actor-framework`, `actor-contact-lifecycle`,
   `four-slot-fixed-collection` and `world-activation`. It removes their
   Patrol, Walker and Hazard definitions, `Place`, `TouchTiles`,
   `LandOnTiles`, `DefeatCaptured`, and `SpawnLayer` on an `ActorPool`, also
   across two scenes.
   *Done (#1440):* each sample keeps its enemies in `ActorSlots` of classes of
   its own, and its tests read what the screen shows over the new symbols.
   `actor-framework` fills a pool of `union Enemy(Crawler, Bat, Drake)` from two
   Tiled layers: the Crawler's patrol is written in its class, since a union
   case cannot hold a piece yet (#1449); the Bat is an `IHitBox` with a
   constant `ContactDamage()`; the game defeats it with `Actors.Defeat` and
   disables the Drake by making it inactive after `Actors.Defeat`; and
   `Scene.AabbTiles` and `Scene.AabbHitTop` replace `TouchTiles` and
   `LandOnTiles`. `actor-contact-lifecycle` captures a stomp with
   `Contact.SlotTouchesBox` and counts its own defeated steps.
   `four-slot-fixed-collection` places its four actors itself, and
   `world-activation` keeps its crawler on a `PatrolMotion` in a pool that
   activating a scene empties. Two Tiled layers on a three-case union cost
   `actor-framework` about 100 bytes of RAM more than V1, nearly all of it
   the temporaries of the two inlined spawn calls, which leaves the NES 10
   bytes of its 222-byte reserve (`Portable2DActors.md`, "Spawning from
   Tiled"). #1463 later recovered 22 of those bytes, the union values the two
   calls built to empty a slot.
3. #1441: the projectile samples `shots-simple`, `shots-bouncy` and
   `runner-projectile`. It removes their `Projectiles` and `Effects` pools:
   `Linear` and `GravityArc` flight, the request queues, off-screen
   retirement, tile bounce and expire effects.
   *Done (#1441):* each sample keeps its shots, and `runner-projectile` its
   muzzle flashes, in `ActorSlots` of a class of its own of about 30 lines:
   whole-pixel flight and gravity, `pool.FreeSlot()` in place of a request
   queue (a press while the pool is full is dropped, as before),
   `pool.InWindow` and a row test before each step (16 px past the edge on
   Game Boy, none in X on the 256-pixel-wide screens, as V1 behaved),
   `pool.Retire`, and `Scene.AabbTiles` for the bounce. No shared
   `LinearShot`/`ArcShot` piece was added: the three share a few lines each.
4. #1376: the original runner game. It removes its eight Tiled Crawlers on
   `Actors.Pool`, `Enemies.Def` (Patrol) and `Actors.SpawnLayer`, and adds a
   frozen copy of the migrated game to `benchmarks/`.
   *Done (#1376):* the Crawlers fill an `ActorSlots<Crawler, 2>` from Tiled; a
   `Crawler` walks on a `PatrolMotion`, holds its slot while the `health` Tiled
   authors is not 0, and counts its own squashed steps; the game draws the
   slots in a fixed order after Pilot and tests a stomp with one unsigned
   compare per axis before `Actors.Defeat`. `benchmarks/runner-slots` was the
   migrated copy beside `benchmarks/runner`, which kept V1 as the reference;
   on every target both copies held Pilot and the Crawlers at the same places
   after every step, and the migrated one cost less CPU per step, mean and
   heaviest, than the V1 copy measured with the same compiler. Against the V1
   copy's stored baseline, its heaviest Master System step is 2.9 % higher
   (25,577 against 24,864 t-states), inside the 5 % tolerance. #1472 then gave
   `benchmarks/runner` the migrated source, keeping its V1 baseline, and
   removed `benchmarks/runner-slots`. The migrated game uses 3 bytes more of
   the user-local reserve (4 on NES): its
   state takes 8 bytes less, and the temporaries of inlined calls, mostly the
   spawn call's, 11 more (12 on NES). Its program is 9 KB smaller on Game Boy and 1.6 KB larger
   in the NES's R6 banks.
5. #1438: V1 itself. It removes `Actors.Pool`, `Enemies.Def`, `Projectiles`,
   `Effects`, and `Actors.SpawnLayer`/`SpawnWindow` on an `ActorPool`: their
   lowering in the plugin, the frontend and the targets, the world-activation
   resets, their documentation and their tests. A V1 call then fails with an
   error that says it no longer exists. Frozen copies under `benchmarks/`
   follow `benchmarks/README.md`.
   *Done (#1438):* #1472 had moved `benchmarks/runner` and the fixtures that
   used V1 to test something else to `ActorSlots`, so this step only deletes:
   `actors.rcs`, the `ActorFrameworkLowerer` and its plugin adapters, the
   plugin's pool transformations, the world-activation actor resets and OAM
   clears of the three targets, the actor-pool sprite budget, and V1's own
   fixtures and tests. Every game and sample ROM is byte-identical but
   `samples/world-activation` on NES, whose two `Scene.AdvanceActivation`
   calls no longer emit the OAM preparation only V1 reached (284 bytes of
   unreachable code). A scene activation on Game Boy no longer
   clears OAM at its commit; since #1474 every target's commit empties the
   hardware sprite table and its shadow, whatever draws them.

Steps 1, 2 and 4 fill a pool of a single type from Tiled; in steps 2 and 4
its actors embed a library piece, and `Retire`, Tiled spawns and the
world-activation reset clear such a slot (#1448). Since #1449 a pool of a
union can mix actor types that embed pieces, since a union case can hold
nested aggregates.

## Cost

- Iterating slots with a runtime index costs 1-3% more CPU per frame than one
  field per actor on every target (`docs/RetroSharp.Language.md`, section 6).
  The budget for the new pool is the same: at most 3% over the game's own
  hand-written array, with the cadence tests of every target green.
- A union slot costs one tag byte and the largest case; projected calls add
  one tag comparison per case.
- A banded draw costs one indexed address computation per pass instead of a
  constant OAM address, and the same hardware sprites as unrolled draws.

## Alternatives considered

- **Embedded SDK state** (an `ActorCore` struct the game embeds). Rejected:
  it fixes a layout the games already pack differently, and arrays of structs
  did not yet hold nested aggregates (#1311 has since allowed them).
- **Unrolling every draw at compile time.** No CPU cost, but ROM grows with
  each slot, which the 32 KB Game Boy profile cannot afford, and it does not
  help draws the game writes in its own loops (shots, HUD lives).
- **A PRODUCT-generated pool** (`Actors.Pool(4)` delegating to the game's
  type). Reuses the existing Tiled activation and scene reset, but keeps
  lifecycle logic in C# that writes RetroSharp text, out of reach of the
  game's types and harder to read.
- **Interfaces as storage or virtual dispatch.** Not allowed by the project
  rules: interface types cannot be stored, and there is no dispatch.

## Prototype

The decision is accepted when a prototype shows, with the cadence tests
green on Game Boy, NES and Master System:

1. banded draws in a loop on every target;
2. the `runner-lift` enemies in a pool with their own behavior;
3. the `ship` enemy and its shots;
4. several kinds and states of `frost-arena`.

Done so far:

- Banded draws work on Game Boy, NES and Master System/Game Gear; no
  existing ROM changes.
- Constant generic parameters work, and so do method calls on arrays inside
  fields (`pool.slots[i].Spawn(x)`), which the language rejected before.
- `runner-lift` keeps its Crawlers in `ActorSlots<EnemyState, 2>`; its
  gameplay is identical frame by frame to master on every target over two
  1,000-frame scenarios. Mean active CPU per frame changes by -4.3% to +1.7%:
  dropping the hidden off-screen draw saves more than the pool costs when
  enemies are off screen, and each drawn enemy costs 300 to 450 cycles more,
  mostly the copy through the band staging on Game Boy and NES.
- `ship` keeps its two lasers and two explosions in `ActorSlots`, one slot per
  ship, with its tests green on every target. Its single enemy stays in
  fields, so this case is shown only in part: a one-slot pool would add
  nothing until the game has several enemies.
- The prototype found and fixed two more gaps: a library's interfaces and
  unions were not namespaced, so a game's own `IActor` clashed with the SDK's;
  and an if/else in a banded loop reserved the sum of its arms.
- `frost-arena` keeps its enemies and shots in `ActorSlots` and draws its
  three HUD lives as one draw in a counted loop. Its gameplay is identical
  step by step and its cadence tests stay green; mean active CPU per step
  falls 1.7-4.2% on Game Boy, 3.4-3.5% on Master System and 9.7-12.4% on
  Game Gear, and holds on NES, mostly by dropping the V1 pool's machinery.
  Each enemy grows from 14 to 15 bytes (its pose) and loses the V1 pool's 13.
  It also showed the limits below.
- Decision 7 works (#1313): `pool.SpawnLayer(scene, "layer",
  Camera.X())`, `pool.SpawnWindow` and `pool.Defeat(slot)` fill an
  `ActorSlots` pool from Tiled, on every target, as
  `samples/actor-slots-spawn` shows with a two-case union. The Portable2D game
  analyzer turns the layer into ROM data and the code that builds each case
  (authored fields over zero, then `Spawn(x, y)`); a wrong kind, property or
  value stops the build. The lifecycle is Portable2D source
  (`actor-spawns.rcs`): the V1 camera window and 16 px retention, a spawn that
  left or that the game made inactive comes back once the window has left it
  and returned, and a defeated one never does. It keeps one byte per slot and
  one per spawn for the pool type, in a static field (#2628). The language cannot yet call a game's type
  from a generic SDK helper, so the SDK claims slots and the generated code
  places the actors; and a table read stands alone as the value of a local, so
  the generated code reads each column into a local first. A pool of a single
  type is written field by field, since whole-class element copies are not
  supported. Each frame's call costs about twice V1's on Game Boy, mostly
  runtime-indexed slot access (#1374).
  Update (2026-10-11, #1404): activating a scene returns these pools to the
  map, as V1 does. Under `Game.Run` the generated code empties every pool filled
  from Tiled on the first frame drawn after the activation completes. Spawn
  calls do nothing while an activation is pending, and with several scenes run
  only for the active one. Until #2704 a game's own loop reset its pools right
  after the request; that reset is gone, and a game's own loop that activates
  a scene and fills a pool from Tiled is a compile error.

## Limits found by the prototype

- **The band staging caps a draw in a loop** at 14 pieces on Game Boy and 9
  on NES, where RAM is short. The frost-arena enemy has 12, so on NES it
  cannot be drawn by `pool.Draw` and the game draws each slot itself.
  Writing each piece to its band directly, through an index, would remove
  both the cap and the copy. #1310 does so: Y indexes the band on NES and HL
  points into it on Game Boy, so a draw in a loop is limited only by the
  target's sprites, and frost-arena draws its enemies with `pool.Draw` on
  every target. Mean active CPU per frame of `runner-lift` falls 1.7% on NES
  and 0.6% on Game Boy, where the drawn enemies save about 290 T-cycles per
  frame but the shorter code moves a bank boundary that costs about 100; the
  frozen frost-arena falls 1.7% on both.
- **Arrays of structs could not hold nested aggregates** on any target, so a
  pooled actor could not embed Kinematics pieces such as `SubpixelShot8` or
  `DiscreteMotion`, and frost-arena copied their fields and code. #1311
  flattens a nested aggregate into its element with the layout and cost of
  the same fields written by hand, and its methods are called on
  `pool.slots[i].motion`; frost-arena's shots hold a `SubpixelShot8` again.
  An element still cannot hold an array field or a nested aggregate with a
  union field.
- **A runtime index costs more for field-heavy bodies.** Stepping frost-arena's
  shots in a loop instead of with constant indices cost up to 1,500 T-states
  per shot on Master System and pushed steps over the frame, so it keeps
  constant indices there. Cheaper element access (#1272, #1284) narrows this
  but does not remove it.
  *Update (#1374):* the 1,500 T-state figure is out of date. With the frozen
  copy's own script, the loop now costs about 361 T-states more per step than
  constant indices on Master System and Game Gear and about 403 cycles more on
  Game Boy; NES is unchanged at about 113 cycles. frost-arena now steps its
  shots in a loop.
- **`Draw` has no context**, so presentation that depends on a shared clock
  costs a byte per actor and a store per step.
- **`X()` and `Y()` mean the drawing origin**, which differs from the hit box
  when the art offset varies per form; contact queries need their own box.
  #1312 gives it a separate interface, `IHitBox`, rather than more
  requirements on `IActor`: the frozen copies under `benchmarks/` implement
  `IActor` and must keep compiling unchanged, and a pool of actors that never
  collide owes no box. Since a pool member cannot constrain `T` further and a
  generic extension on `ActorSlots<T, N>` does not resolve, the queries are
  static helpers that take the pool first: `Contact.SlotTouchesBox`,
  `Contact.SlotsTouch` and `Contact.BoxesOverlap`. They cost what the
  hand-written tests cost once a trivial accessor costs what its field costs
  (#1343).

Follow-up issues:

- #1310: write each pass straight to its band, without the staging cap.
- #1311: nested aggregates in array elements.
- #1312: contact queries for `ActorSlots`, with a hit box of their own.
- #1313: Tiled spawns into `ActorSlots` (done, above).
- #1314: simulation window and offscreen retirement (done, decision 5).
- #1315: the V1 behaviors as source pieces (done, decision 6); the removal
  of V1 is split into #1439, #1440, #1441, #1376 and #1438 ("Removing V1").
- #1316: bands for draws in nested counted loops (resolved by a build error,
  decision 4; a counted loop inside a frame loop bands by the inner loop).
- #1317: diagnostics of `Sprite.Draw` arguments that are not locals.
- #1318: assigning a whole struct element of an array inside a field.
- #1404: reset the Tiled spawns of `ActorSlots` when a scene activates (done,
  above).
