# Generated test media

The test graphics and sounds are original works under the repository's MIT
license. Both generators use the Python standard library. Run them from the
repository root to rebuild all copies, including those under different names.

```sh
python3 tools/assets/graphics.py
python3 tools/assets/audio.py
python3 tools/assets/check.py
python3 tools/test/suite.py focus --project tools/assets
```

## Graphics

`graphics.json` describes each distinct workload once and lists its output
paths. It contains palette and tile budgets, with no source images. A path
ending in `.png` is one picture of that width and height. One ending in
`.aseprite` is a character whose frames, each `frame` pixels wide, lie side
by side in the sheet. `characters.json` gives a character's tags, each with
its first frame and the milliseconds of every frame, and its box. The files
of one character share them: `hero.gb.aseprite` is `hero` there.

The horizontal grid restarts every `frame` pixels
so that a sprite 18 pixels wide, for example, ends with a two-pixel strip
before the next frame begins. The optional `seed` varies the facet positions
to control colour adjacency for target palette planning.

Each row describes one strip of cells up to eight pixels tall. A cell lists
RGBA palette indices and pixel counts. Prefixes `h`, `v`, `r` and `b` require
horizontal, vertical, half-turn or both-axis symmetry. A reference such as
`@12h` reuses cell 12 (counting from zero) flipped horizontally. A dash means
an unflipped copy. An optional palette swap such as `@44-/5:4` changes
colour 5 to 4, so a grayscale target can still reuse the pattern when
those colours resolve to one shade. These constraints keep empty cells empty, preserve
occupied sprite pieces and exercise deduplication and flipping with the same
tile counts. The generator draws fresh facets by ordering pixels around a
moving centre. The HUD and dialogue sheets use a hand-lettered 4×7 alphabet
in 8×8 cells.

The adventure and arena maps use the project's own layouts.

## Platformer stages

The ten Tiled maps grouped in [the inventory](inventory.json) are original
RetroSharp test designs under MIT. The TMX and TMJ files are the source.
The designs start from tile counts, viewport sizes and test inputs. Each
fixture keeps its tile frequencies, including empty cells, and its own
collision budget. Coordinates below are zero-based 16-pixel cells.

- **Runner** uses a viaduct with gates, suspended walkways and three gaps.
  The first two crawlers and the player contacts on the approach to the
  viaduct time the scripted stomps and jumps. The other six patrol the new
  decks. NES checks need clear sky in the initial 16×15 window and two
  animated strips at columns 31–33 and 30–34 on rows 12 and 13. Those cross
  a nametable seam. Runner-hud makes the strips and 30 more cells collectible.
  The diagonal-scroll fixture uses the runner scene.
- **Scrolling samples** use a static version with lights along the bridges.
  The shared map and the runner-lift-v1 fixture use the same scene.
  The horizontal samples shift its bottom 15 rows up, leaving five empty
  rows below. The short sample uses the first 64 columns. The full-stage1-v1
  packing fixture has its own 53-tile variant.
- **Runner-lift** uses raised decks over channels with 31 animated grass
  cells and 187 waterfall cells. The start includes the grass probe at
  (5, 12). Low hurdles time the NES camera reversal as hardware column 106
  enters the screen. Row 3 stays clear for collectible probes. The separate
  159-column fixture uses crossed diagonal bands, a continuous deck and
  318 solid cells to exercise a partially filled final chunk.

## Sound

`audio.py` composes chip-specific register streams with fixed durations,
loop points, voice masks and register write budgets. It also builds the NES
sample data, the Game Boy theme of Push Box and both versions of its step
and clear effects. The separate managed-audio pulse tones and the CC0 NES level
track in the music-operation fixture are outside this generator.

See [asset origins and notices](../../ASSETS.md) for the per-file inventory,
the private comparison and the release check.
