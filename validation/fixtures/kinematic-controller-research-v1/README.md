# Kinematic controller research canary

This is a research fixture, not a published physics SDK. `library/` is a
separate RetroSharp source package. `main.rcs` imports it and uses the managed
Portable2D cycle. No controller code waits for VBlank, polls input, touches
audio, projects through the camera, or writes video memory.

## Reproduce

From the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --lib-path validation/fixtures/kinematic-controller-research-v1/library \
  --target gb --out /tmp/kinematic-research.gb \
  validation/fixtures/kinematic-controller-research-v1/main.rcs
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --lib-path validation/fixtures/kinematic-controller-research-v1/library \
  --target nes --out /tmp/kinematic-research.nes \
  validation/fixtures/kinematic-controller-research-v1/main.rcs
python3 tools/test/suite.py focus --project GameBoy --project NES \
  --filter FullyQualifiedName~KinematicControllerResearchTests
```

Wait 150 physical frames for scene activation. The motion trace then holds
Right+B for 60 frames, releases for 20, holds Right+B for 20, holds Left for
24, holds Right+B until frame 450 to meet the wall, taps A for four, and
releases. The first reversal occurs in free space with positive velocity;
the tests check braking before negative velocity and leftward motion. An
inline copy of the same controller isolates source-package composition cost;
the [research decision](../../../docs/KinematicControllerResearch.md)
compares the separate `basic` and `platformer` manual implementations.
The tests also replay short and held jumps, head contact, and a run off the
gap in the floor. The floor is at scene
Y=288, the wall begins at world X=336, the ceiling is at Y=248, and the gap
starts at X=384. The 64×40 tile scene crosses the 255/256 boundary on both
axes. The Game Boy and NES tests check movement, scene contacts, reset counts,
and observed video-write safety; the ROMs were also loaded into SameBoy DMG
and AprNes for a visible moving sprite, scrolling scene, and wall contact.

The source package assumes a 16×16 body and the standard portable tile masks
`Solid=1`, `Platform=4`. Its per-tick work has a fixed limit: at most three
horizontal and four vertical pixel advances, ten scene queries in the
contact-heavy path, and no catch-up loop. The game supplies axis/run/jump
facts once per logical tick and keeps all tuning values in editable source.
The current canary does not validate arbitrary tuning values or world bounds;
those guards belong in a published implementation. See
[`docs/KinematicControllerResearch.md`](../../../docs/KinematicControllerResearch.md)
for the decision and proposed contract.
