# External SDK authoring runtime fixture

The acceptance test copies `main.rcs` into an isolated consumer, packs the
versioned `retrosharp-sdk-plugin` template against an external contract DLL,
restores from a local feed, and builds both targets. The plugin increments
one demonstration RAM byte after every VBlank (`$CFFE` on GB and `$07FE` on
NES). The test observes counter progress, continued VBlank waits, no unexpected
resets, and no unsafe VRAM/PPU/OAM writes. ROM bytes and exact frame poses are
not acceptance criteria.
