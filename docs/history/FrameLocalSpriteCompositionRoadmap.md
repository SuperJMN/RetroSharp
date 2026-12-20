# Frame-Local Sprite Composition

Status: active design for epic #673.
GitHub child issues own implementation scope and live status.

## Outcome

One portable PNG asset may use a uniform source-frame canvas while each frame
contains a different bounded set of hardware pieces. Logical width, height,
origin, collision, and draw anchor remain stable. Game Boy and NES may lower the
same authored frame to different physical pieces without exposing that
difference to gameplay source.

The first integration is a Frost Arena firing presentation selected through
the existing hero draw call. The visual extension follows facing while world
position, 16x16 gameplay collision, movement, camera, and projectile behavior
remain unchanged.

## Vocabulary

- **Source frame:** one uniform PNG cell used for authoring and frame indexing.
- **Logical rectangle:** stable width, height, and origin used by gameplay,
  transforms, and `Sprite.Width`.
- **Frame composition:** ordered target-owned hardware pieces selected by one
  runtime frame value.
- **Visual extent:** bounds of occupied pixels/pieces in one frame; not gameplay
  size or collision.

## Contract

- The explicit typed declaration supplies source frame size, palette cap,
  logical size, and logical origin as compile-time values.
- The logical rectangle must fit the source frame and remains identical for all
  frames.
- Alpha determines occupancy independently per frame and, where applicable,
  per NES base/overlay layer.
- Piece offsets are normalized relative to the logical origin and may be
  negative. Horizontal and vertical transforms mirror around logical width and
  height, not the source canvas or transient visual extent.
- Runtime frame selection chooses the complete ordered composition. It does not
  allocate, compact, sort, or relocate pieces dynamically.
- A draw site reserves the largest selectable composition. Selecting a smaller
  frame hides every unused reservation so old pieces cannot remain visible.
- Total sprite and Actor-pool budgets use the largest selectable frame;
  scanline validation uses the worst individual frame, not the sum of mutually
  exclusive frames.
- Legacy sprite declarations keep their current behavior. Until a target owns
  the explicit form completely, it must reject it rather than partially lower
  it.
- Collision never derives from frame pixels or visual extent.

## Delivery

| Slice | Owner | Depends on |
| --- | --- | --- |
| #675 | Portable declaration and Game Boy frame-local lowering | — |
| #676 | NES import, palette/overlay, budgets, and OAM lowering | #675 |
| #677 | Frost Arena art and game-owned firing presentation | #676 |
| #678 | Cross-target deterministic and physical acceptance | #677 |

The table explains dependency order only. The live issue body owns acceptance
for each slice.

## Integrated Acceptance

In open stage space, exercise standing, walking, jumping, both facing
directions, a successful shot, an unavailable shot, and launching a complete
snowball.

The integrated result is accepted when:

- a successful shot shows the firing extension on the facing side while body
  and feet stay anchored;
- normal animation returns without stale pieces;
- unavailable shots and complete-snowball launches do not show a phantom pose;
- world position, movement, camera behavior, 16x16 collision, and projectile
  gameplay are unchanged;
- sprite corruption and unsafe OAM writes are absent; and
- focused target evidence and fresh SameBoy/FCEUmm playback agree with those
  observations.

Exact authored firing pixels, pose age, OAM indices, emitted bytes, hashes,
addresses, cycles, cross-target piece parity, and cross-emulator raster parity
are not gates.

## Out Of Scope

- Dynamic OAM allocation, compaction, sorting, multiplexing, or flicker policy.
- Deriving collision or gameplay bounds from rendered pixels.
- A general one-shot animation runtime.
- Target-specific source APIs or authored piece lists.
- Commercial or traced artwork.
