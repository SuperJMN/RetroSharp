# SceneAsset declaration baseline v1

This pre-migration fixture declares exactly one Portable2D `SceneAsset` and
does not call `Scene.BeginActivate`, `Scene.AdvanceActivation`, or `Scene.IsActive`.
Its one authored source file is compiled unchanged for Game Boy and NES by the
focused declaration-baseline tests. The referenced map is intentionally the
small, tracked stage from `requirement-lifetimes-nes-capability-v1`; it keeps
this qualification fixture about declaration consumption, not a second copy of
Tiled assets.

The tests causally observe the imported map's first non-empty background pattern
byte after automatic startup: `12` at Game Boy VRAM `$8010` and `255` at NES
PPU VRAM `$1010`. They then enforce target video safety, reject reset re-entry,
and retain conservative total execution bounds. They do not assert activation
ABI, active/pending state, placement, or generated-byte identity.
