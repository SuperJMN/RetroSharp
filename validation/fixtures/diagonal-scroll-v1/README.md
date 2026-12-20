# Diagonal scroll cadence V1

This fixed map snapshots the runner terrain and tileset at `108852f` to reproduce
scroll preparation under two-axis movement without depending on future gameplay
edits. `src/main.rcs` runs the runner's player (`src/player`, `src/motion`,
`src/frame`) under automatic camera follow, so running jumps move the camera
across both tile boundaries with the same prepare / VBlank / publish order as
the runner.

The game runs under `Game.Run(ref game)`: `RunnerGame`'s `Start` plays the
music and registers `Camera.Follow`, `Draw` presents the previous tick and
`Update` holds the gameplay. Until November 2026 the fixture ran its own loop;
`Game.Run`'s frame (wait, follow, draw, audio, input, update) keeps that loop's
order, and the cadence tests measured the same figures on both. One difference
comes from the SDK: under `Game.Run` the follow's settling at boot also ticks
the music.

The crawlers of `stage1.tmx` fill the game's own `ActorSlots<Crawler, 2>`
through `pool.SpawnLayer` every fourth frame and walk every other frame, as
the runner's do. They moved from the V1 actor pool in #1472, before V1 was
removed: `Crawler` reproduces what the V1 `Patrol` definition did (the facing
Tiled authors, one pixel per step, a turn on every 255th step, a stomp taken in
the V1 capture box and frame 2 for 15 steps once stomped). Over 1,200 frames of
running and jumping right and back left, on the Game Boy and the NES, the player
and the crawlers stand where the V1 build placed them on every frame.

The acceptance is continuous camera movement with one simulation tick per frame
after initialization, correct visible terrain, and safe video writes. The ROM
and its code size are diagnostics, not the contract.
