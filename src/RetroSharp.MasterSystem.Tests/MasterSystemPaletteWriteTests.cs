namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>
/// vblank_palette_write on the Master System, whose palette memory is its 32 CRAM entries of %00BBGGRR. The second write
/// is the border entry, the first sprite entry, which every scene activation loads. The cases every target shares come
/// from <see cref="PaletteWriteTests"/>.
/// </summary>
public sealed class MasterSystemPaletteWriteTests : PaletteWriteTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    protected override int PaletteBytes => 32;

    protected override (int Entry, int Color) First => (0, 0x03);

    protected override (int Entry, int Color) Second => (16, 0x30);

    protected override (int Entry, int Color) Wrapped => (5, 0x0C);
}

/// <summary>
/// vblank_palette_write on the Game Gear, whose palette memory is its 64 CRAM bytes, two to an entry: GGGGRRRR, then
/// ----BBBB. The program writes both bytes of entry 1, which shows as one color.
/// </summary>
public sealed class GameGearPaletteWriteTests : PaletteWriteTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    protected override int PaletteBytes => 64;

    protected override (int Entry, int Color) First => (2, 0x0F);

    protected override (int Entry, int Color) Second => (3, 0x0F);

    protected override (int Entry, int Color) Wrapped => (10, 0xF0);

    // Shown colors are the 32 entries as words: the even byte is the low one.
    protected override int Byte(IReadOnlyList<int> shown, int entry) =>
        entry % 2 == 0 ? shown[entry / 2] & 0xFF : shown[entry / 2] >> 8;

    protected override IReadOnlyList<int> Written(IReadOnlyList<int> shown, int entry, int color) =>
        base.Written(shown, entry / 2, entry % 2 == 0 ? (shown[entry / 2] & 0xF00) | color : (shown[entry / 2] & 0xFF) | ((color & 0x0F) << 8));
}
