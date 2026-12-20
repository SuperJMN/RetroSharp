# Sprite streaming art

`hero.png` and `enemy.png` are copies of the `frost-arena` sheets `hero.png`
and `demon.png` (24x32 frames). Drawn in all four flips, they need more tiles
than the Master System sprite pattern table holds, so the paged sprite tests
(`MasterSystemPagedSpritesTests`, #4587) can rely on them while the game's
art changes.
