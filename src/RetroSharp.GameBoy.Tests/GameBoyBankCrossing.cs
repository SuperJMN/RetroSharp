namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Z80Family;
using Xunit;

/// <summary>
/// Test capacities that make a Game Boy program cross banks whatever the size of its generated
/// code, and the checks that it did (#1298). A test that needs code or data in a switchable bank
/// compiles with one of these instead of a filler program sized to today's code, and asserts its
/// own precondition, so that a change can never make it pass without crossing.
/// </summary>
internal static class GameBoyBankCrossing
{
    /// <summary>The program bytes each switchable bank holds in <see cref="SmallBanks"/>.</summary>
    internal const int SmallBankBytes = 256;

    /// <summary>The program bytes each switchable bank holds in <see cref="DataBanks"/>.</summary>
    internal const int DataBankBytes = 4096;

    private const string Mbc1Profile = "gb-simple-mbc1-current";

    /// <summary>An MBC1 cartridge, with the program in bank 0: for tests about banked data, not banked code.</summary>
    internal static Z80FamilyProgramCapacity Mbc1 { get; } = new() { UnbankedProgramBytes = 0 };

    /// <summary>An MBC1 cartridge whose main program, and everything emitted after it, runs from bank 1.</summary>
    internal static Z80FamilyProgramCapacity MainInBank1 { get; } = Mbc1 with { MainStartsInSwitchableBank = true };

    /// <summary>
    /// <see cref="MainInBank1"/> with switchable banks of <see cref="SmallBankBytes"/> program bytes,
    /// so that a modest program spans several banks.
    /// </summary>
    internal static Z80FamilyProgramCapacity SmallBanks { get; } = MainInBank1 with { SwitchableBankProgramBytes = SmallBankBytes };

    /// <summary>
    /// <see cref="MainInBank1"/> with switchable banks of <see cref="DataBankBytes"/> program bytes,
    /// so that a few kilobytes of read-only data outgrow the program tail and move to data banks,
    /// as a large program's would.
    /// </summary>
    internal static Z80FamilyProgramCapacity DataBanks { get; } = MainInBank1 with { SwitchableBankProgramBytes = DataBankBytes };

    /// <summary>Compiles a Portable2D program, like <see cref="GameBoyRomCompiler.CompileSource"/>, with a test capacity.</summary>
    internal static GameBoyRomBuildResult Compile(
        string source,
        Z80FamilyProgramCapacity capacity,
        string? baseDirectory = null) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory, programCapacity: capacity);

    /// <summary>The build selected the MBC1 cartridge.</summary>
    internal static void AssertMbc1(GameBoyRomBuildResult build) =>
        Assert.True(
            build.Report.SelectedProfile == Mbc1Profile && build.Rom[0x147] == 0x01,
            $"The build selected {build.Report.SelectedProfile}, not MBC1: the test no longer crosses into a switchable bank.");

    /// <summary>The program spans bank 0 and at least <paramref name="switchableBanks"/> switchable banks.</summary>
    internal static void AssertProgramBanks(GameBoyRomBuildResult build, int switchableBanks)
    {
        AssertMbc1(build);
        var placement = build.Report.ProgramPlacement
                        ?? throw new InvalidOperationException("The Game Boy build report has no program placement.");
        Assert.True(
            placement.SwitchableProgramBanks >= switchableBanks,
            $"The program spans {placement.SwitchableProgramBanks} switchable bank(s), fewer than {switchableBanks}: the test no longer crosses the program banks it is about.");
    }

    /// <summary>Every switchable program bank the layout reserves holds program bytes: none is left empty.</summary>
    internal static void AssertFillsEveryProgramBank(GameBoyProgramPlacement placement) =>
        Assert.All(
            Enumerable.Range(1, placement.SwitchableProgramBanks),
            bank => Assert.True(
                placement.Slices().Any(slice => slice.Bank == bank && slice.Length > 0),
                $"The layout reserves {placement.SwitchableProgramBanks} tail banks and the program leaves bank {bank} empty."));

    /// <summary>The program flow runs from a switchable bank now.</summary>
    internal static void AssertRunsInSwitchableBank(GameBoyTestCpu cpu)
    {
        var bank = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        Assert.True(
            bank >= 1,
            $"The program flow runs from bank {bank}: the test no longer runs its code from a switchable bank.");
    }

    /// <summary>The segment <paramref name="owner"/> sits in a data bank after every program bank.</summary>
    internal static void AssertDataBankedApartFromProgram(GameBoyRomBuildResult build, string owner)
    {
        AssertMbc1(build);
        var programBanks = build.Report.ProgramPlacement!.SwitchableProgramBanks;
        Assert.True(
            build.Report.Segments.Any(segment => segment.Owner == owner && segment.Bank > programBanks),
            $"{owner} is not in a data bank after the {programBanks} program bank(s): the test no longer reads banked data from another bank.");
    }

    /// <summary>
    /// Since the ROM bank write at <paramref name="fromWrite"/>, the running program selected a data
    /// bank after every program bank: it read its data from a bank other than its code's.
    /// </summary>
    internal static void AssertSelectedDataBanks(GameBoyTestCpu cpu, GameBoyRomBuildResult build, int fromWrite)
    {
        var programBanks = build.Report.ProgramPlacement!.SwitchableProgramBanks;
        var selects = cpu.RomBankWrites.Skip(fromWrite).Count(write => write.SelectedBank > programBanks);
        Assert.True(
            selects > 0,
            "The program selected no data bank while it ran: the test no longer reads its data from another bank.");
    }

    /// <summary>
    /// Every ROM bank write from the switchable window selects the bank that code runs from, so
    /// no write switches the running code away: the others come from the fixed bank. An inline
    /// audio operation in a switchable bank re-selects that bank after it.
    /// </summary>
    internal static void AssertBankWritesKeepTheRunningCode(GameBoyTestCpu cpu)
    {
        var running = 1;
        foreach (var write in cpu.RomBankWrites)
        {
            Assert.True(
                write.ProgramCounter < 0x4000 || write.SelectedBank == running,
                $"Code at ${write.ProgramCounter:X4} in bank {running} selected bank {write.SelectedBank}, switching itself away.");
            running = write.SelectedBank;
        }
    }

    /// <summary>The program flow entered at least <paramref name="banks"/> different switchable program banks.</summary>
    internal static void AssertEnteredProgramBanks(GameBoyTestCpu cpu, GameBoyRomBuildResult build, int banks)
    {
        var placement = build.Report.ProgramPlacement!;
        var entered = cpu.RomBankWrites
            .Select(write => (int)write.SelectedBank)
            .Where(bank => bank >= 1 && bank <= placement.SwitchableProgramBanks)
            .Distinct()
            .Count();
        Assert.True(
            entered >= banks,
            $"The program flow entered {entered} switchable program bank(s), fewer than {banks}: the test no longer crosses program banks.");
    }
}
