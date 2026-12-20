namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoySymbolFileProjectionTests
{
    [Fact]
    public void Projection_is_complete_deterministic_and_mcp_compatible()
    {
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { i16 playerX = 0; }");

        var first = GameBoySymbolFileProjection.Serialize(result);
        var second = GameBoySymbolFileProjection.Serialize(result);
        var symbols = SymbolFileProjection.ParseSymbols(first);

        Assert.Equal(first, second);
        Assert.EndsWith("\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', first);
        Assert.Equal(
            ExpectedSymbols(result).OrderBy(symbol => symbol.Key, StringComparer.Ordinal),
            symbols.OrderBy(symbol => symbol.Key, StringComparer.Ordinal));

        var addresses = symbols.ToDictionary(symbol => symbol.Key, symbol => symbol.Value.Address, StringComparer.Ordinal);
        Assert.Equal(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, addresses["banking.ActualVisibleBank"]);
        Assert.Equal(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount, addresses["runtime.GameplayTickCount"]);
        Assert.DoesNotContain("camera.XLow", addresses.Keys);
        Assert.DoesNotContain("packed camera.AudioTickCount", addresses.Keys);
        Assert.Equal(
            Assert.Single(result.Report.UserVariables, variable => variable.Name == "playerX").Address,
            addresses["playerX"]);
    }

    [Fact]
    public void Symbol_file_and_runtime_abi_include_only_reserved_library_ram_blocks()
    {
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """);

        var symbols = SymbolFileProjection.ParseSymbols(GameBoySymbolFileProjection.Serialize(result));
        var addresses = symbols.ToDictionary(symbol => symbol.Key, symbol => symbol.Value.Address, StringComparer.Ordinal);
        Assert.Equal(result.RamAddress("camera.XLow"), addresses["camera.XLow"]);
        Assert.DoesNotContain("packed camera.AudioTickCount", addresses.Keys);
        Assert.DoesNotContain("tile changes.Count", addresses.Keys);

        using var abi = System.Text.Json.JsonDocument.Parse(GameBoyRuntimeAbiProjection.Serialize(result));
        var ranges = abi.RootElement.GetProperty("ranges").EnumerateArray().ToArray();
        Assert.Contains(ranges, range =>
            range.GetProperty("id").GetString() == "RetroSharp.Portable2D.camera"
            && range.GetProperty("name").GetString() == "camera");
        var abiAddresses = abi.RootElement.GetProperty("addresses").EnumerateArray().ToArray();
        Assert.Contains(abiAddresses, item =>
            item.GetProperty("domain").GetString() == "RetroSharp.Portable2D"
            && item.GetProperty("name").GetString() == "camera.XLow"
            && item.GetProperty("owner").GetString() == "RetroSharp.Portable2D.camera");
    }

    // The memory symbols in no bank, and where Main and each copy of a function begin, in its bank.
    private static Dictionary<string, DebuggerSymbol> ExpectedSymbols(GameBoyRomBuildResult result)
    {
        var symbols = GameBoyRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.Report.LibraryRamSymbols)
            .Concat(result.Report.UserVariables.Select(
                variable => (Name: variable.Name, Address: variable.Address)))
            .Distinct()
            .ToDictionary(symbol => symbol.Name, symbol => new DebuggerSymbol(null, symbol.Address), StringComparer.Ordinal);
        foreach (var entry in result.Report.FunctionEntries)
        {
            symbols.Add(entry.Name, new DebuggerSymbol(entry.Bank, entry.Address));
        }

        return symbols;
    }
}

public sealed class GameBoyFunctionEntrySymbolTests : FunctionEntrySymbolTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override TargetBuild BuildInSmallBanks(string source)
    {
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        return GameBoyUnderTest.Of(build);
    }
}
