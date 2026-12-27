# Music Switch Sample

Sample Layer: `target-capability-spike`

Build a ROM with two themes and switch between them at runtime. Run one of these commands from this directory.

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out music-switch.gb music-switch.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out music-switch.sms music-switch.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out music-switch.gg music-switch.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out music-switch.gen music-switch.rcs
```

## What it shows

- Declaring more than one theme with `MusicAsset Name = Music.Asset(path)` (each name unique).
- Two Game Boy DMG VGM logs, `assets/music/drift.gb.vgm` and `assets/music/relay.gb.vgm`, each
  compiled to the Game Boy music stream (`docs/GameBoyMusicStream.md`).
- Switching themes at runtime with `Music.Play(other)` -- here on the **START** button.
- No manual bank handling in source: the compiler stores each theme on its own and, when the
  combined program outgrows a 32 KiB ROM-only cartridge, emits an MBC1 banked ROM and resolves
  every bank switch inside the generated audio runtime. These two themes happen to pack into a
  ROM-only cartridge (the music compiler deduplicates aggressively); adding more or
  larger themes flips it to a banked ROM with the exact same source code. The banked multi-theme
  path is covered by `RetroSharp.GameBoy.Tests`.

## Sega variants

The Master System, Game Gear and Mega Drive builds convert both Game Boy DMG logs for the PSG without any change to the
source (`docs/adr/0006-master-system-audio-transcoding.md`); the CLI prints what the PSG loses.
An `.sms.vgm` log beside a song would replace the transcoded one.

## Controls

- **START** (Pause on the Master System): toggle between *Drift* and *Relay*.

## Notes

- `Audio.Update()` runs once per frame after `Video.WaitVBlank()`; `Input.Poll()` provides the
  `Input.WasPressed(Button.Start)` edge used to trigger the switch.
- The sample has no graphics: it boots to a blank screen and plays BGM.

## Music

*Drift* and *Relay* are original MIT-licensed tracks. Run
`python3 tools/assets/audio.py` from the repository root to regenerate them.
