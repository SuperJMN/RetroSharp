# NES Code Banking v1

Status: implemented as a target-private NES final-link profile.

This document owns executable PRG banking and MMC3 board selection for the NES
target. The accepted MMC3/TVROM cartridge shape still owns `WorldPack`, R7,
CHR, reset, DPCM, and interrupt layout. This profile extends that layout when
flattened gameplay code cannot remain fixed, when compact BGM sequence data
cannot remain resident, or when the switchable PRG pool of the current board is
exhausted.
It does not add a source, SDK, CLI, or manifest bank or board selector, and it
does not affect the Game Boy target.

## Final-link selection contract

Normal NES compilation attempts these layouts in order:

1. Preserve the exact mapper-0 link when it fits.
2. Retry the fixed-execution, resident-music MMC3/TVROM profile,
   `nes-mmc3-tvrom-v1`, when the program, its bankable R7 data or its CHR does
   not fit mapper 0, or when the program needs what mapper 0 lacks: R6 banking
   for a packed camera, the scanline split of a HUD, battery-backed RAM for
   `Save`, or PRG-RAM for variables that overflow internal RAM. A DPCM-only
   failure without a packed scene keeps the mapper-0 error.
3. Retry with linker-owned banked BGM when compact sequence residency is the
   owning failure. Retry as `nes-mmc3-tvrom-codebank-v1` when movable gameplay
   is the owning failure. If both are required, reserve music banks before
   giving the remaining pool to the program linker.
4. Retry the fixed/banked-program and resident/banked-music matrix on the next
   larger MMC3 board only when the shared switchable PRG pool is what ran out.

Once on MMC3, a CHR, non-music pinned-R7, DPCM-payload, or
fixed-resident-layout failure is not permission to select banking or a larger
board. A mapper-0 DPCM layout
failure promotes only when a large owning sequence is what consumed the fixed
space; a DPCM-only failure keeps the historical mapper-0 diagnostic. A later
combined pool-capacity failure also keeps its owning diagnostic. A successful
earlier attempt returns directly, so banking does not rewrite fitting mapper-0
or resident-audio MMC3 images.

Each attempt decides on the typed capacity limit the failing link measured
(`NesCapacityLimit`), never on the diagnostic's text: `NesCartridgePromotion`
holds the three decisions (mapper 0 to MMC3, the next link layout on one board,
and a larger board) and `NesCartridgeSelector` walks them. A failure that names
no capacity, or a limit nothing larger lifts, reaches the user unchanged.

A `WorldPack` failure is split by cause, because only one of the two causes more
banks can fix. A pack the current board's R6 pool cannot hold reports that pool
and escalates under step 4. A pack past the banked reader's eight-segment
(64 KiB) addressing ceiling fails identically on every board, so it reports the
reader limit and is never retried on a larger one.

## PRG boards

The MMC3 layout is generated from a bank count rather than listed as eight fixed
sections. Supported boards are 64, 128, 256 and 512 KiB — 8, 16, 32 and 64
physical 8 KiB banks. 512 KiB is the hardware ceiling because MMC3 R6/R7
bank-select values are 6-bit; a board needing a bank number above 63 fails with
its own explicit diagnostic instead of truncating, and that ceiling is never a
promotion signal because no larger board exists on this mapper.

Board choice is a target-private final-link decision. There is no source, SDK,
CLI, or manifest bank or board selector, and step 4 above never skips a smaller
layout that fits. 64 KiB stays the first choice, so an image that already links
there is unaffected.

Bank roles are identical at every size, which is why growing the board is a
capacity change and not a relocation: bank 1 is pinned R7 data, bank 2 is the
boot-only R7 upload, the top two banks are the fixed `$C000-$FFFF` region, and
every remaining bank belongs to the switchable PRG pool. Scene and program
owners map their banks through R6; banked music maps its banks through R7. Every
bank a larger board adds joins that pool. The pool is `0, 3, 4, 5` on 64 KiB, `0, 3-13` on 128 KiB,
`0, 3-29` on 256 KiB, and `0, 3-61` on 512 KiB: four, twelve, twenty-eight and
sixty banks. The iNES PRG-ROM size field follows the emitted image; mapper and
mirroring flags are the same on every board.

## Physical ownership

Code banking retains the 16 KiB CHR TVROM shape and MMC3 PRG mode 0. On the
default 64 KiB board the concrete map is:

