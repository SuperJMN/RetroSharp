# Music assets

`runner.gb.vgz` and `runner.nes.vgz` are original MIT-licensed tracks.
Run `python3 tools/assets/audio.py` from the repository root to regenerate
the music, effects and their copies in the benchmarks and validation fixtures.

A shared source declares `runner.vgz`. The compiler resolves the `.gb.vgz` or
`.nes.vgz` variant for the selected target and repacks the VGM register writes
into the target's compact on-ROM stream. See `docs/GameBoyMusicStream.md` and
`docs/NesApuTraceFormat.md` for the target formats.
