# runner-lift benchmark

This platformer freezes the 2026-10-08 lift and throw workload. Its shared
sprites and effects are included under `assets/shared/`.
It builds with the repository's `RetroSharp.Portable2D` and
`sdk/RetroSharp.Kinematics`. See [the benchmark rules](../README.md).

`script.json` plays the game's enemy interaction, then its scrolling:

- steps 105 to 116: Pilot jumps onto the first crawler as it walks up to him and
  rides it;
- step 150: B lifts it;
- steps 205 to 244: Pilot walks right carrying it, and jumps;
- step 255: B throws it;
- steps 265 to 424: Pilot runs right with B held, jumping every 30 steps, while
  the camera streams the scene and its animated tiles;
- steps 425 to 514: he walks back left.

The first 115 steps are warm-up; the next 400 are measured.

#2370 moved the script 45 steps earlier. The camera used to walk down from the
scene's top before the game drew its first step; now it starts on Pilot, so the
first step the game draws went from step 50 to step 1 on the Game Boy, from 52
to 17 on the Master System and from 28 to 11 on the Game Gear (on the NES it
stays at step 3). The first crawler reaches Pilot sooner, and the old jump at
step 150 came down behind it. The
copy plays the same interaction as before, at a cost within the tolerance
(`frame_budget.py --benchmarks runner-lift`, the old script with the previous
compiler against the new one): mean work +0.5% on the Game Boy, +3.2% on the
NES, +0.5% on the Master System and the Game Gear; heaviest step +2.0%, +3.7%,
-2.9% and -8.3%. The fast run is the
heaviest part: on the Game Boy its heaviest step leaves about 3.7 scanlines
before its frame ends.

## Baselines

The NES baseline was lowered by #1544, which prepares each camera column in one
call, to keep that saving. The previous level, a mean of 14,770.1 and a heaviest
step of 24,961 CPU cycles, was already sufficient for the game: a later change
that needs to give some of the saving back may raise the NES baseline up to that
level, as an explicit decision it states.

The heaviest steps of the Master System and the Game Gear were raised by #1571,
from 36,461 to 39,653 and from 35,640 to 40,106 T-states. The two-phase camera
writes a camera column in the frame wait after the step that brought it into
view, a step later than before, so in this script a column now lands on the same
step as an animated tile's upload (about 3,000 T-states), which it used to
precede by one step. The work of each part barely grew (the mean by under 1%),
and the heaviest step still leaves 88 lines of its frame on the Master
System and 86 on the Game Gear, against the 8 they need.

The NES baseline was lowered again by #1684, which hides the sprites the game
did not draw by their Y alone after each publication instead of clearing the
whole shadow, to keep that saving. The previous level, a mean of 13,662.4 and a
heaviest step of 23,269 CPU cycles, was already sufficient for the game: a later
change that needs to give some of the saving back may raise the NES baseline up
to that level, as an explicit decision it states.

#1718 lowered the NES baseline again, and the heaviest steps of the Master System
and the Game Gear, by removing the 48 px skip of `ActorSlots.Draw`, which cost
more than the draws it saved. The previous levels were already sufficient for
the game: on the NES a mean of 12,931.3 and a heaviest step of 22,757 CPU
cycles, and heaviest steps of 39,653 (Master System) and 40,106 T-states (Game
Gear); a later change may raise these baselines up to those levels, as an
explicit decision it states. The Game Boy's heaviest step fell from 68,812 to
68,188 T-cycles, which raises its margin from 3.1 to 4.5 lines but stays above
its baseline, which therefore stays as it was.

#1640 set every baseline to the cost measured at the end of roadmap #1641,
which unified the SDK's semantics and accepted a loss of performance while it
did. Against the start of the roadmap, the Master System's mean grew from
25,092.4 to 26,227.2 and its heaviest step from 39,653 to 40,604 T-states, and
the Game Gear's from 22,470.5 to 23,163.3 and from 40,106 to 41,197 T-states.
The Game Boy's fell, from 38,395.9 to 38,255.4 and from 68,932 to 68,528
T-cycles, but stays above its baseline of 37,847 and 67,964, which rises to it.
No step overruns its frame, the heaviest leaves 3.7 lines on the Game Boy,
against the 2 it needs, and 83.9 on the Master System and 81.3 on the Game
Gear, against 8, and nothing a player notices asked to win the loss back. The
NES fell from a mean of 13,473.5 and a heaviest step of 23,296 to 12,896.1 and
22,609 CPU cycles; its previous baseline, a mean of 12,906.7 and a heaviest step
of 22,687, was already sufficient for the game.

#2232 raised the Master System baseline, from a mean of 24,778.1 and a heaviest step of 38,846 to 25,267.7 and
40,932 T-states: the camera stages each incoming row in RAM outside the vertical blank, patching the coins taken and
the cells changed into it, which every program that streams rows pays. The heaviest step leaves 82.5 lines, against
the 8 it needs, and no step overruns.

The Game Boy baseline was lowered by #1477, which emits the flow jumps that reach
their target as JR instead of JP, to keep that saving. The previous level, a
mean of 38,255.4 and a heaviest step of 68,528 T-cycles, was already sufficient for
the game: a later change that needs to give some of the saving back may raise
the Game Boy baseline up to that level, as an explicit decision it states.

#1478 lowered the Game Boy baseline again by keeping the hottest runtime
bytes (the word scratch, the camera, input and streaming state, the bank shadow
and the sprite draw state) in high RAM, where a read or a write costs 12
T-cycles instead of 16. The previous level (that of #1477 above) was already
sufficient for the game: a mean of 36,974 and a heaviest step of 67,272 T-cycles
(now 35,269.2 and 64,052). A change that loses the saving back may raise the
baseline up to that level, as an explicit decision it states.

#1476 lowered the Game Boy, Master System and Game Gear baselines by evaluating
a word sum or difference of constants, fixed storage and indexed elements in DE,
where it went through the word scratch in memory. The previous levels were
already sufficient for the game: on the Game Boy a mean of 35,269.2 and a heaviest
step of 64,052 T-cycles, on the Master System 26,227.2 and 40,604 T-states and
on the Game Gear 23,163.3 and 41,197 (now 33,773.7 and 62,064; 24,778.1 and 38,846; 21,696.5 and 39,187). A change that loses the saving
back may raise the baselines up to those levels, as an explicit decision it states.

#4505 lowered the Game Boy baseline by placing the scoped locals, which the generated
code reads and writes most, in high RAM first, where a read or a write costs 12 T-cycles
instead of 16. The previous level was already sufficient for the game: a mean of
33,773.7 and a heaviest step of 62,064 T-cycles (now 32,532.4 and 60,444). A change
that loses the saving back may raise the baseline up to that level, as an explicit
decision it states.

Bypassing jump chains in the NES linker (#162) lowered the peak.
The previous NES limits of 12,896.1 CPU cycles on average and 22,609 at
the peak were already sufficient. The mean limit stays unchanged.

Direct word comparisons on NES (#163) reduced the peak.
The previous limits of 12,896.1 CPU cycles on average and 21,442 at the
peak were already sufficient. The stricter mean limit stays in place.

Direct word addition and subtraction on NES (#164) lowered the peak.
The previous limits of 12,896.1 CPU cycles on average and 21,390 at the
peak were already sufficient. The stricter mean limit stays in place.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 32,532.4 | 60,444 |
| GG | 21,696.5 | 39,187 |
| NES | 12,896.1 | 21,218 |
| SMS | 25,267.7 | 40,932 |
