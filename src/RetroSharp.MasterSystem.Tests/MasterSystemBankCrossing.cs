namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family;
using Xunit;

/// <summary>
/// A test capacity that makes a Master System program banked, with its main program in a code bank,
/// whatever the size of its generated code, and the checks that it did (#1298). A test that needs
/// banked data or banked code compiles with it instead of a filler program sized to today's code,
/// and asserts its own precondition, so that a change can never make it pass without crossing.
/// </summary>
internal static class MasterSystemBankCrossing
{
    /// <summary>The banked layout, with the main program, and everything after it, in code banks.</summary>
    internal static Z80FamilyProgramCapacity MainInCodeBank { get; } = new()
    {
        UnbankedProgramBytes = 0,
        MainStartsInSwitchableBank = true,
    };

    /// <summary>
    /// <see cref="MainInCodeBank"/> with code banks of 256 program bytes, so that a modest program spans several.
    /// </summary>
    internal static Z80FamilyProgramCapacity SmallBanks { get; } = MainInCodeBank with { SwitchableBankProgramBytes = 256 };

    /// <summary>Compiles a Portable2D program with <see cref="MainInCodeBank"/>, or with <paramref name="capacity"/>.</summary>
    internal static MasterSystemCompileResult Compile(
        string source,
        string? directory = null,
        Z80FamilyProgramCapacity? capacity = null,
        MasterSystemProfile? profile = null) =>
        MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
            source,
            capacity ?? MainInCodeBank,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

    /// <summary>The ROM is banked and its first code bank holds code.</summary>
    internal static void AssertMainInCodeBank(MasterSystemCompileResult result)
    {
        Assert.True(result.Rom.Length > 0x8000, $"ROM of {result.Rom.Length} bytes is not banked: the test no longer crosses into banks.");
        var firstCodeBank = result.CodeMap?.FirstCodeBank;
        Assert.True(
            firstCodeBank is { } bank
            && result.Rom.AsSpan(bank * MasterSystemRomBuilder.BankSize, MasterSystemRomBuilder.BankSize).IndexOfAnyExcept((byte)0) >= 0,
            "The first code bank holds no code: the test no longer runs its main program from a code bank.");
    }

    /// <summary>The program's code spans at least <paramref name="banks"/> code banks.</summary>
    internal static void AssertCodeBanks(MasterSystemCompileResult result, int banks)
    {
        var spanned = result.CodeMap?.Symbols().Select(symbol => symbol.Bank).OfType<int>().Distinct().Count() ?? 0;
        Assert.True(
            spanned >= banks,
            $"The program's code spans {spanned} code bank(s), fewer than {banks}: the test no longer crosses the code banks it is about.");
    }
}
