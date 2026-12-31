# Push Box

Sample Layer: `target-acceptance`

`push-box` is a compact Sokoban-style game built with RetroSharp fixed state,
grid collision, input facade, static tile resources, four fixed sprite call
sites, and bounded runtime `Tilemap.Set(...)` writes. The same source builds for
Game Boy, NES, Master System, Game Gear and Mega Drive.

The logical board remains 12x10 cells, while each cell is rendered at 16x16
pixels. NES, Master System and Mega Drive show the complete centered board. Game Boy and
Game Gear, whose screens are 160x144, follow the player over the board's small
32x16-pixel overflow without changing level geometry, movement, collision,
goals, or box positions.

Build the cartridges from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  games/push-box/push-box.retrosharp.json
```

Controls:

- D-pad: move one cell and push a box when the cell behind it is free.
- `B`: restart the current level.
- `Start`: restart while playing.
- `A` or `Start`: advance after every box reaches a goal.

On the Master System, `A` is button 2, `B` is button 1 and `Start` is Pause. On
the Game Gear, `Start` is its own button.

## Level number

On the NES, Master System and Mega Drive, `LEVEL` and the current level's number, 1
to 20, show in the row above the board with `Text.Print`: `LEVEL` once in
`Start`, the number, `$"{game.level + 1}"`, there and when the level changes,
each at the next frame boundary. The font is falling-blocks' `assets/fonts/font.png`, of which only `E`, `L`,
`V` and the digits load; its `font.nes.png` variant drops the gray shadow, for
which the NES backdrop palette has no entry. The text shows only where the
board fits the screen (`View.BoardFits`): on the Game Boy and the Game Gear the
board scrolls, and the text would scroll with it.

## Audio

[RetroSharp's audio generator](../../tools/assets/audio.py) writes the Game
Boy level theme, the two-note step and the ascending clear fanfare. The
NES theme has its own source and dedication below. The game uses
target-specific VGM/VGZ variants behind one portable source:

- Game Boy uses `assets/music/level.gb.vgz` as in-level BGM and
  `assets/sfx/clear.gb.vgz` as its one-shot puzzle-clear fanfare.
- NES uses `assets/music/level.nes.vgz`, the original 2A03 composition *Crate
  Circuit*, as its in-level BGM. Its per-frame chip envelopes intentionally
  make it a real banked-sequence acceptance case. `assets/sfx/clear.nes.vgz`
  provides the matching one-shot puzzle-clear fanfare.
- For Master System, Game Gear and Mega Drive, the compiler transcodes the NES
  traces of the theme, the step effect and the fanfare to the PSG, and reports
  what the PSG approximates as compile warnings.
- `assets/sfx/move.gb.vgm` and `move.nes.vgm` provide one-shot feedback for
  successful steps and pushes. Blocked movement stays silent. On the final push,
  every target stops the level BGM and plays `clear` once instead of masking it
  with the movement effect.

On every target, restarting or advancing starts the level theme again.
`Game.Run(ref game)` owns the input, frame boundary, and audio service;
that service advances the selected BGM and active SFX once per frame. NES
movement feedback temporarily owns pulse 1 while the BGM timeline continues;
the clear fanfare plays after that timeline has stopped and therefore keeps its
full pulse melody on each target.

*Crate Circuit* and its deterministic source
[`generate_level_nes_vgz.py`](assets/music/generate_level_nes_vgz.py) were
created specifically for RetroSharp and are dedicated to the public domain
under [CC0 1.0 Universal](https://creativecommons.org/publicdomain/zero/1.0/).
The composition and recording contain no third-party samples or melodies. Run
the generator with Python 3 to reproduce `level.nes.vgz` byte for byte.

The twenty levels use two or three boxes and progress from immediate
introductory solutions to layouts that require routing and push-order planning.
Packages retain their appearance when placed over a destination, and the player
keeps its last facing direction when the level is complete. After the twentieth
level, advancing starts the first level again.

## Editing levels

[`assets/data/levels.immutable.json`](assets/data/levels.immutable.json) is the single
maintained level source. Edit its 20 ASCII `records` in progression order.
Each record contains the centered 12x10 layout, its name (`id`), and
`shortestMoves`. `#` is wall/exterior, space is floor, `.` is a goal, `$`
is a box, `@` is the player, and `*`/`+` combine a goal with a box/player.
Exterior cells are explicitly `#`; playable geometry is unchanged.