| Physical 8 KiB banks | Runtime window | Owner |
| --- | --- | --- |
| `0, 3, 4, 5` | R6 at `$8000-$9FFF` or R7 at `$A000-$BFFF` | `WorldPack` first, then banked BGM, then banked program |
| `1` | R7 at `$A000-$BFFF` | Pinned runtime/audio data, then the routines that run only under it |
| `2` | R7 during boot | Palette and four-screen nametable upload |
| `6, 7` | Fixed at `$C000-$FFFF` | Runtime, helpers, DPCM, handlers, reset, the veneers fixed code jumps to, vectors |

`WorldPack` placement runs first in its canonical R6 order. Banked BGM sequence
placement then reserves whole physical banks from the remaining pool, and the
program linker receives only the banks left after both owners. A physical bank
is never shared among these owners. Music never selects R6, because R6 may hold
executing gameplay or `WorldPack`; the fixed audio player maps immutable music
bytes through R7 and restores the entry R7 hardware value and its RAM shadow on
every exit.

### Banked BGM sequence placement

The NES link does not know audio: it places ROM data blobs by placement kind
(`NesRomDataPlacementKind`). Portable2D's audio (`NesAudioRomData`, in `RetroSharp.Sdk.Portable2D.NES`) submits its DPCM
samples as `DpcmSample` blobs, which the link places 64-byte aligned at or above
`$C000`, and its music and sound effects as `BankableR7` blobs, which stay in
pinned bank 1 (fixed PRG on mapper 0) in the resident compact format with its
16-bit pointers whenever the complete pinned image fits there. Otherwise the
attempt banks R7 data (`NesR7DataMode.Banked`), and the audio submits
`NesMusicSequenceLinker`'s output as `R7Bank` segments: the linker accepts
compiled, per-asset sequence data after `$4012` relocation and links it into
numbered 8 KiB banks, with far order/body addresses whose physical banks it
reads from the placements the link gave the segments. The link gives each
named R7 bank a free pool bank, in the order the names first appear. APU bodies
stay indivisible and no body or four-byte far order entry crosses an 8 KiB
boundary.
The fixed-resident player advances a target-private far cursor, crosses every
order bank and loop point, and exposes no mapper, bank or residency selector to
source, SDK, CLI or manifest authors.

`Music.Play`, `Music.Stop` and `Audio.Update` retain their portable interfaces.
Normal playback, zero-wait continuation, looping and SFX mixing restore the R7
value observed on entry together with `Mmc3R7Shadow`. In resident mode, SFX
data lives in pinned bank 1; when banked music (`BankedR7`) is active, SFX
sequences are linked into the switchable R7 audio pool alongside BGM, and
`Audio.Update` selects `Audio.SfxBank` transiently while an effect is active
before restoring the caller bank, keeping the BGM channel shadow current and
restoring channels when the effect releases them. DPCM payloads remain fixed,
64-byte aligned and below the `$FF80` reset trailer; relocation and
identical-payload deduplication remain per owning audio asset and do not
consume R7 banks.

The movable program is emitted as named placement units with a residence and an
inferred phase on each unit. `Main` is split in source order into
`program:main:init` for top-level setup before the first perpetual frame loop,
`program:main:frame` for the first top-level `while (true)` that reaches the
wait-frame intrinsic, and `program:main:tail` for source statements after that
loop plus the compiler-generated terminal idle loop. Programs with no such
frame loop emit a single `program:main:init` unit reported as `OneShot` rather
than manufacturing a hot phase. All units remain `ProgramR6` in the code-banked
profile and `Fixed` in the earlier flat profiles. The banked linker keeps
`ProgramR6` units distinct through placement and assigns them to R6 banks by
phase (see "Phase placement policy" below).
Named `Fixed` units remain linear in the fixed stream; the sectioned builder
records their source ranges and the linker projects their final sizes after
shared branch relaxation. A repeated
multi-piece logical sprite draw shape stores its runtime operands in
`NesRuntimeMemoryLayout` scratch and calls one fixed-resident target helper;
single-use and one-piece shapes remain inline when a call would not save code.
This is target-owned SDK lowering, not a user-function ABI. Startup, runtime
initialization, target subroutines, `WorldPack` and MMC3 helpers, generated ROM
tables, DPCM, NMI/IRQ/reset code, and vectors remain fixed (or in the pinned R7
room when interrupt-free). In code-banked builds, shared user function bodies
live in switchable R6 program banks as `program:shared:<name>` placement units;
in flat fixed-program builds they remain in the pinned R7 room or fixed PRG.

### Interrupt residence and bank neutrality

