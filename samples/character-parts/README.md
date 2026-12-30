# Character Parts

Sample Layer: `portable-sdk`

Pim walks in the four directions of the pad and blinks about every two seconds, in any
step of the walk. The blink draws only the head, and `character-parts.rcs` plays
it over the walk, each animation at its own tick:

```csharp
frame = Animation.Over(BlinkDown, eyes, WalkDown, step);
```

`assets/sprites/pim.aseprite` has the parts `body`, `head` and `shield`, its
top-level layers and groups. The tags `walk-down`, `walk-up` and `walk-side` draw
the three; `blink-down` and `blink-side`, only the head. The layer `head` of the
group `points` marks the neck with one pixel in each frame, so the blinking head
goes up and down with the walk. The shield passes behind the body in the frames
that say so, with or without a blink. From behind there are no eyes to close, so
the walk up plays alone.

To see it change, draw another eye in a frame of `blink-down`, save and build
again: it shows in every step. From the root of the repository, `retrosharp-art`
lists the parts each tag moves:

```bash
dotnet run --project src/RetroSharp.Art -- info samples/character-parts/assets/sprites/pim.aseprite --only tags
```

From this directory:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out character-parts.gb character-parts.rcs
```
