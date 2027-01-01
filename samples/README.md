# RetroSharp Samples

[Documentation home](../docs/README.md) ·
[Getting started](../docs/GettingStarted.md) ·
[Language reference](../docs/LanguageReference.md) ·
[Portable2D SDK reference](../docs/Portable2DSdk.md)

Samples are classified by architectural layer in `samples/manifest.json`.
Every manifest entry has a stable, feature-named `id`; automation and historical
results should key on that identity rather than on a path that may move. Target
availability remains explicit in `targets`, while target-specific assets and
generated ROMs use their normal target extensions.

Current samples use the active language surface where it helps readability without hiding target cost: symbolic `const` values, enums for tile/flag names and zero-cost constant groups, aliases for byte-backed values, immutable `let` locals, `inline`/`pure` helper contracts, SDK dot-calls, `ActorSlots` pools of the game's own actor structs and unions, static classes, receiver methods, `switch` expressions, `while (true)` for intentional infinite loops, and compound mutation syntax for direct state updates.

`samples/fixed-union-state/fixed-union-state.rcs` is the smallest shared example of a nominal union projecting static capabilities. A mixed `RoundState` array uses runtime-indexed update and score calls, while one explicit exhaustive switch owns the tag-changing transition. Each element remains one tag plus the maximum case payload on both targets.

`samples/tile-kinds/kinds.rcs` is the `portable-sdk` sample for game-defined tile kinds: the game declares `enum TileKind { None, Mud, Wind }`, its Tiled tileset names the kinds with a `kind` property, the game walks the tiles its runner touches with `Scene.TouchTiles` and calls its `OnTouchMud` and `OnTouchWind` methods, which slow and push it, and `Scene.TileKindAt` finds the mud by name, on Game Boy, NES, Master System and Game Gear.

