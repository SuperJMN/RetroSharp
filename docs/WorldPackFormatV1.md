# `WorldPack` v1 Format

Status: current binary and staging contract.

`WorldPack` separates portable scene semantics from target-owned visual
expansion and cartridge placement. It defines deterministic random-access
chunks, independent visual/collision planes, relative offsets, and fixed
runtime staging. Banking, mapper choice, camera policy, and gameplay physics
remain target or source concerns.
## Format Goals

- deterministic output from one logical scene;
- independent visual and collision lookup;
- bounded random access without decoding preceding chunks;
- fixed-size staging independent of authored map size;
- target-owned visual expansion and physical cartridge placement.
## Layer boundary

The target-neutral logical model owns:

- dimensions in portable 8x8 cells;
- source-metatile expansion width and height;
- the 8x8-metatile chunk grid and deterministic traversal order;
- one visual-metatile reference and one collision-profile reference per source
  cell;
- collision profile bytes using `WorldTileFlags` meanings, with a game-defined
  tile kind's code in bits 3..7;
- format version, relative offsets, lengths, codecs, and malformed-data rules.

Each target owns:

- the bytes in a visual expansion record, including generated tile IDs and any
  palette/provenance metadata required by that target;
- generated pattern data and its placement;
- cartridge placement and the mechanism used to reach a relative pack offset;
- the reader/decompressor implementation and target residency bookkeeping;
- conversion of a staged logical edge into its bounded VRAM/PPU commit.

A target profile may reject a pack that exceeds its total physical capacity,
but the size of one CPU-visible ROM window is not itself a v1 pack-length
limit. When a target declares ordered continuation segments, placement and the
reader map the unchanged 32-bit pack-relative byte ranges across those segments;
they do not insert serialized padding or expose physical banks in this format.

`Scene.Load(...)` remains the public authoring boundary. No chunk, bank, mapper,
PPU address, MBC register, cartridge window, or target expansion record becomes
a portable SDK argument. The packed bytes are an internal compiler artifact,
not a new gameplay-visible file API.

## Logical shape

### Units and metatile identity

`hardwareWidth` and `hardwareHeight` count portable 8x8 cells. Every pack has a
uniform `metatileWidth` and `metatileHeight`, also in 8x8 cells, and both
hardware dimensions must divide exactly by the corresponding metatile size.
The resulting source grid is:

```text
sourceWidth  = hardwareWidth  / metatileWidth
sourceHeight = hardwareHeight / metatileHeight
```

For Tiled input, one authored source cell is one logical metatile. Its visual
identity is the complete ordered authoring tuple needed for composition (for
the current importer, the reference of each layer the map draws, from the back
to the front, after GID validation). This preserves target-owned per-subcell
composition: a target expands the same logical identity to its own record.
Visual IDs are assigned by lexicographic authoring-key order. Empty references
sort before non-empty references, tilesets use importer order, and local tile
IDs use ascending numeric order. Duplicate target expansion bytes are allowed;
v1 does not make target quantization part of portable identity.

The compatibility adapter for an already-expanded `WorldTileGrid` uses a 1x1
metatile and orders distinct one-cell target records lexicographically. It is a
target lowering path, not a portable visual-ID promise.

### Collision profiles and overrides

