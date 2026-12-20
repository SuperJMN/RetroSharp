# Game Boy scene-activation physical tracer v1

`src/scope-free.rcs` executes Home to StageA to Home to StageB to Home with
authored `Scene.BeginActivate`, retrying `Scene.AdvanceActivation`, and
authored `Video.WaitVBlank` calls.

The imported background-pattern counts are fixed at Home 10, StageA 117,
and StageB 117, and the shared Marker contributes exactly 18 sprite tiles.
Every scene numbers its tiles from tile 1 and its activation loads them
(#3702), so the background takes 118 tiles, the blank one and the largest
scene's, and shares one table with the sprites. The two stages animate the same
tile numbers, each with its own timers.

The ROM is expected to stay on the 32 KiB ROM-only profile. Automated
GameBoyTestCpu acceptance owns map/flag/active-world commits, VRAM/OAM safety,
reset and bank behavior, deterministic builds, importer counts and each scene's
own tiles and animation frames in video memory.
