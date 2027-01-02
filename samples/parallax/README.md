# Parallax

Sample Layer: `portable-sdk`

Four programs whose Tiled maps hold several tile layers, each with a parallax factor of its own.
The same source builds for Game Boy, NES, Master System, Game Gear and Mega Drive, without naming a
target, and moves without input.

**The Mega Drive gives every layer of the four maps its own speed.** The Game Boy, the Master System and the Game Gear
do so in `landscape` and `stress`, whose layers never share a row. Every other layer, and all of them on the
NES, moves with `scene`: the NES shows layers of their own speed in scenes of up to 64 columns, and these maps have 72. The factors and the table below say how
the maps are meant to move.

Each build warns of every layer it draws at the scene's speed instead of its own (`RS2006`), and its build report lists under `layers`
how each layer is shown and the factor it shows at ([scenes](../../docs/Portable2DScenes.md)).

Build them from the repository root. The cartridges go to `out/roms/samples/`.

```bash
python3 tools/roms/build_all.py parallax-landscape parallax-overlap parallax-diagonal parallax-stress
```

## The maps

Cells are 8x8 pixels. Every layer has posts with a number, one every 64 pixels unless the table says
otherwise, so a screenshot tells how far each layer has moved. Every mark lies in the top left 160x144
pixels, which all five screens show. The tileset has four tones, all of them opaque, which fit one NES
palette and the four shades of the Game Boy.

| Program | Map | Layers, from the back, with their factor and rows | Camera |
| --- | --- | --- | --- |
| `landscape` | 72x32 | `background` 0 (0-2), `ridge` 0.15 (3-5), `hills` 0.30 (6-8), `trees` 0.60 (9-11), `scene` 1 (12-15), `foreground` 1.40 (16-31). No two share a row. | X 48 to 148 and back, 1 pixel a frame, resting 30 frames at each end |
| `overlap` | 72x32 | `background` 0.50, a 16x16 motif that repeats (3-8) and a town that never does (11-16, a post every 32 pixels); `scene` 1, a wall with openings over both | As `landscape` |
| `diagonal` | 72x60 | `background` 0.50 across and 0.25 down, a chequered field; `scene` 1, platforms. Two digits name each mark: its row and its column. Marks stand every 64 pixels across and 48 down on `background`, and every 144 across and 56 down on `scene`. | (0, 0) to (288, 216) and back, 4 pixels a frame on both axes, then on X alone. It rests 8 frames and activates the scene again. |
| `stress` | 72x32 | `background` 0 (0-3), `hills` 0.50 (4-9), `scene` 1 (10-31) | X 0 to 200 and back, 2 pixels a frame, without a rest |

The screen shows 160x144 pixels on Game Boy and Game Gear, 256x192 on Master System (whose first 8
columns stay blank), 256x240 on NES and 256x224 on Mega Drive. The pans of `landscape`, `overlap` and
`stress` go past the 256-pixel tile map of Game Boy, Master System and Game Gear. They fit in the 512
pixels of NES and Mega Drive.

On X the camera of `diagonal` goes past the tile map of all five consoles, so the picture wraps round it.
On Y it does on all but the NES, whose four name tables hold the 60 rows. A 16x16 box at (72, 64) on the
screen touches the platforms on 36 steps of each trip, and the hero shows there while it does.

`stress` adds what a game does in a frame: a HUD that counts, four sprites that walk the scene, music and
an effect, animated water, and a lamp that `Scene.SetTile` changes every 16 steps.

`landscape.tmx` is the same map as `landscape.tmj`. Both build the same cartridge.

## Where each layer should be

Tiled moves a layer by how far the centre of the view is from the map's parallax origin, which is at
pixel (128, 0) of these maps, and (128, 120) of `diagonal`. With the camera at C, a screen W pixels wide and a
factor f, the pixel x of a layer shows at screen column

```text
x - C - (f - 1) * (C + W / 2 - 128)
```

Over the 100-pixel pan of `landscape` each layer moves 100 times its factor. Post 3 is at x = 192.

| Layer | Moves | Post 3, 160 pixels wide | Post 3, 256 pixels wide |
| --- | ---: | --- | --- |
| `background` | 0 | 144, then 144 | 192, then 192 |
| `ridge` | 15 | 144, then 129 | 184.8, then 169.8 |
| `hills` | 30 | 144, then 114 | 177.6, then 147.6 |
| `trees` | 60 | 144, then 84 | 163.2, then 103.2 |
| `scene` | 100 | 144, then 44 | 144, then 44 |
| `foreground` | 140 | 144, then 4 | 124.8, then -15.2 |

## Replaying a route

Build one target with symbols and run a [retrodebug](../../docs/RuntimeDebugging.md) script next to it.
The same script works on the five targets by changing the cartridge.

```bash
retrosharp --target gb --out landscape.gb --symbols-out landscape.sym samples/parallax/landscape.rcs
retrodebug script pan.rdbg --json
```

`pan.rdbg` captures both ends of the pan of `landscape` or `overlap`:

```text
open landscape.gb --symbols landscape.sym
until 'game.cameraX == 148' --length 2 --max-frames 300
run 4
screenshot end.png
until 'game.cameraX == 48' --length 2 --max-frames 300
run 4
screenshot start.png
close
```

For `diagonal`, the second trip starts after the scene is activated again and touches it as the first did:

```text
open diagonal.gb --symbols diagonal.sym
until 'game.trips == 1' --max-frames 300
assert 'game.lastContacts == 36'
until 'game.trips == 2' --max-frames 600
assert 'game.lastContacts == 36'
close
```

For `stress`, `count` goes up every 16 steps of the game, and `edits` with each lamp that changes:

```text
open stress.gb --symbols stress.sym
run 300
run 300
read game.count game.edits
screenshot stress.png
close
```

`python3 tools/test/suite.py focus --project CrossTarget --filter Parallax` compares every displayed frame
of these routes with the picture the Tiled map gives for it, with each layer at the speed the build report says, on the five targets.
