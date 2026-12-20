# Audio SFX Priority

Sample Layer: `target-acceptance`

This focused Game Boy/NES/Master System sample keeps the runner BGM active while either of two
one-shot effects temporarily owns the voices it needs. The BGM sequencer keeps
advancing; an overwritten voice stays silent after the effect until a later BGM
note triggers it again.

- **A**: play the original tone-channel `throw.vgm` effect.
- **B**: play the original DPCM `pull.vgm` effect on NES. Game Boy selects the
  corresponding `pull.gb.vgm` platform variant.

On the Master System the music and both effects are transcoded to the PSG
(ADR 0006): the BGM and the tone effect from their NES traces, and the pull
effect from `pull.gb.vgm`, since its NES trace is DPCM only. The compiler
reports what each loses as warnings. `validation/scenarios/audio-sfx-priority.sms.json` checks
that every frame is served and both effects start and end over the music.

Build every target from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  samples/audio-sfx-priority/audio-sfx-priority.retrosharp.json
```

The source remains target-neutral. Target asset variants select the runner BGM
and Game Boy effects; NES consumes the original tone and DPCM VGM traces.
