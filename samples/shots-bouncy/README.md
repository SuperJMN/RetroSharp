# Shots Bouncy Sample

Sample Layer: `target-acceptance`

`samples/shots-bouncy/shots-bouncy.retrosharp.json` is a Game Boy/NES/Master System
`target-acceptance` sample. It is the bouncing companion to `shots-simple`: the
same two-slot `ActorSlots<Shot, 2>` pool, but each shot falls under gravity and
bounces off a solid floor while it travels right.

As in `shots-simple`, a fixed-cadence timer (`Fire.Interval`) stands in for a
player mashing the **B** (fire) button much faster than a shot can leave the
screen. Only two bouncing shots are ever live at once: a press finds no
`shots.FreeSlot()` while both slots fly and is dropped, and a new shot only
appears after an earlier one leaves the screen.

The floor is a solid row along the bottom of the scene, which starts at the top
of the screen (`StreamY` 0) so the floor is on screen: `Scene.Column(...)` draws
the visible floor tiles and the matching `Scene.Flags(...)` mark those cells
`Solid` (1). Each frame a shot moves 2 pixels right, moves by its vertical
speed, which gravity then grows by 1, and asks `Scene.AabbTiles(...)` whether
its 8x8 box overlaps a solid cell; if so, it bounces up at 6 pixels per frame
and gravity pulls it back into an arc. The scene is 32 columns wide, so the
floor runs under the whole screen on every target. A shot frees its slot once it
leaves the screen: at once on the 256-pixel-wide NES and Master System screens,
and 16 pixels past the edge on Game Boy (`shots.InWindow` for X, the shot's own
`InRows` for Y).

Build it with:

```sh
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out samples/shots-bouncy/bin/shots-bouncy.gb \
  samples/shots-bouncy/shots-bouncy.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes \
  --out samples/shots-bouncy/bin/shots-bouncy.nes \
  samples/shots-bouncy/shots-bouncy.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms \
  --out samples/shots-bouncy/bin/shots-bouncy.sms \
  samples/shots-bouncy/shots-bouncy.retrosharp.json
```
