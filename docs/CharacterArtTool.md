# Checking character art: `retrosharp-art`

`retrosharp-art` tells an agent, or a person, what a build reads in a
character's Aseprite file: its animations, box, layers and drawings as JSON, and
pictures when they are needed. It needs neither a game nor Aseprite. For a built
game, use `retrodebug` ([Playing and debugging at runtime](RuntimeDebugging.md)).

The SDK's own reader and checks decide everything it says
([Sprites from Aseprite files](Portable2DSprites.md#sprites-from-aseprite-files)). It
changes no art.

## Running it

From a checkout:

```sh
dotnet run --project src/RetroSharp.Art -- info samples/named-animations/assets/sprites/pip.aseprite
```

To install it as a tool, pack it and install the package:

```sh
dotnet pack src/RetroSharp.Art -c Release -o /path/to/feed
dotnet tool install --global RetroSharp.Art --add-source /path/to/feed
retrosharp-art --help
```

| Command | Answer |
| --- | --- |
| `info <file>` | Everything the file holds |
| `check <file>` | What stops a build, and hints, in every file of the character |
| `compare <file> <other>` | The frames that look different, and where |
| `draw <file> --out <picture.png\|animation.gif>` | A numbered sheet, one frame alone, or an animation |

It exits with 0 when it is done, 1 when `check` finds a problem, `compare` finds
a difference or a problem in the file makes the answer wrong, and 2 when the
command cannot run, such as a file that is not there. The JSON goes to standard
output with each item of a list on its own line, and an error to standard error.

These filters choose what `info`, `compare` and `draw` work on, and combine:

| Filter | Takes |
| --- | --- |
| `--console <gb\|nes\|sms\|gg\|md>` | The file that console reads |
| `--tag <name>` | The frames of an animation, in the order it plays them |
| `--frame <n>` | One frame |
| `--layer <path>` | A layer or group with what is inside, such as `body/arm`. It may repeat. In a picture, a layer named here shows even when it is hidden |

**Frames count from 1**, as Aseprite and the build's errors do. **Positions are
relative to the box**: 0, 0 is the corner that `Sprite.Draw` places.

## Asking

```sh
retrosharp-art info hero.aseprite                                  # everything
retrosharp-art info hero.aseprite --only tags                      # how long each animation lasts
retrosharp-art info hero.aseprite --only layers                    # the tree of groups
retrosharp-art info hero.aseprite --tag walk --only frames,drawings  # which frames reuse a drawing
retrosharp-art info hero.aseprite --layer body/arm --only colors   # the colors of one part
retrosharp-art info hero.aseprite --only files                     # each console's file, and how they differ
```

`canvas`, `box` and `frameCount` always come. The box says whether it comes from
the slice named `box` or is the whole canvas. `problems` comes when the file, or
the layers chosen, break a rule that `check` lists. The sections of `--only` are:

- `files`: every file of the character, the consoles that read it, its canvas,
  box, number of frames and colors, and the frames and total time of each tag.
- `tags`: `direction` and `repeatCount` as in Aseprite (0 is no count), `plays`
  as the game does (`loop`, `pingPong`, `once`, `pingPongOnce`), the `parts` it
  draws, which are those it moves over another animation ([Animations by
  parts](Portable2DSprites.md#animations-by-parts)), and its drawings in order, the
  way back included, in `milliseconds` and in `ticks` of 60 Hz. A tag that no
  clip can play has `problems` instead of ticks.
- `layers`: the tree, with the path of each layer and whether it is `visible`,
  `hidden`, `hidden by its group` or an ignored reference layer.
- `frames`: the drawing of each layer, from back to front: its number, place,
  size, and its `flip`, `order` and `hidden` when it has them.
- `drawings`: each drawing with the layers and frames that use it. Two cels show
  the same one when their pixels are equal, as they are or flipped, wherever
  they are placed.
- `points`: the place of each point in each frame, which has none where the file
  does not give one ([Points of the
  art](Portable2DSprites.md#points-of-the-art)), and the `variant` it is of, if
  any. Their layers are no drawings.
- `variants`: the variants a game may put on the character, each with its part
  and whether it is the `initial` one ([Variants of a
  part](Portable2DSprites.md#variants-of-a-part)).
- `colors`: the colors of what the filters choose, with their pixels.

## Checking

```sh
retrosharp-art check hero.aseprite
```

`problems` are rules of the SDK that the art breaks, in any file of the
character. Each has its `rule`, `file`, `tag`, `frame`, `layer`, `values` and a
`message` that says what to do. A build stops at the first one of the art it
uses: a point that a frame or a file lacks stops only a game that reads it. The
points of a hidden variant are checked too.

`hints` never fail. They point at what deserves a look, since a sword swing also
jumps:

| Hint | Means |
| --- | --- |
| `drawing-missing`, `drawing-alone` | A layer has no drawing for one frame of a tag, or has one only there |
| `jump` | The same drawing moves 3 pixels or more from one frame to the next |
| `loop-step` | When a loop starts again, a drawing moves more than anywhere inside the loop |
| `outside-box`, `cut` | A layer reaches past the box, or past the canvas, where it is lost. The values say how far on each side. Expected of a thing whose box is the pixel it is held by |
| `layer-repeated` | Several layers have one path, so nothing here tells them apart, and `--layer` refuses it |
| `part-split`, `part-cut`, `tag-parts-differ` | A game that plays this animation over another stops there: a part has another between its layers, the canvas would cut a part, or the files of the character draw other parts in the tag. The message names the animations. They are hints because most games combine few of them |
| `part-unplaced` | An animation moves a part that has no point with its name, and another could play over it, leaving the part still |
| `variant-only-in-other`, `variant-part-repeated`, `variant-repeated`, `variant-hidden`, `variant-initial`, `variant-initial-differs` | A game that puts this variant on stops there: a file of the character lacks one of its part, two parts or two groups have one name, its part is hidden, or shows none or several of its groups, or the files start with different ones. A drawing of a hidden variant that no build can show is a hint too, with the rule it breaks |
| `variant-missing` | A variant has no drawing in some frames where another of its part has one. One that never draws, such as `sword/none`, is no hint |
| `no-box` | No slice named `box`: the whole canvas is the box |

## Comparing

```sh
retrosharp-art compare before.aseprite after.aseprite
```

An agent that reorganizes layers proves with it that the picture did not change:
`same` is true and it exits with 0. Otherwise `frames` gives each frame that
looks different, how many pixels differ and the rectangle that holds them. The
two files are lined up by their boxes, so a canvas that is cut around the same
box is no difference, and a box that moves is one. With `--tag`, it compares
that animation in both, whichever frames it holds in each.

## Seeing

```sh
retrosharp-art draw hero.aseprite --tag walk --out walk.png          # a sheet, numbered
retrosharp-art draw hero.aseprite --tag walk --out walk.gif          # at its real pace
retrosharp-art draw hero.aseprite --frame 3 --box --out frame.png    # one frame and its box
retrosharp-art draw hero.aseprite --points --out points.png          # its points over the drawing
retrosharp-art draw hero.aseprite --layer sword/long --out sword.png # a hidden variant
retrosharp-art draw hero.aseprite --tag walk --from-tick 20 --ticks 120 --out later.gif
```

| Option | Takes |
| --- | --- |
| `--scale <n>` | Pixels for each pixel of the art, 1 to 32. 4 without it |
| `--background <color>` | `#rrggbb`, `checker` (the default) or `none` |
| `--box` | Outlines the box |
| `--points` | Fills the pixel of each point, those of the hidden variants left out, in the color that `points` of the answer gives beside its name |
| `--from-tick <n>`, `--ticks <n>` | Plays the tag from a tick, for as many as asked, up to 36000 each, ten minutes. A sheet then shows a cell for each change of frame |

**An agent that places points from a script** checks them with three commands:
`check` finds the frames that lack one, `info --only points` gives the places as
numbers, and `draw --points` shows whether each is on the hand.

The answer gives the place of each frame in the sheet. An agent reads a
sheet better than a GIF.

A GIF counts time in hundredths of a second, so each frame is within one of its
real time and the animation as a whole keeps its pace. Many viewers slow down a
frame that lasts a single hundredth, which only a drawing of one tick may get.

**The colors are the file's.** A console's palette is chosen with every sprite of
a game, so one character's file cannot tell them. With `--console` the answer
says so in `consoleColors`; to see the console's own, build the game and take a
screenshot with `retrodebug`.
