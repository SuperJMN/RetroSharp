# Kinematic controller v1 executable consumer

This versioned scene promotes the #993 research canary to the
[RetroSharp.Kinematics source contract](../../../sdk/RetroSharp.Kinematics/README.md).
The authored scene and sprite are unchanged: 64×40 tiles, floor Y 288, ceiling
Y 248, wall X 336, ledge X 384. Coordinates cross 255 on both axes. The fixed body
uses maxX 496 and maxY 304. Runner and runner-lift also consume the library's separate horizontal profile;
templates retain their editable physics.

Build local ROMs, symbols and ABI sidecars from the repository root:

```sh
bash tools/kinematics/generate_fixture.sh
```

Focused executable tests:

```sh
python3 tools/test/suite.py focus --project GameBoy --project NES --filter FullyQualifiedName~KinematicControllerTests
```

After reset, wait 150 physical frames. Hold Right+B 60, release 20, hold
Right+B 20, Left 24, then Right+B 176 to reach the wall; tap A 4 and release 36.
Separate reset runs compare A held 2 vs 30, spawn under ceiling at X 160, and run
from X 360 off the ledge. The tests check acceleration, release, reversal with
inertia, walking/running caps, jump height, floor/head/wall contacts, ledge
fall, repaired negative/large edited state, world limits, and safe writes.
A separate Platform-only scene checks upward passage, a low jump reversing
inside the platform, and landing from above after a higher jump.

Game Boy cost belongs to WorldPack camera preparation and commit. The old
path decoded visual chunks for this narrow tall map. The existing bounded
column plane now also covers tall maps (>32 tiles high), while keeping the
16KiB limit and byte-height iterator limit. The existing early VBlank
admission path is also used for these compiled columns; admitting after slot
validation could defer a commit and create alternating zero/two updates.
Neither the authored map nor a new scheduler is needed.

The complete-scene regression instruments completed steps per physical frame
and budgets Step at <=20,000 DMG cycles, DrawWorld at <=3,000, and the following
camera/commit/wait phase at <=70,224. These bounds include the fixture's
running corridor and wall. They are scene-specific CPU budgets; the ten-query
algorithmic bound applies to all legal library state/rules. No byte identity,
exact pose, or cross-emulator equality is required.

`completedVelocityX` is a diagnostic snapshot after Step. Reading an i16 at
an arbitrary instruction can catch its low byte before the high-byte store.
That was the research NES 0x00F4 observation: the completed value is 0xFFF4.
The signed-state tests exercise negative values beyond an i8, copies, signed
ordering, arithmetic and editable aggregate state on both targets.

Clean external installation (source-only package 1.0.0, pinned Portable2D,
standalone compiler, isolated HOME, online restore and offline locked rebuild):

```sh
bash tools/standalone/verify_clean_install.sh 0.1.1005 /tmp/retrosharp-standalone
```

This copies the versioned consumer and assets outside the checkout and runs
the restored GB/NES ROMs through sustained Right+B, scrolling and video safety
checks. It needs no source `--lib-path` or local override. Package publication
is a separate action.

Physical observation: SameBoy DMG and AprNes both completed the sustained
Right+B corridor with one completed gameplay tick at every sampled physical
frame boundary, and visible sprite/camera movement after initial acceleration.
The full timeline above also observed release, reversal, wall stop, jump and
landing. Bounded two-frame video traces were not truncated and contained no
unsafe writes; the longer deterministic routes provide gameplay-wide safety.
