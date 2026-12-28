# Scene Activation

Sample Layer: `portable-sdk`

Portable Game Boy/NES/Master System/Mega Drive canary for explicit `SceneAsset` activation. It runs
Stage1 -> Stage2 -> Stage1 automatically while the music `Game.Run` plays goes
on through every activation.

The stages use distinct visuals and collision flags. Stage1 owns one actor and
Stage2 intentionally owns none. The actor is the sample's own `Crawler`, which
walks right on a `PatrolMotion` from `RetroSharp.Kinematics`, in an
`ActorSlots<Crawler, 1>` pool, a field of the game, that `pool.SpawnLayer(...)`
fills from each stage's `actors` layer. Both scene-bound spawn calls stay in
`Update`, and each runs only while its scene is active. The game requests each
scene with `Scene.Activate`, and `Game.Run` empties the pool once the scene is
active: Stage2 does not keep Stage1's crawler, and returning to Stage1 spawns it
afresh where Tiled placed it rather than restoring its last position.

The project manifest loads `RetroSharp.Kinematics` from `sdk/` through
`libraryPaths`, as `samples/actor-slots-behaviors` does. Until #1440 the crawler
was a V1 `Enemies.Def` Patrol, which turned round every 256 steps; a
`PatrolMotion` counts at most 255, so on the last Stage1, which the sample
never leaves, the crawler turns one step sooner. The first two stages last 120
frames, too few for either to turn.

Build from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --runtime-abi-out samples/world-activation/bin/world-activation.gb.runtime-abi.json \
  --out samples/world-activation/bin/world-activation.gb \
  samples/world-activation/world-activation.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes \
  --runtime-abi-out samples/world-activation/bin/world-activation.nes.runtime-abi.json \
  --out samples/world-activation/bin/world-activation.nes \
  samples/world-activation/world-activation.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms \
  --out samples/world-activation/bin/world-activation.sms \
  samples/world-activation/world-activation.retrosharp.json
```

Master System reads the shared crawler art from its `.nes.png` variant (ADR 0010)
and plays the music through its PSG (ADR 0006).
