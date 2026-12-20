# Portable2D managed cycle investigation canaries

`screen/main.rcs` is the literal #990 consumer without palette declarations.
Its 16x16 generated geometric fixture sprite starts at (72,64); left/right moves
one pixel per logical tick within the viewport. `screen/override.rcs` adds the
literal explicit palette declarations, `screen/alternate.rcs` changes only the
asset path, and `screen/too-many-colors.rcs` must fail before ROM emission.
`screen/manual.rcs` is the complete #987 manual form with explicit palettes.
The manifest selects only main.rcs.

`world/main.rcs` is the literal #988 program: nested player, follow registration
in `Start`, scene AABB collision, world sprite and screen HUD. The 64×40 Tiled
scene has solid borders and internal walls, with tiles in its own `assets`
directory for external consumer builds. Both scene axes extend beyond 255. The player
starts at (72,64), and the HUD marker stays at (8,8). `world/hit-top.rcs` is the
literal signed `AabbHitTop` expression variant.

These projects compile for GB/NES with the explicitly composed Portable2D source
and plugin. The focused `ManagedGameTests` execute both ROM targets, inspect
stable state, sustained movement and release, and check reset/video safety.
The owner contract and temporal limits are in
[`docs/ManagedGameCycle.md`](../../../docs/ManagedGameCycle.md).

## Audio

`audio/main.rcs` is literal #989, with supported target VGZ variants. `audio/manual.rcs` substitutes the explicit loop. `world/audio.rcs` combines literal scene gameplay and these controls, starting music before follow. CPU regressions cover one service/input snapshot, repeated edge queries, Play/Stop, no-audio cost and extra follow waits. Physical/audio evidence is recorded separately by the coordinator.

## Scene changes

`transitions/main.rcs` is the literal #991 A → B → A consumer; its two Tiled
rooms and tiles are self-contained. `transitions/audio.rcs` adds music and an
effect without changing the world-change protocol. The managed cycle advances
the pending activation while callbacks are suspended, then resumes them on the
committed scene. See [the lifecycle contract](../../../docs/ManagedGameCycle.md)
for input and repeated-request behavior.
