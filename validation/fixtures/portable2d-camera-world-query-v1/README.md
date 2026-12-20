# Portable2D camera/world query baseline v1

This fixture declares exactly one `SceneAsset`, which remains the startup scene;
it does not begin or advance activation. It then queries its 3x2 collision map
through `Camera.AabbTiles`, observing `hit = 1` and `miss = 0` as complete
zero-extended `i16` values on both targets, together with video/OAM/reset safety.
The 3x2 map has one Hazard outside the 16x16 AABB's nine probes across four
distinct tiles, so the
Hazard miss cannot take the Game Boy's absent-flag fast path. Write markers
bracket each query. The focused bounds include that complete query
and its terminal marker store, not startup: 16,000 Game Boy T-cycles and 400 NES CPU
cycles.

`assets/stage1.tmj` is a fixture-local 3x2 derivative of the visual/collision map
shape used by the former activation fixture; it deliberately contains no actor
or activation layers. Its explicit image provenance is the tracked shared
`samples/shared/platformer-assets/tilesets/stage1.png` input. Thus the fixture
owns the map and collision declaration while preserving the repository's shared
asset rule instead of depending on another fixture's stage file.

The camera stands at the scene's column 0, where `Camera.SetPosition(0, 0)` walks it from its start
left of the narrow scene, frame by frame (#3603):
a camera no call moves shows the narrow scene centred (#3611).
