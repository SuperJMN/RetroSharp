# Platformer Mechanics from Tiled

Sample Layer: `portable-sdk`

A small platformer level that puts the SDK's Tiled mechanics together: a vine
to climb, a spring, spikes, coins, and a door to another scene with its own
music. Everything is placed in Tiled and every piece is a high-level SDK call.
The same `src/main.rcs` builds for Game Boy, NES, Master System and Game Gear.

## The level

Two scenes, `Meadow` and `Cave`, are Tiled maps of 32 by 9 tiles of 16 pixels,
`meadow.tmj` and `cave.tmj`, over one tileset, `tiles.tsj`. They are wider than
the screen of every target, and the camera follows the hero
(`Camera.Follow(hero)`).

Walking right through the meadow, the hero:

1. takes three coins on the ground;
2. climbs a vine to a ledge with two more coins, which no jump reaches;
3. drops off the ledge and crosses spikes set in the ground, which cost a
   heart unless the hero jumps them;
4. jumps onto a spring, which launches it onto a high ledge that only the
   spring reaches;
5. takes the coin on the high ledge and presses Up in front of the door.

The cave loads with its own music. Its door leads back to the meadow, with the
meadow's music, and every coin is there again: activating a scene brings back
its collectibles.

Controls: Left and Right walk and B runs, A jumps, Up and Down climb the vine,
and Up in front of a door goes through it. After the third heart the hero
starts again at the meadow's left end.

## The pieces

**Tile kinds.** The game names its kinds, `None` first, and `tiles.tsj` gives
each tile its kind with a string property `kind`:

```c
enum TileKind { None, Vine, Spring, Spikes, Coin }
```

The vine is not solid; its top tile is a `Vine` and also a one-way `Platform`,
so the hero stands on it after climbing out. The spring and the spikes are
solid. The ledges are one-way platforms.

**Tile pieces.** The game walks the tiles of each kind under the hero's box with
`Scene.TouchTiles`, and its method for each kind calls a
[RetroSharp.Kinematics tile piece](../../sdk/RetroSharp.Kinematics/README.md#tile-pieces):
`ClimbPiece` for the vine, `SpringPiece` for the spring and `SpikesPiece` for the
spikes, which hurt only from above, once a second. What a hurt does, a lost
heart and a bounce, is the game's.

**Coins.** The coin tile has the kind `Coin` and a string property `collected`
that names the tile it leaves behind, `sky`, the `name` of the sky tile. Every
frame the game takes the coins under the hero:

```c
coins += Scene.Collect(hero.body.x, hero.body.y, 16, 16, TileKind.Coin);
```

A taken coin turns into sky and stays sky while the camera scrolls away and
back, until the meadow is activated again.

**Doors.** Each scene has a `doors` object layer with one door, an object of
type `Door` whose properties name the scene it leads to, the column the hero
enters at and the music:

```c
struct Door : ITrigger
{
    SceneAsset target;
    u8 entry;
    MusicAsset music;

    void OnInteract(ref Hero hero)
    {
        i16 x = (i16)entry * 16;
        hero.StandAt(x);
        Scene.Activate(target);
        Music.Play(music);
    }
}
```

The meadow's door has `target` `Cave`, `entry` 16 and `music` `CaveTheme`; the
cave's door leads back with `Meadow`, 13 and `MeadowTheme`. A trigger handler
takes a type the game declares, so the game keeps its `KinematicBody` inside its
own `Hero`, which is also what the camera follows:

```c
struct Hero : ICameraTarget
{
    KinematicBody body;

    pure i16 X() => body.x;
    pure i16 Y() => body.y;
    pure i16 Width() => body.Width();
    pure i16 Height() => body.Height();
    ...
}
```

**One frame.** The game counts down the spikes, touches the tiles, climbs or
steps, takes the coins, and runs the doors last:

```c
spikes.Step();
TileTouch touch = Scene.TouchTiles(hero.body.x - 1, hero.body.y, 18, 17);
while (touch.Next())
{
    if (touch.kind == TileKind.Vine) { OnTouchVine(touch.contact); }
    else if (touch.kind == TileKind.Spring) { OnTouchSpring(touch.contact); }
    else if (touch.kind == TileKind.Spikes) { OnTouchSpikes(touch.contact); }
}
bool climbed = climb.Step(ref hero.body, axis, vertical, jumpPressed, ..., tiles);
if (!climbed) { hero.body.Step(rules, axis, run, jumpPressed, jumpHeld, Tuning.MaxX, Tuning.MaxY); }
coins += Scene.Collect(hero.body.x, hero.body.y, 16, 16, TileKind.Coin);
...
Triggers.Update(ref hero, hero, interact: Input.WasPressed(Button.Up));
```

The order matters: once a door asks for a scene, the SDK refuses tile queries
and camera moves for the rest of the frame, so the doors come after the tile
pieces and the coins. `Triggers.Update` runs the active scene's doors, with the
hero's box (`Hero : IHitBox`).

## What it costs

Each piece costs what its own documentation says; this level adds no runtime of
its own.

- Tile kinds cost no RAM: a kind lives in the flags byte every scene cell
  already has. A handler runs on every frame the box covers its tile.
- The tile pieces are fixed state and inline statements: a climbing pixel costs
  about one `Scene.AabbTiles` probe, and a touch, a launch or a step off the vine
  300 to 1,200 of the target's cycles ("Tile pieces" in
  [`docs/Portable2DScenes.md`](../../docs/Portable2DScenes.md)).