An NMI can arrive at any instruction boundary, including inside
`mmc3_select_r6` between its `STA $8000` latch write and its `STA $8001` bank
write. Two properties keep that harmless, and both are load-bearing:

- **Fixed-resident.** The vector slots at `$FFFA-$FFFF` sit in the last bank,
  which PRG mode 0 always maps. Their targets resolve through the fixed
  `PrgBuilder`, whose base is `FixedRuntimeCpuBaseAddress` (`$C000`) and whose
  payload is capped below the trailer, so a handler address in the switchable
  window is unrepresentable. Emitting a handler inside a placement unit is a
  hard link error, not a silent relocation.
- **Bank-neutral.** The handler must leave R6, R7, the bank-select latch and
  the CPU registers exactly as it found them, and must not execute from or
  touch `$8000-$BFFF`. MMC3 bank registers are write-only, so a handler that
  switches banks cannot restore what it displaced; only the RAM shadows record
  the intended selection. The emitted NMI handler and every routine it calls,
  the world activation's commit among them, therefore run from fixed PRG: the
  stack analyzer walks the handlers' calls and fails the build when one of them
  reaches code in the pinned R7 room or in a switchable R6 bank, which the
  handler may find mapped away.

An MMC3 program runs with interrupts enabled: the boot ends with `CLI` once
the pinned R7 bank is set. The mapper is the only IRQ source: reset disables
it through `$E000`, the boot writes `$4017 = $40` and `$4010 = $00`, and the
music and effect compilers keep bit 6 of every `$4017` write set and bit 7 of
every `$4010` write clear (`NesMusicAssetCompiler`), so neither
the frame counter nor the DMC raises one. A program that splits the
picture for its HUD (`NesTarget.md`, "HUD") arms the scanline counter through
`$E001`, and the fixed-resident handler shows the HUD's rows there. In any other
program the handler acknowledges the IRQ with `STA $E000` and returns. Neither
touches the bank-select latch. Mapper 0 builds keep `I` set.

Adding work to the NMI - a music tick, a streaming commit, an OAM DMA - is the
realistic way to break this, because the code such work would reach already
calls `mmc3_select_r6`. `NesInterruptBankNeutralityTests` measures both
properties from linked ROMs under held input and carries its own negative
control.

## Phase placement policy

`NesProgramBankPlanner.Plan(...)` is the deep module that turns the analyzer's
phase-classified units into an R6 bank assignment. It takes the units in
emission order with their indivisible atoms and returns one plan: a bank and
offset per atom, used bytes per bank, the required bank count, a per-phase
bank/byte summary, and the hot phase's bank when it occupies exactly one. Bin
packing, atom indivisibility, the bank-edge reserve, and hot-phase placement
live inside it; `NesPrgLinker`
consumes the plan and does not re-derive placement, and neither `PrgBuilder` nor
`NesRomBuilder` participates in placement decisions.

The policy is:

- units are placed in emission order, so the linear bank-to-bank fallthrough
  chain the linker writes stays valid and no unit is reordered;
- the program takes the fewest banks that order allows: the banks an in-order
  fill needs, which closes a bank only for an atom that does not fit it. The
  bank count, and so the board and the ROM size, never depends on where a
  loop falls;
- within that count, a span to keep whole, a `Hot` unit or a loop of one,
  that fits in one bank does not straddle a bank cut, since code that runs on
  every frame would switch banks there on every pass. If it does not fit in
  the remaining space of the current bank, that bank is closed early (its
  bank-edge jump still lands immediately after its last atom) and the span
  starts a fresh bank, right after that bank's veneer table (at `$8000` when
  the bank keeps none). Spans take the room the count leaves in program
  order: one whose fresh bank would push the rest of the program past the
  count straddles the cut instead;
- everything else, a `Hot` unit larger than one bank included, keeps
  atom-granular source-order placement, reuses the open tail of the preceding
  bank, and continues through as many R6 banks as required. The linker-owned
  fallthrough jumps and veneers make those bank cuts transparent while
  preserving the R6 hardware selection and RAM shadow. `Cold` and `OneShot`
  code shares and straddles banks freely.

V1 duplicates no shared bytes into phase banks. Shared SDK helper bodies are
always mapped, in fixed PRG or the pinned R7 bank's room (see "What fixed PRG
holds"), and are reached by ordinary bank-neutral `JSR`; shared user function
bodies are emitted once each in switchable R6 banks in code-banked builds (or
in pinned R7 / fixed PRG in fixed-program builds), never duplicated per bank.
`DuplicatedSharedBytes` is therefore structurally `0` in v1 rather than a tuning
knob.

