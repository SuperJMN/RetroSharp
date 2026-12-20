# ADR 0007: Master System streams large scenes from uncompressed columns split across banks

- Status: Accepted
- Date: 2026-10-02

## Context

Game Boy and NES store large Tiled scenes as a WorldPack: 8x8-metatile chunks
with run-length planes, a chunk directory, metatile expansions and collision
profiles (`WorldPack.cs`). Their runtimes decode chunks into WRAM caches,
validate the pack, and prepare camera edges into staging slots before
committing them in VBlank. The Game Boy route is about 6,000 lines of SM83
emitters. Both targets need it because their ROM budgets are tight: Game Boy
caps a raw scene at 255 tiles wide and 32 rows tall, and NES ROM banks are
8 KiB. Even so, the Game Boy prefers a precompiled column plane for camera
streaming whenever one fits a bank, because decoding per tile costs frame time.

The Master System raw route (#1104) stores a scene as column-major tile bytes
behind a column pointer table, and its collision flags as rows behind a row
pointer table. Each was one data blob of at most one 16 KiB bank. That limit
holds 546 columns of 28 rows. Every current sample and game fits under it,
including runner (312x40) and runner-lift (320x30). A larger scene needed a
different route.

## Decision

1. **The Master System keeps large scenes uncompressed.** It does not port the
   WorldPack chunk and metatile runtime. Its Sega mapper addresses up to the ROM
   sizes the header can state, and its column and row writers read one byte per
   tile with no decoding. That keeps every camera step to a few hundred cycles in
   VBlank, in line with AGENTS.md: a useful step on every frame and compact,
   predictable runtime code.
2. **Columns and flag rows split across consecutive data banks when they do not
   fit one bank** (`MasterSystemLineTable`):
   - Every bank of a split table starts with the same table, at the same
     address, with 3-byte entries: a pointer, then the line's bank counted from
     the first bank.
   - The rest of each bank holds as many whole lines as fit.
   - A reader maps any bank of the table, reads the entry, and maps the line's
     bank. The row writer maps a bank per tile it writes, and a collision
     query maps one per row it reads.
   - Tables that fit one bank keep 2-byte entries, so smaller scenes compile
     to the same bytes.
3. **The placement gives a split table consecutive banks.** These are
   bank-aligned blobs placed before any other data. A program with a split
   table always takes the banked layout.
4. **The limit is per line:** one bank must hold a table entry per line and one
   line. That is about 5,400 columns, or 5,400 rows at its narrowest, so ROM
   size is the practical bound.

## Consequences

- No target-specific chunk decoder, cache or staging exists on the Master
  System; the streaming plan (`SdkCameraStreamPlan`) and the AABB probe plan
  stay the neutral ones.
- A scene costs its full size in ROM: `W×H` bytes of tiles plus a `3W`-byte
  table in each of its banks, and likewise for the flags when a query can hit. If a future game outgrows the ROM, it
  can bring the WorldPack runtime to the target then. The pack format and its
  planners are neutral already.
- Scene activation (#1106) can switch between scenes by mapping a different
  table, since each scene's data is self-describing in its banks.

## Amendment (2026-10-02)

Scene activation (#1106) places each scene's tables at the start of a bank of
their own, so the camera and collision code built for one scene reads any of
them. A split table's entries now hold the line's absolute bank, which each
bank's blob writes from the bank it lands in, instead of a bank counted from
the first one plus a constant in the code: the readers store the entry's byte
into the mapper as it is, whichever scene's table they walk.
