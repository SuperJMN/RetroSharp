namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesSymbolFileProjectionTests
{
    [Fact]
    public void Projection_is_complete_deterministic_and_mcp_compatible()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                i16 playerX = 0;
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(156, 0, 20);
                Camera.Apply();
            }
            """;
        var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var first = NesSymbolFileProjection.Serialize(result);
        var second = NesSymbolFileProjection.Serialize(result);
        var symbols = SymbolFileProjection.ParseSymbols(first);

        Assert.Equal(first, second);
        Assert.EndsWith("\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', first);
        Assert.Equal(
            ExpectedSymbols(result).OrderBy(symbol => symbol.Key, StringComparer.Ordinal),
            symbols.OrderBy(symbol => symbol.Key, StringComparer.Ordinal));

        var addresses = symbols.ToDictionary(symbol => symbol.Key, symbol => symbol.Value.Address, StringComparer.Ordinal);
        Assert.Equal(result.RamAddress("camera.X"), addresses["camera.X"]);
        Assert.Equal(NesRuntimeMemoryLayout.Interrupts.FramePending, addresses["interrupts.FramePending"]);
        Assert.Equal(0x0400, addresses["WorldPack.VisualSlot0"]);
        Assert.Equal(
            Assert.Single(result.Report.UserVariables, variable => variable.Name == "playerX").Address,
            addresses["playerX"]);
    }

    // The memory symbols in no bank, the libraries' among them, and where Main and each copy of a function begin, in its bank.
    private static Dictionary<string, DebuggerSymbol> ExpectedSymbols(NesRomBuildResult result)
    {
        var symbols = NesRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.Report.Libraries.RamSymbols)
            .Concat(result.Report.RuntimeRegions.Select(
                region => (Name: region.Name, Address: region.Start)))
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

public sealed class NesFunctionEntrySymbolTests : FunctionEntrySymbolTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override TargetBuild BuildInSmallBanks(string source)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(
            source,
            mmc3PrgBankCount: 64,
            programCapacity: NesBankCrossing.SmallR6Banks);
        NesBankCrossing.AssertProgramBanks(build, banks: 2);
        return NesUnderTest.Of(build);
    }
}
