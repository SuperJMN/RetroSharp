# Climbing, Springs and Spikes on Tile Kinds

Sample Layer: `portable-sdk`

A hero climbs a vine, bounces off a spring and gets hurt by spikes. The game
declares the tile kinds and decides what each one does; the
[RetroSharp.Kinematics tile pieces](../../sdk/RetroSharp.Kinematics/README.md#tile-pieces)
do the motion. The same `src/main.rcs` builds for Game Boy, NES, Master System
and Game Gear.

The game names its kinds, `None` first:

```c
enum TileKind { None, Vine, Spring, Spikes }
```

In Tiled, each tile of `pieces.tsj` names its kind with a string property
`kind`. The vine is climbable and not solid. Its top tile is a `Vine` and also
a one-way `Platform`, so the hero stands on it after climbing out and climbs
down through it. The spring and the spikes are solid blocks on the ground.
`level.tmj` puts the vine beside a one-way ledge that no jump reaches, with a
short vine standing on that ledge, the spring under a higher ledge, and the
spikes at the far left.

For each kind, a method of the game calls a piece:

```c
void OnTouchVine(TileContact contact) { climb.Touch(player, contact); }

void OnTouchSpring(TileContact contact)
{
    bool launched = SpringPiece.Launch(ref player, contact, Tuning.SpringImpulse);
    ...
}

void OnTouchSpikes(TileContact contact)
{
    u8 damage = spikes.Touch(player, contact, TileSides.Bottom, Tuning.SpikeDamage, Tuning.SpikeCooldown);
    ...
}
```

Once per frame the game counts down the spikes, walks the tiles its box
touches and calls the method of each kind, then climbs or steps:

```c
spikes.Step();
TileTouch touch = Scene.TouchTiles(player.x - 1, player.y, 18, 17);
while (touch.Next())
{
    if (touch.kind == TileKind.Vine) { OnTouchVine(touch.contact); }
    else if (touch.kind == TileKind.Spring) { OnTouchSpring(touch.contact); }
    else if (touch.kind == TileKind.Spikes) { OnTouchSpikes(touch.contact); }
}
bool climbed = climb.Step(ref player, axis, vertical, jumpPressed, Tuning.ClimbSpeed, rules.jumpImpulse, Tuning.MaxX, Tuning.MaxY, tiles);
if (!climbed)
{
    player.Step(rules, axis, run, jumpPressed, jumpHeld, Tuning.MaxX, Tuning.MaxY);
}
```

The box reaches one pixel to each side, so the spikes' sides count as touched,
and one pixel below the feet. Controls:

- Left and Right walk, and B runs.
- A jumps.
- Up and Down climb the vine one pixel a frame, with no gravity. Climbing out of
  its top leaves the hero standing on it, and a jump lets go.
- Landing on the spring launches the hero with twice a jump's speed. It still
  moves at most four pixels a frame, so it keeps that top speed longer and rises
  high enough for the ledge above the spring.
- The spikes hurt only from above. Each hurt costs a heart, bounces the hero
  and makes it blink, and they cannot hurt again for 60 frames. Their sides
  are safe to touch. After the third heart the game puts the hero back at the
  start.

Measure its frame cost from the repository root with the script in this
directory, which walks the hero onto the spikes, up the vine and onto the
spring:

```bash
python3 tools/perf/frame_budget.py tile-pieces --script samples/tile-pieces/budget-script.json
```

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out pieces.gb tile-pieces.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out pieces.nes tile-pieces.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out pieces.sms tile-pieces.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out pieces.gg tile-pieces.retrosharp.json
```

The tiles are in `../shared/tile-pieces` and the hero comes from
`../shared/managed-world`.
