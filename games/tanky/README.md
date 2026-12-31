# Tanky

SuperJMN's Godot game [Tanky](https://github.com/SuperJMN/Tanky) for the Game Boy,
NES, Master System, Game Gear and Mega Drive, with one source: only the resources
differ. Three pixels of the Godot game are one here.

Left and Right drive, A jumps, B shoots, and Up and Down aim. The stage is new,
not the one of the Godot game: cross the valley to the door at the foot of the
cliff, climb the cave and reach the flag on the heights. Walls of bricks
close the way until a shot breaks them, and they stand again when Tanky enters
the area again. Clockwork mice, drones that drop bombs, spring hoppers and
popguns that aim at the tank stand in the way. A toy that Tanky breaks stays
broken through the doors and returns when the stage starts again, which A does
after the flag.

SuperJMN drew Tanky and the Game Boy's art; a script turned the climbs into the
two descending poses. The world, the toys, the effects and
the music were made for this game.

## Build and measure

From the repository root:

```sh
python3 tools/roms/build_all.py tanky
python3 tools/perf/frame_budget.py tanky --script games/tanky/budget-script.json
```

## Tanky's drawing

`art/tanky.aseprite` holds the six poses in layers, 32x32 with the ground under
the middle of the tracks at (16, 24):

1. level
2. level with the body a pixel lower, which alternates with the first on the move
3. climbing 27 degrees
4. climbing 45 degrees
5. descending 27 degrees
6. descending 45 degrees

The game uses them pixel by pixel on the Mega Drive. Retouch any frame there and
keep the order. The level cannon of the first frame, turned with
`tools/clean_edge.py`, a port of the algorithm behind Aseprite's Clean Rotate,
gives every aim; the cannon of the other frames is only a guide.

The toys and the shot are letters in `tools/art.py`, which also draws the
explosion, the bomb, the cork, the flag and the letters of the final box.

## The Game Boy's drawings

The Game Boy has its own drawings, `art/gameboy/*.aseprite`, which enter the game
pixel by pixel:

```sh
python3 games/tanky/tools/gameboy.py
```

- `valle` and `cueva` hold the tiles as whole pictures, `agua` the four frames of
  the water, and the others a frame for each picture. Keep the canvas, the place
  of each picture and the order of the frames. Hidden and reference layers
  stay out of the game; the one that each file brings shows the Mega Drive's drawing.
- The scenery takes the console's four greys, and the sprites black, light grey,
  white and transparent.
- `canon` has the cannon alone in its 18 angles; the script leaves out what the
  tank covers, because the console puts the leftmost sprite in front whatever the
  drawing order.
- The valley uses 167 different pieces of 8x8 pixels, which the script counts. The
  build fails when they do not fit: 36 more still did.

## Rebuild the assets

For the other consoles, `tools/convert.py` rewrites the sprites, the font and the
effects, and `tools/world.py` the tilesets: `.png` for the Mega Drive, `.sms.png`
and `.nes.png`. Both need Pillow:

```sh
python3 games/tanky/tools/convert.py
python3 games/tanky/tools/world.py
```

Each sprite sheet has a
`.md.aseprite` with 15 colours, a `.sms.aseprite` in the palette that the Master
System and the Game Gear share, and a `.nes.aseprite` with three tones. The scripts
overwrite them, so draw in `art/`.

## The stage

Edit `assets/maps/stage1.tmx` and `assets/maps/cave1.tmx` in Tiled. The layer
`toys` holds the enemies with their fields, and `ways` the doors, the points
where they lead and the goal. The game reads the ground from the kinds that
`world.py` gives the tiles, and a broken brick becomes the tile named `air`.

- An area keeps at most 25 broken bricks: the SDK remembers no more changes.
- Tanky jumps two tiles high, and needs two free rows over the ground he lands on.
- Keep the water of an area wide: the NES moves it only when more than 32 of its
  8x8 cells can be on the screen at once.

## Music

`tools/music.py` holds three original songs, for the hills, the cave and the
flag, and writes `assets/music/`. Each is one score, a melody with a chord for
each bar, that the script plays on every sound chip: six FM voices in stereo on
the Mega Drive, and three tones and noise on the other consoles, where an effect
silences for a moment the voices it uses.

```sh
python3 games/tanky/tools/music.py
```

Judge the Mega Drive's balance in Genesis Plus GX or PicoDrive, not in
`retrodebug`, whose effects sound too loud beside FM.
