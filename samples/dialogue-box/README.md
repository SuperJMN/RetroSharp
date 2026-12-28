# Dialogue Box

Sample Layer: `portable-sdk`

A box of text at a place of the screen over a scene that scrolls, which gives
the map back when it closes (#3704): A opens a box of two lines over the last
two rows of the playfield, right above the HUD, and A again closes it. It
builds for the Game Boy, the NES (#4013), the Master System and the Game Gear
(#4012), and the Mega Drive (#297).

- The zone, 40x28 tiles of 16 pixels, is the one of `samples/pause-screen`:
  it scrolls on both axes under a HUD row, which counts the talks. A slime,
  placed in Tiled, paces left and right.
- A calls `Scene.Cover(rows: 2)`: the cover over the playfield's last two
  rows, blank, while the zone keeps showing above them. The game prints the
  box's two lines with `Text.Print` at those rows of the screen
  (`Viewport.Height / 8 - 2` and the next), from column 2, wherever the camera
  is, and adds
  one to the HUD's count. While `Scene.IsCovered()` the game skips its own
  update, so the hero and the slime stand where they were; it still draws
  them.
- A again calls `Scene.Uncover()`: the map shows under the box as it was. On
  the Game Boy the box is the cover's page shown from a scanline down, so the
  map is never written and no frame is without a picture.
- On Mega Drive the VDP window extends up from the HUD. Both lines fit
  in one publication and stay aligned with the screen, even during diagonal
  scrolling. Sprites can pass in front of the box. The sample pauses walking
  while the box is open.
- On the Master System and the Game Gear the box's cells are the zone's own
  under the camera: its two rows turn blank one each frame, its text follows,
  and A writes the zone's cells into them again, a row each frame, with no
  frame without a picture. The box sits on the zone's cell grid, so where the
  camera stands a part of a cell into the zone it shows up to 7 pixels left
  of and above the cells the game names; that is why its lines start at
  column 2, clear of the column the Master System hides.
- On the NES the box's cells are the zone's own under the camera too, but its
  rows turn blank one column of the screen's 33 each frame, so the box takes
  some 33 frames to open and as many to close, with no frame without a
  picture. The NES colours blocks of two rows, so where the camera puts the
  box's first row at the lower of its block, the row above it goes blank too.
- The two lines are 35 cells of run-time text. The Game Boy, the Master
  System and the Game Gear write 18 a frame, so they show over 2 frames; the
  NES writes 8, so over 5, and its HUD line of 9 cells over 2: the builds'
  RS2012 warnings.

`DialogueBoxSampleTests` plays it on the Game Boy: with the zone scrolled off the cell grid on
both axes, every frame until the box shows is the zone's, the box's rows draw
the page and the rows above them the zone as it was, the two lines read at the
screen cells the game names with the HUD's own glyphs, the game's variables do
not change while the box is open, and the first frame without the box equals
the last before it. `MasterSystemDialogueBoxSampleTests` plays it on the
Master System and the Game Gear: every frame has a picture, the zone above
the box never changes, the box's rows show blank from the line the zone's
grid puts them at, its lines read at the cells the screen shows there, the
HUD's sprites stay, the map comes back to the pixel, and the zone streams on
as one that never showed a box. `NesDialogueBoxSampleTests` plays it on the
NES the same way.