A collision profile is exactly
`metatileWidth * metatileHeight` bytes in subcell row-major order. Profile 0 is
the all-`Empty` profile. Remaining unique profiles are sorted lexicographically
by their flag bytes. Bits 0..2 are the `WorldTileFlags` (`Solid`, `Hazard` and
`Platform`); bits 3..7 are the code of the game-defined tile kind the subcell
carries, `0` for none (#1442), so every bit of a profile byte is defined. Kinds
add profiles only where a kind and its flags make a combination no other
subcell has; a scene without kinds keeps its v1 profiles byte for byte.

Every source-cell record carries a collision-profile ID independently from its
visual ID. There is no implicit visual-to-collision coupling in v1. Collision
resolution happens before profile interning:

1. Without an explicit collision layer, tileset/object metadata supplies the
   profile.
2. An explicit collision layer overrides that metadata for the source cell.
3. An existing `WorldMap2D` supplies its exact per-8x8-cell flags; grouping must
   reproduce those bytes without loss.

This rule preserves the current Tiled behavior (the current metadata or direct
collision value repeats over the source cell) while allowing a later importer
to describe non-uniform subcell profiles without changing the format. The
separate collision plane also lets collision lookup avoid decoding visual data.

## Deterministic chunk ordering

Chunks are fixed at 8x8 source metatiles. Edge chunks are clipped; padding
cells are neither serialized nor addressable.

```text
chunkColumns = ceil(sourceWidth  / 8)
chunkRows    = ceil(sourceHeight / 8)
chunkIndex   = chunkY * chunkColumns + chunkX
```

Horizontal scenes (`chunkRows == 1`) are stored left to right. Vertical scenes
(`chunkColumns == 1`) are stored top to bottom. Two-axis scenes are stored by
chunk row, then chunk column. Cells inside a chunk are stored by local row,
then local column. This is the only v1 ordering; camera direction does not
alter serialization.

## Binary envelope

All integers wider than one byte are unsigned little-endian. All offsets are
32-bit byte offsets relative to the first byte of the pack, never CPU or
cartridge addresses. Sections have byte alignment and no implicit padding.

### Header (48 bytes)

| Offset | Width | Field | V1 rule |
| ---: | ---: | --- | --- |
| 0 | 4 | `magic` | ASCII `RWPK` |
| 4 | 1 | `major` | `1` |
| 5 | 1 | `minor` | `0` |
| 6 | 2 | `headerBytes` | `48` |
| 8 | 2 | `hardwareWidth` | Positive 8x8-cell width |
| 10 | 2 | `hardwareHeight` | Positive 8x8-cell height |
| 12 | 1 | `metatileWidth` | Positive expansion width |
| 13 | 1 | `metatileHeight` | Positive expansion height |
| 14 | 1 | `chunkWidth` | `8` source metatiles |
| 15 | 1 | `chunkHeight` | `8` source metatiles |
| 16 | 2 | `chunkColumns` | Derived ceiling division |
| 18 | 2 | `chunkRows` | Derived ceiling division |
| 20 | 2 | `visualMetatileCount` | Positive; maximum 65,535 |
| 22 | 2 | `collisionProfileCount` | Positive; maximum 65,535 |
| 24 | 1 | `visualIdBytes` | Canonical width: 1 through 256 entries, otherwise 2 |
| 25 | 1 | `collisionIdBytes` | Canonical width: 1 through 256 entries, otherwise 2 |
| 26 | 1 | `targetCellStride` | Target-owned bytes per expanded 8x8 visual cell |
| 27 | 1 | `flags` | Must be zero in v1 |
| 28 | 4 | `collisionProfilesOffset` | Start of collision profiles |
| 32 | 4 | `targetExpansionsOffset` | Start of target visual records |
| 36 | 4 | `directoryOffset` | Start of the chunk directory |
| 40 | 4 | `chunkDataOffset` | Start of the first chunk plane |
| 44 | 4 | `packLength` | Exact total byte length |

The canonical section order is header, collision profiles, target expansions,
directory, and chunk data. Each section begins exactly where the previous one
ends. This makes output byte-for-byte deterministic and turns overlapping,
gapped, reordered, or trailing data into malformed input.

Collision profiles contain
`collisionProfileCount * metatileWidth * metatileHeight` bytes. Target visual
records contain
`visualMetatileCount * metatileWidth * metatileHeight * targetCellStride`
bytes. Subcells are row-major in both tables: subcell
`y * metatileWidth + x` is serialized before the next subcell.

The Game Boy target stride is exactly one byte per subcell: generated tile ID
`0..255`. Every byte value is a valid ID; there are no reserved GB expansion
bits or bytes in v1.

The NES target stride is exactly two bytes per subcell, in this order:

1. generated tile ID `0..255`;
2. render metadata: bits 0–1 are palette slot `0..3`, bit 2 is `1` when the
   non-empty value came from the `scene` layer and `0` for background/empty,
   and bits 3–7 are zero.

The NES provenance bit preserves the existing attribute-quadrant tie-break in
which world-layer cells beat background cells before the upper/lower-row
rules. A NES reader rejects an expansion record whose metadata reserved bits
are non-zero. These exact records are deterministic target-owned bytes; their
layout is internal to NES lowering and never appears in a portable SDK type or
argument.

### Directory entry (20 bytes)

There are exactly `chunkColumns * chunkRows` entries in canonical chunk order.

| Offset | Width | Field | Rule |
| ---: | ---: | --- | --- |
| 0 | 4 | `visualOffset` | Relative offset of this chunk's visual plane |
| 4 | 2 | `visualStoredBytes` | Encoded visual-plane length |
| 6 | 2 | `visualDecodedBytes` | `cellCount * visualIdBytes` |
| 8 | 4 | `collisionOffset` | Relative offset of this chunk's collision plane |
| 12 | 2 | `collisionStoredBytes` | Encoded collision-plane length |
| 14 | 2 | `collisionDecodedBytes` | `cellCount * collisionIdBytes` |
| 16 | 1 | `validWidth` | Source cells in this chunk, 1 through 8 |
| 17 | 1 | `validHeight` | Source cells in this chunk, 1 through 8 |
| 18 | 1 | `visualCodec` | `0` raw, `1` element RLE |
| 19 | 1 | `collisionCodec` | `0` raw, `1` element RLE |

Chunk data is contiguous in directory order: visual plane, then collision
plane, for each chunk. A raw plane is the row-major ID sequence using its
declared one- or two-byte ID width.

### Element RLE

Compression is selected independently for each chunk plane. Codec 1 operates
on complete one- or two-byte IDs, not individual bytes:

- control `0..127`: `control + 1` literal IDs follow;
- control `128..255`: `(control & 0x7f) + 3` copies of the one following ID;
- runs of three or more are encoded as runs; shorter sequences join literals;
- packets are emitted left to right, with a maximum literal length of 128 and
  maximum run length of 130.

The encoder scans left to right. It emits maximal run packets (splitting runs
longer than 130) and otherwise accumulates the maximal literal packet up to 128
IDs or the next run of at least three. A one- or two-ID tail left after a split
run is encoded as a literal. This removes encoder-choice ambiguity.

The default canonical packer uses RLE only when it is strictly shorter than
raw; ties use raw. A target may explicitly request raw visual, collision, or
both planes through `WorldPackRawPlanes`; serialization then preserves each
declared codec instead of replacing a valid raw plane with its smaller RLE
form. No v1 codec may span chunks or planes, and a whole-level sequential
stream is invalid.

## Random access

For hardware-cell coordinate `(x, y)`:

```text
metatileX = x / metatileWidth       subcellX = x % metatileWidth
metatileY = y / metatileHeight      subcellY = y % metatileHeight
chunkX    = metatileX / 8           localX   = metatileX % 8
chunkY    = metatileY / 8           localY   = metatileY % 8
entry     = chunkY * chunkColumns + chunkX
cell      = localY * validWidth + localX
subcell   = subcellY * metatileWidth + subcellX
```

Runtime readers on every target take this arithmetic from
`WorldPackRuntimeGeometry` and the entry field offsets from
`WorldPackDirectoryLayout`, the same constants the serializer writes. The
geometry also gives the clipped width and height of the last chunk column and
row (`validWidth` of every chunk but the last column is 8), the section lengths,
and each chunk's planes in directory order. Targets add only their own envelope
checks and physical layout.

A collision lookup reads one directory entry and one profile ID, then reads
the selected profile byte. Raw planes permit a direct ID read; RLE planes,
which only Game Boy reads, decode only that chunk into a fixed slot. A camera edge applies the same policy
to the intersecting visual chunks, expands IDs through the target table, and
writes the target edge slot. Neither path reads or decompresses the whole
level; visual lookup never requires the collision plane and collision lookup
never requires the visual plane.

## Fixed staging and residency

The v1 staging contract has no dynamic allocation and no compressed-input
buffer. The decoder reads the target-owned ROM source directly into a slot.

- Two visual chunk slots, each `64 * visualIdBytes` bytes. A Game Boy program
  with a packed camera and 1-byte visual IDs keeps six.
- Two collision chunk slots, each `64 * collisionIdBytes` bytes.
- Two target edge slots. A Game Boy slot is 23 tile bytes: a 21-tile row and
  one spare tile at each end for diagonal movement. An NES slot is 60 tile bytes plus 16 attribute
  bytes, the column of the tallest static band: a 60-row band covers both
  vertical name tables and reaches 16 blocks (#1615, #2289).

The two edge slots are peers, not permanently `current` and `next`. Each slot is
tagged with state (`empty`, `preparing`, `resident`, or `committing`), axis
(`column` or `row`), direction (negative or positive), and the logical
world-edge coordinate it represents. The accepted
[LW-0.4 coordinate contract](WorldCoordinateCollisionContract.md) stores that
hardware-cell coordinate as a two-byte little-endian non-negative `i16`; the
tag equality and residency rules remain fixed here.

Outside VBlank/NMI, the scheduler fills the slots required by the requested
movement before exposing a crossing:

- For one same-axis crossing, one slot holds that edge.
- For Game Boy movement that crosses twice on one axis in a frame, the slots
  hold the near and far edges. The packed scheduler consumes them in crossing
  order across consecutive VBlanks so each commit stays within the 21-write
  bound. The separate raw compatibility scheduler retains its already-merged
  two-edge behavior.
- For diagonal Game Boy or NES movement, one slot holds the column and the
  other holds the row. The axes drain on staggered VBlanks and take turns
  (`SdkCameraStepPlan.EdgesTakeTurns`, #1791): the column goes first when both
  wait, and the axis that waited takes the next VBlank; the other resident
  edge is retained. A phased
  NES row remains in its slot until all four tile phases and its attribute
  phase complete, each phase taking its turn. A crossing whose slot is still
  full holds the camera at the edge of its tile until the commit frees it.

A resident slot is immutable. It becomes reusable only after its whole edge or
final target phase commits. A slot already tagged for the same
axis/direction/world-edge is reused as-is; a direction reversal may invalidate
and rebuild a `preparing` or uncommitted `resident` slot, but never a
`committing` one. A third same-axis edge, a replacement diagonal edge, or any
camera crossing for which the correctly tagged slot is not resident is
deferred. No camera state exposes tiles from an unstaged edge.

The NES packed camera keeps a window of the scene columns its 64-column
nametable ring holds, committed ahead of the screen, and walks only inside it
(ADR 0015): a column joins the window once the NMI has committed it, so no
column is on screen before its tiles and attributes are in the nametables.

Intersecting chunks may be decoded sequentially into the chunk slots while both
expanded edge slots stay resident. Thus the same two payload slots cover both
near/far same-axis and column/row diagonal scheduling without allocating four
target edges.

This fixes payload staging without selecting a bank register or mapper. The
runtime coordinate and collision sentinel are now fixed by
[`WorldCoordinateCollisionContract.md`](WorldCoordinateCollisionContract.md)
without changing the pack topology.

| Fixed staging | Full `stage1` (1-byte IDs) | V1 maximum (2-byte IDs) |
| --- | ---: | ---: |
| Two visual slots + two collision slots | 256 bytes | 512 bytes |
| Two Game Boy edge slots | 46 bytes | 46 bytes |
| **Game Boy total** | **302 bytes** | **558 bytes** |
| Two NES edge slots (60 tiles and 16 attribute bytes each) | 152 bytes | 152 bytes |
| **NES total** | **408 bytes** | **664 bytes** |

The six visual slots of a Game Boy packed camera take 256 bytes more than the
first column shows, which also makes 558.

The NES reserves 616 bytes, so its pack takes 2-byte IDs for visual or collision
IDs, not both (#2289); the build refuses that combination naming the two sizes.

The totals are the complete pack payload/edge buffers. Small target-owned
control fields (slot state/progress plus the two-byte logical edge coordinates
selected by LW-0.4) are not pack buffers; their fixed scalar budget is recorded
by the coordinate ADR rather than these payload totals.

## Malformed data and version compatibility

A v1 reader must reject the pack before staging any payload when any of these
conditions is true:

- magic, version, header size, fixed chunk dimensions, flags, or a codec value
  is not the v1 value;
- dimensions, metatile sizes, counts, ID widths, or target stride are zero;
- hardware dimensions are not exact multiples of metatile dimensions;
- any checked product, sum, ceiling division, range end, or relative-offset
  calculation overflows, or its result does not fit the field's declared
  8-/16-/32-bit width before allocation or reading;
- derived chunk counts, canonical ID widths, directory length, section starts,
  or `packLength` do not match the header;
- a section or plane is out of bounds, overlaps another range, introduces a
  gap, is out of canonical order, or leaves trailing bytes;
- an edge chunk's valid dimensions differ from the exact remaining source
  rectangle, or a decoded length differs from `validWidth * validHeight *
  idBytes`;
- raw stored and decoded lengths differ;
- RLE ends early, overruns the declared decoded length, splits a two-byte ID,
  contains trailing encoded bytes, or produces an out-of-range ID;
- collision profile 0 is not all `Empty`, remaining profiles are not strictly
  lexicographic and unique, a collision value does not fit its byte, or any
  visual/collision ID is outside its table;
- a target stride differs from the linked reader (`1` for Game Boy, `2` for
  NES), or a NES expansion metadata byte has any reserved bit 3–7 set.

All derived byte products and offset/range arithmetic are evaluated with
checked arithmetic at least 64 bits wide. A writer rejects a result that cannot
be serialized; a reader rejects it before converting to an allocation length
or target address. Wraparound is never a compatibility behavior.

Major versions are incompatible. The v1 implementation emits exactly 1.0 and
accepts exactly 1.0. A future minor version may add behavior only through an
explicitly specified reader update; v1 readers do not silently accept it.
Portable `WorldMap2D` and target-owned `WorldTileGrid` constructors and lookup
semantics remain unchanged. Tests may materialize the legacy tile grid by
walking chunks, but large-world runtimes use bounded lookup. Existing small
outputs stay on the current raw path and remain byte-identical unless a test or
later task explicitly selects packing.

The LW-1.3 model lives in Portable2D's compile-time assembly, `RetroSharp.Sdk.Portable2D`, as
`RetroSharp.Sdk.Portable2D.WorldPack`.
It keeps decoded visual and collision-profile IDs beside their validated directory entries,
holds target expansion records as opaque bytes plus their declared cell stride,
and exposes coordinate lookup without interpreting those bytes. Its
`TargetCellAt(x, y)` method returns one hardware cell's expansion record; the
Game Boy and NES runtimes and the round-trip tests read cells through it, and
each target interprets the record's bytes itself.

LW-1.4 adds `TiledWorldPackPlan.Create(...)` beside the logical Tiled importer.
The plan selects the playable source slice, validates background/world GIDs,
assigns visual IDs by the authoring tuple order above, and interns collision
profiles independently. `WorldPackSerializer` builds the clipped chunk model,
selects raw or canonical element RLE independently for every plane by default,
honors an explicit `WorldPackRawPlanes` construction policy, writes the binary
envelope, and can deserialize it for tooling/tests without canonicalizing a
declared raw plane. The inspection
seams are Portable2D.GameBoy's `GameBoyTiledMapImporter.CompileWorldPack(...)`
and Portable2D.NES's `NesTiledWorldImporter.CompileWorldPack(...)`.

Those target seams first execute the unchanged historical lowering traversal:
the complete background precedes the playable scene, so first-encounter pattern
deduplication, GB pattern bytes, and NES CHR/palette planning remain identical.
They then emit expansion records in the plan's lexicographic visual-ID order.
The NES record retains palette slot and world-layer provenance in its second
byte. Duplicate target records remain legal when distinct authoring identities
quantize to the same target result.

The focused full-`stage1` builds measure 2,609 serialized bytes on Game Boy and
7,924 on NES. NES spends 3,120 bytes on each raw plane; Game Boy keeps its
smaller canonical raw/RLE choice. Both builds retain 60 clipped chunks, 53 visual metatiles, three collision
profiles, 82 GB patterns, 90 NES patterns, 836 solid hardware cells, and 160
one-way platform cells. Tests also cover external TSJ/TSX tilesets, target PNG
variants, background/world composition, explicit collision overrides, target
metadata parity, raw and RLE round-trip decoding, and two fresh byte-identical
compilations. NES reads raw planes only: a build rejects a pack with an RLE
plane, naming the plane, and asks for the scene to be packed with raw planes,
as the Tiled importer does.

## Non-Goals

`WorldPack` does not define target tile numbers, palette registers, banking,
mappers, runtime camera scheduling, coordinate width, or collision response.
Whole-level streams that require decoding all preceding data are outside v1.
New codecs or expansion-record shapes require an explicitly compatible
format version.
