# Portable2D palette declarations V1 fixture

This is the same-source, explicit-Portable2D pre-migration baseline for #843.
It declares one background palette and both Game Boy sprite slots using the
portable four-tone form. The running loop is only a physical materialization
witness: GB must reach BGP/OBP0/OBP1, and NES must upload the corresponding
logical slots to palette RAM. No raw `Palette.Set(...)` call is part
of this fixture.

The fixture deliberately stays within the tightest common target capability:
one background slot and two sprite slots. Its tests compile with explicit
Portable2D source composition and the current Portable2D plugin; they then
observe three frames and enforce
target-native video/OAM safety.
