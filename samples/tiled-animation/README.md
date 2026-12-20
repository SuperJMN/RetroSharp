# Tiled background animation

Sample Layer: `target-acceptance`

This cross-target canary exercises native Tiled tile animations loaded through
`Scene.Load`. Two instances start on screen and stay synchronized; a third
instance enters through horizontal streaming. Tile `4` remains static next to
them, proving that animation state belongs only to the authored animation root.

Durations are authored in milliseconds in `animated.tsj` and quantized by the
compiler to 60 Hz ticks. Collision continues to come from the animation root,
independently of the visual frame.

Games can suspend this work at runtime with
`BackgroundAnimation.SetEnabled(false)` and resume it with `true`. Disabling
freezes the current frame and remaining duration, so it is also useful for
comparing gameplay performance with and without background animation commits.
Press `Select` in this canary to toggle that state. The Master System and Game Gear have
no Select button, so there the animation always runs (ADR 0008).

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb --out animation.gb animation.rcs

dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes --out animation.nes animation.rcs

dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms --out animation.sms animation.rcs

dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gg --out animation.gg animation.rcs
```

On both Sega targets each frame change rewrites the animated tile's own
patterns in the vertical blank, so streaming and the name table never change;
see `docs/MasterSystemTarget.md`.
