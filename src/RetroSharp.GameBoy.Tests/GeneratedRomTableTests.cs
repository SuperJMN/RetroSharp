namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The compiler-generated ROM tables an SDK analyzer declares (the Tiled spawn columns of
/// <c>ActorSlots</c>), project immutable data and const arrays use: each is emitted byte for byte, read by one
/// constant-time indexed load whatever its length, and a banked table restores the bank the program
/// sees after the read.
/// </summary>
public sealed class GeneratedRomTableTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(240)]
    public void A_generated_rom_table_is_emitted_exactly_and_read_by_one_indexed_load(int recordCount)
    {
        var columns = GeneratedRomTableLookupProgram.Columns(recordCount);
        var tables = GeneratedRomTableLookupProgram.Tables(columns);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            GeneratedRomTableLookupProgram.Source(columns, includeReturn: false),
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            generatedRomTablesOverride: tables);

        Assert.Equal("gb-rom-only-current", build.Report.SelectedProfile);
        foreach (var table in tables.Values)
        {
            var segment = Assert.Single(
                build.Report.Segments,
                candidate => candidate.Owner == $"generated-rom-table:{table.FunctionName}");
            Assert.Equal(table.Data, build.Rom.AsSpan(segment.PhysicalStart, table.Data.Length).ToArray());

            // The constant-time lookup from the index in A, however A came to hold it: the contract is
            // one indexed read of this table, not how the index was loaded.
            int?[] shape =
            [
                0x5F,             // LD E,A
                0x16, 0x00,       // LD D,0
                0x21, (byte)segment.CpuAddress, (byte)(segment.CpuAddress >> 8), // LD HL,table
                0x19,             // ADD HL,DE
                0x7E,             // LD A,(HL)
            ];
            Assert.Equal(1, CountPattern(build.Rom, shape));
        }
    }

    [Fact]
    public void A_banked_rom_table_lookup_restores_the_actual_visible_bank()
    {
        var table = new CompilerGeneratedRomTable("lookup", [0x10, 0x20, 0x30, 0x40]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            ProgramThatReadsLookup(),
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            generatedRomTablesOverride: new Dictionary<string, CompilerGeneratedRomTable>(StringComparer.Ordinal)
            {
                ["lookup"] = table,
            },
            programCapacity: GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, $"read-only:{table.Label}");
        var segment = Assert.Single(
            build.Report.Segments,
            candidate => candidate.Owner == $"read-only:{table.Label}");
        Assert.True(segment.Bank > 0);
        Assert.True(segment.CpuAddress + table.Data.Length <= 0x8000);

        var helper = FindGeneratedTableReadHelper(build.Rom, segment.CpuAddress);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);

        var result = cpu.RunFarReadSubroutine(helper, bank: 2, address: 0x4000);

        Assert.Equal(0x30, result.Data);
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.Contains(cpu.RomBankWrites, write => write.SelectedBank == segment.Bank);
        Assert.Equal(3, cpu.RomBankWrites[^1].SelectedBank);
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    [Fact]
    public void A_const_array_stays_in_the_fixed_bank_and_is_read_in_place_where_other_read_only_data_is_banked()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            """
            const u8 Steps[] = [3, 5, 7, 9];

            void Main() {
                Video.Init();
                Scene.Column(0, 0, 4);
                Scene.Column(1, 0, 4);
                Scene.Column(2, 0, 4);
                Scene.Flags(0, 0, 1);
                Scene.Flags(1, 0, 1);
                Scene.Flags(2, 0, 1);
                Scene.Map(3, 11, 2);
                Camera.Init(3, 11, 2);
                u8 i = 2;
                u8 step = Steps[i];
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:tile_data");

        var steps = Assert.Single(build.Report.Segments, candidate => candidate.Owner.EndsWith("_Steps", StringComparison.Ordinal));
        Assert.Equal([3, 5, 7, 9], build.Rom.AsSpan(steps.PhysicalStart, 4).ToArray());
        Assert.True(steps.Bank == 0 && steps.CpuAddress < 0x4000, $"Steps sits at bank {steps.Bank}, ${steps.CpuAddress:X4}, outside the fixed bank.");
        int?[] inPlaceRead =
        [
            0x5F,             // LD E,A
            0x16, 0x00,       // LD D,0
            0x21, (byte)steps.CpuAddress, (byte)(steps.CpuAddress >> 8), // LD HL,Steps
            0x19,             // ADD HL,DE
            0x7E,             // LD A,(HL)
        ];
        Assert.Equal(1, CountPattern(build.Rom, inPlaceRead));

        // The report still gives the program's world data, after the table, its own bytes.
        Assert.Contains(build.Report.Segments, segment => segment.Owner == "map-data:default");
        var ordered = build.Report.Segments.OrderBy(segment => segment.PhysicalStart).ToArray();
        Assert.All(
            ordered.Zip(ordered.Skip(1)),
            pair => Assert.True(
                pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart,
                $"{pair.First.Owner} overlaps {pair.Second.Owner}"));
    }

    private static string ProgramThatReadsLookup() =>
        """
        inline u8 lookup(u8 index) => index;

        void Main() {
            Video.Init();
            u8 value = 0;
            u8 slot = 2;
            value = lookup(slot);
            while (true) {
                Video.WaitVBlank();
            }
        }
        """;

    private static ushort FindGeneratedTableReadHelper(byte[] rom, ushort tableAddress)
    {
        var loadTable = new byte[] { 0x21, (byte)tableAddress, (byte)(tableAddress >> 8) };
        var loadTableOffset = IndexOfSequence(rom.AsSpan(0, 0x4000), loadTable);
        Assert.True(loadTableOffset >= 0, $"Could not find LD HL,${tableAddress:X4} in fixed bank.");
        for (var offset = loadTableOffset; offset >= Math.Max(0, loadTableOffset - 24); offset--)
        {
            if (rom[offset] == 0x5F)
            {
                return (ushort)offset;
            }
        }

        throw new InvalidOperationException($"Could not find generated table helper entry before LD HL,${tableAddress:X4}.");
    }
}
