# emberwick benchmark

A frozen top-down adventure from 2026-11-26 (#3758),
with the pools the sample had, `ActorSlots<Foe, 5>` and `ActorSlots<Shot, 4>`.
It builds with the repository's `RetroSharp.Portable2D`, which is part of what
it measures. It changes only by migration; see [../README.md](../README.md).

It is the copy of a game that scrolls on both axes with tile kinds
(`Scene.TouchTiles`), triggers (`Triggers.Update`), a pool of a union of
enemies, shots that test that pool (`Contact.SlotsTouch`), tiles changed at run
time (`Scene.SetTile`) and a HUD row.

`script.json` plays the overworld. The hero waits 40 steps, walks right 122
steps and up to the chest, which gives the wand and opens the dialogue; A
closes it, Start opens the bag, Down chooses the wand and Start goes back to
the overworld, which the game activates again. Then he walks down 66 steps and
left and up 100, pressing B on two steps of every 20 to fire wand bolts. The
first 381 steps are warm-up; the 60 measured ones are that diagonal walk from
its 26th step.

The walk passes the two slimes and the bat of the overworld's north-east. On
the Game Boy, played in the debugging emulator, a slime is live and stepping
through the measured steps and a second enemy for part of them: the other
slime as they begin, the bat, which flies at the hero and hits him once, as
they end. The walk moves the view 120 pixels on each axis and an enemy comes
in and leaves by the camera window, so no two enemies stay on a 160-pixel
screen for all of it; the wider screens of the NES and the Master System hold
more of them. The chest stays open, so the scene has one changed cell.

## What it is held to

The roadmap of the adventure (#3715) and the product-polish roadmap (#4165) ask
for at least 57 steps in 60 displayed frames of this walk on every target with
wand bolts in flight (#4161). On all four targets the game does not yet keep
every step inside its frame, so `benchmarks/manifest.json` gives this copy
`minimumStepsIn60Frames` of 57 on every target instead of a margin: the fewest
steps the game may take in any 60 displayed frames of the measured walk.

| | Game Boy | NES | Master System | Game Gear |
| --- | --- | --- | --- | --- |
| Fewest steps in 60 displayed frames | 58 | 58 | 57 | 57 |
| Minimum in the manifest | 57 | 57 | 57 | 57 |
| Mean step, of one frame | 56,249 of 70,224 | 24,938 of 29,781 | 51,631 of 59,736 | 48,777 of 59,736 |

The follow's dead zone, centred on the screen since #4163 (#4174), scrolls the
view at other steps of the walk: on the wider screens of the NES and the Master
System it then holds more of the enemies, whose steps and collision boxes the
frame pays for.

With the `b` wand-bolt hold restored (#4161), the baseline guards the bolt path
again (mean / heaviest 56,248.8 / 89,908 on the Game Boy, 24,937.9 / 34,987 on
the NES, 51,631.4 / 82,411 on the Master System and 48,776.5 / 70,816 on the
Game Gear). Before #4161 restored the bolt hold, the no-bolt script held mean /
heaviest 48,177.5 / 88,188 on the Game Boy, 20,355.4 / 28,123 on the NES,
46,787 / 77,900 on the Master System and 42,657 / 67,997 on the Game Gear
(already sufficient for no-bolt play); until #3934 the earlier bolt script had
held mean / heaviest 59,899 / 99,464 on the Game Boy, 30,231 / 37,817 on the
NES, 49,567 / 80,170 on the Master System and 51,798 / 77,666 on the Game Gear.

#4505 lowered the Game Boy baseline by placing the scoped locals, which the generated
code reads and writes most, in high RAM first, where a read or a write costs 12 T-cycles
instead of 16. The previous level was already sufficient for the game: a mean of
56,248.8 and a heaviest step of 89,908 T-cycles (now 53,789.1 and 87,288). A change
that loses the saving back may raise the baseline up to that level, as an explicit
decision it states.

The baseline's costs, the resets and the unsafe video writes are held as for
every copy.

Bypassing jump chains in the NES linker (#162) lowered the peak.
The previous NES limits of 24,937.9 CPU cycles on average and 34,987 at
the peak were already sufficient. The mean limit stays unchanged.

Direct word comparisons on NES (#163) reduced the peak.
The previous limits of 24,937.9 CPU cycles on average and 34,667 at the
peak were already sufficient. The stricter mean limit stays in place.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 24,937.9 CPU cycles on average and 34,447 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 53,789.1 | 87,288 |
| GG | 48,776.5 | 70,816 |
| NES | 24,494.2 | 33,814 |
| SMS | 51,631.4 | 82,411 |
