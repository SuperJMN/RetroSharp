# Platformer Landing

Sample Layer: `target-acceptance`

This is the focused cross-target platformer mechanics rung. One shared source
and one compact Tiled map exercise idle support, a solid wall, one complete
jump and landing, horizontal camera follow, collision on the floor at scene
Y=304, packed-world boundaries, bidirectional traversal, and an authored hole
that is the only gameplay-reset path.

Build the three cartridges (Game Boy, NES and Master System) from the
shared project:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- platformer-landing.retrosharp.json
```

Master System reads the shared Pilot art from its `.nes.png` variant, since there is
no `.sms.png` one (ADR 0010).

The sample deliberately omits music, enemies, projectiles, and full-stage
content. Platformer response remains source policy over the portable input,
camera, sprite, Tiled-scene, and collision APIs; packing, banking, mapper
selection, VRAM/PPU writes, and OAM publication remain target-owned.
