# Text, HUD and covering the scene

[Portable2D SDK reference](Portable2DSdk.md)

Printing text, numbers and icons, the HUD, pause pages and dialogue boxes.

## Text and numbers on screen

| Signature | Semantics |
| --- | --- |
| `FontAsset Name = Font.Asset(path, characters)` | Declare a top-level compile-time font: a PNG of 8x8 glyphs, read left to right and top to bottom, and the string of their characters in the same order. A field, local or parameter of type `FontAsset` holds one of the declared fonts, as other asset selectors do. |
| `IconAsset Name = Icon.Asset(path)` | Declare a top-level compile-time icon: a PNG of one 8x8 picture, which text shows in one cell as a hole, `$"{Name} {lives}"` (see [Icons in text](#icons-in-text)). A field, local or parameter of type `IconAsset` holds one of the declared icons, as other asset selectors do. |
| `Text.Print(font, x, y, text)` | Write `text`, constant or interpolated with numbers, icons, and fixed `u8[N]` ASCII byte arrays (`$"STAGE {stage}"`, `$"{cursor}{option0}"`), with the glyphs of a declared font from column `x` of row `y` of the screen, one 8x8 cell for each character: constant text in setup, drawn with the screen; anywhere else, and text with numbers or dynamic byte arrays, at the next frame boundaries; over a scene too, but for one a program builds with `Scene.Map`; over a scene the camera scrolls, outside the HUD and a cover, the text moves with the scene instead, and the build warns (RS2014, see [Text and numbers on screen](#text-and-numbers-on-screen)). |

The image is a grid of 8x8 cells, each cell one glyph, and `characters` names
one character for each cell: `Font.Asset("assets/font.png", "0123456789ABC")`
needs an image of 13 cells, such as 104x8 pixels. Each character appears once
and is a Latin-1 character (U+0000 to U+00FF), one byte for each when text is
printed. A target variant beside the file, ending in `.gb.png`, `.nes.png`,
`.sms.png` or `.md.png`, replaces it on that target, and the Master System and Game Gear
fall back to other targets' art as for sprites. Each target checks the art it
would load: a glyph count that differs from the number of characters, an image
whose width or height is not a multiple of 8, a repeated character, a
character outside Latin-1 and a missing file stop the build at the
declaration, saying what to write. A font loads nothing by itself: a font no
call prints costs no ROM.

`Text.Print` writes constant text on the background, as the screen is set up
or while the game runs:

```csharp
FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!");

void Main()
{
    Video.Init();
    Text.Print(Ui, 4, 7, "HELLO WORLD!");
    while (true) { Video.WaitVBlank(); }
}
```

At the top level of `Main` or `Start`, or in a helper called there, it is
setup, as `Tilemap.Fill` is (see [Static tile setup](Portable2DScenes.md#static-tile-setup)), with
a declared font, constant coordinates and constant text: a string literal or a
named `const string`, which a helper's `string` parameter may pass on. A
helper's `FontAsset` parameter passes the font each call names, and a
`FontAsset` local assigned only where it is declared passes its font. The cells
are drawn with the screen, so they show on its first frame.

Anywhere else, inside an `if` or a loop or in a helper called there, it prints
at run time. A print at run time never waits and never writes video memory
itself: it copies its glyphs into cells the build keeps in RAM for the
program's run-time prints, from the first to the last cell each row's prints
write, two bytes a cell and ten more (two more on the NES up to 256 cells,
three past it), which the build
report lists among the compiler's storage, and each frame boundary writes the
cells changed since, as many as one vertical blank takes: 18 on the Game Boy,
the Master System and the Game Gear, 8 on the NES and 64 on Mega Drive, or 48
there when the program collects or changes tiles. A print of up to that many
cells shows on the next frame, and a longer one over the frames after, while
the game keeps its step on every frame; the build warns at a print of more
cells than one frame writes, naming the frames it takes. A frame boundary
that runs out of room goes on from the cell it stopped at, so a longer print
made on every frame shows whole too. On the Game Boy, the Master System and
the Game Gear the frame boundary looks only at the cells from the first to
the last that changed, the playfield's apart from the HUD's, so a short print
costs it the same however many cells the program keeps (#4730). On the NES, up to 256 kept cells use
direct 8-bit indexing and larger stores switch automatically to 16-bit slot
indexing with no 256-cell ceiling (#4298): they share internal RAM with the
staging of scenes the program loads or activates that its camera streams
(leaving 103 internal cells beside a packed scene's 408-byte staging), and
spill automatically into 8 KiB cartridge PRG-RAM when they exceed internal
staging (#4234). A later print to the
same cells replaces what is still waiting there, and so does a later run-time
`Tilemap.Set` or `Tilemap.Fill` of one of them. In a program that never waits
for a frame, the print writes each cell in a vertical blank of its own before
the program goes on. A print at run time takes constant text or text with
numbers (see [Numbers in text](#numbers-in-text)), and a font
chosen at run time, such as a field's, prints with the font it holds. Its
column and row may be any integer expressions: a print whose row is not a
constant keeps the cells of its columns in every row, one whose column is not
a constant every cell of its row, and one whose column and row are both not
constants every cell of the screen (720 bytes on the Game Boy and the Game
Gear, 1,536 on the Master System, 1,920 on the NES, 1,792 on Mega Drive
without a HUD). Mega Drive keeps two bytes per background cell and four per
fixed HUD cell, whose displayed value it also keeps. A variable position
costs no extra RAM in the fixed rows. Elsewhere the
build warns at such a print, naming the cells and bytes it keeps and the
cheaper form, a constant position. On the NES a row that is not a constant
keeps 30 cells for each character; past 256 kept cells the NES switches to
16-bit indexing, which costs more per cell (spilling to cartridge PRG-RAM when
overflowing internal staging). Such a print takes at most 255 characters, which it
places at run time counting them in a byte; a longer text fails at the text.
Its cells past an edge of the screen do not show, whatever the values. A setup print of a cell that
a run-time write may set before it prints at run time too, so the cell shows
what the program wrote last.

`x` and `y` count
8x8 cells from the top-left corner of the screen: 20 by 18 on the Game Boy and
the Game Gear, 32 by 30 on the NES, 32 by 28 on Mega Drive and 32 by 24 on the
Master System. Cells past an edge of the screen
do not show, and the build warns, naming how many. A character the
font lacks stops the build at the text, saying which; a space the font lacks
draws the blank background. Only the glyphs the program's texts use load, and
the build report's `fonts` lists each font's loaded glyphs in the font's
order, their bytes and the background tile of the first (`firstTile`); the
glyphs take tiles from there in the font's order, except that under a HUD
drawn with sprites (Master System and Game Gear) the glyphs the HUD can show
take the first, since only those are copied into sprite tiles, and the build
report's `hud` says which sprite tiles they take. In a
program without a scene they follow the sprites' tiles. In a program whose
scene numbers its own tiles (a `SceneAsset`, `Scene.Load` or `Scene.Strip`)
they take the first background tiles a scene numbers, the same in every scene,
and each scene numbers its own tiles after them; a scene with no room left
beside them stops the build, naming the font, its glyphs and the scene. A
setup print draws over the scene the program shows when it starts; an
activation replaces the screen, text included, so print a screen's text after
activating its scene. A print at run time belongs to the screen it is made on:
what a print left waiting when `Scene.BeginActivate` begins goes with the
scene it replaces, and a print made while the activation is pending shows once
the new scene does, the same on every target (#3293).

A glyph shows the font's colors through the background palette its cell shows:
on the NES the palette of the cell's 16x16 attribute area, as a tile
`Tilemap.Set` writes does, by the numbers the font's colors take in palette 0;
the 16 background colors on the Master System and the Game Gear; the four
shades on the Game Boy, where a color shows as the shade of its lightness, as
the backdrop of the scene the program starts with leaves the shades, or, when
no scene shows at boot, the backdrop most of its scenes share. A transparent
pixel shows the screen's background color, entry 0.
A print at run time shows over every scene the program activates, and each
font's glyphs are painted once, for the palette most of those scenes show under
the cells its prints reach, the first declared scene's on a tie (#3324): on the
Game Boy the shades of the backdrop most scenes share, on the NES the palette
most scenes' attributes give those cells, and of one scene's several the one
under the first cell. Over a scene whose palette holds other colors
at the glyphs' entries (on the Game Boy a map whose `backgroundcolor` is another
shade, which exchanges white and that shade; on the NES another palette under
the cells) the print shows those colors, and the build warns at the font,
naming the colors and the scenes. On the Master System and the Game Gear the
glyphs' entries are the same in every scene, so the colors stay.
A color the palette already holds in an entry the program set (a
`BackgroundPalette` declaration, `Palette.Set`) takes that entry; the others
take the entries the program leaves, three on the NES and fifteen on the
Master System and the Game Gear, chosen as for a scene's tileset, so the built-in
tiles, which show the palette's colors by their numbers, show them too. A color
the palette has no room for shows as the nearest color it holds, and the build
warns at the font, naming those colors. On the Master System and the Game Gear,
in a program whose scenes number their own tiles, each scene's art takes the
first entries of the background palette and the glyphs the last entries the
program does not set, one for each color of the fonts that no entry it sets
shows, from entry 2 on, the same in every scene, so an activation keeps them;
a transparent pixel shows each scene's own entry 0, which is never the one
color of a font drawn in a single color while the scene's art offers another; a
scene whose declared `backgroundcolor` is that color warns, naming the scene and
the font. On the NES, in a program
whose scenes number their own tiles, each scene colors its palettes with its own
art and the glyphs take no entry of them: each color of a font shows as the color
of the palette painted for that matches it or, failing one, the nearest, with
the warning, so the scenes' tiles keep their colors. The exception is a font the
HUD prints under a camera that scrolls the map, whose split shows palette 0
(#3478): every scene keeps that font's colors in the first entries of its
palette 0, up to the three it has, before its own art, so the HUD's text always
reads. When the scene's colors no longer fit beside them, it merges the shades
that cost it least, and the build names each shade it merged for the HUD and the
color it shows as.
`Text.Print` does not draw in a program that builds a scene with `Scene.Map`,
whose tile numbers leave its glyphs no place, and the build says so at the
print. Text writes the background, so a scrolling scene carries it along: a
`Text.Print` outside the HUD's rows, under a camera that a call moves, drawn
with the setup or at run time, does not stay at the screen cell it names on any target. It moves with the
scene, may show cut, off the screen or not at all, and the columns and rows
the camera writes next cover it, so the build warns at the print (RS2014) and
names what to write instead (#4014). In a program that covers the scene
(`Scene.Cover`), a print made while the scene is covered writes the page at
the screen cells it names; whether a print runs covered is known only at run
time, so the build does not warn there, and a print it makes uncovered shows as
above. Over a scrolling scene, show text in a box, `Scene.Cover(rows)` (see
[A dialogue box](#a-dialogue-box)), in the HUD with `Hud.Print`, or with sprites.
Beside it, what exists is tiles and sprites:

- `Tilemap.Set(x, y, tile)` at run time (a non-constant argument, or a call outside the setup) writes a background cell
  at the next frame boundary (see [Static tile setup](Portable2DScenes.md#static-tile-setup));
  `Tilemap.Fill` is setup-only with constant arguments, so write a run of cells
  with `Tilemap.Set`. In a scene, the tile is the number of a tile of the active
  scene's tileset, from 0, as Tiled shows it, so the glyphs are tiles you draw in
  it, which need not appear in the map. `Set` writes the background plane and
  leaves the scene's own tiles as they are: a scrolling background carries the
  cells with it.
- `Sprite.Draw(asset, x, y, frame)` draws a frame chosen at run time, so an
  Aseprite file of ten 8x8 frames, one digit each, shows one digit per draw. Sprites
  stay put while the camera moves, and are the way to place a score over a
  scrolling scene. Draw it every tick (see
  [Logical sprites and animation](Portable2DSprites.md#logical-sprites-and-animation)).

To show a score over a scrolling scene, keep it as digits in `u8` variables that count
0-9 with a carry, not as one number split with `/` and `% 10` each frame, and
draw one sprite per digit. Letters work the same way with a larger sheet. Text
and numbers in a game whose screen stays still are `Text.Print`.

### Numbers in text

Interpolated text prints numbers between its constant parts, in the language's
formats (see "Interpolated text" in the language reference):
`{score}`, a width `{score,5}` (right-aligned) or `{score,-5}` (left-aligned),
padding zeros `{score:D6}` and hex digits `{flags:X2}`:

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789LV");

void Main()
{
    Video.Init();
    u8 level = 1;
    Text.Print(Ui, 1, 1, $"LV {level}");
    while (true)
    {
        Input.Poll();
        if (Input.WasPressed(Button.A))
        {
            level += 1;
            Text.Print(Ui, 1, 1, $"LV {level}");
        }

        Video.WaitVBlank();
    }
}
```

A hole of a `u8`, `u16`, `i8` or `i16` takes the cells of its widest form:
the digit count of its proven value range (a constant, a mask, a modulo by a
positive constant such as `hp % 10`, an enclosing `if` range check, or a counted
loop variable) in the hole's base, plus 1 for `-` when a signed decimal range
can be negative — falling back to its type's full width when no tighter range is
proved (3 for a `u8`, 4 for an `i8`, 5 for a `u16` and 6 for an `i16`, 2 and 4
in hex) — or its alignment or padding when wider, and blanks the cells
its value does not fill. The hole itself must be the proven expression (such as
`{hp % 10}` or a local narrowed by an enclosing `if`): a `let` bound to a
masked or modulo value falls back to its type's width unless an `if` narrows it.
So `$"LV {level}"` shows `LV 10` and then `LV 9`
with no digit of 10 left over, and the text after a number keeps its place.
Text with numbers always prints at run time, in setup too, as constant text
does inside a loop, and its digits are worked out on the CPU by subtracting
powers of ten, with no division. The font needs the characters the hole can
show: the digits of its radix, `-` for a signed number and `A` to `F` in hex.
A font that lacks one stops the build at the hole, naming the character; a
space the font lacks draws the blank background, as in constant text. Only the
glyphs of those characters load.

Print a number when it changes, not on every frame: a print writes its cells
at the frame boundaries, at most a vertical blank's writes a frame, and the
CPU time of the digits counts against the game's step. The heaviest
six-cell print, `$"{score:D6}"` of 59999, which subtracts the most (an `i16`
such as `$"{depth}"` of -29999 takes a little less), costs the step, measured
on each target's test machine:

| Target | A six-cell print | Of a frame |
| --- | --- | --- |
| Game Boy | about 20,400 T-cycles | 29% |
| NES | about 4,800 CPU cycles | 16% |
| Master System, Game Gear | about 17,700 T-states | 30% |

A program that prints keeps, beside the cells, the text sink's one instance:
11 bytes for the digits of the number it prints, which the build report lists
among the compiler's storage.

### Dynamic character buffers in text

Any fixed-size byte array `u8 buf[N]` (RAM or `const` ROM, `N` from 1 to 255,
zero extra storage bytes) prints directly inside `Text.Print` and `Hud.Print`
interpolated strings, with no width or format:

```csharp
u8 row0[18];
u8 bark[16];
u8 cursor[2];
u8 option0[16];

Text.Print(Ui, 1, 14, $"{row0}");
Hud.Print(Ui, 0, 1, $"> {bark}");
Text.Print(Ui, 1, 14, $"{cursor}{option0}");
```

The whole array of `N` bytes is printed in order, one screen cell per byte, so
a print at constant coordinates reserves only its exact cells in kept-cell RAM
(with no whole-screen kept-cell warning) and overwrites any stale glyphs from
earlier prints. Encoding is ASCII: bytes of `0`, bytes outside the font's
trimmed ASCII span `[min..max]`, and ASCII codes absent from the font clamp
uniformly to the blank tile (tile `0`, or the font's `' '` glyph when declared)
before indexing the font's compact ROM lookup table.

Printing a `u8[N]` loads every declared ASCII glyph of the font into
pattern memory, as the build report's `fonts` lists: those glyphs take tiles
in every scene, and, when a print of it can write the HUD's rows, in the
sprite pattern table for a HUD drawn with sprites. While they fit, the build
says nothing more; when a scene's own tiles find no room beside them, or the
sprite pattern table none, the build fails naming the scene and the font, and
says to trim the font to the characters its dynamic text prints need. Under a
scrolling camera on Master System and
Game Gear (`Hud.UsesSprites`), each cell of a `u8[N]` in `Hud.Print`
counts toward the 8-sprites-per-scanline HUD row warning (RS2013), while blank
cells (`0` or space when space is omitted) consume no hardware sprites at run
time.

Because run-time prints drain through each target's VBlank tilemap queue, a
54-cell burst (such as three 18-cell dialogue lines printed together) does not
finish in one frame; measured on each target's emulator, it drains cleanly
while the game keeps stepping on every frame:

| Target | Queue per VBlank | 54-cell text drain (after cover blanking) |
| --- | --- | --- |
| Game Boy | 18 cells | 3 VBlank frames (`18 -> 36 -> 54`, ~50 ms at 60 Hz) |
| Master System, Game Gear | 18 cells | 3 VBlank frames (`18 -> 36 -> 54`, ~50 ms at 60 Hz) |
| NES | 8 cells | 7 VBlank frames (`8 -> 16 -> 24 -> 32 -> 40 -> 48 -> 54`, ~117 ms at 60 Hz) |

On Mega Drive the queue takes 64 cells, or 48 in a program that collects or
changes tiles, so the same text needs one or two.

### Icons in text

An icon is a picture that text shows in one cell, beside its characters and
numbers: a face beside the lives, a coin beside the coins. Declare it with
`Icon.Asset` and write it as a hole, with no width or format:

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789");
IconAsset Face = Icon.Asset("face.png");
IconAsset Coin = Icon.Asset("coin.png");

void ShowStatus(u8 lives, u8 coins)
{
    Hud.Print(Ui, 1, 0, $"{Face} {lives}");
    Hud.Print(Ui, 1, 1, $"{Coin} {coins:D3}");
}
```

The image is one 8x8 picture; a target variant beside it, such as
`face.nes.png`, replaces it on that target, as for a font, and an image of
another size or a missing one stops the build at the declaration. The icon
shows as a glyph of the font that prints it: it loads beside the font's
glyphs, only when a print shows it, and its colors go through the palette as
the font's do. A font prints any declared icon, and an icon two fonts print
loads with each. A field, local or parameter of type `IconAsset` holds one of
the declared icons, so a face can change with the game: assign it in an `if`
(`if (lives == 0) { face = Sad; }`), since an icon chosen with `?:` is an error,
as for every asset. The build report's `fonts` lists, for each font, the icons
it loads (`icons`) among its glyphs.

## HUD

| Signature | Semantics |
| --- | --- |
| `Hud.Print(font, x, y, text)` | Write `text` with the glyphs of a declared font from column `x` of row `y` of the HUD, rows at the bottom of the screen that stay whole over every scene, taking what `Text.Print` takes (see [Text and numbers on screen](#text-and-numbers-on-screen)). |
| `Hud.UsesSprites` | Compile-time `bool`: `true` where the HUD is drawn with sprites, 8 to a line, the Master System and the Game Gear under a camera that scrolls the map; `false` elsewhere. |
| `Hud.Rows` | Compile-time `u8`: the HUD's rows, `0` in a program without one. A box that covers the HUD's rows too, `Scene.Cover(rows, hud: true)`, counts its rows by it (see [A box over the HUD](#a-box-over-the-hud)). |

The HUD has as many rows as the highest row a `Hud.Print` names, plus one, and
takes the screen's last rows: a program whose prints name rows 0 and 1 has a
HUD of two rows, the screen's last two, and its row 0 is the upper one. On the
NES the HUD ends one row higher, on row 28, since row 29 may fall in the
overscan a television crops: a HUD of two rows takes rows 27 and 28, and row
29 below it shows the HUD's blank background. A row is a constant written at
the call or a `const` generic parameter resolved at each reached
specialization. Every author `Hud.Print` counts, including one in an uncalled
author function (such as a handler only a generated document calls), so the
HUD's rows do not change with the code that runs; uncalled library functions
and prints reached only through branches a constant leaves out do not, as that
code runs on no build, so a HUD written under `if (Hud.UsesSprites)`, there or
in a function only that branch calls, has that branch's rows where it holds and
the other's elsewhere. A program without a live `Hud.Print` has no HUD and
builds as it would without the call.

On Mega Drive the VDP window covers the bottom `Hud.Rows` rows, including
the parts of sprites that cross into them. Even a blank cell hides sprites.
`Hud.UsesSprites` is false. Fonts and icons are resident across scenes.
`Text.Print` writes to the background above the HUD and to the window in
the HUD rows. It shares a limit with `Hud.Print` of 64 cells per blank,
48 when pickups or edits reserve the other 16.

The HUD's rows are not playfield: `Viewport.Height` is the screen's height
less 8 pixels for each HUD row and for the NES's row below the HUD, the
camera's vertical limit
(`Camera.VerticalScrollMax()`, and the one `Camera.Follow` reads) stops the
camera with the scene's last row right above the HUD, and every sprite draw
hides each hardware piece whose top starts at or below `Viewport.Height` (a
piece starting above `Viewport.Height` that straddles the playfield's last line
may show its lower lines over the HUD's first lines). The playfield keeps its
origin at the screen's top. A HUD row written over `Viewport.Height`, whose
value the HUD's rows decide, builds when some playfield height gives the rows
that leave it: the build tries the screen's height, then the height each HUD
leaves. It stops at the print when the heights it tries come back without
holding, such as `Viewport.Height / 64` on the Game Boy (rows 0 to 2 leave 120
pixels, which give rows 0 to 1, which leave 128, which give rows 0 to 2 again).

A HUD is icons and numbers: a face and the lives, a coin and the coins. The
icon is a hole of the text, as a number is (see [Icons in text](#icons-in-text)):

```csharp
FontAsset Ui = Font.Asset("font.png", "0123456789");
IconAsset Face = Icon.Asset("face.png");

void Main()
{
    Video.Init();
    u8 lives = 3;
    Hud.Print(Ui, 1, 0, $"{Face} {lives}");
    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        if (Input.WasPressed(Button.A) && lives > 0)
        {
            lives -= 1;
            Hud.Print(Ui, 1, 0, $"{Face} {lives}");
        }
    }
}
```

The row is a constant written at the call, a number or a named constant,
since the HUD's height is fixed when the game is built: a row a local or a
parameter holds stops the build at the row, which says to write one
`Hud.Print` for each row a value can take, and so does a negative row. A HUD
as tall as the screen stops the build at the print that names its last row.
The column, the font and the text are those of a `Text.Print` at run time,
numbers included.

A HUD print, in setup too, is a print at run time (see
[Text and numbers on screen](#text-and-numbers-on-screen)): it keeps its cells
in RAM and shows at the next frame boundaries. The build keeps the HUD's rows
whole, two bytes a cell, and draws them whole from the first frames, with what
was last printed in them and the blank background elsewhere; a scene
activation leaves them as they are, so the HUD shows the same over every
scene from its first picture (#4097, #4121), and a HUD print made as the
activation begins shows once it ends. A scene's own tiles under the HUD's rows
do not show. A `Text.Print` in the HUD's rows, in setup too, prints at run
time and stays there as a HUD print does. A `Tilemap.Set` or `Tilemap.Fill`
there also writes at run time: where the HUD is the background's last rows it
shows until a print or another write covers it, over later scenes too; on the
Game Boy, whose HUD is the window, it writes the background behind the HUD,
which keeps showing what was printed.

On the Game Boy the HUD is the window layer, which stays still whether or not
the camera scrolls the map. On the NES the HUD is the screen's last
background rows under a camera that does not scroll the map, and a split of
the screen under one that does: from the HUD's first line the picture shows
name-table rows the scenes leave, which takes the MMC3 cartridge. On the
Master System and the Game Gear the
HUD is the screen's last background rows under a camera that does not scroll
the map, and sprites under one that does, since their background scrolls
whole: the first of the sprite table, so a full line drops an actor, never a
glyph, and at most 8 a row, since a line shows 8, so a row of more glyphs
rotates which it shows and flickers. Only the glyphs the HUD can show take
sprite tiles: those of each print that may write a cell of the HUD's rows, its
text, its numbers' digits and the ASCII glyphs of a `u8[N]` array it shows;
glyphs only the playfield prints take none. Under a camera that scrolls vertically
that limit is the machines' own: their vertical scroll is latched once a
frame, so no background row stays still. On the Master System a camera that
scrolls also blanks the screen's leftmost column, the HUD's sprites included,
so the build warns at a HUD print that shows a glyph in column 0 (RS2011).

A HUD written as icons and numbers, a face and `3`, fits every target as it
is: an icon is one glyph, a sprite where the HUD is sprites. Where a row needs more, `Hud.UsesSprites` tells the game its HUD is
sprites, so it can write another row there; the arm the constant leaves out
costs no code:

```csharp
if (Hud.UsesSprites) { Hud.Print(Ui, 1, 0, $"L{score}"); }
else                 { Hud.Print(Ui, 1, 0, $"SCORE {score}"); }
```

The compiler decides it from the target and the program's camera, with or
without a HUD: a camera that scrolls the map only where `Hud.UsesSprites` is
false would make it true only where the game says it is false, an error at
that camera's call. Where the HUD is
sprites, the build warns at the first print of each HUD row that may show more
glyphs than a line shows, with the row and its count: the glyphs of its
constant text, not its blanks, one for each icon, and each number at its widest
form — the digit count of its proven value range (such as `hp % 10` for 1 digit,
`gems % 100:D2` for 2, a constant, a mask, an enclosing `if` range check or a
counted loop variable), plus 1 for `-` when the range can be negative, or its
type's full width when no tighter range is proved (3 digits for a `u8`, 4 for an
`i8`, 5 for a `u16` and 6 for an `i16`), or its alignment or padding when wider;
any cell of the row for a print at a column that is not a constant. The SDK never shortens or
rearranges the HUD: the screen shows what the game wrote.
The build report's `hud` gives the HUD's `rows`, the screen rows that show it
(`shown`) and why (`why`). On the NES the HUD's last row is the screen's row
29, which a television may crop.

## Covering the scene

A pause or inventory screen shows over the running scene and returns to the
same moment. `Scene.Activate` cannot do that: an activation starts a scene
afresh. `Scene.Cover()` leaves the scene active and untouched and shows a
blank page of the background colour in its place, above the HUD, which stays:

```c
void OpenBag()
{
    choice = 0;
    Scene.Cover();                       // the scene stops showing; nothing in it changes
    Text.Print(Ui, 2, 2, "ITEMS");      // on the page, at screen cells
    Text.Print(Ui, 4, 5, "POTION");
}

void Update()
{
    if (Scene.IsCovered())
    {
        if (Input.WasPressed(Button.Down)) { choice = 1 - choice; }
        if (Input.WasPressed(Button.Start)) { Scene.Uncover(); }   // the scene shows again, the same moment
        return;
    }
    // the game's own update
}

void Draw()
{
    if (Scene.IsCovered()) { Sprite.Draw(Cursor, 16, 40 + choice * 16, 0); return; }
    // the world's draws
}
```

- The page shows with the first sprites the game draws for it, and the scene
  likewise after `Scene.Uncover()`: under `Game.Run`, which draws a frame
  before it updates the game, on the second frame after the `Update` that
  asks; in a program with its own loop, at its next frame wait. The game
  decides what stops while the page is open: it skips its own update and its
  world draws while `Scene.IsCovered()`. The SDK stops nothing of the scene:
  a camera whose target the game moves follows it, and animated tiles go on,
  unseen. On the Master System, the Game Gear and the NES, whose page takes
  the scene's own name table, the camera stays where it was while the page
  shows and walks to its target once the scene is back; on the NES the tile
  animation holds its frame too.
- A run-time `Text.Print` made while the scene is covered writes on the page,
  at the screen cells it names, whatever the scene's scroll; so does one made
  earlier in the step that covers. `Hud.Print` writes the HUD as always.
  `Scene.Uncover()` drops what the page shows and any print still pending, and
  the next `Scene.Cover()` starts from a blank page. `Scene.Uncover()` and
  `Scene.Cover()` in the same step turn the page, from an inventory to a map:
  it stays on screen, and its text goes for what the game prints next.
- While the scene is covered, `Scene.SetTile` and `Scene.Collect` change
  nothing and answer false and 0. Everything else of the scene answers as
  always: collision queries, sizes, `Scene.IsActive`.
- `Scene.Activate` uncovers: the request closes the page. While an activation
  is pending `Scene.Cover()` does nothing, and `Scene.IsCovered()` stays
  false.
- A program that covers waits for frames (`Game.Run`, or a frame wait in its
  own loop): the frame wait is what shows the page. One that never waits is a
  compile error at the cover.

### A dialogue box

A sign, a villager or "you found the wand" needs a line or two at a fixed
place of the screen while the scene keeps showing. That is the same cover
over a band of rows: `Scene.Cover(rows)` covers only the bottom `rows` rows of
8 pixels of the playfield, the rows right above the HUD, and the scene shows
above them as it stood. The game prints the box's lines at those rows of the
screen, whatever the scene's scroll, and `Scene.Uncover()` gives the map back:

```c
const u8 BoxRows = 2;
const i16 BoxTop = Viewport.Height / 8 - BoxRows;   // the box's first row of the screen

void Say()
{
    Scene.Cover(rows: BoxRows);
    Text.Print(Ui, 2, BoxTop, "THE CAVE IS NORTH.");
    Text.Print(Ui, 2, BoxTop + 1, "BEWARE THE SLIME!");
}

void Update()
{
    if (Scene.IsCovered())
    {
        if (Input.WasPressed(Button.A)) { Scene.Uncover(); }   // the map is back under the box
        return;
    }
    // the game's own update
}
```

- Everything said of the page above holds for the box: it is blank, of the
  background colour, when it opens; a run-time `Text.Print` made while the
  scene is covered writes on it at the screen cells it names; `Hud.Print`
  writes the HUD; `Scene.IsCovered()` is true; `Scene.SetTile` and
  `Scene.Collect` change nothing; `Scene.Activate` uncovers; and
  `Scene.Uncover()` drops its text. The game decides what waits meanwhile.
- `rows` counts from 1 and may be computed at run time. `Scene.Cover()`,
  `Scene.Cover(0)` and a `rows` of the playfield's rows
  (`Viewport.Height / 8`) or more cover the whole playfield. A print above the box's rows writes on the part of the
  page that does not show. Sprites show over the box as over the scene: a
  game that draws its world while the box is open keeps its actors off those
  rows or skips them.
- Its lines are run-time prints, and show as fast as the target writes text:
  the build's RS2012 warning says over how many frames.
- The Mega Drive extends the HUD window upwards. The box holds 32 cells
  per row and stays on the screen grid while both camera axes keep moving.
  The window replaces the visible part of plane A without changing its cells.
  Page text and the HUD share up to 64 updates per blank, or 48 when the
  program edits tiles or collects items.
- The Game Boy builds it (#3704): the box opens and closes at a frame wait,
  no frame is without a picture, and the map under it is never written, so
  it comes back as it was. The box holds the screen's 20 characters a row.
- The Master System and the Game Gear build it over a scene a camera scrolls
  (#4012), with no frame without a picture. Their video chip has one
  background, so the box's cells are the scene's own under the camera:
  - **Where it sits.** The box takes the cells the screen shows at its rows,
    those of the scene's grid, and its text the cells the screen shows at the
    columns and rows the game names. A camera that stands a part of a cell
    into the scene shows them up to 7 pixels left of and above the screen
    cells named, with as many lines of the scene between the box and the HUD.
    The camera stands while the box shows, so the box does not move. A line
    that must show whole leaves a column free on each side, so a row holds 30
    characters on the Master System and 18 on the Game Gear: start it at
    column 2, since the Master System hides the screen's first column under a
    camera.
  - **Opening.** From the frame the page would show, the box's rows turn
    blank one each frame, top to bottom, and its text shows from the frame
    after the last: a box of two rows is blank after 2 frames and holds two
    lines of 18 characters after 4.
  - **Closing.** The scene's cells are written into the box's rows again one
    row each frame, with the cells the game collected and changed and the
    lines the scene printed: the map is back after as many frames as the box
    has rows. The game's update goes on from the `Scene.Uncover()`, and the
    camera stands until the last row.
  - A print above the box's rows writes nothing: those cells are the scene's.
  - Works over every kind of scene (#4012, #3996): row-streaming cameras,
    column-only cameras, and fixed or activated scenes with no camera (each
    staged row uses one 32-byte staging buffer and writes one name-table row
    per vertical blank).
- The NES builds it over every kind of scene (#4013, #3996: packed camera with
  a lead, plain camera, and fixed or activated scenes with no camera), with no
  frame without a picture. As on the Master System, the box's cells are the
  scene's own under the camera (or fixed screen), in the name tables' ring:
  - **Where it sits.** As on the Master System, on the scene's grid. The NES
    colours blocks of two rows, so where the box's first row is the lower of
    its block the row above it goes blank too, and under a camera that scrolls
    vertically the part of a row the screen shows under the playfield goes
    blank with the box. The box's cells take the first palette, the fonts'.
  - **Opening.** From the frame the page would show, the box's rows turn
    blank one column each frame (33 columns with a horizontal camera, 32
    without), left to right, and its text shows from the frames after the last:
    the box is blank some 32-33 frames after the call and holds its lines a few
    frames later. The camera stands from the call.
  - **Closing.** The scene's cells come back into the box's rows the same
    way, a column each frame, with the cells the game collected and changed,
    their palettes, and the lines the scene printed: the map is back some 32-33
    frames after the `Scene.Uncover()`. The game's update goes on, and the
    camera stands until the last column.
  - `Scene.Uncover(); Scene.Cover(rows)` of the same rows blanks the box
    again the same way before the new text shows; a box of other rows first
    gives the scene's rows back, then opens.
  - Its lines are kept cells, as the page's text: beside a one-row HUD a
    packed scene leaves 39 of them for the box (or more in cartridge PRG-RAM),
    while a plain-camera or fixed scene stages columns through one 76-byte slot
    (`574 + 17 * rows` cycles, or `601 + 22 * rows` with a non-zero stream row,
    plus `46` cycles per overlapping attribute group per column in vertical
    blank).
- `Scene.Cover()` builds on every target. The dialogue box sample shows the
  box on every target.

### A box over the HUD

A conversation wants more lines than a box above the HUD leaves room for.
`Scene.Cover(rows, hud: true)` covers the HUD's rows too, below the box's
`rows` playfield rows, so the box reaches the screen's last row; the HUD
comes back when the box closes. `Hud.Rows`, the HUD's rows as a constant,
lets a box count its rows the same on every target:

```c
const u8 BoxRows = 6;                                   // the box's rows, the HUD's among them
const i16 BoxTop = Viewport.Height / 8 + Hud.Rows - BoxRows;

void Say()
{
    Scene.Cover(rows: BoxRows - Hud.Rows, hud: true);
    Text.Print(Ui, 1, BoxTop, "LYRA:");
    Text.Print(Ui, 1, BoxTop + BoxRows - 1, "SEE YOU AT THE GATE.");   // a HUD row
}
```

- Everything said of the box above holds, and `rows: 0` covers the whole
  screen, the HUD's rows included.
- A run-time `Text.Print` at a HUD row, `Viewport.Height / 8 + y`, writes on
  the page while it shows so; `Hud.Print` goes on writing the HUD, unseen,
  and the HUD shows again at `Scene.Uncover()` with what it last wrote, in the
  frame the page goes. Over an uncovered scene, or a box that leaves the HUD,
  a `Text.Print` at a HUD row writes the HUD, as always.
- In a program without a HUD, `hud` changes nothing.
- The Game Boy builds it (#4281): the page goes on below the HUD's rows of the
  window's map, and the window is off while the page shows so, with no frame
  without a picture. The kept cells hold the page's at the HUD's rows beside
  the HUD's: 2 bytes a cell, 80 for a HUD of 2 rows. The Master System and
  the Game Gear build it too. Under a camera that scrolls the map their HUD
  is sprites (#4282), which hide while the page covers their rows. Over a
  scene no camera streams it is the name table's last rows (#4290), which
  the page takes and which are written again from the HUD's kept cells,
  whole, when it leaves them. Either way a box takes the HUD's rows last and
  gives them back last, a row a frame, as its own, and the whole page with
  the display off, as it takes the playfield. There a cover over a cover
  that changes only `hud` takes or gives back the HUD's rows of the whole
  page and leaves its text; a box so changed is blank again, as one of
  other rows. The NES builds it both for a HUD in the first name table's last
  rows (#4283) and for one shown through the MMC3 split under a camera that
  scrolls the map (#4293): the page takes the screen down to its last row (with
  the split off while it does), a box's band runs to the screen's last row, and
  the HUD comes back unchanged with what `Hud.Print` last wrote when the cover
  ends; the kept cells' copy of a HUD of two rows and the cropped row takes 96
  additional kept cells (spilling automatically into cartridge PRG-RAM when the
  kept cells exceed internal staging, with no 256-cell ceiling, #4298).

A program that never calls `Scene.Cover` pays nothing for it: its ROM is the
same byte for byte. The cover is the library's source over one operation of
its own, `RetroSharp.Portable2D.ScenePage`, which sets the page the background shows and
takes the prints on. The Game Boy has it, with no frame without a picture
either way. The Master System and the Game Gear have one name table, so there
the page is written over the scene's picture and the scene's is written again
when the page closes (#3746): the screen has no picture for at most 4 frames as
the page opens and at most 10 as it closes (1 and 4 in the pause screen
sample), no frame mixes the two screens, and the game's loop, its music
included, waits those frames. Over a scene that fits the screen, or without a
camera, the page there is the rows above the HUD's, which keep showing (#3942).
On both targets, over either kind of scene, a `Text.Print` the scene showed
outside the HUD comes back with it, as its collected and changed cells do
(#3971), unless something wrote over its cells since (the camera's columns or
rows, a changed or collected cell, a `Tilemap.Set`); a run-time `Tilemap.Set`
made before the cover does not come back, and a Master System program that
prints outside the HUD over the uncovered scene and whose prints sit at columns
and rows that are not constants gets a build warning that its scene's prints do
not either. On the NES no name table is spare, so the page is written over the
first one, above the HUD, and the scene is written again when it closes,
whatever brings it to the screen (#3747, #3974): the columns the camera
streams, or the image of a scene no camera streams. It comes back with its
collected and changed cells, its camera where it stood and, as on the Master
System, the lines it printed outside the HUD, unless a build warning says the
program prints outside the HUD over the uncovered scene and keeps too many
cells for that. One frame goes without a picture as the page opens, and as it
closes 2 or 3 over a scene no camera streams and 6 in the pause screen sample,
whose camera streams it, bounded at 4 and 15; the camera stays where it was
while the page shows, and beside a HUD of one row the page holds 39 cells of
text. The pause screen sample shows it.
