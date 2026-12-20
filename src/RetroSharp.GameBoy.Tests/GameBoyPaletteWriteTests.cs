namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// vblank_palette_write on the Game Boy, whose palette memory is its three palette registers: BGP, OBP0 and OBP1, with
/// entry 3 dropped. The write after the scene activation wraps to OBP0, so the activation's BGP must be the one its
/// upload brings. The cases every target shares come from <see cref="PaletteWriteTests"/>.
/// </summary>
public sealed class GameBoyPaletteWriteTests : PaletteWriteTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    protected override int PaletteBytes => 4;

    protected override (int Entry, int Color) First => (0, 0x1B);

    protected override (int Entry, int Color) Second => (2, 0x6C);

    protected override (int Entry, int Color) Wrapped => (1, 0x93);

    [Fact]
    public void A_write_to_entry_3_is_dropped_and_touches_no_register_after_the_palettes()
    {
        const ushort Wy = 0xFF4A;
        var reference = Target.Run(Program(string.Empty));
        reference.RunFrames(10);

        var run = Target.Run(Program("palette_write(3, 0x55); palette_write(7, 0x55);"));
        run.RunFrames(10);

        Assert.Equal(reference.ShownColors, run.ShownColors);
        Assert.Equal(reference.BusReader!(Wy), run.BusReader!(Wy));
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void A_read_of_entry_3_answers_0()
    {
        var reference = Target.Run(Program(string.Empty));
        reference.RunFrames(10);

        var run = Target.Run(Program("palette_write(0, palette_read(3)); palette_write(1, palette_read(7));"));
        run.RunFrames(10);

        Assert.Equal([0, 0, reference.ShownColors[2]], run.ShownColors);
        Assert.Equal(0, run.Resets);
    }

    private static string Program(string writes) => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_read")]
        extern u8 palette_read(u8 entry);

        [intrinsic("vblank_palette_write")]
        extern void palette_write(u8 entry, u8 color);

        void Main()
        {
            Video.Init();
            {{writes}}
            while (true) { }
        }
        """;
}
