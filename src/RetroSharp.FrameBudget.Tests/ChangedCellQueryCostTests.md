# Changed-cell query sweep

Run from the repository root with private inputs unset. The test writes JSON
only when `RETROSHARP_SWEEP_DIR` is set. Use a fresh directory on every run
so an interrupted run leaves a visible gap.

```bash
export RETROSHARP_SWEEP_DIR=$(mktemp -d)
python3 tools/test/suite.py focus --project FrameBudget --filter ChangedCellQueryCostTests
jq -s '[.[] as $g | $g.positions[] | [$g.target, $g.query, $g.location, .actualPosition]] | {count:length, distinct:(unique|length)}' "$RETROSHARP_SWEEP_DIR"/source-*.json
```

Expect 400 keys and 400 distinct keys. Each of 16 `source-*.json` files
covers one target (nes, gb, sms, gg), query (aabb, touch) and location
(beside, inside). `positions` contains 25 rows. `position` and the slot
observed in RAM, `actualPosition`, both run from 1 through 25.

Each pair plays the same Emberwick scene, 40 warm-up steps and 30 measured
steps. The 25 positions of a group share one ROM per program, which the pad
fills during the warm-up: the program writes on the steps that hold A, from
step 10 on, when the camera has settled, and above the box on those that also
hold B. The pad is idle in the measured steps. The box at (291, 259)
measures 16 by 16 pixels and the walk adds one pixel on each side. The last
write is always on row 16, column 25 beside the box or 18 inside. Of the 24
other writes in columns 1 through 24, the first `position - 1` go on rows 1
through 12 and the rest on rows 18 through 28. Both programs report their successful writes in
`made`. The emulator reads `counts` and sorted `entries` from the linked
change list. Each program names just one tile, so its tile index is zero.
The test checks the list throughout measurement and records the stable
entries once. `hits` gives the answer at each measured step.

`one` is the pair with just the relevant write. Each row has a `full` pair.
In both pairs, `asked` and `empty` report the work with and without the
query in the machine's cycle unit, including `cycles` for every measured step, `mean`
and `peak`. Subtract the empty mean from the asked mean for `q`. Subtract
the one-change Q from the full-list Q for `growth`. `growthFromNative` always
subtracts the native one-change Q for the same target, query and location.
The test checks these against `limit` and `fromNativeLimit`, respectively,
at every position. The reference is the integration tree immediately after
#226. Its NES TouchTiles control has one extra cycle across the 30 steps.
To reproduce it, run the same filter in that tree, use its `native-*.json`
files, and compare the totals before dividing by 30.

## Controls outside the 400

The other tests of `ChangedCellQueryCostTests.cs` guard the empty, distant and
same-row lists. The `controls-*.json` files cover 56 full lists, and 8 of one
change inside the box, whose `position` is null. In those and at positions
1, 13 and 25 the test gives the existing solid Chest tile the name `probe`
in a temporary tileset. Only a change inside the box produces a hit.
At position 13 inside, an extra solid open chest without a kind must
produce a hit for AabbTiles and a miss for TouchTiles. Expect 36 hits and
28 misses.

The 32 `geometry_*.json` files check all four combinations of 8- and
16-pixel cell widths and heights at opposite corners on each machine.
`setup` records the camera and writes. `answers` records twelve 8-by-8
boxes with the marked tile and again after replacing it, including
the signed 16-bit coordinate limits. Across 768 boxes each scene query
has 96 hits and 672 misses. This separate correctness run uses 90 warm-up
steps to settle the camera and fill the list, then 30 steps. The scene
queries clip to the authored world at both borders, including when
the camera shows another copy of the map. Only the camera query
(`wrapped`) follows horizontal repetition past the left and right edges.
[Portable2D](../../docs/Portable2DScenes.md#changing-tiles) disallows
`Scene.SetTile` with vertical repetition, so neither the native nor the
candidate changed-cell run can exercise vertical wrap.
