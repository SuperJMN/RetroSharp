# frost-arena benchmark

This single-room platformer freezes the 2026-10-08 shooting and jumping
workload.
It builds with the repository's `RetroSharp.Portable2D` and
`sdk/RetroSharp.Kinematics`. See [the benchmark rules](../README.md).

`script.json` waits 60 steps for the round to start, then walks right for 100
steps, left for 120 and right again, shooting every 30 steps and jumping every
50, among the demons: shots, freezing, the hero's collisions and, on the Game
Boy, the horizontal scroll. The first 120 steps are warm-up; the next 300 are
measured.

Heavier play takes this copy to the edge of its frame: shooting every 8 to 23
steps over 300 steps overruns a few frames on the Game Boy and the Master System.
The script stays below that, so that the benchmark measures the toolchain with
headroom.

## Baselines

The Game Boy and NES baselines were lowered by #1684, which hides the sprites
the game did not draw after each publication instead of through draw marks (Game
Boy) or by clearing the whole shadow (NES), to keep that saving. The previous
levels, a mean of 44,350.7 and a heaviest step of 58,588 T-cycles on the Game
Boy and a mean of 17,394.2 and a heaviest step of 20,431 CPU cycles on the NES,
were already sufficient for the game: a later change that needs to give some of
the saving back may raise these baselines up to those levels, as an explicit
decision it states.

#1718 lowered the Game Boy and NES baselines, and the Game Gear's heaviest step,
by removing the 48 px skip of `ActorSlots.Draw`, which cost more than the draws
it saved. The previous levels were already sufficient for the game: a mean of
43,371 and a heaviest step of 57,688 T-cycles on the Game Boy, a mean of
15,322.9 and a heaviest step of 18,370 CPU cycles on the NES, and a heaviest
step of 48,291 T-states on the Game Gear; a later change may raise these
baselines up to those levels, as an explicit decision it states.

#1640 set every baseline to the cost measured at the end of roadmap #1641,
which unified the SDK's semantics and accepted a loss of performance while it
did. Against the start of the roadmap, the Game Boy's mean grew from 45,274.8 to
47,073.9 and its heaviest step from 59,584 to 61,752 T-cycles, the Master
System's from 38,003.1 to 39,816.5 and from 50,000 to 52,607 T-states, and the
Game Gear's from 37,875.7 to 38,686.5 and from 47,365 to 48,710 T-states, all
above the levels noted above. No step overruns its frame, and the heaviest
leaves 18.6 lines on the Game Boy, against the 2 it needs, and 31.3 on the
Master System and 48.4 on the Game Gear, against 8; nothing a player notices
asked to win the loss back. The NES fell from a mean of 17,387.3 and a heaviest
step of 20,437 to 15,276.6 and 18,285 CPU cycles; its previous baseline, a mean
of 15,279.7 and a heaviest step of 18,318, was already sufficient for the game.

The Game Boy baseline was lowered by #1477, which emits the flow jumps that reach
their target as JR instead of JP, to keep that saving. The previous level, a
mean of 47,073.9 and a heaviest step of 61,752 T-cycles, was already sufficient for
the game: a later change that needs to give some of the saving back may raise
the Game Boy baseline up to that level, as an explicit decision it states.

#1478 lowered the Game Boy baseline again by keeping the hottest runtime
bytes (the word scratch, the camera, input and streaming state, the bank shadow
and the sprite draw state) in high RAM, where a read or a write costs 12
T-cycles instead of 16. The previous level (that of #1477 above) was already
sufficient for the game: a mean of 46,074.4 and a heaviest step of 60,452 T-cycles
(now 43,264.4 and 56,864). A change that loses the saving back may raise the
baseline up to that level, as an explicit decision it states.

#1476 lowered the Game Boy, Master System and Game Gear baselines by evaluating
a word sum or difference of constants, fixed storage and indexed elements in DE,
where it went through the word scratch in memory. The previous levels were
already sufficient for the game: on the Game Boy a mean of 43,264.4 and a heaviest
step of 56,864 T-cycles, on the Master System 39,816.5 and 52,607 T-states and
on the Game Gear 38,686.5 and 48,710 (now 41,145.5 and 54,296; 37,678 and 49,949; 36,653.5 and 46,290). A change that loses the saving
back may raise the baselines up to those levels, as an explicit decision it states.

#2232 raised the Master System and Game Gear baselines, from a mean of 37,678 and a heaviest step of 49,949 T-states
(Game Gear 36,653.5 and 46,290) to 37,824.7 and 53,482 (36,830.9 and 49,033): the camera stages each incoming row in RAM
outside the vertical blank, which every program that streams rows pays, and a vertical blank without a camera edge keeps
its upload of 6 sprite tiles. The heaviest step leaves 27.4 lines on the Master System and 46.9 on the Game Gear, against
the 8 it needs, and no step overruns.

Bypassing jump chains in the NES linker (#162) lowered the mean and peak.
The previous NES limits of 15,276.6 CPU cycles on average and 18,285 at
the peak were already sufficient.

Direct word comparisons on NES (#163) reduced the mean and peak.
The previous limits of 14,760 CPU cycles on average and 16,493 at the
peak were already sufficient.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 14,650.2 CPU cycles on average and 16,371 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 41,145.5 | 54,296 |
| GG | 36,830.9 | 49,033 |
| NES | 14,497.2 | 16,229 |
| SMS | 37,824.7 | 53,482 |
