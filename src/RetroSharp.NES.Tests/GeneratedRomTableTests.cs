namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The compiler-generated ROM tables an SDK analyzer declares (the Tiled spawn columns of
/// <c>ActorSlots</c>) and project immutable data use: each is emitted byte for byte and read by one
/// constant-time indexed load whatever its length.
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
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            GeneratedRomTableLookupProgram.Source(columns, includeReturn: true),
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            generatedRomTablesOverride: tables);

        Assert.Equal("nes-mapper-0-current", build.Report.SelectedProfile);
        foreach (var table in tables.Values)
        {
            var address = build.Report.FixedSymbols[table.Label];
            var physicalOffset = 16 + address - 0x8000;
            Assert.Equal(table.Data, build.Rom.AsSpan(physicalOffset, table.Data.Length).ToArray());

            int?[] shape =
            [
                0xA5, null, // LDA index
                0xAA,       // TAX
                0xBD, (byte)address, (byte)(address >> 8), // LDA table,X
            ];
            Assert.Equal(1, CountPattern(build.Rom, shape));
        }
    }

    // A call of a table's function reads the table, so the function is never one body its calls enter, however large
    // the body that stands in for the table (#3819).
    [Fact]
    public void A_function_a_rom_table_stands_for_stays_a_read_of_the_table_at_each_call()
    {
        const string source = """
            u8 table_x(u8 index) => (u8)(index + index + index + index + index + index + index + index + index + index + index + index);

            void Main() {
                u8 index = 1;
                u8 first = table_x(index);
                index += 1;
                u8 second = table_x(index);
                return;
            }
            """;
        var tables = new Dictionary<string, RetroSharp.Sdk.CompilerGeneratedRomTable>(StringComparer.Ordinal)
        {
            ["table_x"] = new("table_x", [5, 6, 7, 8]),
        };

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            generatedRomTablesOverride: tables);

        var choice = Assert.Single(build.Report.SharedBodies, choice => choice.Function == "table_x");
        Assert.False(choice.Shared);
        Assert.Equal(RetroSharp.Sdk.Portable2D.SdkSharedBodies.ReadFromRomTable, choice.Reason);
    }
}
