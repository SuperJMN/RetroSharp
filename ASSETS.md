# Asset origins and notices

[The inventory](tools/assets/inventory.json) lists each tracked resource by
path or by its generator's exact outputs. It covers the games, benchmarks,
samples, validation fixtures, templates and editor extension. RetroSharp's own
work uses the [MIT license](LICENSE), except for the CC0 dedication below.

## Third-party material and separate terms

- [Ship](https://github.com/thatbruh8080/ship) by thatbruh (2026, MIT) is
  the source of the port, the ships, enemy, explosion frames and background.
  Keep the notices for the [game](games/ship/LICENSE) and
  [benchmark](benchmarks/ship/LICENSE). The laser, HUD font and Game Boy
  variants were drawn for [the port](games/ship/README.md).
- [Push Box](games/push-box/README.md#level-provenance) uses 20 centered
  layouts by MB Auto-Generated from the [C-Soko collection](https://github.com/kwimbeep/csoko/blob/master/levels/csoko.txt).
  [C-Soko](https://kwimbeep.github.io/csoko/) distributes them under the
  [WTFPL](http://www.wtfpl.net/). The game notes list each original layout.
- *Crate Circuit*, the original Push Box NES theme, its
  [composer script](games/push-box/assets/music/generate_level_nes_vgz.py)
  and the identical validation recording are dedicated to the public domain
  under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).
- [cleanEdge](https://gist.github.com/torcado194/e2794f5a4b22049ac0a41f972d14c329)
  by torcado (2022, MIT) is the source of
  [the script](games/tanky/tools/clean_edge.py) that turns Tanky's cannon, which
  keeps its notice.

## Original RetroSharp resources

- Falling Blocks and Push Box use project artwork and lettering. Push Box
  reuses the Falling Blocks font and drops its shadow on NES. Its Game Boy
  theme and both versions of its step sound and fanfare come from
  [the audio generator](tools/assets/audio.py).
- [The media generators](tools/assets/README.md) draw the test sheets and
  letter the glyphs in [the graphics profiles](tools/assets/graphics.json).
  They synthesize the chip scores, percussion, wave instruments and NES
  samples from scratch. [The managed-audio sample](samples/shared/managed-audio/README.md)
  supplies its own pulse melody and blip, also used in validation.
- The other sample and validation resources are project drawings, tile and
  sprite sheets, fonts, Tiled scenes and tileset metadata. The two
  [static drawing](samples/static-drawing/README.md) screenshots capture
  the sample's own output.
- RetroSharp designed the [platformer stages](tools/assets/README.md#platformer-stages)
  for the frozen runner, runner-hud and runner-lift workloads, the scrolling
  samples and their validation fixtures. The MIT license covers the new
  terrain, collision layers, animation placements and actor layouts.
- [Tanky](games/tanky/README.md) comes from SuperJMN's Godot game of that name.
  SuperJMN drew the hero, whose two descending poses a script turned from the
  climbs, and the Game Boy art. The maps were made for this game. Its scripts draw
  the world, the toys and the font, and write the music and the effects from
  scratch.
- SuperJMN created the [templates](templates/RetroSharp.Templates/README.md#game-assets)
  including their maps, robot art and chip music and effects. The VS Code
  [icon](tools/vscode/retrosharp/icon.png) is drawn by
  [the extension's script](tools/vscode/retrosharp/images/icon.py) under
  [its MIT license](tools/vscode/retrosharp/LICENSE).

## Checking the inventory

Stage new resources and record their origin and license. Run from a Git checkout.

```sh
python3 tools/assets/check.py
python3 tools/test/suite.py focus --project tools/assets
```

The check compares the inventory to Git's tracked paths, rejects excluded
names and reproduces generated audio in a temporary directory. The suite also
rebuilds the generated graphics. For a release, reject unresolved origins and
compare against the separate private checkout when available.

```sh
python3 tools/assets/check.py --release --private-dir /path/to/RetroSharp-Private
```

The private comparison uses file contents, including decompressed VGM logs,
so renaming a file does not hide a match. Both trees intentionally contain
the CC0 composition and a few original Tiled definitions. The public check
requires no private files. Review new sources and changes to hand-authored
assets for rights and attribution before adding them to the inventory.
