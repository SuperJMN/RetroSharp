namespace RetroSharp.NES.Tests;

/// <summary>
/// vblank_palette_write on the NES, whose palette memory is the 32 entries at $3F00: the backdrop, which the sprite
/// palettes' first entries mirror, takes the color at both places. The cases every target shares come from
/// <see cref="PaletteWriteTests"/>.
/// </summary>
public sealed class NesPaletteWriteTests : PaletteWriteTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    protected override int PaletteBytes => 32;

    protected override (int Entry, int Color) First => (0, 0x16);

    protected override (int Entry, int Color) Second => (0x11, 0x2A);

    protected override (int Entry, int Color) Wrapped => (5, 0x12);

    // $3F10, $3F14, $3F18 and $3F1C are $3F00, $3F04, $3F08 and $3F0C.
    protected override IReadOnlyList<int> Written(IReadOnlyList<int> shown, int entry, int color) =>
        entry % 4 == 0 ? base.Written(base.Written(shown, entry, color), entry ^ 0x10, color) : base.Written(shown, entry, color);
}
