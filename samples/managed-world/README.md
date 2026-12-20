# Managed scene

Sample Layer: `portable-sdk`

`Game.Run` owns the frame cycle and input snapshot. The game registers
`Camera.Follow(player)` in `Start`; its fixed nested player state is used by
`Update` and `Draw`. The 64×40 Tiled room has solid borders and two internal
walls. Hold Right and Down to cross world coordinate 255; the AABB query stops
the 16×16 player at solid tiles. Scene and sprite coordinates stay signed
16-bit values at this API boundary.

`Sprite.DrawWorld` projects against the published camera, while `Sprite.Draw`
uses screen coordinates. The second sprite at (8,8) is a stationary HUD marker.
`Scene.AabbHitTop` returns the selected tile top in world pixels or `-1` when
there is no hit. Movement policy remains in the source, not in the compiler.

Build from this directory with:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- managed-world.retrosharp.json
```

The project builds `bin/managed-world.gb`, `bin/managed-world.nes` and
`bin/managed-world.sms`. The source uses only `samples/shared/managed-world`
assets, shared by GB, NES and Master System; on Master System the hero's planned
colors keep off the entries its sprite palette declaration fixes.
