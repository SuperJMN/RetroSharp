# Runner Projectile Sample

Sample Layer: `target-acceptance`

`samples/runner-projectile/runner-projectile.retrosharp.json` is a small Game Boy/NES/Master System target-acceptance variant of the runner setup. It reuses the runner Pilot spritesheet and keeps the scene intentionally minimal so game-owned shots and effects in `ActorSlots` pools, `Input.WasPressed(Button.B/A)` and two throw call sites are easy to inspect. `B` throws a fireball to the right and `A` to the left; the sample's `Fireball` struct flies 3 pixels per frame sideways, falls under gravity, bounces at 4 pixels per frame off a simple world-floor collision row (`Scene.AabbTiles(...)`) and burns out after 96 frames. The fireballs live in an `ActorSlots<Fireball, 2>` pool, so a throw while both fly finds no `shots.FreeSlot()` and is dropped, and one that leaves the screen frees its slot (16 pixels past the edge on Game Boy). The scene starts at the top of the screen (`StreamY` 0) and is 32 columns wide, so the floor is drawn where the fireballs bounce, under the whole screen on every target. Each accepted throw also starts a `Flash` in an `ActorSlots<Flash, 4>` pool where the fireball left Pilot's hand; it shows for three frames, with its own sprite (`assets/muzzle-flash.png`) so the flash reads as a distinct spark instead of looking like a duplicate shot.

Build it with:

```sh
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --out samples/runner-projectile/bin/runner-projectile.gb \
  samples/runner-projectile/runner-projectile.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes \
  --out samples/runner-projectile/bin/runner-projectile.nes \
  samples/runner-projectile/runner-projectile.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms \
  --out samples/runner-projectile/bin/runner-projectile.sms \
  samples/runner-projectile/runner-projectile.retrosharp.json
```

Master System reads the shared Pilot art from its `.nes.png` variant, since there is
no `.sms.png` one (ADR 0010).
