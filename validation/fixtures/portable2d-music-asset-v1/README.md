# Portable2D MusicAsset V1 fixture

This is the same-source, explicit-Portable2D pre-migration baseline for #813.
`runner.vgz` deliberately resolves to the tracked `runner.gb.vgz` or
`runner.nes.vgz` variant from the fixture base directory. The declaration is
erased; `Music.Play` and per-frame `Audio.Update` are only the causal playback
witness. Focused GB/NES tests require three frames, target APU activity, safe
video/OAM writes, no unexpected reset, and conservative startup-plus-three-frame
cost bounds. They also retain the target-owned format negatives in the existing
music-asset validation suites.