`samples/bobbing-sprite/bobbing.rcs` is the `portable-sdk` sample for a drawing that only moves between frames (#348): a ghost whose second frame is the first one a pixel lower stores its tiles once on Game Boy, NES, Master System and Game Gear, which its [README](bobbing-sprite/README.md) shows in the build report.

`samples/named-animations/animations.rcs` is the `portable-sdk` sample for sprites and animations read by name from Aseprite files (#366): the game asks `Animation.Clip` for the tags `walk` and `rest` of one file, and Mega Drive plays them from a file of its own with other colors and twice the steps, at the same pace and with the same source, on Game Boy, NES, Master System, Game Gear and Mega Drive, as its [README](named-animations/README.md) explains.

`samples/held-item/held-item.rcs` is the `portable-sdk` sample for points of the art (#349): `Sprite.Point` gives the place of a character's hand in the frame it shows, which its Aseprite file marks with a pixel, and a lamp follows it through a walk and a rest on both sides, on Game Boy, NES, Master System, Game Gear and Mega Drive, as its [README](held-item/README.md) explains.

`samples/parallax/` holds the `portable-sdk` programs `parallax-landscape`, `parallax-overlap`, `parallax-diagonal` and `parallax-stress`, whose Tiled maps give each tile layer a parallax factor: strips that never share a row, openings in a wall, a round trip on both axes with the scene activated again, and a pan under a HUD, sprites, audio, animation and changing tiles, on Game Boy, NES, Master System, Game Gear and Mega Drive. No target gives a layer its own speed yet, so they show a single-speed picture, without the layers the import does not draw yet (four of `parallax-landscape`, one of `parallax-stress`); the [README](parallax/README.md) says where each layer should be.

`samples/character-parts/character-parts.rcs` is the `portable-sdk` sample for animations by parts (#346) and variants of a part (#353): `Animation.Over` plays a blink that draws only the head over a walk in four directions, each at its own pace, with the head where a point of the Aseprite file marks it and a shield that passes behind the body, and `Sprite.Variant` changes the shield for a larger one with a button at any moment, on Game Boy, NES, Master System, Game Gear and Mega Drive. The source is the same on the five, and Mega Drive reads a file of its own with twice the steps at the same pace, as its [README](character-parts/README.md) explains.

`samples/collectibles/coins.rcs` is the `portable-sdk` sample for collectible tiles: the game declares `enum TileKind { None, Coin }`, its Tiled tileset names the coin's kind and the sky tile it leaves behind with `kind` and `collected` properties, and `Scene.Collect` takes the coins a runner's box covers, which stay taken while the camera scrolls a level wider than the screen away and back and come back when `Scene.Activate` starts the level again, on Game Boy, NES, Master System, Game Gear and Mega Drive.

`samples/tile-switches/gate.rcs` is the `portable-sdk` sample for changing tiles at run time: touching a switch, a tile of the game's `Switch` kind, runs `Scene.SetTile` from the game's `OnTouchSwitch` method, which turns a gate far to the right into sky, by the `name` its Tiled tileset gives the sky tile, and the switch into a pressed one; the runner walks through where the gate stood, the changes stay while the camera scrolls a level wider than the screen away and back, and `Scene.Activate` closes the gate again, on Game Boy, NES, Master System, Game Gear and Mega Drive.

`samples/tile-pieces/tile-pieces.retrosharp.json` is the `portable-sdk` sample for the tile pieces of `RetroSharp.Kinematics` over game-defined tile kinds: the game's `OnTouchVine`, `OnTouchSpring` and `OnTouchSpikes` methods, called for each kind `Scene.TouchTiles` walks, call `ClimbPiece`, `SpringPiece` and `SpikesPiece`, so a `KinematicBody` hero climbs a vine without gravity, is launched by a spring above a ledge no jump reaches, and loses a heart, once per cooldown, only when it lands on spikes, on Game Boy, NES, Master System and Game Gear.

`samples/platformer-showcase/platformer-showcase.retrosharp.json` is the `portable-sdk` sample that puts the Tiled platformer mechanics together in one level: a vine, a spring and spikes of game-defined tile kinds whose methods call the `RetroSharp.Kinematics` tile pieces, coins taken with `Scene.Collect` that stay taken while the camera scrolls away and back, and a door placed in Tiled, an `ITrigger` that `Triggers.Update` runs, whose handler activates a second scene with its own music; the second scene's door leads back and the coins are there again. Its README says what each piece costs and which limits the level touches, on Game Boy, NES, Master System and Game Gear.

`samples/top-down-rooms/top-down-rooms.retrosharp.json` is the `portable-sdk` sample of the RPG roadmap (#3327): a top-down world of three rooms, a hall one Game Boy screen big, a field that scrolls on both axes and a tower taller than every target's screen, joined by doors, `ITrigger` objects whose target names a place in another room, and a chest that opens with `Scene.SetTile` when the player touches it, on Game Boy, NES, Master System, Game Gear and Mega Drive. Its README says which sub-issue of the roadmap changes what it shows.

`samples/pause-screen/pause-screen.retrosharp.json` is the `portable-sdk` sample for `Scene.Cover` (#3705): Start covers a zone that scrolls on both axes with a page of text and a cursor the pad moves, under a HUD row that stays, and Start again shows the zone as it was, with its slime mid-walk, its cut bush and the gem the bush dropped. It builds for the Game Boy, the NES, the Master System and the Game Gear.

`samples/dialogue-box/dialogue-box.retrosharp.json` is the `portable-sdk` sample for the dialogue box, `Scene.Cover(rows)` (#3704): A covers the last two rows of the playfield of a zone that scrolls on both axes with a box of two lines, above a HUD row that stays, while the zone keeps showing above the box, and A again gives the map back as it was. It builds for all five targets.

[`samples/save/save.rcs`](save/README.md) demonstrates `Save` on all five targets. A adds a coin, Start stores the game's `Progress` and B erases it. Restart to see the last saved count. The build selects MBC1 on Game Boy, the Sega mapper on Master System and Game Gear, MMC3 on NES and odd-address SRAM on Mega Drive.

`samples/emberwick-ai/emberwick-ai.retrosharp.json` (id `emberwick-ai-fixture`) is the fixture of the `RetroSharp.AI` tests (#4210, #4218, #4531), a top-down adventure with original test media. It extends the game with zero-copy `AI.Expose` state (including live `foes` union slots and `boss` HP), lifecycle-aware `AIEvent` emission (`HeroDied` vs `NewGame`), `CompanionActions : IAIActor` dispatched via `AI.Poll`, `AI.DescribeFile` lore, paginated `AIDialogue` with choice menus, and non-blocking HUD row 1 `AIBark` remarks when connected to `RetroSharp.AI.Mcp` or `RetroSharp.AI.Runner`, while falling back cleanly to classic static villager dialogue and stationary behavior when offline (`AI.IsConnected() == false`), on Game Boy, NES, Master System and Game Gear (with `AIBark` degrading cleanly under `Hud.UsesSprites` on SMS/GG).

`samples/actor-slots-behaviors/actor-slots-behaviors.retrosharp.json` is the `portable-sdk` sample for the enemy behaviors of `RetroSharp.Kinematics`, which replace V1's `EnemyBehavior`: `ActorSlots` pools of the game's own Sentries (`PatrolMotion` and `Cadence`), Hounds (`ChaserMotion`) and Drops (`FlyerMotion`), on Game Boy, NES, Master System and Game Gear.

Use `static class` for constant groups and helpers, and `struct` for fixed values with fields and methods. Free functions can add behaviour with an explicit receiver.

| Layer | Meaning |
| --- | --- |
| `portable-sdk` | A source sample that is allowed to prove cross-target SDK portability. It must not call target intrinsics or transitional helpers. |
| `target-intrinsic` | A sample that demonstrates raw setup or hardware-shaped calls. It may build on more than one declared target, but it is not evidence that those calls form a portable API. |
| `target-capability-spike` | A target-specific spike for a capability-gated SDK feature whose cross-target contract is not complete yet. |
| `target-acceptance` | A target-specific acceptance sample for a runnable scenario. It can use transitional calls while they are explicitly documented. |

The portable quarantine check in `RetroSharp.Core.Tests` reads the manifest and rejects transitional or target-intrinsic calls inside `portable-sdk` samples. Raw calls such as `Scroll.Set(...)`, `Tilemap.Set(...)`, `Tilemap.Fill(...)`, and `Palette.Set(...)` belong only in `target-intrinsic`, `target-capability-spike`, or documented `target-acceptance` samples.

## Stable Canaries And The Runner

The repository distinguishes between focused technical samples in `samples/` and playable games in `games/`.

The games are live and editable: no test reads them
(`docs/workflow/Gameplay.md`).

Focused samples are the stable behavioral canaries. In particular,
`platformer-landing` and `oneway-platform` own platformer collision and landing;
`actor-contact-lifecycle` owns top-contact capture over `ActorSlots` and
`Contact`, conditional single defeat, state preservation, defeated
presentation, and the freed slot; `world-activation` owns portable Stage1 ->
Stage2 -> Stage1 activation, explicit audio service, the reset of an
`ActorSlots` pool filled from Tiled, and authored-fresh reentry;
`tiled-triggers` owns game-defined Tiled triggers: doors whose `SceneAsset`
and `MusicAsset` fields switch rooms and music from their own handler under a
following camera, and signs whose `OnEnter` and `OnExit` handlers show a
message;
the `tiled-hscroll-*`, `tiled-vertical-scroll`, and `deadzone-follow` samples own
streaming and camera behavior; and `audio-mixed-load` owns mixed audio, sprite,
camera, and cadence load. The `executable-banking` sample owns the NES's
tracked automatic-selection path for `nes-mmc3-tvrom-codebank-v1`, and the
NES-only `phase-banked-frame` pair owns phase-based R6 bank placement: a
candidate whose hot frame loop must stay whole in one bank, and a control that
shares the same frame source for the steady-state baseline. Full-stage
pack and layout contracts use the versioned
fixtures under `validation/fixtures/`, not the runner. Shared canaries consume
assets from `samples/shared/platformer-assets` and `samples/shared/emberwick`; no
sample may depend on assets under `games/`.

For game-owned source organization, samples can use a `retrosharp.json` or
`*.retrosharp.json` project manifest that lists multiple source files and local
`libraryPaths`/`libraries`. That manifest is not a new architectural layer: it
just defines the compilation unit and the source-only library imports that are
loaded for it. `libraryPaths` discovers local packages; `libraries` names the
import paths to inject. Source-only library packages remain the separate
mechanism for code that should be reused across projects.

`samples/source-library-package/source-library.retrosharp.json` is the smallest
portable source-library sample: the project loads `Acme.Timing` from
`samples/source-library-package/lib` and proves that local source-only packages
compile for Game Boy and NES without adding compiler plugins.

Full playable games live under `games/`:
- `games/push-box`: Sokoban puzzle game with 20 levels.
- `games/falling-blocks`: Tetris-style falling blocks game.
- `games/ship`: vertical shooter ported from a TI-84 Plus CE game.
- `games/tanky`: platformer with a tank for the five consoles.

See [`games/README.md`](../games/README.md) for game documentation and instructions for building game ROMs.

`samples/static-drawing/drawing.rcs` is the canonical static-rendering identity
for the five cartridge targets. Private compile-time target variants in that one
source retain each original raw palette/tilemap fixture and its exact visible
projection without adding runtime dispatch or a target-specific public API.
The manifest alone declares target availability for the neutral identity.

`samples/platformer-landing/platformer-landing.retrosharp.json` is the focused
Game Boy/NES/Master System `target-acceptance` platformer identity. One shared source and one
32x20 Tiled map prove word-wide Y=304 grounding, a collision wall, horizontal
camera and packed boundaries, a complete jump/apex/landing, return without
reset, and exactly one authored fall reset. It uses only existing Portable2D
calls; the genre policy stays in sample source. Exact-ROM budgets and visual
evidence are recorded in
[`docs/history/PlatformerLandingFunctionalAcceptance.md`](../docs/history/PlatformerLandingFunctionalAcceptance.md).

`samples/audio-mixed-load/audio-mixed-load.retrosharp.json` is the shared
Game Boy/NES `target-acceptance` audio canary. One Portable2D source keeps BGM
active while two SFX complete, the player performs airborne work, two
metasprites move, collision probes execute, and the packed camera/background
remain active. Its per-physical-frame service, ordered APU/DPCM, visual, bank,
and write-timing contract is recorded in
[`docs/history/AudioMixedLoadFunctionalAcceptance.md`](../docs/history/AudioMixedLoadFunctionalAcceptance.md).

`samples/audio-sfx-priority/audio-sfx-priority.retrosharp.json` is the focused
interactive sample for channel priority on Game Boy, NES, Master System
and Mega Drive. Press A to throw or B to pull. The Sega builds convert
the NES throw and the Game Boy pull for the PSG. The music keeps advancing
and takes back each channel when the effect ends.

`samples/world-strip/strip.rcs` is the `portable-sdk` sample for `Scene.Strip`: a corridor drawn 208 pixels wide with a wall on each side, composed for the screen of Game Boy, NES, Master System and Game Gear from one source, with a ship that finds the walls from `Viewport.Left`, `Viewport.Width` and the wall width. `samples/repeat-vscroll/repeat.rcs` is the `portable-sdk` sample for `Scene.RepeatVertically()`: an 80-pixel strip the camera climbs without end on Game Boy, NES and Master System from one source, with a ship drawn in world space whose `Camera.AabbOverlaps` answer follows the repeated rows. `samples/source-vscroll/vscroll.rcs` is a Game Boy and Master System `target-acceptance` sample for vertical camera movement over source-authored columns. `samples/tiled-tall/tall.rcs` is the Game Boy and Master System `target-acceptance` sample for vertical camera movement over a tall Tiled map loaded with `Scene.Load(...)`, proving row streaming into the wrapped background buffer. `samples/tiled-hscroll/` contains four Tiled canaries for Game Boy, NES, Master System and Mega Drive over stable `stage1` visuals: `tiled-hscroll-short` scrolls a collision-free 64x20-cell crop, `tiled-hscroll-full` scrolls the complete collision-free 156x20-cell `stage1` at zero NES Y, `tiled-hscroll-offset` repeats the full fixture at a non-zero vertical camera offset, and `tiled-stage1-diagonal-speed-sweep` traverses the full stage diagonally at slow, medium, and runner-fast cadences while omitting players, input, sprites, audio, and collision queries. `samples/tiled-vertical-scroll/vertical-scroll.rcs` is the Game Boy, NES, Master System and Mega Drive `target-acceptance` sample for vertical camera movement over a 40x60 Tiled map loaded with `Scene.Load(...)`: Game Boy builds the same source, and NES proves the Tiled source enters the four-screen vertical path across all four nametables. `samples/tiled-gb-diagonal-streaming/diagonal-streaming.rcs` is the Game Boy-only `target-acceptance` sample for diagonal camera movement over a 40x40 Tiled map loaded with `Scene.Load(...)`, proving both wrapped columns and rows are streamed from the imported map. `samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs` is the Game Boy, NES, Master System and Mega Drive `target-acceptance` sample for diagonal camera movement over a 50x60 Tiled `Scene.Load(...)` map: NES proves the imported map populates the four-screen surface across both axes, and Game Boy keeps diagonal Tiled streaming coverage. `samples/deadzone-follow/deadzone.rcs` is the Game Boy, NES and Master System `target-acceptance` sample for 2-axis dead-zone camera following over a 64x60 Tiled `Scene.Load(...)` map: the scripted player point moves inside a central band before the camera advances by at most one pixel per frame on both axes. `samples/source-free-scroll/freescroll.rcs` is a Game Boy, NES and Master System `target-acceptance` sample for diagonal camera movement over source-authored columns: NES proves preloaded four-screen free scroll over a bounded 64x60 surface, and Game Boy proves staggered one-edge-per-VBlank streaming over source-authored columns. The frozen `benchmarks/runner` project exercises this path in a full gameplay loop. `samples/runner-projectile/runner-projectile.retrosharp.json` is the minimal runner-derived Game Boy/NES/Master System projectile acceptance path: Pilot stays on screen, pressing `B` or `A` throws a fireball from separate call sites, and the sample keeps its own `Fireball` and muzzle-flash `Flash` structs in two `ActorSlots` pools against a small source-authored floor instead of the full runner scene: the fireballs arc, bounce off the floor through `Scene.AabbTiles`, burn out and leave the screen, and a throw while both fly is dropped. `samples/shots-simple/shots-simple.retrosharp.json` is a Game Boy/NES/Master System `target-acceptance` sample focused purely on the cap of a pool of shots: a scripted fire cadence stands in for a player mashing `B`, and an `ActorSlots<Shot, 2>` pool proves that at most two straight shots are ever on screen at once (a press finds no free slot and is dropped until a shot leaves the screen, which `pool.InWindow` tells and `pool.Retire` frees). It carries no effects, gravity, or tile collision. `samples/shots-bouncy/shots-bouncy.retrosharp.json` is its bouncing companion: the same two-slot cap, but each shot falls under gravity and bounces off a solid floor (`Scene.Flags` `Solid` cells that the shot finds with `Scene.AabbTiles`) while it travels right. Its scene starts at the top of the screen, so the floor the shots bounce on is visible on every target.

`samples/effects/effects.rcs` is the `portable-sdk` sample for `Screen.Play` and the sprite effects of `Sprite.Draw`, built for Game Boy, NES, Master System, Game Gear and Mega Drive from one `Game.Run` source: the game starts with `Effect.FadeIn`, `A` plays `Effect.Flash` and `B` plays `Effect.FadeOut` and then `Effect.FadeIn`, while four faces show `Effect.Blink`, a `Flash` hit every 64 frames, `Effect.Glow` and `Effect.None`.

## Building ROMs

Sample ROMs are build outputs and are not tracked in the repository. Run this
from the repository root to build every manifest sample and game for each
declared target into `out/roms/`:

```sh
python3 tools/roms/build_all.py
```

Pass sample ids such as `platformer-landing` to build fewer, `--target` to
build one target, or `--dry-run` to list the selection. Manifest entries can
declare `libraryPaths` for local source-only packages and `libraries` for the
import paths to load.
