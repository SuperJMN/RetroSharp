# Tiled Triggers

Sample Layer: `portable-sdk`

Doors and signs placed in Tiled, with what they do programmed by the game. The
same `src/main.rcs` builds for Game Boy, NES, Master System, Game Gear and Mega Drive.

Two rooms, `RoomA` and `RoomB`, are Tiled maps of 32 by 9 tiles of 16 pixels in
`samples/shared/tiled-triggers/`, wider than the screen of every target, and
the camera follows the player (`Camera.Follow(player)` in `Start`). Each room
has a `triggers` object layer with a door and two signs, drawn as rectangles,
whose Tiled class names their type. The game declares one struct per kind of
object, conforming to `ITrigger`:

```c
struct Door : ITrigger
{
    TriggerTarget target;
    MusicAsset music;

    void OnInteract(ref Player player)
    {
        player.x = target.x;
        player.y = target.y;
        Scene.Activate(target.scene);
        Music.Play(music);
    }
}

struct Sign : ITrigger
{
    u8 message;
    void OnEnter(ref Player player) { player.message = message; }
    void OnExit(ref Player player) { player.message = 0; }
}
```

Each object's type in Tiled names the struct, and its properties are named like
the fields: RoomA's door has `target` `room-b/middle` and `music` `ThemeB`,
and RoomB's door leads back with `room-a/middle` and `ThemeA`. A `TriggerTarget`
field takes the name of a Tiled object, written `<map>/<object>`: the map's file
name without `.tmj` (the one a `SceneAsset` loads) and the object's Name. Here
`middle` is a point object in each room's `places` layer, so moving it in Tiled
moves where the door puts the player, with no number to keep in the other map.
A door can just as well name the other door, once that door has a Name in Tiled
(`room-b/door`). The SDK resolves it when it compiles to the scene and the
object's position. It checks everything: a type, field, music or map the game
does not declare, and an object that is missing or named twice, stop the build
with the map, layer and object. The coordinate form still works:
`SceneAsset target; u8 entry;`.

Each frame the game calls, once, with the player as the body whose box the
triggers test (`Player : IHitBox`):

```c
Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
```

Hold Right or Left to walk; the room scrolls with the player. While the player
stands by a sign, its message (1 to 4) shows as a row of heroes at the top of
the screen. Press Up in front of the door, at the right end of the room: the
other room loads with its own music, the player stands at the object the door
names, and the room shows with the camera already centred on the player: the
display stays off while the camera moves there. The call runs the active
room's triggers, and once a door asks for a scene the rest of that frame's
triggers wait.

The door activates the scene from its own handler, under the following camera:
`Scene.Activate` only records the request, and `Game.Run` loads the scene and
places the camera on the player at its fixed point of the frame
(`docs/SceneActivation.md`). An actor's method or a helper function can request
it the same way.

The SDK turns each layer into ROM columns, one loop that tests the player's
box against each object, and one helper per type and handler; no dispatch table
is added, and each further object costs a few bytes of ROM. The sign's type has
`OnEnter` and `OnExit`, so the SDK keeps one bit per sign in `Player`, which
says whether the player was inside. A trigger's fields are read-only: the
handlers keep what they change in `Player`. The door's scene and music are
asset selectors, each held in a byte (`docs/RetroSharp.Language.md`).

Build from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out samples/tiled-triggers/bin/tiled-triggers.gb \
  samples/tiled-triggers/tiled-triggers.retrosharp.json
```

Use `--target nes`, `--target sms`, `--target gg` or `--target md` for the other machines. The rooms are the
same size and stream origin, which the NES needs to switch scenes
(`docs/SceneActivation.md`). Master System and Mega Drive play the music through the PSG
(ADR 0006).
