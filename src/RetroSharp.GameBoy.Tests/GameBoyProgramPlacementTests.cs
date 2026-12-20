namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using Xunit;

public sealed class GameBoyProgramPlacementTests
{
    [Fact]
    public void The_cartridge_capacity_keeps_the_program_contiguous_after_the_header()
    {
        var placement = GameBoyProgramPlacement.Mbc1(40_000, switchableProgramBanks: 2, fixedResidentBytes: 1_000);

        Assert.All(
            new[] { 0, GameBoyProgramPlacement.FixedBankCapacityBytes - 1, GameBoyProgramPlacement.FixedBankCapacityBytes, 30_000 },
            offset => Assert.Equal(0x150 + offset, placement.PhysicalStart(offset)));
        Assert.Equal(GameBoyProgramPlacement.FixedBankCapacityBytes + (2 * 0x4000), placement.CapacityBytes);
    }

    // A test capacity (#1298) ends bank 0 early and fills each switchable bank only partly; every
    // slice still starts its bank, so the CPU window sees it where the linker addressed it.
    [Fact]
    public void A_lowered_capacity_starts_each_slice_at_the_start_of_its_bank()
    {
        var placement = GameBoyProgramPlacement.Mbc1(
            programBytes: 700,
            switchableProgramBanks: 3,
            fixedResidentBytes: 94,
            fixedBankProgramBytes: 100,
            switchableBankProgramBytes: 256);

        Assert.Equal(100 + (3 * 256), placement.CapacityBytes);
        Assert.Equal(
            [(0, 0, 100), (1, 100, 256), (2, 356, 256), (3, 612, 88)],
            placement.Slices().Select(slice => (slice.Bank, slice.ProgramOffset, slice.Length)));
        Assert.Equal(0x150 + 99, placement.PhysicalStart(99));
        Assert.Equal(0x4000, placement.PhysicalStart(100));
        Assert.Equal(0x8003, placement.PhysicalStart(359));
        Assert.Equal(1, placement.ContiguousBytesFrom(99));
        Assert.Equal(253, placement.ContiguousBytesFrom(359));
    }

    // With small test banks the data after the code starts a whole bank of its own, so a table is
    // never split at a small bank's end.
    [Fact]
    public void Data_after_small_code_banks_fills_whole_banks()
    {
        var placement = GameBoyProgramPlacement.Mbc1(
            programBytes: 400 + 20_000,
            switchableProgramBanks: 4,
            fixedResidentBytes: 94,
            fixedBankProgramBytes: 100,
            switchableBankProgramBytes: 256,
            inlineDataStart: 400);

        Assert.Equal(
            [(0, 0, 100), (1, 100, 256), (2, 356, 44), (3, 400, 0x4000), (4, 400 + 0x4000, 20_000 - 0x4000)],
            placement.Slices().Select(slice => (slice.Bank, slice.ProgramOffset, slice.Length)));
        Assert.Equal(3 * 0x4000, placement.PhysicalStart(400));
        Assert.Equal((4 * 0x4000) + 5, placement.PhysicalStart(400 + 0x4000 + 5));
        Assert.Equal(44, placement.ContiguousBytesFrom(356));
        Assert.Equal(0x4000, placement.ContiguousBytesFrom(400));
        Assert.Equal(100 + (2 * 256) + (2 * 0x4000), placement.CapacityBytes);
    }
}
