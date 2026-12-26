namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemSymbolFileProjectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Projection_is_complete_deterministic_and_mcp_compatible(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            struct Stats { u8 hp; u16 xp; }
            void Main()
            {
                i16 playerX = 0;
                Stats hero;
                hero.hp = 5;
                hero.xp = 100;
                u8 bag[2];
                bag[0] = hero.hp;
                bag[1] = 1;
                playerX = (i16)hero.xp;
            }
            """,
            profile: profile);

        var first = MasterSystemSymbolFileProjection.Serialize(result);
        var second = MasterSystemSymbolFileProjection.Serialize(result);
        var symbols = SymbolFileProjection.ParseSymbols(first);

        Assert.Equal(first, second);
        Assert.EndsWith("\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', first);
        Assert.Equal(
            ExpectedSymbols(result).OrderBy(symbol => symbol.Key, StringComparer.Ordinal),
            symbols.OrderBy(symbol => symbol.Key, StringComparer.Ordinal));

        var addresses = symbols.ToDictionary(symbol => symbol.Key, symbol => checked((ushort)symbol.Value.Address), StringComparer.Ordinal);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.Interrupts.FramePending, addresses["interrupts.FramePending"]);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.UserStorage.Start, addresses["UserStorage"]);
        Assert.Equal(
            Assert.Single(result.UserVariables, variable => variable.Name == "playerX").Address,
            addresses["playerX"]);
        Assert.Equal(
            Assert.Single(result.UserVariables, variable => variable.Name == "hero.hp").Address,
            addresses["hero.hp"]);
        Assert.Equal(
            Assert.Single(result.UserVariables, variable => variable.Name == "bag[0]").Address,
            addresses["bag[0]"]);
        var functions = result.CodeMap!.FunctionEntries().Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            addresses.Where(symbol => !functions.Contains(symbol.Key)).ToDictionary(StringComparer.Ordinal),
            MasterSystemSymbolFileProjection.Symbols(result));
    }

    // The memory symbols in no bank, and where Main and each copy of a function begin, in its bank.
    private static Dictionary<string, DebuggerSymbol> ExpectedSymbols(MasterSystemCompileResult result)
    {
        var symbols = MasterSystemRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.UserVariables.Select(
                variable => (Name: variable.Name, Address: variable.Address)))
            .Distinct()
            .ToDictionary(symbol => symbol.Name, symbol => new DebuggerSymbol(null, symbol.Address), StringComparer.Ordinal);
        foreach (var entry in result.CodeMap!.FunctionEntries())
        {
            symbols.Add(entry.Name, new DebuggerSymbol(entry.Bank, entry.Address));
        }

        return symbols;
    }
}

public sealed class MasterSystemFunctionEntrySymbolTests : FunctionEntrySymbolTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    internal override TargetBuild BuildInSmallBanks(string source)
    {
        var build = MasterSystemBankCrossing.Compile(source, capacity: MasterSystemBankCrossing.SmallBanks);
        MasterSystemBankCrossing.AssertMainInCodeBank(build);
        return MasterSystemUnderTest.MasterSystem.Of(build);
    }
}
