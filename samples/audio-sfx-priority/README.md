# Audio SFX Priority

Sample Layer: `target-acceptance`

The runner music keeps playing while either of two one-shot effects
temporarily takes over the channels it needs. On Master System and Mega Drive,
the music resumes on those channels at its current position when the effect ends.

- **A**: play the original tone-channel `throw.vgm` effect.
- **B**: play the original DPCM `pull.vgm` effect on NES. Game Boy selects the
  corresponding `pull.gb.vgm` platform variant.

On Master System and Mega Drive the music and both effects are transcoded to the PSG
(ADR 0006): the BGM and the tone effect from their NES traces, and the pull
effect from `pull.gb.vgm`, since its NES trace is DPCM only. The compiler
reports what each loses as warnings. `validation/scenarios/audio-sfx-priority.sms.json` checks
that every frame is served and both effects start and end over the music.

Build every target from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  samples/audio-sfx-priority/audio-sfx-priority.retrosharp.json
```

To hear the Mega Drive build, open `bin/audio-sfx-priority.gen` from this
sample directory in an emulator. The screen stays blank.

The source remains target-neutral. Target asset variants select the runner BGM
and Game Boy effects; NES consumes the original tone and DPCM VGM traces.
