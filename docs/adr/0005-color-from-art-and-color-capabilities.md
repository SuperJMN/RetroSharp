# ADR 0005: Color comes from the art; targets declare color capabilities

- Status: Accepted
- Date: 2026-10-02

## Context

Game Boy and NES both have four-color palettes and 2bpp tiles, so shared code
grew around those numbers: the palette validator required four colors, the
Portable2D plugin capped a sprite at two palette slots, and the canonical tile
generator reduced tilesets to four luminance tones. The Master System has two
16-color palettes, 4bpp tiles, and sprites that always draw from a palette the
background can also use. `Target2DCapabilities` described palettes only as slot
counts, and `docs/ArchitectureOverview.md` called palette declarations "target
color values" although the code accepted logical tones 0..3.

Converting RGB art into palettes already lives in target code: Game Boy maps
luminance to shades, and NES matches colors by frequency and nearest hardware
color, then packs sprite and background palettes into slots.

## Decision

1. **Color comes from the art.** The portable color contract is the RGB of the
   resources (PNG and Tiled tilesets). Each target derives its hardware
   palettes from that RGB through a target-neutral palette plan; targets only
   project the plan onto their hardware. There is no new public API and no
   explicit RGB control; a separate issue opens only if a real need appears.
2. **Palette declarations stay logical.** `Palette.Background(slot, c0..c3)`
   and `Palette.Sprite(...)` name `SdkLogicalPalette.ToneCount` (four) logical
   tones, darkest last, on every target. A target with more colors per palette
   projects them onto a four-entry ramp, as NES already does. The four-tone
   count is a portable contract, not a hardware assumption, and shared code
   names it instead of repeating the literal.
3. **Targets declare color capabilities.** `Target2DCapabilities.Color`
   (`TargetColorCapabilities`) is required and gives:
   - colors per hardware palette;
   - bits per pixel;
   - the color space entries come from;
   - the transparent sprite index;
   - whether sprites draw from a palette the background can also use;
   - how many logical palette slots one sprite asset may span;
   - how many hardware palettes background tiles and sprites can select;
   - whether every background palette shows one common color at entry 0.

   Shared validation reads these limits instead of fixed numbers. A target
   whose palettes hold fewer colors than the logical tones rejects palette
   declarations, and a sprite asset's `maxPaletteSlots` is checked against the
   target once it is known.

| Target | Colors per palette | Bits per pixel | Color space | Sprites share background palettes | Palette slots per sprite | Background / sprite palettes | Common entry 0 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Game Boy | 4 | 2 | four gray levels | no | 2 | 1 / 2 | no |
| NES | 4 | 2 | 64-entry master palette | no | 2 | 4 / 4 | yes |
| Master System | 16 | 4 | RGB 2-2-2 | yes | 4 | 2 / 1 | no |

All three use index 0 for transparent sprite pixels.

## Consequences

- Shared code assumes neither four colors per palette nor 2bpp. Portable2D's
  palette binder reads the four-tone count from `SdkLogicalPalette.ToneCount`
  (#3424).
  An omitted `maxPaletteSlots` still defaults to two slots. The canonical
  tile generator takes its tone count from the caller, and the Portable2D
  plugin leaves the sprite palette-slot limit to the target.
- Game Boy and NES produce the same ROMs; their declared values are the ones
  their code already used.
- The neutral palette plan (`PalettePlan`, #1053) profiles resource colors, groups compatible
  sets into slots by these capabilities, and quantizes with a typed diagnostic
  when they do not fit; a target may turn a diagnostic into an error. Game Boy (#1054) and NES (#1055) then replace their local RGB
  derivation with a projection of that plan, and Master System projects the
  same plan onto its 16-color palettes.
- Explicit palette declarations keep overriding derived colors in their
  slots.

## Considered alternatives

### Explicit RGB palette API

Letting source declare RGB palettes would give authors exact control on
16-color targets, but every program would carry per-target color tables and
the same source would no longer build everywhere unchanged. Rejected until a
concrete need appears.

### Widen palette declarations to the target's color count

Accepting 16-entry declarations on Master System would make palette
declarations target-specific. Rejected; derived palettes already give
16-color targets their full range from the art.