## Linker module

`NesPrgLinker.Link(...)` is the deep final-link module for every NES cartridge
profile. Its internal interface accepts fixed `PrgBuilder` emission, named
placement units with per-unit residence, and the fixed and available R6 layout
(empty for a flat profile). It returns fixed bytes, physical program segments,
resolved symbols, unit descriptions, and capacity totals. Callers do not place
branches or synthesize bank switches.

The sectioned builder records indivisible emitted atoms, labels, typed
relocations, and `Fixed` versus `ProgramR6` residence. The linker owns these
rules:

- fixed and `ProgramR6` relative branches share one monotone relaxation pass;
  the builder is emitted once, short branches stay relative, and every long
  branch grows to the inverse condition plus an absolute jump before final
  relocation;
- absolute fixed-layout anchors such as DPCM blocks and the reset trailer keep
  their CPU addresses by shrinking their recorded padding as earlier branches
  grow;
- an atom is never split across banks;
- a local relative branch stays short when its final displacement fits;
- a long branch expands monotonically to the inverse condition plus an
  absolute jump;
- after placement, a jump or taken branch in R6 bypasses a chain of
  unconditional jumps within its bank. The linker keeps the original target
  for cycles and for short branches that cannot reach the end of the chain.
  Only relocated operands change. Calls, veneers and code positions stay put.
- each non-final program segment ends in an absolute fallthrough jump;
- cross-bank jumps, branches, and fallthroughs target deduplicated 12-byte
  jump veneers, one per far destination;
- a jump veneer saves status and A, selects R6 through the fixed helper,
  restores A and status, and jumps to the destination; X and Y are untouched;
- calls from `ProgramR6` into a `ProgramR6` symbol (`AbsoluteCall` / `JSR`)
  target deduplicated 16-byte bank-table call veneers, one per callee:
  `LDA Mmc3R6Shadow; PHA; LDA #targetBank; JSR mmc3_select_r6; JSR target; PLA; JMP mmc3_select_r6`.
  A call veneer preserves X and Y, updates `Mmc3R6Shadow` before entering the
  callee (so fixed/pinned-R7 SDK helpers that switch R6 save and restore the
  callee's bank, and nested cross-bank calls save each caller's bank on the
  hardware stack), takes 94 CPU cycles round-trip (0.315% of an NTSC frame) and
  +3 hardware stack bytes while the callee runs (peak +6 during
  `JSR mmc3_select_r6`), and uses zero bytes in fixed PRG; fixed/resident
  `JSR` directly into `ProgramR6` remains rejected as an internal error;
- a veneer that a program bank enters lives in the program banks, never in
  fixed PRG: each bank starts, at `$8000`, with a veneer table allocated in
  4-byte granules (3 granules per 12-byte jump veneer, 4 granules per 16-byte
  call veneer), and each veneer is written whole at the same offset of every
  bank that enters it and of its destination bank — and, for a call veneer, of
  every bank occupied by the callee's placement unit, so a multi-bank callee
  whose `RTS` executes in a later bank still lands on the veneer's
  `PLA; JMP mmc3_select_r6` tail and restores the caller's bank. A jump veneer
  starts in the source bank, the fixed selector returns into the same address
  of the destination bank, and the same bytes there finish it. A veneer takes
  the first contiguous granule run free in all of its banks, so a bank keeps
  room only for the veneers it enters and those that land in it;
- the tables move the atoms of their banks, which can change the veneers a
  placement needs, so their sizes join the relaxation pass and only grow
  until a placement needs no more than the banks keep;
- only a veneer that fixed or resident code enters (such as the program's
  entry) lives in fixed PRG, after the fixed payload and the resident units
  fixed PRG holds;
- a resident unit (`NesPrgResidence.Resident`) is placed in emission order in
  the pinned R7 bank's room while it fits there, otherwise in fixed PRG after
  the payload, where it stays for the rest of the link; its branches relax as
  fixed ones do, it reaches the program through the fixed veneers, and nothing
  reaches it through a veneer;
- the selector updates the R6 software shadow together with the mapper;
- fixed `WorldPack` helpers restore the caller's R6 bank and shadow before
  returning to banked gameplay.

