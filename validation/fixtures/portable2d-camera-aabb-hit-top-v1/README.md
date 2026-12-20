# Portable2D camera AABB hit-top baseline v1

This explicit Portable2D composition declares one startup `SceneAsset` and
initializes the existing 3x2 camera. It observes `topHit = 256` for a solid
tile top and `noHit = -1` (`0xFFFF`) for a hazard query outside the 8x8 probe on
both targets. Both result bytes, query markers, video/OAM safety, and resets
are asserted by the focused target tests. The map keeps one Hazard outside the
probe so the no-hit route cannot use Game Boy's absent-flag shortcut. The
nonzero high result byte makes a zero-extended plugin result invalid.

The bounded marker-to-marker intervals include each collision query and its
terminal marker store, but exclude startup/materialization: 16,000 Game Boy
T-cycles and 400 NES CPU cycles. `assets/stage1.tmj` owns this focused map and
uses the tracked shared stage image.

The camera stands at the scene's column 0, where `Camera.SetPosition(0, 0)` walks it from its start
left of the narrow scene, frame by frame (#3603):
a camera no call moves shows the narrow scene centred (#3611).