The normal build above reads those rows directly through generic project
`immutableData`. The 28 declarative selectors in the same artifact produce
560 immutable ROM bytes on every target. [`src/level-data.rcs`](src/level-data.rcs)
is ordinary maintained game code that interprets them. No plugin, generated
payload, generated source adapter, or separate freshness command is required.

The build validates the generic artifact contract; it does not solve levels,
and no test checks them, so play an edited level through and keep its
`shortestMoves` true.

## Level provenance

The layouts are reproduced from the C-Soko original level collection by
MB Auto-Generated, which the official C-Soko page distributes under the
[WTFPL](http://www.wtfpl.net/):

- [C-Soko](https://kwimbeep.github.io/csoko/)
- [Source collection](https://github.com/kwimbeep/csoko/blob/master/levels/csoko.txt)

The selected layouts are centered in RetroSharp's fixed 12x10 board without
changing their playable geometry, box positions, goals, or player positions.
They are ordered by the length of a shortest solution found by an independent
grid solver; that measurement guides progression and is not a runtime gate.

| Level | C-Soko layout | Shortest moves |
| ---: | --- | ---: |
| 1 | `Two Boxes 1` | 2 |
| 2 | `Three Boxes 1` | 4 |
| 3 | `Two Boxes 3` | 22 |
| 4 | `Two Boxes 2` | 29 |
| 5 | `Three Boxes 3` | 31 |
| 6 | `Two Boxes 10` | 40 |
| 7 | `Two Boxes 9` | 43 |
| 8 | `Two Boxes 4` | 48 |
| 9 | `Two Boxes 6` | 50 |
| 10 | `Two Boxes 7` | 55 |
| 11 | `Two Boxes 15` | 60 |
| 12 | `Three Boxes 9` | 61 |
| 13 | `Two Boxes 13` | 63 |
| 14 | `Three Boxes 13` | 65 |
| 15 | `Two Boxes 5` | 66 |
| 16 | `Two Boxes 12` | 67 |
| 17 | `Two Boxes 11` | 68 |
| 18 | `Three Boxes 16` | 69 |
| 19 | `Three Boxes 2` | 70 |
| 20 | `Three Boxes 12` | 71 |

`assets/sprites/hero.aseprite` is the compiled source for the 16x16 player frames for down,
left, and up; right mirrors the left frame. It resolves target-specific sprite variants
(`hero.gb.aseprite` and `hero.nes.aseprite`) at compile time; with no `.sms` variant,
Master System takes `hero.aseprite` itself.

`assets/sprites/stage.aseprite` is the compiled source for the 16x16 solid block, movable
package, and destination tiles, in that order. It resolves target-specific sprite variants
(`stage.gb.aseprite` and `stage.nes.aseprite`) at compile time; Master System takes
`stage.aseprite` itself. Transparent destination pixels become color zero, revealing
the floor, and NES uses a matching colored background palette. Both assets cap NES to one palette slot so their extra
source colors are quantized without overlay sprites, keeping the bounded redraw
inside VBlank.

All gameplay state occupies fixed fields: three box positions, the player
position, and redraw state. There is no heap, dynamic collection, physics
engine, or runtime allocation. Level geometry and goals become project-owned
immutable ROM tables. Initial drawing and level transitions redraw one 2x2
background cell per VBlank while hiding the pieces. A complete redraw lasts 120
frames (about two seconds at 60 Hz), keeping every visible update bounded on
every target. Runtime `Tilemap.Set(...)` keeps this sample in the
`target-acceptance` layer rather than serving as portable SDK evidence.
