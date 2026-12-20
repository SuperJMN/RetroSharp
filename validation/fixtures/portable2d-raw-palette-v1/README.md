# Portable2D raw `Palette.Set` V1 fixture

This is the explicit-Portable2D baseline for the production candidate selected
by #847. `Palette.Set(index, color)` is a target-native raw setup call, not a
portable four-tone declaration: `gb.rcs` uses Game Boy's four two-bit entries
and `nes.rcs` uses NES palette-RAM index/value pairs. They deliberately do not
share values or a portable colour meaning.

Both target tests compose Portable2D explicitly (its import and its plugin),
observe three frames, and assert the
authored physical palette writes plus each target's video/OAM safety checks.
NES deliberately proves raw indices 1--3, rather than index 0: the later boot
upload to `$3F10` aliases (and therefore physically overwrites) `$3F00`.
