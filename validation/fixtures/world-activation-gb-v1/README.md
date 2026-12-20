# Game Boy scene activation v1

This fixture is the actor-free Game Boy acceptance harness for issue #625 C2. It automatically shows Stage1 for 90 frames, activates Stage2 for 90 frames with its distinct camera maximum, then returns to a fresh Stage1.

Stage1 and Stage2 deliberately disagree at the same coordinate:

- an animated Stage1 root versus a static Stage2 root, with authored-fresh reentry;
- `Solid` versus `Hazard` collision;
- 20x18 versus 24x20 hardware-tile camera bounds.

Build a fresh ROM from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out out/world-activation-gb-v1.gb \
  validation/fixtures/world-activation-gb-v1/world-activation-gb-v1.retrosharp.json
```

The deterministic `GameBoyWorldActivationTests` guard observes the same Stage1 -> Stage2 -> Stage1 lifecycle in `GameBoyTestCpu`, including collision, camera, animation reset, hidden-wait absence, resets, and VRAM safety.

The C2 candidate was also run twice from reset in SameBoy/Zafiro.GameBoy.Debug. Both 210-frame runs matched at frames 30, 120, and 210: active ids `1 -> 2 -> 1`, bounds `20x18 -> 24x20 -> 20x18`, vertical scroll `0 -> 16 -> 0`, distinct Stage1/Stage2 tilemaps with the Stage1 tilemap restored on reentry, LCD enabled at every observation, and zero visible OAM entries. These values document the observed canary; they are not byte/hash gates.
