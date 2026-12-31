# RetroSharp games

Build and play any of these games from a standalone checkout. Their
[manifest](manifest.json) lists the supported targets. The
[asset inventory](../ASSETS.md) covers their artwork, levels and audio.
The [benchmarks](../benchmarks/README.md) keep separate frozen workloads
for the test suite.

## Included Games

| Game | Targets | Description |
| --- | --- | --- |
| [Push Box](push-box/README.md) | Game Boy, NES, Master System, Game Gear, Mega Drive | Sokoban-style puzzle game featuring 20 C-Soko levels, box pushing, wall collision, victory detection, chiptune BGM/fanfare, and the level number printed with `Text.Print` on NES, Master System and Mega Drive. |
| [Falling Blocks](falling-blocks/README.md) | Game Boy, NES, Mega Drive | Classic block-stacking puzzle game with all 7 tetrominoes, rotation, soft/hard drop, line clearing, preview panel, increasing speed, a cleared-line meter, and a line count printed with `Text.Print`. |
| [Ship](ship/README.md) | Game Boy, NES, Master System, Game Gear, Mega Drive | Vertical shooter ported from [ship](https://github.com/thatbruh8080/ship) for the TI-84 Plus CE: an endlessly scrolling corridor, one diving enemy at a time, three-frame explosions, invincible redeploys, and score combos. |
| [Tanky](tanky/README.md) | Game Boy, NES, Master System, Game Gear, Mega Drive | Platformer with a small tank: slopes, a cannon that aims, brick walls to shoot open, four kinds of toy enemies, a valley and a cave joined by doors, and original music, FM on Mega Drive. |

## Asset Layout

Every game, sample and game template keeps its own assets under `assets/` with
lowercase file names (`<name>.<target>.<ext>` for target-specific variants),
grouped by resource kind (only the directories a project uses are present):

| Directory | Contents |
| --- | --- |
| `assets/sprites/` | `Sprite.Asset` art: `.aseprite` files, `.png` files of one still picture, and their target variants |
| `assets/fonts/` | `Font.Asset` glyph sheets |
| `assets/icons/` | `Icon.Asset` HUD icons |
| `assets/maps/` | `Scene.Load` Tiled maps (`.tmx` / `.tmj`) and Tiled project files (`.tiled-project`) |
| `assets/tilesets/` | Tiled tilesets (`.tsx` / `.tsj`) and their tileset images |
| `assets/backgrounds/` | `Scene.Strip` background images |
| `assets/music/` | `Music.Asset` background music tracks and authoring sources |
| `assets/sfx/` | `Sfx.Asset` sound effects and fanfares |
| `assets/data/` | `immutableData` and other structured static game data |

## Building ROMs

Game ROMs are build outputs and are not tracked in the repository. Build every
game and sample for each target its manifest declares from the repository root:

```bash
python3 tools/roms/build_all.py
```

The ROMs land in `out/roms/games/<game>.<gb|nes|sms|gg|gen>` (and
`out/roms/samples/` for the samples), with debugger symbols and a build report
beside each ROM, and a runtime ABI beside each Game Boy and NES ROM.

```bash
# One game, every target
python3 tools/roms/build_all.py ship

# One target
python3 tools/roms/build_all.py --target nes

# One game for one target
python3 tools/roms/build_all.py --target nes push-box

# List what would be built
python3 tools/roms/build_all.py --dry-run
```

Building a game project directly with the CLI still writes to the `outputs`
the project declares, such as `games/<game>/bin/<game>.gb`; those files are
ignored by git.

For additional games in a separate checkout, follow the
[optional setup](../docs/workflow/Validation.md#optional-private-games).
