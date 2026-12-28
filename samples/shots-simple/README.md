# Shots Simple Sample

Sample Layer: `target-acceptance`

`samples/shots-simple/shots-simple.retrosharp.json` is a Game Boy/NES/Master System
`target-acceptance` sample focused on a single thing: proving that a pool of
shots caps the number of on-screen shots at **2**, with no glitches.

The scene is deliberately bare - a small player marker on a blank scene - so the
only moving pieces are the shots. A fixed-cadence timer (`Fire.Interval`) stands
in for a player mashing the **B** (fire) button much faster than a shot can
leave the screen. The shots live in an `ActorSlots<Shot, 2>` pool, so only two
are ever live at once: a press finds no `shots.FreeSlot()` while both slots
fly and is dropped, and a new shot only appears after an earlier one leaves the
screen and frees its slot.

`Shot` is the sample's own struct: it flies right at a constant 2 pixels per
frame, with no gravity, tile collision or effects. Each frame the game steps the
live shots itself and frees with `shots.Retire(slot)` a shot that
`shots.InWindow(slot, ...)` finds past the screen (by more than 16 pixels on
Game Boy), and
`shots.Draw(...)` draws the live ones. A separate sample covers bouncing shots.

Build it with:

```sh
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out samples/shots-simple/bin/shots-simple.gb \
  samples/shots-simple/shots-simple.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes \
  --out samples/shots-simple/bin/shots-simple.nes \
  samples/shots-simple/shots-simple.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms \
  --out samples/shots-simple/bin/shots-simple.sms \
  samples/shots-simple/shots-simple.retrosharp.json
```
