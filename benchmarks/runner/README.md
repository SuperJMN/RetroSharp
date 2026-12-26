# runner benchmark

This side-scrolling platformer freezes the 2026-10-08 runner workload.
It builds with the repository's `RetroSharp.Portable2D` and
`sdk/RetroSharp.Kinematics`. See [the benchmark rules](../README.md).

It was migrated on 2026-10-12 (#1472) from the V1 actor pool to `ActorSlots`,
following the same migration in the playable game (#1376), before V1 was removed.
Its baselines were measured again on `ActorSlots` by #1640. The eight crawlers of
`stage1.tmx` fill an `ActorSlots<Crawler, 2>` through `pool.SpawnLayer` every
fourth frame; each walks with a `PatrolMotion` every other frame, the game draws
them after Pilot in slot order and tests a stomp with one unsigned compare per
axis, taken at the edges of the V1 pool's capture box.

`script.json` waits 60 steps for the game to start, then runs right with B held
for 240 steps, jumping every 32 steps among the crawlers while the camera streams
the stage, and runs back left for 120 steps. The first 120 steps are
warm-up; the next 300 are measured.

## Baselines

The NES baseline was lowered by #1562, which prepares each camera column in one
call, its question blocks' animated cells included, to keep that saving. The
previous level, a mean of 17,212.3 and a heaviest step of 25,881 CPU cycles,
was already sufficient for the game: a later change that needs to give some of
the saving back may raise the NES baseline up to that level, as an explicit
decision it states.

The Master System's heaviest step was raised by #1571 from 24,864 to 28,803
T-states. The two-phase camera writes a camera column in the frame wait after
the step that brought it into view, a step later than before, so in this script
a column now lands on the same step as an animated tile's upload (about 3,000
T-states) and the audio, which the column (about 4,400) used to precede by one
step. The work of each part barely grew (the mean by under 1%), and the
heaviest step still leaves 135 lines of its frame, against the 8 the target
needs.

The Game Boy and NES baselines were lowered by #1684, which hides the sprites
the game did not draw after each publication instead of through draw marks (Game
Boy) or by clearing the whole shadow (NES), to keep that saving. The previous
levels, a mean of 39,137.5 and a heaviest step of 52,368 T-cycles on the Game
Boy and a mean of 14,012.9 and a heaviest step of 20,806 CPU cycles on the NES,
were already sufficient for the game: a later change that needs to give some of
the saving back may raise these baselines up to those levels, as an explicit
decision it states.

#1640 set every baseline to the cost measured at the end of roadmap #1641,
which unified the SDK's semantics and accepted a loss of performance while it
did. Against the start of the roadmap, the Master System's mean grew from
17,750.9 to 19,038 and its heaviest step from 28,803 to 30,166 T-states, and
the Game Gear's from 17,713 to 18,871.4 and from 26,726 to 27,983 T-states,
which raises the Game Gear's heaviest-step baseline from 25,509. No step
overruns its frame, the heaviest still leaves 129.7 lines on the Master System
and 139.3 on the Game Gear, against the 8 they need, and nothing a player
notices asked to win the loss back. The other baselines fell, and their
previous levels were already sufficient for the game: on the Game Boy a mean of
38,483.1 and a heaviest step of 51,380 T-cycles (now 38,261 and 50,640), on the
NES a mean of 13,091.2 and a heaviest step of 20,572 CPU cycles (now 12,997.2
and 20,322), and on the Game Gear a mean of 19,361.5 T-states.

The Game Boy baseline was lowered by #1477, which emits the flow jumps that reach
their target as JR instead of JP, to keep that saving. The previous level, a
mean of 38,261 and a heaviest step of 50,640 T-cycles, was already sufficient for
the game: a later change that needs to give some of the saving back may raise
the Game Boy baseline up to that level, as an explicit decision it states.

#1478 lowered the Game Boy baseline again by keeping the hottest runtime
bytes (the word scratch, the camera, input and streaming state, the bank shadow
and the sprite draw state) in high RAM, where a read or a write costs 12
T-cycles instead of 16. The previous level (that of #1477 above) was already
sufficient for the game: a mean of 37,045.2 and a heaviest step of 50,124 T-cycles
(now 35,375 and 48,028). A change that loses the saving back may raise the
baseline up to that level, as an explicit decision it states.

#1476 lowered the Game Boy, Master System and Game Gear baselines by evaluating
a word sum or difference of constants, fixed storage and indexed elements in DE,
where it went through the word scratch in memory. The previous levels were
already sufficient for the game: on the Game Boy a mean of 35,375 and a heaviest
step of 48,028 T-cycles, on the Master System 19,038 and 30,166 T-states and
on the Game Gear 18,871.4 and 27,983 (now 34,227.7 and 46,876; 18,039 and 28,962; 17,856.1 and 26,762). A change that loses the saving
back may raise the baselines up to those levels, as an explicit decision it states.

#4505 lowered the Game Boy baseline by placing the scoped locals, which the generated
code reads and writes most, in high RAM first, where a read or a write costs 12 T-cycles
instead of 16. The previous level was already sufficient for the game: a mean of
34,227.7 and a heaviest step of 46,876 T-cycles (now 32,128.5 and 45,868). A change
that loses the saving back may raise the baseline up to that level, as an explicit
decision it states.

Bypassing jump chains in the NES linker (#162) lowered the mean and peak.
The previous NES limits of 12,997.2 CPU cycles on average and 20,322 at
the peak were already sufficient.

Direct word comparisons on NES (#163) reduced the mean and peak.
The previous limits of 12,923.7 CPU cycles on average and 19,935 at the
peak were already sufficient.

Direct word addition and subtraction on NES (#164) lowered the mean and peak.
The previous limits of 12,896.9 CPU cycles on average and 19,923 at the
peak were already sufficient.

Before the cheaper zero tests (#260), these cycle limits were already sufficient.

| Target | Mean | Heaviest step |
| --- | ---: | ---: |
| GB | 32,128.5 | 45,868 |
| GG | 17,856.1 | 26,762 |
| NES | 12,736.2 | 19,762 |
| SMS | 18,039 | 28,962 |
