# Sprites, animation and effects

[Portable2D SDK reference](Portable2DSdk.md)

Declaring and drawing sprites, animating them, and the effects of a sprite or of the whole screen.

## Logical sprites and animation

| Signature | Semantics |
| --- | --- |
| `SpriteAsset Name = Sprite.Asset(path[, maxPaletteSlots])` | Declare a sprite. An Aseprite file, `"hero.aseprite"`, gives its frames, box and animations ([Sprites from Aseprite files](#sprites-from-aseprite-files)); a PNG, `"gem.png"`, is one still picture. `maxPaletteSlots` defaults to 2 and may not exceed the target's palette slots per sprite. Each hardware sprite of a frame, the mirrored copies any draw of the asset shows included, lies at most 255 pixels from the corner of the box on each axis, or -128 to 127 once one lies above or left of it, as a drawing that reaches past its box puts one, or a flipped draw of a box that is not a whole number of hardware sprites wide or tall; a larger frame of an asset the program draws is rejected when the program is built, with the same diagnostic naming the asset on every target. One exception: the Game Boy's 8x16 pieces put the last piece of a box whose height is 8 more than a multiple of 16 above the corner when it is flipped on Y, so such art 136 pixels tall or more drawn flipped on Y is rejected on the Game Boy alone (#1799). |
| `AnimationClip Name = Animation.Clip(Hero, "walk")` | Declare the animation a tag of the sprite's Aseprite file names, with its drawings, durations and way of repeating. `Hero` is a `SpriteAsset` declared at top level. |
| `Sprite.Width(asset)` | Return logical width, a `u8`, at compile time. |
| `Sprite.Draw(asset, x, y, frame[, flipX[, paletteSlot[, effect]]])` | Draw one logical frame at a screen position with horizontal transform and logical palette slot. A 16-bit (`i16`, `u16`, `Pixel`) coordinate, an `i8` variable, field or element, a constant from -32768 to 32767 or an explicit `(i8)` cast is a signed screen position: each hardware piece past a screen edge, or whose top starts at or below the playfield's bottom (`Viewport.Height`, the [HUD](Portable2DText.md#hud)'s rows), is hidden, never wrapped to the other side; a piece that starts above `Viewport.Height` and straddles the playfield's last line may show its lower lines over the HUD's first lines. A constant outside that range is rejected. Any other byte coordinate, such as a `u8`, an explicit `(u8)` cast or a byte expression stored in a `u8` local, is 0-255, and a piece that its offset carries past 255, or whose top starts at or below `Viewport.Height`, is hidden on every target, on both axes, never shown at the opposite edge. A frame computed at run time past the sprite's last shows nothing on every target; a constant one is rejected. |
| `Sprite.DrawWorld(asset, worldX, worldY, frame[, flipX[, paletteSlot[, effect]]])` | Project a full-word world position against the published camera before drawing, both in the active scene's pixels in any activated scene; offscreen pieces are clipped without coordinate wrap, as `Sprite.Draw` clips a 16-bit screen position. |
| `Sprite.DrawTransformed(asset, x, y, frame, flipX, flipY[, paletteSlot[, effect]])` | Draw with horizontal and vertical transforms. `effect` (default `Effect.None`) is the sprite effect of all three draws ([Sprite effects](#sprite-effects)). |
| `Sprite.Point(asset, "name", frame[, flipX[, flipY]])` | The place of a point of the sprite's Aseprite file in that frame, with those flips ([Points of the art](#points-of-the-art)): a `SpritePoint`, whose `i16` fields `x` and `y` count from the corner `Sprite.Draw` places. The name is a constant string. |
| `Animation.Frame(clip, tick)` | Resolve a clip frame, a [`SpriteFrame`](#the-frame-of-a-sprite), for the supplied tick. A looping clip wraps around its total duration; a one-pass clip shows its held frame from its end on. Constant ticks fold. On Mega Drive, a clip queried at run time uses one 256-byte table indexed by the byte counter, or two when it shows a frame past 255. |
| `Animation.Over(over, overTick, under, tick)` | The frame, a `SpriteFrame`, of two animations of a sprite played together, each at its own tick: `over` moves the parts of the character it draws and `under` the rest ([Animations by parts](#animations-by-parts)). |
| `Sprite.Variant(asset, "sword/long", frame)` | The same frame, a `SpriteFrame`, with another variant of one part of the character, such as the sword it holds ([Variants of a part](#variants-of-a-part)). The name is a constant string. |
| `Animation.Pose(clip, index)` | The frame of the drawing at position `index` of the clip, a `SpriteFrame`, counted from 0 ([Drawings picked by a number](#drawings-picked-by-a-number)). A constant position folds, and one past the last is rejected, saying how many the clip has. One computed at run time is read as a byte, as a tick is, and past the last `Sprite.Draw` shows nothing. |
| `Animation.Advance(clip, tick)` | The tick after `tick`, a `u8`, for a counter the game keeps in a byte: `tick + 1`, except at the clip's last tick, where a looping clip starts over at 0 and a one-pass clip stays. A constant tick folds; a runtime one costs a compare and an increment, with no table and no extra storage. |

A draw's position, frame and flip may be any expression, such as `x + 4` or
`facing < 0`; one that is not read in place is stored once in a local before
the call ([Expression arguments](Portable2DSdk.md#expression-arguments)). The local's type
decides signedness as it does for any coordinate: `px + 4` with an `i16` `px`
is a signed position, and a sum of `u8` values wraps at 256 as a `u8` local
would.

Typed resource handles are compile-time values and allocate no runtime object,
path string, or identity. The statement forms `Sprite.Asset(name, path, ...)`,
`Music.Asset`, `Sfx.Asset` and `Animation.Clip(name, ...)` are rejected with the
declaration to write.

A sprite's box stays the same in every frame, whatever each one draws, and
transforms mirror around it. The selected backend owns hardware tiles, palettes
and OAM pieces, and hides those a frame leaves unused. A generic path may resolve
a target variant beside it, such as `.gb.png`, `.nes.png`, `.sms.aseprite` or `.md.aseprite`.

Every target reads a sprite's file alike. A pixel shows when its alpha is 128 or
more and is transparent otherwise, and a color looks the same in every frame.

An empty part of a frame takes no hardware sprite: the build looks at the pixels,
whether the art is a PNG or an Aseprite file. A draw whose frame is chosen at run
time reserves those of the frame that needs most, which is what the target's
budgets count. On the NES those draws have code for each frame when the frames
fill different parts, so drawing a sprite of many frames from one place keeps the
program small. Mega Drive instead covers the whole canvas with rectangles of up to
32x32, the same ones in every frame.

A drawing that only moves down or up between frames, such as an idle bob or a
flame that jumps a pixel, stores its tiles once (#348): each frame is cut into
hardware sprites from the row that needs the fewest tiles, never with more
hardware sprites than cut from its first row, in the frame or on a line. It shows
in the build report, whose `sprites` section gives each asset's tiles. A drawing
that moves sideways is stored again, unless it moves by whole tiles: a piece that
starts left of the screen is hidden whole on the NES and the Master System, so
cutting it elsewhere would change what shows there. Mega Drive stores every frame,
except those of a character it draws in parts ([Animations by parts](#animations-by-parts)).

### The frame of a sprite

A frame has a type of its own, `SpriteFrame`. `Animation.Frame`, `Animation.Over`,
`Animation.Pose` and `Sprite.Variant` return one, and `Sprite.Draw`, `Sprite.DrawWorld`,
`Sprite.DrawTransformed`, `Sprite.Point` and `Sprite.Variant` take one. A game keeps it in a
variable, a field, an array or a parameter, chooses between two and draws it
later:

```csharp
SpriteFrame frame = Animation.Frame(HeroWalk, tick);
if (hurt > 0) { frame = 2; }
Sprite.Draw(Hero, x, y, frame, facingLeft);
```

A number names a frame of the file, counted from 0, with no cast: `frame = 2`,
`Sprite.Draw(Hero, x, y, 0)`, `frame = hurt ? 2 : Animation.Frame(HeroWalk, tick)`
or a `u8` the game counts itself. The number must fit the type as in any other
assignment: 300 where a frame takes one byte, or an `i16` that no check bounds, is
an error at that place, in a draw too.

A frame is no number, so `frame + 1`, `frame < 4` and `u8 n = frame;` are errors:
which frame comes next is the animation's to say, and what the build numbers a
frame of `Animation.Over` or `Sprite.Variant` is its own. Compare two frames with `==`, and count in
a `u8` what the game counts: `Sprite.Draw(Coin, x, y, first + step)`. Where the
number itself is wanted, a cast says so: `(u8)frame`.

The type is an `[opaque]` enum of the language (see "Structs, enums, and memory
layout" in the language reference), which costs nothing over its number. A frame
takes one byte in a program whose sprites have 256 frames at most, those that
[`Animation.Over`](#animations-by-parts) and [`Sprite.Variant`](#variants-of-a-part)
add included. The limit is 255 in a program that computes at run time the number it
gives `Animation.Pose`, which keeps one for a drawing the tag does not have.

**A larger sprite** needs no other call and no change in its art, and the build
gives a frame two bytes in the whole program:

- Every `SpriteFrame` variable, field and array element takes two bytes, and
  passing, comparing or drawing one handles both. In a game that draws one walk the
  program grows by 19 bytes on the Game Boy and 128 on the NES.
- The tables that hold the larger sprite's frame numbers, those of `Sprite.Variant`
  and `Animation.Over`, have two bytes for each entry. A sprite of 256 frames or
  fewer beside it keeps tables of one.
- The Game Boy keeps eight bytes of RAM, not four, for each sprite it loads frame by
  frame.

Declare such a sprite at top level: one declared inside a function does not count
for the width, and a draw that names its frame 256 or a later one with a number is
an error that says so. A sprite has 16384 frames at most, and long before that its
tiles fill a cartridge, or the video memory of a console that keeps them all there,
which is an error that says so.

### Sprites from Aseprite files

One Aseprite file holds a character: its drawings, how long each one shows, its
box and its animations, which the game asks for by name:

```csharp
SpriteAsset Hero = Sprite.Asset("hero.aseprite");
AnimationClip HeroWalk = Animation.Clip(Hero, "walk");

Sprite.Draw(Hero, x, y, Animation.Frame(HeroWalk, tick));
tick = Animation.Advance(HeroWalk, tick);
```

- **Frames.** The visible layers, flattened as Aseprite shows them. RGB,
  grayscale and indexed files, groups, linked cels, the order of cels and the
  background layer are read; hidden and reference layers are left out.
- **Box.** The canvas is the sprite's logical box and its corner the origin. A
  slice named `box` marks a smaller one, for a character whose drawings reach
  past its body: `Sprite.Draw` places the slice's corner at `x`, `y`, and
  `Sprite.Width` is the slice's width.
- **Animations.** Each tag is one, named as in the file, letter case included.
  Its direction counts, forward, reverse or ping-pong, and so does its repeat
  count: none goes on without end, one plays it once and holds its last
  drawing, and two in a ping-pong tag, which Aseprite counts one for each
  direction, go there and back once and hold the first.
- **Durations.** Milliseconds become ticks of 60 Hz: each drawing starts at the
  tick nearest to its time in the animation, so rounding does not add up and an
  animation of 400 ms lasts 24 ticks whichever drawings share them. A clip
  lasts 255 ticks at most, about 4.2 seconds, and a drawing one tick at least.
- **Points.** A top-level group named `points` marks places of the drawing, such
  as a hand, and is never drawn ([Points of the art](#points-of-the-art)).
- **Parts.** Each top-level layer or group is a part of the character, which an
  animation may move on its own ([Animations by parts](#animations-by-parts)).
- **Variants.** The groups directly inside a part are its variants when one of
  them is visible and the others hidden, and the game may change which one shows
  ([Variants of a part](#variants-of-a-part)).
- **A file for one console.** `hero.nes.aseprite` beside `hero.aseprite`
  replaces it on the NES, as with any image. It may have other colors, sizes
  and numbers of drawings. The game stays the same, so every build checks that
  the character's files have the same tags, that each tag repeats alike and
  that it lasts the same milliseconds in all of them. A tag the game takes
  poses of also needs the same number of drawings in all of them.

What the build cannot show is an error in the file that says what to change in
Aseprite: a visible layer with a blend mode other than Normal or an opacity
below 255, a cel with an opacity below 255, a visible tilemap layer, two tags of
one name, a tag with any other repeat count, or a `box` slice that changes
between frames or leaves the canvas. A pixel that is itself translucent shows
from half opaque on, as in a PNG. A tag the file does not have is an error at
the declaration, which lists the ones it has. The `named-animations` sample
plays one character on the five targets, with a file of its own for Mega Drive.

`retrosharp-art`, a tool of its own, checks such a file, lists what it holds and
draws it without building a game.

### Points of the art

A game places things on a character: a sword in its hand, a hat on its head, the
flash of a shot. The art says where, frame by frame, and the game asks for it by
name:

```csharp
SpritePoint hand = Sprite.Point(Hero, "hand", frame, facingLeft);
Sprite.Draw(Sword, x + hand.x, y + hand.y, 0, facingLeft);
```

Give it the frame and the flips of the draw, whichever animation they come from.
When the pixel moves in the art, the sword moves and the game stays the same.

In Aseprite, a top-level group named `points` holds a layer for each point, and
that layer has **one visible pixel in each frame**: the point. The build never
draws the group, whether it is visible or not. A point inside another group is
named by its path there, such as `feet/left`. A place may lie outside the box.

**What is held has a place of its own to be held by.** A flip turns a drawing
around its box, so there are two ways to keep it in the hand on both sides:

- Its `box` slice is the single pixel it is held by, as in the call above. A
  sprite wider than its box appears and disappears by its box in
  `Sprite.DrawWorld`: near a side of the screen, use `Sprite.Draw`.
- It has a point too, and the game subtracts it. This also places a part of a
  character over another, such as a head that nods by its own animation:

```csharp
SpritePoint at = Sprite.Point(Body, "neck", bodyFrame, facingLeft);
SpritePoint neck = Sprite.Point(Head, "neck", headFrame, facingLeft);
Sprite.Draw(Head, x + at.x - neck.x, y + at.y - neck.y, headFrame, facingLeft);
```

Which of two overlapping sprites is in front depends on the console
([Sprites on a full line](Portable2DActors.md#sprites-on-a-full-line)).

**The build checks the points the game reads.** A name the file does not have is
an error at the call, which lists the ones it has. A point the game reads needs
its pixel in every frame of every file of the character, since the frame may be
any when the game runs: a frame without it, or with two pixels, is an error that
names the file and the frame. A constant frame past the last is an error too; one
computed at run time gives a place that means nothing, for a frame whose draw
shows nothing. Points the game does not read are not checked and take nothing.

**Cost.** A coordinate that changes between frames is a table with a byte for
each frame, or two when it reaches above or left of the box, and one that never
changes is a constant. Reading a point is a lookup for each table and, with a flip
chosen at run time, a subtraction. The sprite is one declared at top level. One
chosen at run time may be any that has a point of that name: the call compares
it with each, and gives 0, 0 for a sprite that has none.

`retrosharp-art`, a tool of its own, lists the points of a file with their place
in each frame, marks them over the drawing and reports the frames that lack one.
The `held-item` sample carries a lamp through a walk on the five targets.

### Animations by parts

A character blinks while it walks, or strikes with one arm while its legs go on.
Each part has its own animation and its own time, and the game asks for the
frame of the two together:

```csharp
AnimationClip HeroWalk = Animation.Clip(Hero, "walk");
AnimationClip HeroBlink = Animation.Clip(Hero, "blink");

Sprite.Draw(Hero, x, y, Animation.Over(HeroBlink, blinkTick, HeroWalk, tick), facingLeft);
```

The first animation moves the parts it draws and the second keeps the rest. Each
follows its own tick, length and repeat, and the character is still one sprite:
one draw, one flip, one effect.

In Aseprite:

- **A part is a top-level layer or group**, such as `body`, `head` and `shield`,
  named alike in every frame.
- **A tag moves the parts it draws.** In the frames of `blink`, draw the head and
  leave the other layers empty. A part drawn in some frames of a tag and not in
  others is hidden in the others. The files of one character must draw the same
  parts in a tag that plays over another.
- **A point with the name of the part places it.** The layer `points/head` marks
  the same spot of the head in every frame, such as the neck
  ([Points of the art](#points-of-the-art)). When the walk lowers the head a
  pixel, the blink goes down with it. A part without a point stays where its tag
  draws it, which is enough for one that the other animation does not move.
- **The order of the parts is the one of the animation below**, frame by frame:
  a shield that passes behind the body stays behind. A part that it does not
  draw comes in where the frame on top has it.

Mind the direction: a blink drawn from the front goes over the walk from the
front, and the one from the side over the walk from the side. A tag that draws
every part leaves nothing of the animation below, and the build warns about it.

`Sprite.Point` takes the frame of `Animation.Over` as any other. It gives the
points of the animation below, and those of a part that the one on top moves,
such as `points/arm/hand`, go with that part.

**Cost.** The build draws every combination of the two animations: a blink of 2
drawings over a walk of 4 makes 8 frames more, which take tiles as any frame does
where they differ. Prefer a few short animations over others: past 256 frames,
combinations included, [a frame takes two bytes](#the-frame-of-a-sprite). At run
time a call costs the two animations, a lookup and an addition. Name both clips in
the call: one chosen while the game runs may be any animation of the sprite, so
the build draws them all. It must name a tag of the same sprite as the other: with
one of another sprite, the call gives frame 0. A game that does not call
`Animation.Over` pays nothing for its parts.

**Mega Drive draws the parts apart.** Its sprites are large and it shares no
tiles between frames, so storing every combination whole would repeat the
character once per combination. There a character that `Animation.Over` or
[`Sprite.Variant`](#variants-of-a-part) names keeps each distinct drawing of a
part once, also when the drawing only moves between frames, and each frame, the
file's own and the combinations, is a list of the drawings it shows and where. The calls and the frame number are the
same, and the picture too. The build chooses per character and says it in the
build report ([What a character costs](#what-a-character-costs)).
A character goes whole when one draw of it in parts would pass the 64 sprites
of the table, 16 on a line or 256 sprite pixels on a line, when the draws of
the program in parts pass the table or 16 sprites on a line that the build can
add up, when a translucent pixel of a part lies
over another part, or when the program shows sprite tiles as background cells.
One that fits in neither form is an error that names what each form takes. The
other consoles store these characters whole.

What cannot be combined is an error at the call that says what to change: a part
with another between its layers, a part that the canvas would cut where the other
animation has it, or a point without its pixel in some frame. `retrosharp-art
info --only tags` lists the parts of each tag, and `check` hints at these errors
and at a part that needs a point.

The `character-parts` sample walks in four directions and blinks at its own pace
on the five targets, with a file of its own for Mega Drive, ending in `.md.aseprite`,
whose walks have twice the drawings.

### Variants of a part

A character picks up a longer sword, or puts on a helmet. Its file holds them
all, and the game says which one shows in the frame it is about to draw:

```csharp
SpriteFrame frame = Animation.Frame(HeroWalk, tick);
if (hasLongSword) { frame = Sprite.Variant(Hero, "sword/long", frame); }
Sprite.Draw(Hero, x, y, frame, facingLeft);
```

The game keeps what the character wears, in a variable of its own, and asks for
it in every frame. The call changes that part and nothing else: the step of the
walk, the blink over it and the variants of the other parts stay, so one call
for each part dresses the character. Of two calls for one part, the last wins,
and naming the variant the file shows goes back to it.

In Aseprite:

- **A variant is a group directly inside the top-level group of its part**, such
  as `short`, `long` and `none` inside `sword`. Its name is its path,
  `sword/long`. What is inside the group is free.
- **The visible one is what the character starts with.** Hide the others. The
  build draws them when the game asks for them. A part whose only group is
  visible has no variants.
- **An empty group is a variant too**, such as `sword/none` for a hand with
  nothing in it. A variant with no drawing in some frame shows nothing there.
- **Layers that are not variants always show**: those of the other parts, and
  those directly inside the group of the part.
- **A point may differ with the variant.** The layer `points/sword/long/tip` is
  the point `sword/tip` while the character has the long sword, and
  `points/sword/tip` is that of every variant without one of its own. The game
  reads `"sword/tip"` from the frame, whatever the character wears.
- **Every file of a character has the same variants** and starts with the same
  ones. The drawings may differ.

What is wrong is an error at the call: a name the file does not have, with the
ones it has, a variant that is missing in the file of another console, a part
that shows none or several of its groups, or a point the game reads that some
variant it uses does not mark. A sprite chosen at run time may be any that has a
variant of that name, and one that has none keeps its frame. A name chosen at
run time is an error: choose between two calls.

**Cost.** Each variant the game names adds a frame for each frame, combinations
of `Animation.Over` included, in which the character looks different or a point
of the part moves, and with variants in two parts, one for each pair of them. Past
256 frames [a frame takes two bytes](#the-frame-of-a-sprite). Tiles are stored
where they differ, as in any frame, and Mega Drive draws the parts apart
([Animations by parts](#animations-by-parts)).
At run time a call is a lookup in a table of a byte for each frame, two in a sprite
of more than 256, and a sprite chosen at run time is compared with each that has
the variant. The next draw shows the new variant whole, never parts of two. A
variant that no call names takes nothing.

The build report's `spriteVariants` section lists, for each sprite, the variants
the game puts on it with the `frames` that show each and the `tiles` that only
those frames use.

`retrosharp-art info --only variants` lists the variants of a file, and `check`
reports what would go wrong with each. In the `character-parts` sample a button
changes the shield in the middle of a step, on the five targets.

### What a character costs

The build report's `spriteForms` section lists each character that
`Animation.Over` or `Sprite.Variant` names and the game draws, on every console: its
form, `whole` or `in parts`, in `chosen`, and why in `decidedBy`. With the form come the tiles
stored, the most hardware sprites a frame takes and puts on a line, and the sprite
pixels on a line. On Mega Drive, the only console with both forms, `romBytes` adds
the bytes of ROM with the tables, and `other` tells the same of the form not chosen.

| Console | Form | Why |
| --- | --- | --- |
| Game Boy | Whole | The sprite further left shows in front, so a head over a body would not stay over it facing both ways |
| NES, Master System, Game Gear | Whole | A line shows 8 sprites, and parts side by side may take more of them than the frame put together |
| Mega Drive | In parts when it fits | It shares no tiles between frames, so each combination whole is stored again |

What makes a character expensive where it is drawn whole:

- **Tiles**, where drawings differ. Combinations share the tiles that are equal, so
  a blink or a shield adds only the cells it touches. A character that no longer
  fits in video memory is loaded frame by frame where the console can ([Sprite
  residency and scene draw guards](#sprite-residency-and-scene-draw-guards)); on
  Game Boy, Master System and Game Gear its frames then share no tiles, and the
  cartridge grows.
- **Lists of pieces**, where combinations differ, even if they add no tile. Each
  distinct frame has its list, with 5 bytes and 4 more for each sprite on Game Boy,
  5 and 3 on Master System and Game Gear, and 4 for each sprite on NES, and every
  frame 2 bytes to find it, 4 on NES. All but NES keep them again for each flip the
  game draws. They go in the bank that is always visible, which on Game Boy and NES
  has 16 KiB once the cartridge has several.
- **Parts that multiply.** Two swords and two shields make four of every frame. Name
  in the game only the variants it uses.

`character-parts`, with 60 frames, takes 164 tiles and 2,888 bytes of lists on Game
Boy, 61 and 1,856 on NES, and 113 and 3,184 on Master System and Game Gear. On Mega
Drive, whose own file makes 116 frames, it takes 129 tiles and 8,672 bytes in parts,
against 1,392 and 44,544 whole.

### Drawings picked by a number

A tag can hold drawings that a number picks instead of the time, such as a
battery's level or the direction a turret points:

```csharp
SpriteAsset Battery = Sprite.Asset("battery.aseprite");
AnimationClip BatteryLevel = Animation.Clip(Battery, "level");

Sprite.Draw(Battery, 12, 18, Animation.Pose(BatteryLevel, health));
```

`Animation.Pose` counts the tag's drawings from 0, in the order the tag plays
them: a reverse tag starts at its last frame, and the way back of a ping-pong
one is not counted. Their durations do not matter, but the limits of a clip
still hold.

The number means the same on every console, so every file of the character must
have as many drawings in that tag. When they differ, the build of any target
reports it at the call with each file's count. A tag the game only animates may
differ.

A number computed at run time is compared with the positions one by one, as
`Animation.Frame` does with its ticks, and Mega Drive reads a table for each clip
as `Animation.Frame` does.

### Hardware pieces

Mega Drive draws screen sprites in rectangles up to
32×32. Its 256×224 viewport clips all four edges. The first wait can span
several blanks while loading patterns. The sprite table appears with the
palette once the whole upload has finished.

## Sprite residency and scene draw guards

In a multi-scene program, the compiler classifies every drawn `SpriteAsset` as
either `resident` (always loaded) or `scene` (scoped to a strict subset of
declared scenes) from two SDK-owned facts alone:

1. **Tiled spawn pools (`pool.SpawnLayer` / `pool.SpawnWindow`)**: every actor
   type that Tiled spawns into a pool is scoped to the scenes whose layers
   spawn that type. A union case that no Tiled layer spawns, or any pool never
   filled by `SpawnLayer` or `SpawnWindow`, stays `resident`.
2. **`Scene.IsActive(S)` dominance**: draws dominated by `Scene.IsActive(S)`
   (through `if`/`else`, `!`, `&&`, `||`, early `return`, or pure boolean
   helpers) are scoped to the scenes in which the draw can run.

Everything else — draws outside scene-scoped actors, HUD art, code-spawned
pools, assets used in every declared scene, and draws guarded only by user
variables such as `if (room == 1)` — stays `resident`. At `Scene.Activate`,
each target loads the active scene's `scene`-resident sprite tile set and
per-scene sprite palette alongside the scene's background tiles and palettes
(Game Boy display-off VRAM copy to `$8000` and per-scene `OBP0`/`OBP1`, NES
MMC3 `R1` 2 KiB bank switch and 32-byte PPU palette upload, Master System and
Game Gear display-off VRAM copy to `$2000` from per-scene ROM blobs and CRAM
16–31), so scene-scoped assets overlap in the sprite pattern window and sprite
palette instead of counting against a single whole-program budget. An asset
whose draws are scoped to a subset of scenes draws only while one of those
scenes is active: when a draw is not already statically dominated by
`Scene.IsActive`, the backend checks the active scene at run time and skips the
draw otherwise, so an actor left active across a scene switch draws nothing
instead of corrupting sprites with another scene's tiles. Resident draws and
`Scene.IsActive`-dominated draws pay no guard overhead.

`--build-report-out` includes a `sprites` section on every target but Mega
Drive, which keeps every drawn sprite in video memory, with `windowTiles`, `residentTiles`, `pagedBufferTiles` (the largest paged slot on
banked-CHR targets such as NES; the sum of both double-buffer slots across all
paged instances on VBlank-paged targets such as Game Boy, Master System, and
Game Gear), `totalTiles`, per-asset
`assets` (`name`, `residency` — `"resident"`, `"scene"`, or `"paged"` —
`tiles`, `scenes` for scene-scoped assets, and
`keptResidentBy` draw sites for resident assets), and per-scene `scenes`
(`scene`, `residentTiles`, `sceneTiles`, `pagedBufferTiles`, `roomLeft`,
`paletteEntries`, `paletteCapacity`, and `sceneAssets`). When a large
actor asset is automatically promoted to VBlank double-buffered paging
(single-owner and bounded multi-instance assets on Game Boy, Master System
and Game Gear, with at most six paged instances in total on Game Boy), each instance is hidden on its very
first draw until its initial frame finishes loading; after that it keeps
showing its previous coherent frame while a new frame streams across VBlanks
(with zero tearing) and swaps immediately with zero VRAM writes when
ping-ponging back to the frame still in the other buffer, while static resident
and scene sprites incur zero VBlank tile uploads. When sprite tiles
overflow a target's pattern window, the diagnostic names the largest resident
assets, the draw site keeping each resident, and (in multi-scene programs)
hints `if (Scene.IsActive(...))` or `pool.SpawnLayer(...)`.

Sprite draws are immediate-mode per publication: each sprite publication shows
the latest pose of every draw call executed since the previous publication. A
`Sprite.Draw` call that has not run since then, such as a blink frame, a branch
not taken, or a despawned actor, is hidden; it never republishes a pose that
was already published. Draw every sprite that should stay visible on every
tick. A target may skip publication at a frame boundary whose VBlank is already
spent; its draws then join the next publication. The arms of an if/else share
their hardware sprites, since a frame runs one of them; a loop that goes round
before its frame wait can run both arms in one frame. On NES and Mega Drive
the later draw replaces the earlier one when both use the same unbanded slot.
A counted group in its own bands stays separate. On Game Boy, Master System
and Game Gear the later draw replaces the earlier one only where the arm
written first draws as many pieces or more, both arms showing otherwise.

Each draw in the source keeps hardware sprites of its own, as many as the
widest frame it may show takes, only the named frame's when the frame is a
constant, and every call of a helper that draws, `inline` or not, gets its own
copy of the helper's draws on every target, so a helper called once per enemy
shows every enemy. The build stops, with the same message on every target, on
a constant frame past the sprite's last and on draws that keep more hardware
sprites than the target has (40 on the Game Boy, 64 on the NES, Master
System, Game Gear and Mega Drive).

A draw inside a `for` loop that runs a constant number of times, such as
`for (u8 i in 0..3)`, keeps one band of hardware sprites per pass, so every
pass shows. The loop must step by one and its body must not write
the loop variable. Since each pass runs one arm of an `if`/`else` inside the loop, mutually
exclusive arms share bands sized to the largest arm regardless of arm order,
and smaller arms hide their spare pieces. When two passes of
a loop draw into the same frame without separate bands, changing arms
replaces a whole sprite even if the new one is smaller. This includes a
draw after a wait in one pass and a draw before the wait in the next. Mutually exclusive `if`/`else` arms
outside a loop never run in the same frame, so their draws share hardware
sprites across different pass counts, band sizes and unbanded draws on every
target. Each pass writes its pieces straight
into its band, so a draw in a loop is limited only by the target's sprites.
A loop that waits for a frame on every pass draws each pass in a frame of its
own, so its draws keep the single reservation of their sites, and a counted
loop inside it bands its own draws:
`for (u8 t in 0..60) { for (u8 i in 0..3) { ... } Video.WaitVBlank(); }`
shows every `i` on every frame. A wait on only some paths of a pass, such as
one a helper skips with an early `return`, does not count. A loop of one pass
adds no level, and a draw in a loop that never runs is never drawn. Any other
`for` loop must give its draws a band per pass, or only their last pass would
show, so the build stops on a draw inside two loops that run in the same frame
(the nesting can come through a called function: a loop inside an actor's
`Draw` that `pool.Draw` calls, or `pool.Draw` called from a loop), and on a
draw in a loop that cannot band it, such as one with a run-time bound or a
step other than one. Write the inner loop's draws as separate draws, draw them as one larger
sprite asset, wait for a frame on each pass of the outer loop, or draw from one
loop over every pass, such as `for (u8 p in 0..rows * columns)` with the row
and column computed from `p`, with a constant bound and an `if` inside to skip
passes. A loop with a run-time bound that draws and then always breaks, so
that it draws once, is rejected too; a constant bound with an `if` inside fixes
it. The message names the sprite, not the line of the draw.
The bands follow each other in pass order in the sprite table, so on a line
holding more sprites than the target draws the last passes drop;
`ActorSlots.Draw` rotates which slot takes the first band to share that
loss (see [Sprites on a full line](Portable2DActors.md#sprites-on-a-full-line)), while other loops keep their order. When
a pass draws through a method of an array element whose index is not the loop
variable, as `things[k].Draw()`, what the band shows belongs to that element:
the position follows the pass, and a target with multi-instance VBlank paged
sprite slots (Game Boy, Master System and Game Gear) keeps each paged actor's
double buffer with the element, so it follows it as `ActorSlots.Draw` rotates
bands. Each pass claims a paged slot at run time: the element's own when in
range and unclaimed in that frame, or else the first unclaimed slot, so passes
that name the same element, or an index past the loop's passes, never share a
double buffer.

## Sprite effects

`Sprite.Draw`, `Sprite.DrawWorld` and `Sprite.DrawTransformed` take a last
parameter `Effect effect = Effect.None`, usually written by name (`effect:`), which may be computed
at run time:

```csharp
Sprite.Draw(Pilot, sx, sy, frame, effect: star > 0 ? Effect.Glow : hurt > 0 ? Effect.Blink : Effect.None);
```

| Effect | The sprite |
| --- | --- |
| `None` | drawn as usual |
| `Blink` | not drawn on the off frames: 4 frames shown, 4 hidden, on every target |
| `Flash` | shown white on every frame; a `Flash` drawn in a frame makes every glowing sprite white too |
| `Glow` | shown on every frame in its colors lightened by 0, 1, 2 and 1 shades, 4 frames each |
| `Flash`, `Glow` without their colors | drawn as `Blink` when the target has no colors left for them: on the Game Boy and the NES when the program's draws use every sprite palette (both on the Game Boy, all four on the NES), on the Master System and the Game Gear when the sprite palette has too few entries left for the colors of the sprites drawn with them, or the sprite pattern table no room for a copy of their tiles; the build warns at each draw that can ask for one, a draw whose effect has a value that is `Flash` or `Glow` (a constant, or a branch of a `?:` or an arm of a `switch` expression whose branches are all constants), or one not known before the game runs (a stored or computed value, which can hold any member), and says why and what to write instead (`Screen.Play(Effect.Flash, frames)` for the whole screen). `hurt > 0 ? Effect.Blink : Effect.None` asks for neither. A library's draws are judged like the game's |
| `FadeOut`, `FadeIn` | screen effects: written as a constant (`Effect.FadeOut`, or a constant number) they fail the build at the effect, naming `Screen.Play(Effect.FadeOut, frames)`; computed at run time they draw as `None` |

On Mega Drive, `None` and `Blink` use the resident sprite art. The compiler
copies the patterns for `Flash` and `Glow` with their own colors in one
palette. If the colors do not fit in the entries free across all rooms
or the pattern copies do not fit in video memory,
the draw uses `Blink` and the compiler warns.

`Flash` and `Glow` need a color change on one sprite. The Game Boy and the NES give it the
sprite palette no draw uses: a draw that asks for one of them draws in that
palette, whose colors the frame boundary changes, so the other sprites keep
theirs. `Glow` starts from the colors of the lowest base palette the draws
that can glow are placed in, and a glowing sprite of another palette glows in
those colors too. On the NES a sprite whose art needs two palettes shows its
base layer in one and the rest in the next: `Flash` makes every piece white,
while `Glow` lightens the base layer and the other layer keeps its palette and
colors. The free palette is one that no sprite shows in while it keeps its
colors: a program whose sprites use every palette that way leaves none for them
(on the NES, a sprite whose colors need two palettes takes its slot and the
next, a glowing one the next), and its build warns that they blink: leave one
`paletteSlot` unused to show them. The Master System and the Game Gear share one
16-color sprite palette for every sprite, so a draw that asks for one of them
shows a copy of its sprite's tiles in entries of that palette no other sprite
shows, which start with the sprite's colors and which the frame boundary
changes; every other draw, of the same sprite too, keeps its tiles and colors.
A program whose sprites leave too few entries for those colors, or too few
sprite tiles for the copies, gets the warning, which says which. Under
`Screen.Play` the effect's colors fade with the screen, and a screen `Flash`
makes them white.
An effect never changes the colors of other sprites or of the game's art.

Portable2D keeps a one-byte clock for sprite effects. `Video.WaitVBlank()`
increments it once after each completed wait, wrapping after 255, in both
`Game.Run` and a game's own loop. Waiting for hardware alone with
`vblank_wait` does not advance it. The clock also stands still when the
Game Boy camera settles with the LCD held off. A program whose draws use
no effects needs no clock byte or increment.
Sprite tinting starts from the original palette in ROM, including when a
custom loop omits `Video.Init`. On Mega Drive, sprite copies use spare entries
in one palette shared across rooms. The frame wait selects their tint after
applying the screen level.

The fade spreads its levels evenly over the requested duration. Game Boy
and Master System have three steps to black, NES four luminance rows,
Mega Drive seven steps per component and Game Gear fifteen.

Static setup supplies the boot and scene palettes in ROM. Where supported,
`Palette.Set` is a setup declaration and its overrides are already in these
colors. Runtime changes through the low-level `vblank_palette_write` affect
the displayed palette only. The next screen repaint or scene load restores
the planned colors at the current effect level.

When a scene is requested, the old picture keeps its colors until the
transfer starts. The SDK pauses the effect clock during loading and stages
the new palette at the current level before the first transfer. The target
publishes it before showing the new picture. A completed fade out therefore
stays black through the change, including the first frame of the new scene.

## Screen effects

`Screen.Play(effect, frames)` plays an effect over the whole screen for
`frames` frames (1 to 255; 0 counts as 1), from the next frame, while Start,
Update and their helpers keep running. `effect` is an `Effect`:

| Effect | On the screen |
| --- | --- |
| `FadeOut` | darkens from the game's colors to black over the frames, then stays black, scene changes included, until the next effect |
| `FadeIn` | starts black and returns to the game's colors over the frames |
| `Flash` | shows white for the frames, then the game's colors |
| `None` | ends the effect playing and shows the game's colors |

A new `Screen.Play` replaces the effect playing. `Screen.IsPlaying()` is true
until the effect's last frame, and false after `Effect.None`. The effect
changes only the colors the screen shows, never those of the game's art, so
after `FadeIn` and `Flash` the game shows its own colors again. A scene
activated while the screen is faded out stays black until a `FadeIn`:

```csharp
void Update()
{
    if (Screen.IsPlaying()) { return; }
    if (leaving) { Screen.Play(Effect.FadeOut, 16); leaving = false; entering = true; return; }
    if (entering) { Scene.Activate(NextRoom); Screen.Play(Effect.FadeIn, 16); entering = false; }
}
```

`Screen.Play` works in Update, inside an if or a loop, and in a helper, in a
game run by `Game.Run`, whose loop steps the effect once a frame (frames spent loading a scene do
not count, so an effect started with `Scene.Activate` plays whole on the new
scene); a program
with its own frame loop fails the build naming `Screen.Play`. `Effect.Blink`
and `Effect.Glow` are sprite effects: written in `Screen.Play` they fail the
build (the message points to drawing one sprite with that effect), and an
effect computed at run time that is one of them acts as `Effect.None`.
