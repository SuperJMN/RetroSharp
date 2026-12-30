# Held Item

Sample Layer: `portable-sdk`

Lumi walks with left and right, blinks while standing still, and holds a lamp
that stays in the hand on both sides. `held-item.rcs` asks the art where the
hand is and draws the lamp there:

```csharp
SpritePoint hand = Sprite.Point(Lumi, "hand", frame, facingLeft);
Sprite.Draw(Lamp, x + hand.x, y + hand.y, 0, facingLeft);
```

`assets/sprites/lumi.aseprite` has a group `points` with a layer `hand`, which
marks the hand with one pixel in each frame and is never drawn. Its tags are
`walk`, four drawings whose body goes up and down as the arm swings, and `rest`,
two with the eyes open and closed. In `assets/sprites/lamp.aseprite` the slice
`box` is the one pixel the lamp is held by, so a flip turns the lamp around the
hand.

To see it change, move the pixel of `hand` in a frame, save and build again: the
lamp moves and the game stays the same. From the root of the repository,
`retrosharp-art` marks the points over the art:

```bash
dotnet run --project src/RetroSharp.Art -- draw samples/held-item/assets/sprites/lumi.aseprite --points --out points.png
```

From this directory:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out held-item.gb held-item.rcs
```