The code-banked raw `WorldPack` fast path also reuses target-private staging
storage as direct-mapped visual, collision-cell, and collision-metatile caches.
Repeated raw lookups therefore avoid an R6 round trip without changing the
pack, SDK, or runtime ABI. Packed-camera preparation keeps the selected scene
data bank across one bounded preparation call (one whole column) and
restores the entry program bank before every return to gameplay. Fixed MMC3,
interrupt handlers, and the VBlank commit path retain their previous banking
behavior; VBlank still performs no bank selection.

V1 rejects fixed/resident `JSR` into `ProgramR6`, address-only references to
program labels, and program-label relocation addends. Explicit `inline` user
helpers always use call-site substitution. A user function the compiler's one
decision shares (`RetroSharp.Language.md`, "One body or a copy at each call")
has one body: in fixed-program builds it stays in the pinned R7 room or fixed
PRG (reached by a plain 12-cycle `JSR`, keeping fitting Mapper 0 and
fixed-program MMC3 images unchanged), and in code-banked builds
(`nes-mmc3-tvrom-codebank-v1`) it is emitted as its own `program:shared:<name>`
`ProgramR6` placement unit placed atom-by-atom in emission order. A call writes
its arguments to the parameters' zero-page/RAM slots and enters the body
through its 16-byte bank-table call veneer. Because R6 (`$8000-$9FFF`) is
disjoint from R7 (`$A000-$BFFF`), a shared user body in R6 that updates banked
music or runs other `MapsR7Away` code never unmaps itself while R7 holds a
music or boot bank. A function with a receiver has one shared body for each
variable of the program it is called on (#1479). Fixed-program builds plan
shared bodies with `LanguageFrontend.PlainCallCycles` (12); when a build with
shared-body candidates promotes to `BankedR6`, `NesRomBuilder` replans in place
with `NesPrgLinker.FarCallCycles` (94 CPU cycles) — and restores
`PlainCallCycles` on any subsequent fixed-program attempt on a larger board —
matching Game Boy and Master
System so small hot-loop helpers stay inline rather than paying cross-bank call
overhead on every frame while fixed-program ROMs stay untouched. When
locals overflow, shared slots can use free user storage. Only RAM
exhaustion (`user-locals`/`user-storage`) drops parameter slots or shared
bodies; fixed PRG overflow on MMC3 fixed-program builds promotes to `BankedR6`
instead of expanding functions inline. NMI and IRQ code stay fixed and
bank-neutral.

Requirement-region ownership does not create a separate region-owned R6
placement unit in v1: `Main` remains phase-only (`program:main:init`, `:frame`,
and `:tail`), while shared user bodies are emitted as `program:shared:<name>`
units placed atom-by-atom in emission order with `Cold` phase. This
is a deterministic statement of the current linker representation, not a
permanent restriction and not permission to infer banks from source spelling.

Shared SDK helpers are always mapped, as other SDK routines are, and use the
`AbsoluteCall` relocation. Their shape key retains compile-time asset, palette, transform,
frame, and flip specialisation; per-call coordinates and runtime frame/flip
values use the named scratch aliases. No new relocation, veneer, stack, or
public ABI is introduced.

## Capacity and diagnostics

Each program bank is 8 KiB. A bank's atoms start after its veneer table, and
every non-final bank reserves a three-byte bank-edge jump, so an indivisible
atom placed before the final position may be at most 8,189 bytes less its
bank's table. The final bank needs no fallthrough and can use all 8,192 bytes
less its table. An atom that does not fit after the table of the bank it
starts is rejected, not moved to a later bank with a shorter table.
Branch expansion and veneers count against their final regions; a distinct
far destination costs one 12-byte cell in each program bank that jumps to it
and in its own. The link never grows the ROM
beyond the R6 banks of the selected board, and it only selects a larger board
after the current one proves its pool is exhausted.

### What fixed PRG holds and how it grows

The two fixed banks (`$C000-$FFFF`, 16,384 bytes) are the same on every board,
so they are the one region a larger cartridge does not widen. The pinned R7
bank is the other window gameplay always sees: it holds the pinned data first
(packed-world lookups, world tables, resident music and sound effects, the
column tables), and the room it leaves up to `$C000` takes routines. A routine
there is reached by the same `JSR` as a fixed one, so a call adds no cycle.

Fixed PRG keeps only what must be there, each for its reason:

- reset, the boot and the frame boundary: the boot runs before R7 is pinned;
- the NMI and IRQ handlers, the world activation's NMI quantum, the tile
  animation reset its commit calls, and the MMC3 selectors: an interrupt may
  land while R7 holds a music bank (see "Interrupt residence");
- the audio routines and the music bank tables: the player maps music banks
  through R7;
- the camera restart: its nametable redraw maps the boot-only R7 bank;
- DPCM samples: the hardware reads them at `$C000` and above;
- the fixed data (generated ROM tables, world activation and world map data),
  the reset trailer, and the program itself on the fixed-program profiles;
- one 12-byte veneer for each program label fixed or resident code jumps to,
  which is the program's entry.

Every other routine group, which no interrupt and no boot code before R7 is
pinned runs, is emitted as a resident unit
(`PrgBuilder.MeasureResidentRoutines`): the SDK
routines a program references (camera and packed-column streaming, sprites,
world box queries, tile kind reads, screen and sprite effects, text, tilemap
writes, `Scene.Collect`, `Scene.SetTile`), tile animation, world activation,
the world-pack runtime, and (on fixed-program MMC3 builds only) shared user
functions. The linker places them in the pinned R7 room while
they fit and in fixed PRG otherwise. On code-banked builds, shared user
function bodies move out of `Resident` into switchable R6 program banks so
`fixed-prg` headroom does not shrink as game logic grows. A unit whose code
maps a music bank or the boot bank into R7 and goes on running, such as a
shared user function that updates banked music on a fixed-program build (the
update is emitted inline), records so as it is emitted (`PrgBuilder.MapsR7Away`),
and the linker places it in fixed PRG; on code-banked builds, shared user
functions execute from R6 (`$8000-$9FFF`), which R7 switches never displace. In a
program that activates multiple packed scenes, physical bank 1 remains the sole
pinned R7 bank across every scene transition: the shared uniform `WorldPack`
lookup tables, resident audio, and pinned R7 routines live once in bank 1, while
each scene's variable column attributes, straddling visual plane copies, and
column animation tables are bin-packed into shared R6 banks alongside activation
descriptors. Scene activation updates the active
scene's pack-bank table and table pointers in RAM without switching R7, keeping
resident code in bank 1 continuously mapped and avoiding an 8 KiB bank clone per
extra scene. Mapper 0 pins no R7 bank, so its resident groups stay in fixed PRG
and its images do not change.

The program itself is in the R6 banks, and so are the veneers its banks use
to reach each other (about five for each bank cut of a large frame phase), so
neither a longer program nor more bank cuts take fixed PRG. The SDK routines
grow with the kinds of construct a game uses, not with its size. Emberwick
(the original Emberwick game, about 800 lines, world activation, `Scene.Collect`,
`Scene.SetTile`, a HUD) left 68 bytes of fixed PRG when fixed PRG held all its
routines; with two music themes and fourteen sound effects added (#3966), it
fills the pinned R7 bank with 8,103 of its 8,192 bytes and uses 13,343 of the
16,384 bytes of fixed PRG, 3,041 left.

When the routines and data that must be fixed, the resident units the room
could not hold and the fixed veneers no longer fit (before the link, at the
link, or when the image is written), the build fails with `NES fixed-prg is
exhausted`, naming the needed and available bytes, what fixed PRG holds
largest first by the construct that asked for each group (recorded as the
routines are emitted), and the remedy: use fewer SDK constructs together
— such as world activation, `Scene.Collect`, `Scene.SetTile`, packed-camera
streaming, tile animation, runtime text, or DPCM audio — or reduce fixed
tables, whose routines and data stay in fixed PRG
and the pinned R7 room, which no larger cartridge widens, while gameplay and
shared user function bodies span R6 banks.

The internal `NesRomBuildReport` identifies the selected profile and exposes
placement-unit names, residences, inferred phases, and linked sizes (including
branch expansion and any bank-edge fallthrough owned by the unit) together with
`PrgRomSize`, `ProgramR6Bytes`, `FixedVeneerBytes`, `FixedHeadroomBytes`,
`program:r6:*` segments, and bank-aware symbols. A banked build also reports
`BankPlacement`: the physical bank(s) and byte count of every phase, the hot
phase's name and size, its physical bank when it is a singleton (otherwise
`null`), the linked occupancy of every R6 program bank, remaining R6 headroom,
and duplicated shared bytes. R6 exhaustion reports
the `WorldPack` banks and bytes,
program banks and linked bytes, and the selected board's physical pool — for
example `[0, 3, 4, 5]` on 64 KiB. A `WorldPack` that outgrows that pool reports
its own capacity diagnostic; the banked reader indexes
segments from bits 13-15 of a 16-bit offset, so one physical pack stays within
eight R6 segments even on a larger board. A fixed veneer with no room is a
fixed PRG overflow, and unsupported relocation shapes fail explicitly. These linker details do not
change the public `retrosharp.nes.runtime-abi` v1 sidecar or its schema.

`NesCapacityReportProjection` turns a finished build into the author-facing
`retrosharp.nes-capacity/v1` report, which the CLI writes to stdout for
`--capacity-report` (see `README.md`). It names the selected profile, PRG/CHR
size, the current `bindingConstraint`, both headroom figures against the region
that owns them, the phase-to-bank map with per-bank occupancy, the bytes
attributed to fixed veneers, pinned R7 (its data and the routines in its room), R7 bank data, boot R7 and resident CHR, the top
user-function duplication holders, and per-frame CPU work per named window.
`locals` measures the zero-page user-local reserve: the allocator's high-water
mark against its capacity, with named and unnamed bytes. `resources` repeats
user locals, fixed PRG, whole R6, a single-bank hot phase's per-bank cap, and
the CPU windows with one vocabulary: use, capacity, headroom, binding
status, next unit cost, and named remedy. A multi-bank hot phase is governed by
the whole-R6 resource rather than a fictitious single-bank capacity. Shared SDK
subroutines and shared user bodies are counted with their call sites
rather than sized, because no build report measures their bytes. `r7Banks` (region `r7-banks`) groups the
R7 bank segments by owner, such as banked audio's `music:sequence:<asset>` and
`sfx:sequence:<asset>`, with physical banks, CPU addresses, segments, bytes and
owned-bank headroom. Region capacity is reported as used plus headroom exactly
as the build measured it, never as a re-derived board constant. The video-safe
CPU window reports the complete `NesFramePlan` cost the build already imposes,
not only the calibrated retained-OAM contributor. The report is diagnostic: when
any resource's headroom falls below five per cent it emits a `near-cliff`
warning and the build still succeeds, because warnings do not add gates. The
only build-time failures in this area stay
`NesProgramBankCapacityException`, `NES fixed-prg is exhausted`
(`NesCapacityReportProjection.FixedPrgExceeded`),
`NesFramePlan.RequireVideoSafeBudget`, and
the user-local overflow, whose `CapacityExceededException` names `user-locals`
and its capacity. The resource vocabulary, binding choice and near-cliff rule
are target-neutral (`CapacityResources`) and shared with the Game Boy report.
`locals` and the `user-locals` resource were added within
`retrosharp.nes-capacity/v1`: report fields are additive, so the version did
not change.

## Stable evidence

[`samples/phase-banked-frame`](../samples/phase-banked-frame) is the tracked
canary pair for phase placement. The candidate and the control share one
`src/scene.rcs` frame loop and differ only in one-shot cold init, so the control
is an honest steady-state baseline for the same gameplay work. The candidate's
cold init is bulky enough that a raw emission-order fill would cut the hot
frame phase across a bank boundary. `NesPhaseBankPlacementCanaryTests` owns the
evidence: automatic selection of `nes-mmc3-tvrom-codebank-v1`, the hot phase
whole in a single R6 bank distinct from the cold init bank, the discriminating
straddle margin, positive R6 and fixed headroom, zero duplicated shared bytes,
steady-state execution that never leaves the hot bank, one logical tick per
physical frame, zero unsafe PPU/OAM writes, and an upper-bound active-tick
budget derived from the control. It pins no ROM bytes and no exact cycle count.

[`benchmarks/frost-arena`](../benchmarks/frost-arena) owns the real multi-bank hot
frame evidence: enabling its target-resolved Stage 1 BGM automatically selects
the code-banked profile, places `program:main:frame` across multiple R6 banks,
keeps hardware R6 equal to its RAM shadow, advances APU writes through gameplay,
continues through VBlank without another reset, and records no unsafe PPU/OAM
writes. `NesTestCpu` supplies deterministic banking and safety evidence; user or
integrator playback remains the authority for audible continuity and fluidity.

[`samples/executable-banking`](../samples/executable-banking) is the
build canary for automatic executable banking. Its two inline passes over a running mixer
expand beyond fixed PRG capacity, so the normal selector must choose
`nes-mmc3-tvrom-codebank-v1` and emit the NES ROM through the real
sample-generation path.

[`validation/fixtures/nes-code-banking-v1`](../validation/fixtures/nes-code-banking-v1)
is the versioned canary. It combines a small Tiled `WorldPack`, pinned NES
music, and 260 distinct branch folds. The first 140 folds run twice, each time
with a fresh counter. The normal
selector must reserve the scene bank first, place gameplay across at least two
remaining R6 banks without source-authored banking, keep R7 pinned during
runtime, and let a fixed `WorldPack` read restore the active code bank.

[`validation/fixtures/nes-prg-board-escalation-v1`](../validation/fixtures/nes-prg-board-escalation-v1)
is the versioned board-selection canary. It runs two inline passes of 400 branch
folds alongside a `WorldPack` bank and pinned music, so the 64 KiB R6 pool
cannot hold it. The selector must climb to the 128 KiB board, place gameplay
across the enlarged pool, boot, keep one logical tick per physical frame, and
make zero unsafe PPU/OAM writes.

[`validation/fixtures/nes-banked-frame-load-v1`](../validation/fixtures/nes-banked-frame-load-v1)
is the focused behavioral canary for representative banked frame load. It
combines packed camera movement, raw `WorldPack` visual and collision reads,
retained sprites, actor-style work, input, and audio. Its automated observer
owns build, liveness, progress, banking restoration, and safe PPU/OAM evidence;
the editable runner and user playback remain the authority for perceived
smoothness.

[`samples/platformer-landing`](../samples/platformer-landing) is the stable
shared-operation canary. Its repeated collision probes must compile to one
fixed helper body per shape with one call per site, use less fixed PRG than the
same unrolled control, remain at one logical tick per physical frame in steady
state with no worse peak active tick, and retain its existing cross-target
camera, background, OAM, input, reset, and video-write acceptance. No sample
source is edited to manufacture the repetition.

The shared *sprite* helper is declared unit-test-only. Sharing requires two
draw sites with the same compile-time shape, and no current sample has that
shape twice, so `NesSharedSdkOperationSubroutineTests` covers the mechanism
with synthetic programs only. That status is deliberate: the machinery is
generic and correct, and widening the shape key so a constant operand can share
a body with a runtime one is what activates it on real samples. It is recorded
here rather than left silently dead.

Focused evidence is split by owner:

- `NesPrgLinkerTests` owns atom placement, local and relaxed branches,
  cross-bank fallthrough/jump veneers, cross-bank and multi-bank call veneers,
  register preservation, unsupported address-only relocations,
  resident units in the pinned R7 room or fixed PRG, and deterministic capacity
  diagnostics.
- `NesWorldActivationTests` owns multi-scene packed activation sharing physical
  bank 1 (pinned R7) without per-scene 8 KiB bank cloning, R6-packed per-scene
  column attributes, straddling visual plane copies, column animation tables,
  wrapped attributes, and `BankedR7` audio continuity across scene transitions.
- `NesProgramBankPlannerTests` owns the single-bank preference and multi-bank
  hot placement in atom/source order, including reuse of an already-open bank.
- `NesRomCompilerTests.RomBanking.cs` owns automatic selection, whole-bank
  `WorldPack`/program ownership, loops with `break`/`continue`, NMI
  interruption, audio/R7 coexistence, mapper-shadow restoration, determinism,
  and safe observed PPU/OAM writes.
- `NesRuntimeAbiProjectionTests` owns the NES expectations of the unchanged
  public ABI v1 projection; `RuntimeAbiProjectionTests` owns its shared shape.
- `NesInterruptBankNeutralityTests` owns interrupt residence and bank
  neutrality: every linked ROM with a switchable PRG window is observed under
  held input, every NMI it takes must stay inside `$C000-$FFFF` and leave R6,
  R7, the bank-select latch and A/X/Y unchanged, the banked canary must
  actually be interrupted while running from a switched bank, and a patched
  bank-hostile handler must be reported.
- `NesMmc3PrgBoardTests` owns board generation, bank roles at every size, the
  6-bit bank-number ceiling, iNES header agreement, board escalation, and the
  escalation canary's boot, tick keep-up, and write safety.
- Existing mapper-0 and MMC3 `WorldPack` suites own compatibility of the two
  earlier selection stages.
- `NesMusicSequenceLinkerTests` owns generated multi-bank sequence placement,
  smallest-board selection, two-loop ordered APU behavior in matching runs,
  R7 hardware/shadow restoration, fixed DPCM relocation, pulse-1 SFX mixing,
  complete-ROM safety, mapper-0 preservation and deterministic capacity
  projection/owning exhaustion diagnostics.

Run the focused NES tests and the relevant repository validation. An external
AprNes run is useful physical diagnostic evidence when available, but it is not
a separate product gate.
