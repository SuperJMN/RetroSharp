# Bobbing sprite

Sample Layer: `portable-sdk`

A ghost floats by bobbing: its second frame is the first one's drawing a pixel
lower. The compiler cuts each frame into hardware sprites from the row where the
asset needs the fewest tiles (#348), here the row the ghost starts at, so both
frames show the same tiles and the drawing is stored once. The art is an ordinary
Aseprite file of two 16x16 frames; nothing in it, or in the draw, says that it
bobs. Move the ghost with the directional pad.

A `box` slice in the file marks the ghost's box, here the whole frame. Game Boy,
Master System and Game Gear also store the drawing once without it. The NES needs
the box: without one, its draw places the pieces of every frame alike, so there it
stores both frames.

Build it with a build report, whose `sprites` section gives the tiles of each
asset:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out bobbing.gb --build-report-out bobbing.json samples/bobbing-sprite/bobbing.rcs
```

```json
"assets": [ { "name": "Ghost", "residency": "resident", "tiles": 4, ... } ]
```

`Ghost` takes 4 tiles on Game Boy, NES, Master System and Game Gear, and would
take 8 if both frames were cut from their first row. Mega Drive stores each frame
by itself, and its build report has no `sprites` section.
