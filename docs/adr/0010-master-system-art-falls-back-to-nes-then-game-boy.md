# ADR 0010: Master System art falls back to the NES, then the Game Boy variant

- Status: Accepted
- Date: 2026-10-03

## Context

A PNG asset can have one variant per platform beside it: `hero.gb.png`,
`hero.nes.png`, `hero.sms.png`. Each target reads its own variant, or the
unsuffixed `hero.png` when there is none (`PlatformAssetPathResolver`). Some
shared art exists only as platform variants: `pilot-player` and `crawler` have a
`.gb.png` and a `.nes.png` but no unsuffixed file. `platformer-landing`,
`oneway-platform`, `runner-projectile`, `actor-contact-lifecycle` and
`world-activation` declare that art, so they failed on `sms` with "Master
System sprite asset file '…' does not exist" (#1118, #1132).

The options were:

- **Add `.sms.png` copies** of the shared art. Every new asset made for Game Boy
  and NES would need a third copy before it builds for `sms`.
- **Fall back to another platform's variant.** The Master System draws sprites
  with 15 colors at once from a 64-color space, so it can show NES art, made in
  the NES palette, and Game Boy art, made in four shades. Master System audio
  already prefers its logs in the same platform order, `sms`, `nes`, then `gb`
  (ADR 0006).

## Decision

On `sms`, a PNG resolves to the first of these that exists: the `.sms` variant,
the requested file, the unsuffixed file, the `.nes` variant, then the `.gb`
variant. The unsuffixed
file comes before the other platforms' variants because it is the art meant for
every target. The art is then planned and quantized like any other `sms` art,
under the color contract of ADR 0005. Game Boy and NES keep resolving only
their own variant or the unsuffixed file.

## Consequences

- Programs whose art exists only as Game Boy or NES variants build for `sms`
  from the same source, and Game Boy and NES ROMs do not change.
- NES art gives `sms` its colors. Game Boy art gives it gray shades, which is
  still readable but plainer; an `.sms.png` variant replaces either when the art
  deserves it.
- The rule covers every PNG the `sms` target reads: sprites, Tiled tileset
  images and the color counts SDK source stages ask for.
