# Animations By Name

Sample Layer: `portable-sdk`

Pip walks with left and right and blinks while standing still. The drawings,
their durations and the two animations live in one Aseprite file,
`assets/sprites/pip.aseprite`, and `animations.rcs` asks for them by name:

```csharp
SpriteAsset Pip = Sprite.Asset("assets/sprites/pip.aseprite");
AnimationClip PipWalk = Animation.Clip(Pip, "walk");
```

The file has the tags `walk`, four drawings of 100 ms, and `rest`, one of
1000 ms and a blink of 100 ms. Its canvas is the sprite's box.

Mega Drive has a file of its own, `pip.md.aseprite`, with colors, eight walking
drawings of 50 ms and a blink in three steps. Each animation lasts as long
there as in the shared file, so the game is the same source on Game Boy, NES,
Master System, Game Gear and Mega Drive. To see it change, move the frames of a
tag in Aseprite, save and build again.

From this directory:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out animations.gb animations.rcs
```
