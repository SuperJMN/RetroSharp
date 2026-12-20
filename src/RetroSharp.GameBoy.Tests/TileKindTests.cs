namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Game-defined tile kinds on the Game Boy as on every other target (<see cref="TileKindPrograms"/>), and
/// Scene.TileFlagsAt, which only the Game Boy has, keeps answering the collision flags alone.
/// </summary>
public sealed class TileKindTests
{
    public static TheoryData<string> Cases => TileKindPrograms.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tile_kind_program_leaves_its_values(string name) =>
        TileKindPrograms.Assert(TileKindPrograms.Named(name), (source, directory) => GameBoyCodegenRun.Run(Compile(source, directory)));

    [Fact]
    public void A_world_read_through_the_world_pack_keeps_its_kinds()
    {
        var build = Compile(TileKindPrograms.TallWorldGame, TileKindPrograms.TallWorldDirectory);
        Assert.True(build.Report.FixedSymbols.ContainsKey(TileKindPrograms.PackedCollisionLookup),
            "The tall scene is no longer read through the scene pack's collision lookup, so the test does not exercise it.");
        Assert.True(build.Report.FixedSymbols.ContainsKey(TileKindPrograms.CompiledCollisionAddress),
            "The tall scene has no compiled collision plane any more, so the rows of the test's walk are not read from one in place.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(30);

        TileKindPrograms.AssertWorldValues("Game Boy", name => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8));
    }

    // Code that runs from a switchable bank walks the plane, which another bank holds, and goes on in its own bank: the
    // walk gives the bank it found back on every way out.
    [Fact]
    public void A_walk_over_the_compiled_plane_from_a_switchable_bank_gives_that_bank_back()
    {
        var build = GameBoyBankCrossing.Compile(TileKindPrograms.TallWorldGame, GameBoyBankCrossing.MainInBank1, TileKindPrograms.TallWorldDirectory);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        Assert.True(build.Report.FixedSymbols.ContainsKey(TileKindPrograms.CompiledCollisionAddress),
            "The tall scene has no compiled collision plane any more, so the test's walks do not read one in place.");
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "worldpack:default");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(30);

        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);
        TileKindPrograms.AssertWorldValues("Game Boy", name => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8));
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.Equal(0, cpu.ResetCount);
    }

    // A world wider than 256 columns is read as a word column: the kinds at the columns from the 256th are the world's,
    // not those of the columns a byte would name, and the cell past the last column has none.
    [Fact]
    public void A_world_wider_than_256_columns_keeps_its_kinds_past_the_256th()
    {
        var build = Compile(TileKindPrograms.WideWorldGame, TileKindPrograms.WideWorldDirectory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(30);

        TileKindPrograms.AssertWorldValues("Game Boy", name => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8), TileKindPrograms.WideWorldValues);
    }

    // The worlds activate: the wide one answers its kinds past the 256th column, and the narrow one that follows it
    // answers none where its own columns have none, whatever the wide one held there.
    [Fact]
    public void A_wide_world_activates_and_answers_its_kinds_past_the_256th_column_and_a_narrower_one_after_it_its_own()
    {
        var run = GameBoyCodegenRun.Run(
            Compile(TileKindPrograms.WideThenNarrowGame, TileKindPrograms.WideAndNarrowWorldDirectory),
            maxInstructions: 50_000_000,
            displayTimed: true);

        run.AssertValues(TileKindPrograms.WideThenNarrowValues);
    }

    [Fact]
    public void World_tile_flags_at_answers_the_flags_without_the_kind()
    {
        var run = GameBoyCodegenRun.Run(Compile(
            """
            enum TileKind { None, Mud, Wind }

            void Main()
            {
                Scene.Load("kinds.tmj");
                i16 mud = Scene.TileFlagsAt(0, 16);
                i16 wind = Scene.TileFlagsAt(8, 8);
                u8 done = 1;
                while (true) { }
            }
            """,
            TileKindPrograms.WorldDirectory));

        run.AssertValues("mud=1 wind=0");
    }

    private static GameBoyRomBuildResult Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
}
