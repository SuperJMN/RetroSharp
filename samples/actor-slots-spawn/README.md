# Tiled Spawns Into Game-Owned Actors

Sample Layer: `portable-sdk`

Enemies placed in Tiled fill an `ActorSlots` pool of the game's own types. The
same `spawns.rcs` builds for Game Boy, NES and Master System.

A scout walks the 960 px level of `stage.tmj` and back while the camera follows
it. The level's `enemies` object layer places four Walkers and four Bats. The
game keeps them in `ActorSlots<Enemy, 4>`, where `Enemy` is the union
`Enemy(Walker, Bat)`, and calls once per frame:

```c
enemies.SpawnLayer(Stage, "enemies", Camera.X(), Camera.Y());
```

For each object, the SDK picks the union case its `kind` names (`Walker` or
`Bat`). Its other properties set the case fields of the same name: `speed` on
a Walker, `swing` on a Bat. The fields an object leaves out stay zero, and the
case's `Spawn(x, y)` runs last, so a Bat with no `swing` sets its own default
there. The SDK does this when it compiles the map, from the game's types: there
is no table of defaults per field.

The SDK also runs each enemy's lifecycle. An enemy comes in when the camera
window reaches it, keeps its slot while the window shows its place in the map,
and leaves it once the window no longer shows that place and the enemy is more
than 16 px outside the window. It comes in again the next time the window
reaches it. When the scout
touches a Walker, the game calls `enemies.Defeat(slot)` and makes the
Walker inactive, and that Walker never comes back. The Bats are never defeated:
they come back each time the scout returns.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out spawns.gb spawns.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out spawns.nes spawns.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out spawns.sms spawns.rcs
```

The art and tiles come from `../shared/managed-world` and
`../shared/four-slot-fixed-collection`. See "Game-owned actors (`ActorSlots`)"
in `../../docs/Portable2DActors.md` for the spawn API.
