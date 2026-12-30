# Sprite streaming art

`hero.aseprite` and `enemy.aseprite` hold the pictures of the `frost-arena` hero
and demon (24x32 frames). Drawn in all four flips, they need more tiles
than the Master System sprite pattern table holds, so the paged sprite tests
(`MasterSystemPagedSpritesTests`, #4587) can rely on them while the game's
art changes.
