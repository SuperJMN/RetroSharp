# Ship

A port of [ship](https://github.com/thatbruh8080/ship) by thatbruh, a vertical
shooter for the TI-84 Plus CE written in C with the CE C Toolchain. The original
is released under the MIT License; its notice is kept in [`LICENSE`](LICENSE),
and the art in `assets/` (`backgrounds/`, `sprites/`, `fonts/`) comes from it unchanged except `laser.png`, the
HUD's font `font.png` and the `.gb.png` variants, drawn for this port.

The same source builds for Game Boy, NES, Master System, Game Gear and Mega Drive:

```bash
python3 tools/roms/build_all.py ship
```

## Controls

- `Left` / `Right`: fly.
- `A`: fire. After losing a ship, `A` deploys the next one; after the last one,
  it starts a new game.

## The game

A corridor scrolls down without end while one enemy at a time patrols the top.
When it lines up with the player it dives, steering toward the player, and
fires a laser now and then. A diver that leaves the bottom of the screen comes
back in from the top and patrols again. Shooting it down scores 100 points
times a combo multiplier that grows every three kills in a row and resets when
a shot misses, the player is hit, or three seconds pass without a kill. Every
5,000 points bring an extra ship.

A ship that is hit or rammed explodes in three frames. The next one waits for
the fire button, then flies in from below the screen invincible for three
seconds: it blinks, the enemy flees from it and holds its fire, and ramming the
enemy destroys only the enemy.

## Port notes

The original draws on a 320x240 framebuffer. Here the corridor is a
`Scene.Strip` scene that repeats vertically: its walls stand at each screen's
edges and the ships fly between them, so the playfield is as wide as the screen
allows. Ships, explosions and lasers are sprites; the original's 2x10
rectangles become an 8x8 laser sprite with a 2x8 bar.

The two lasers and the two explosions live in Portable2D's `ActorSlots`, one
slot for the player's and one for the enemy's (`ShipSlot`). Each is the game's
own type, and `bolts.Draw` and `blasts.Draw` draw them in sprite bands of their
own. An explosion stores where it started and draws one of three frame assets;
since they have the same size, the three arms of its `switch` share one band.

The art is the original's, quantized by each target to the colors it can show,
except on the Game Boy. Its sprites take only the three darkest of its four
shades, so on the original's dark floor they would lose their dark hulls. The
`.gb.png` variants light the corridor instead, with a white floor, light-gray
lines and walls shaded dark to black, and draw the lasers and the HUD's text in
black.

On a playfield shorter than 192 lines, the 128 the Game Boy and Game Gear and
the 176 the Master System keep above the HUD, the enemy patrols higher and the
player flies lower, and the enemy dives and fires more slowly, so the player
keeps about as much time to react as on the original's 240 lines.

The lasers sit in Portable2D `ActorSlots` and give it their hit box
(`IHitBox`); the game asks `Contact.SlotTouchesBox` whether a laser touches a
ship and `Contact.BoxesOverlap` whether the two ships touch, then decides what
each contact does.

The score is kept in hundreds in a `u16`, since it always grows by hundreds,
and the high score lasts for the session. The HUD, two rows at the bottom of
the screen printed with `Hud.Print`, shows the score (`SC 000600`) and, below
it, the high score (`HI 000100`), each 9 cells wide and centred, printed when it
changes; once the last ship's blast ends, `GAME OVER` replaces the high score
until `A` starts a new game, and the ship's laser, if still flying, goes with
it, so no later kill changes the score. A number prints as 7 cells, a blank and six digits, so
that each print fits the 8 cells the NES writes in a frame and each row the 8
glyphs a line shows where the HUD is sprites. The build still warns there
(RS2013) that a row may show 9, counting a `u16` at its widest and every print of
the row at once, although the score stops at 999900 and no frame shows more
than 8. The HUD is the window on the Game Boy and Mega Drive, a split of the screen on the NES
and sprites on the Master System and the Game Gear (see `docs/Portable2DText.md`,
"HUD"). The ships left are tracked but not shown. The enemy enters at a random
column from a seeded `Random` that mixes in the frame on which each ship is
deployed.
