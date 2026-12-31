# Portable2D automatic camera follow V1

This immutable scenario snapshots the platformer template's staircase, player,
actors, collisions, sprites, and audio. Template edits do not redefine this
acceptance fixture. It consumes the SDK; it does not contain camera math.
Since November 2026 it runs under `Game.Run(ref game)`: `StaircaseGame`'s
`Start` registers `Camera.Follow`, `Draw` presents the previous step and
`Update` holds the gameplay, in its former own loop's frame order. Under
`Game.Run` the follow's settling at boot also ticks the music.

Build both cartridges with:

```sh
dotnet run --project src/RetroSharp.Cli -- validation/fixtures/portable2d-camera-follow-v1/game.retrosharp.json
```

Load the corresponding cartridge from this fixture's `bin/` directory into
SameBoy (DMG) or AprNes. Starting from a fresh load, replay `gb-input.json` or
`nes-input.json` as complete held-button steps. An empty button list releases
all buttons. Do not change the recorded input to accommodate a regression.
Both inputs were recorded on the own-loop build and no test replays them.

The action walks to the right-hand pipe, jumps onto it, then jumps leftward up
the reverse staircase. The player must reach the upper terrain (world Y below
80), remain visible, and move the camera upward without exposing space beyond
the authored scene. The framebuffer must keep the player, terrain, and actor
projection coherent. Bounds are X 0..352 / Y 0..176 on GB and X 0..256 / Y 0..80
on NES. No unexpected reset or unsafe VRAM/PPU/OAM write is acceptable.

## Walkers on ActorSlots

The two Walkers of the map's `actors` layer moved from the V1 actor pool to the
game's own `ActorSlots<Walker, 2>` in #1472, before V1 was removed. `Walker`
reproduces what the V1 `Patrol` definition did: it starts walking right, one
pixel per step on alternate frames, turns round on every 255th step, takes a
stomp in the V1 capture box (the player's 18 x 32 box reaching the top 8 rows
of its 16), and shows its frame 1 for 15 steps once stomped. `enemies.Draw`
skips a Walker far off the screen, as the V1 draw did. Replaying
`nes-input.json` on the NES, the player and the Walkers stand where the V1
build placed them on every frame. Replaying `gb-input.json` on the Game Boy,
they match for the first 676 frames; there one game step of the migrated build
spans two frames and the rest of the replay runs one frame later, since
`ActorSlots` spawn calls cost more CPU than the V1 pool's did
(`docs/Portable2DInternals.md`, "The cost of spawning from Tiled", gives their cost).

## Evidence recorded on 2026-09-14 (V1 actor pool)

Both ROM debuggers completed the ascent and showed the player standing on the
upper platform. SameBoy's camera Y moved from 169 to 8; AprNes's from 80 to 0.
The final player Y was 49 in both observations. These particular positions and
frame counts are diagnostics, not equality gates across emulators.

`observations.json` retains the recorded checkpoints; no test reads it, and it
was not recorded again after the move to `ActorSlots`. The final staircase
segments were repeated with untruncated traces in chunks of at most eight
frames: 22,141 Game Boy video events over 179 frames, with no VRAM/OAM/DMA
write outside VBlank; 435 NES writes to selected PPU registers ($2000-$2007)
over 145 frames, all on scanlines 242..243. NES status-bit clearing is not used
as a timing test: the actual scanline determines VBlank. OAM DMA safety is
additionally covered by the native CPU tests, not claimed from the PPU-register
trace. The debugger traces do not constitute a physical-console playtest.

`CameraFollowTests` compile this fixed consumer for each target and play the
ascent twice from fresh CPU instances, steering by the player's own position
rather than by the recorded input files, and check ascent, projection, bounds,
resets, and unsafe video/OAM writes. The complete ascent is bounded to 800
frames per boot (468 on the Game Boy and 491 on the NES measured under
`Game.Run`); exact timings are not gates.

The focused coordinate fixture additionally covers diagonal ascent/descent,
dead-zone stability, negative/out-of-world targets, manual precedence/resume,
and scene activation/reuse. GB varies world dimensions; NES uses the native
bounded activation profile and separately tests tall-scene vertical follow.
`Vertical_follow_prevents_the_fixed_camera_regression` runs the same ascent
with following enabled and with the vertical position held fixed: the fixed
policy loses the target, while following keeps it visible. It is a behavioral
counterexample for the former template policy, not an emitted-byte comparison.

Non-goals: changing jump/collision rules, decorative platform semantics, actor
behavior, audio, native world-activation capabilities, or smoothing curves.