- Each coin is one bit of RAM, and the collectible runtime takes its RAM and
  vertical blank once for the program; a 16x16 box over 16x16 tiles costs
  about 5,000 Game Boy T-cycles a frame, 1,000 NES cycles and 3,500 Master
  System T-states ("The cost of collectibles" in
  [`docs/Portable2DInternals.md`](../../docs/Portable2DInternals.md)).
- Each door is a few bytes of ROM columns; the SDK adds one loop over a scene's
  doors and one helper per handler ("Triggers from Tiled").
- An activation loads the whole scene with the display off, and the camera
  shows it already on the hero.

Measured with the script in this directory, which plays the whole level, from
the repository root:

```bash
python3 tools/perf/frame_budget.py platformer-showcase --script samples/platformer-showcase/budget-script.json
```

| Target | Mean step of play | Heaviest step of play | Frame | Each door |
| --- | --- | --- | --- | --- |
| Game Boy | about 43,400 T-cycles | about 68,300 T-cycles | 70,224 T-cycles | 1 step with the display off, of about 280,000 to 310,000 T-cycles |
| NES | about 17,400 CPU cycles | about 22,900 CPU cycles | 29,781 CPU cycles | 7 or 8 steps with the display off, of up to about 26,600 CPU cycles |
| Master System | about 35,800 T-states | about 51,600 T-states | 59,736 T-states | 8 steps with the display off, one of about 129,000 to 137,000 T-states |
| Game Gear | about 35,900 T-states | about 51,700 T-states | 59,736 T-states | 8 steps with the display off, one of about 86,000 to 91,000 T-states |

Every step of play fits its frame on every target. The Game Boy is the tight
one: its heaviest step of play leaves about 2,000 T-cycles, under 5 scanlines,
of its frame. A door is another matter: its activation loads the scene with
the display off, in one step on the Game Boy, which takes about four frames,
and over several steps on the other targets, one of which takes about two
frames on the Master System and one and a half on the Game Gear. The tool
tells those steps from steps of play by the display, as the test machine sees
it: its "display off" line names them, two runs of steps in this script, one
per door, and the work, margins and overruns leave them out.
`FrameBudgetSampleTests` measures the sample with this script on every target
and holds both: the script goes through both doors, and no step of play
overruns.

## The limits it touches

- **One scene size.** Both scenes are 32 by 9 tiles of 16 pixels. The Master
  System and the Game Gear activate scenes of one size, and the NES keeps the
  whole 512-pixel scene in its two name tables, so it streams nothing; both
  scenes also share the stream origin, which the NES needs to switch scenes
  (`docs/SceneActivation.md`).
- **Coins per column.** The Game Boy, the Master System and the Game Gear
  stream the meadow's columns, and a streamed column redraws at most 16
  collected 8x8 tiles on the Game Boy and 8 on the Master System and the Game
  Gear, so four and two 16x16 coins; the meadow has at most one coin a column.
- **Doors last.** A door's activation stops the frame's tile queries, so
  `Triggers.Update` comes after `Scene.TouchTiles` and `Scene.Collect`.
- **The trigger's player type.** It must be a struct of the game, not
  a library type such as `KinematicBody`, which is why the hero wraps its body.
- **Door entries.** The level puts both entries in the middle of their scenes,
  away from the ends: a choice of this level, not an SDK limit. The camera
  reaches the hero while the display is still off, and an entry at the far end
  of a wide scene shows about as soon, since the camera does not walk there
  (original issue #1509).
- **The vertical room.** Nine tiles are enough for a vine of five tiles and a
  spring launch, which rises about 90 pixels.

## Build the ROMs

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out showcase.gb platformer-showcase.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out showcase.nes platformer-showcase.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out showcase.sms platformer-showcase.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out showcase.gg platformer-showcase.retrosharp.json
```

The tiles are in `../shared/platformer-showcase`: the tile-pieces tiles at twice
their size, the collectibles' coin and a door. The hero comes from
`../shared/managed-world`, the meadow's music from
`../shared/platformer-assets` and the cave's from `../shared/managed-audio`. The
Master System plays both themes through its PSG (ADR 0006).
