namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The capacity report of a Master System backend profile: what every target's report shows
/// (<see cref="CapacityReportTests"/>), and what this report alone names, its profile and ROM.
/// </summary>
public abstract class MasterSystemFamilyCapacityReportTests : CapacityReportTests
{
    internal abstract MasterSystemProfile Profile { get; }

    internal override string TargetName => Profile.DisplayName;

    internal override CapacityReading Capacity(string source, string? directory = null)
    {
        var report = MasterSystemCapacityReportProjection.Create(Compile(source, directory), Profile);
        return new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings);
    }

    internal override CapacityReading CapacityWithUserRam(string source, int? userLocalsBytes = null, int? userStorageBytes = null, string? directory = null)
    {
        var result = MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
            source,
            new RetroSharp.Z80Family.Z80FamilyProgramCapacity
            {
                UserLocalsBytes = userLocalsBytes,
                UserStorageBytes = userStorageBytes,
            },
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: Profile);
        var report = MasterSystemCapacityReportProjection.Create(result, Profile);
        return new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings);
    }

    [Fact]
    public void A_pool_past_user_locals_compiles_into_user_storage_and_reads_every_slot_back()
    {
        var result = Compile(ActorSlotsStorageCases.LargePoolRuntimeProgram(), null);
        var report = MasterSystemCapacityReportProjection.Create(result, Profile);

        var storage = Assert.IsType<UserLocalsCapacity>(report.UserStorage);
        Assert.Equal(2, storage.Breakdown.Pools.Count);
        Assert.True(storage.UsedBytes > MasterSystemRuntimeMemoryLayout.UserLocals.Length, "The pools must exceed the user-locals reserve.");
        Assert.All(
            result.UserVariables.Where(variable =>
                variable.Name.StartsWith("crates.", StringComparison.Ordinal)
                || variable.Name.StartsWith("extra.", StringComparison.Ordinal)
                || variable.Name.StartsWith("marks[", StringComparison.Ordinal)),
            variable => Assert.True(MasterSystemRuntimeMemoryLayout.UserStorage.Contains(variable.Address), $"Storage variable '{variable.Name}' at ${variable.Address:X4} must live in {Profile.DisplayName} user-storage."));

        ITargetUnderTest target = Profile == MasterSystemProfile.GameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
        target.RunToDone(ActorSlotsStorageCases.LargePoolRuntimeProgram())
            .AssertValues($"mismatches=0 checksum={ActorSlotsStorageCases.LargePoolExpectedChecksum}");
    }

    [Fact]
    public void Report_names_its_profile_rom_and_the_reserve_it_binds_on()
    {
        var result = Compile(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SampleSlots), ActorSlotsStorageCases.SampleDirectory);

        var report = MasterSystemCapacityReportProjection.Create(result, Profile);

        Assert.Equal(MasterSystemCapacityReportProjection.Schema, report.Schema);
        Assert.Equal(Profile.Id, report.Target);
        Assert.Equal(result.Rom.Length, report.RomSizeBytes);
        Assert.Equal(
            result.Rom.Length > 0x8000 ? MasterSystemCapacityReportProjection.SegaMapperProfile : MasterSystemCapacityReportProjection.RomOnlyProfile,
            report.SelectedProfile);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.UserLocals.Length, report.Locals.CapacityBytes);
        var storage = Assert.IsType<UserLocalsCapacity>(report.UserStorage);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.UserStorage.Length - (result.UserStorageRange.Start - MasterSystemRuntimeMemoryLayout.UserStorage.Start), storage.CapacityBytes);
        Assert.Equal([CapacityResources.UserLocalsName, CapacityResources.UserStorageName], report.Resources.Select(resource => resource.Name));
        Assert.Equal(CapacityResources.UserLocalsName, report.BindingConstraint.Name);
        Assert.Contains(Profile.DisplayName, report.BindingConstraint.Message, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(MasterSystemCapacityReportProjection.Serialize(report));
        var pool = Assert.Single(json.RootElement.GetProperty("userStorage").GetProperty("breakdown").GetProperty("pools").EnumerateArray());
        Assert.Equal(ActorSlotsStorageCases.Pool, pool.GetProperty("name").GetString());
        Assert.Equal(ActorSlotsStorageCases.SampleSlots, pool.GetProperty("slots").GetInt32());
    }

    // A library's RAM blocks come out of the start of user storage: the reports show each under the library that
    // reserved it, user storage starts after them, and the debugger symbols name them.
    [Fact]
    public void Library_ram_shows_under_its_library_and_user_storage_starts_after_it()
    {
        const string sample = "samples/scrolling-hud";
        var plain = Compile("void Main() { while (true) { } }", null);
        var hud = Compile(File.ReadAllText(TestRepository.Path($"{sample}/scrolling-hud.rcs")), TestRepository.Path(sample));

        var plainReport = MasterSystemCapacityReportProjection.Create(plain, Profile);
        var hudReport = MasterSystemCapacityReportProjection.Create(hud, Profile);

        Assert.Empty(plainReport.LibraryRam);
        Assert.Equal(["camera", "camera_edges", "camera_staged_row", "hud_sprites", "sprite_draw", "sprite_passes", "sprite_table", "text_cells"], hudReport.LibraryRam.Select(block => block.Name).Order(StringComparer.Ordinal));
        Assert.All(hudReport.LibraryRam, block =>
        {
            Assert.Equal("RetroSharp.Portable2D", block.Library);
            Assert.Equal("RAM", block.MemoryClass);
        });
        var plainStorage = Assert.IsType<UserLocalsCapacity>(plainReport.UserStorage);
        var hudStorage = Assert.IsType<UserLocalsCapacity>(hudReport.UserStorage);
        Assert.Equal(plainStorage.CapacityBytes - (hud.UserStorageRange.Start - plain.UserStorageRange.Start), hudStorage.CapacityBytes);
        Assert.Equal(hud.UserStorageRange.Start, hudReport.LibraryRam.Max(block => block.EndExclusive));
        Assert.All(hud.UserVariables, variable => Assert.DoesNotContain(hudReport.LibraryRam, block =>
            variable.Address < block.EndExclusive && block.Address < variable.Address + variable.Size));

        using var buildReport = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(hud, Profile));
        Assert.Equal(
            hudReport.LibraryRam.Select(block => (block.Name, (int)block.Address)),
            buildReport.RootElement.GetProperty("libraryRam").EnumerateArray()
                .Select(block => (block.GetProperty("name").GetString()!, block.GetProperty("address").GetInt32())));
        var symbols = MasterSystemSymbolFileProjection.Symbols(hud);
        var cells = Assert.Single(hudReport.LibraryRam, block => block.Name == "text_cells");
        Assert.Equal(cells.Address, symbols["RetroSharp.Portable2D.text_cells"]);
        Assert.Equal(cells.Address + 10, symbols["text cells.Cells"]);
        using var abi = JsonDocument.Parse(MasterSystemRuntimeAbiProjection.Serialize(hud.Rom, hud.UserVariables, hud.LibraryRam, hud.LibraryRamAbiAddresses));
        Assert.Contains(abi.RootElement.GetProperty("ranges").EnumerateArray(), range =>
            range.GetProperty("id").GetString() == "RetroSharp.Portable2D.text_cells" && range.GetProperty("start").GetInt32() == cells.Address);
    }

    // Scene.Collect and Scene.SetTile keep their state in RAM blocks Portable2D reserves for the program that calls
    // them (#4868): the reports show each under the library, user storage starts after them, and the limits and notes
    // of the collectibles and the changes name where they are.
    [Fact]
    public void Collected_and_changed_tiles_keep_their_state_in_blocks_their_library_reserves()
    {
        var plain = Compile("void Main() { while (true) { } }", null);
        var game = MasterSystemManagedGame.CompileProject("samples/pause-screen", profile: Profile);

        var report = MasterSystemCapacityReportProjection.Create(game, Profile);

        Assert.Empty(MasterSystemCapacityReportProjection.Create(plain, Profile).LibraryRam);
        Assert.Superset(
            new HashSet<string>(["collectibles", "redraw_queue", "tile_changes", "tile_change_scratch", "column_list"], StringComparer.Ordinal),
            report.LibraryRam.Select(block => block.Name).ToHashSet(StringComparer.Ordinal));
        Assert.All(report.LibraryRam, block => Assert.Equal("RetroSharp.Portable2D", block.Library));
        Assert.Equal(game.UserStorageRange.Start, report.LibraryRam.Max(block => block.EndExclusive));
        var changes = Assert.Single(report.LibraryRam, block => block.Name == "tile_changes");
        Assert.Contains(report.Notes, note => note.Contains($"${changes.Address:X4}", StringComparison.Ordinal));
        Assert.Contains(report.Resources, resource => resource.Name == WorldCollectibles.Reserve.Name);
        var symbols = MasterSystemSymbolFileProjection.Symbols(game);
        Assert.Equal(changes.Address, symbols["tile changes.Count"]);
        Assert.Equal(Assert.Single(report.LibraryRam, block => block.Name == "collectibles").Address, symbols["collectibles.Bits"]);
    }

    // The camera keeps its state in RAM blocks Portable2D reserves for the program whose paths read it (#4869): a
    // program that only reads Camera.X and Camera.Y reserves none and reads the scene's origin, and a scrolling one
    // has its position, its edges and the row it stages under the library, named in the symbols and the notes, before
    // user storage.
    [Fact]
    public void The_camera_keeps_its_state_in_blocks_its_library_reserves_for_the_paths_that_read_it()
    {
        const string readsOnly = """
            import RetroSharp.Portable2D;

            void Main()
            {
                i16 x = Camera.X();
                i16 y = Camera.Y();
                u8 done = 1;
                while (true) { }
            }
            """;
        const string sample = "samples/scrolling-hud";
        var reader = Compile(readsOnly, null);
        var scroll = Compile(File.ReadAllText(TestRepository.Path($"{sample}/scrolling-hud.rcs")), TestRepository.Path(sample));

        var report = MasterSystemCapacityReportProjection.Create(scroll, Profile);

        Assert.Empty(MasterSystemCapacityReportProjection.Create(reader, Profile).LibraryRam);
        ITargetUnderTest target = Profile == MasterSystemProfile.GameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
        target.RunToDone(readsOnly).AssertValues("x=0 y=0");
        var position = Assert.Single(report.LibraryRam, block => block.Name == "camera");
        var edges = Assert.Single(report.LibraryRam, block => block.Name == "camera_edges");
        var row = Assert.Single(report.LibraryRam, block => block.Name == "camera_staged_row");
        Assert.All([position, edges, row], block => Assert.Equal("RetroSharp.Portable2D", block.Library));
        Assert.True((row.Address & 0xFF) + 32 <= 0x100, $"The staged row at ${row.Address:X4} crosses a page, and its routines add a column to its low byte.");
        var symbols = MasterSystemSymbolFileProjection.Symbols(scroll);
        Assert.Equal(
            (position.Address, position.Address + 4, edges.Address + 8, row.Address),
            (symbols["camera.XLow"], symbols["camera.TargetXLow"], symbols["camera edges.PendingRow"], symbols["camera staged row.Tiles"]));
        Assert.Contains($"camera rows: the camera streams rows, which stage the row they bring into view in 32 bytes of RAM at ${row.Address:X4}, outside the vertical blank.", report.Notes);
        Assert.Equal(scroll.UserStorageRange.Start, report.LibraryRam.Max(block => block.EndExclusive));
    }

    // What a program keeps of the scenes it activates and of its box queries is in RAM blocks Portable2D reserves for the
    // paths that read it (#4872): the activation's 18 bytes; the display's hold; a query's box, whose X only some queries
    // keep; and the rows Scene.TouchTiles walks.
    [Theory]
    [InlineData("samples/tiled-triggers", "display_hold: 1, world_activation: 18")]
    [InlineData("samples/platformer-showcase", "collision: 8, display_hold: 1, tile_touch: 3, world_activation: 18")]
    [InlineData("samples/dialogue-box", "collision: 6, display_hold: 1")]
    public void Activated_scenes_and_box_queries_keep_their_state_in_blocks_their_library_reserves_for_the_paths_that_read_it(string project, string expected)
    {
        var game = MasterSystemManagedGame.CompileProject(project, profile: Profile);

        var report = MasterSystemCapacityReportProjection.Create(game, Profile);

        string[] names = ["collision", "display_hold", "tile_touch", "world_activation"];
        Assert.Equal(expected, string.Join(", ", report.LibraryRam
            .Where(block => names.Contains(block.Name))
            .OrderBy(block => block.Name, StringComparer.Ordinal)
            .Select(block => $"{block.Name}: {block.Bytes}")));
        Assert.All(report.LibraryRam, block => Assert.Equal("RetroSharp.Portable2D", block.Library));
        Assert.Equal(game.UserStorageRange.Start, report.LibraryRam.Max(block => block.EndExclusive));
    }

    // The active scene's size is kept only where the scenes differ in size, and the last row of a box only where a query
    // answers a row (#4872).
    [Fact]
    public void The_symbols_name_the_state_of_the_activation_and_the_queries_the_program_keeps()
    {
        var oneSize = MasterSystemManagedGame.CompileProject("samples/platformer-showcase", profile: Profile);
        var sizes = MasterSystemManagedGame.CompileProject("samples/top-down-rooms", profile: Profile);
        var kinds = Compile(File.ReadAllText(TestRepository.Path("samples/tile-kinds/kinds.rcs")), TestRepository.Path("samples/tile-kinds"));

        var symbols = MasterSystemSymbolFileProjection.Symbols(oneSize);
        var sizeSymbols = MasterSystemSymbolFileProjection.Symbols(sizes);

        Assert.Equal(
            (oneSize.RamBlock("world_activation").Address, oneSize.RamBlock("display_hold").Address, oneSize.RamBlock("collision").Address + 7, oneSize.RamBlock("tile_touch").Address),
            (symbols["world activation.ActiveWorld"], symbols["display hold.HoldsDisplay"], symbols["collision.RowEnd"], symbols["tile touch.Mask"]));
        Assert.DoesNotContain("world activation.WidthLow", symbols.Keys);
        Assert.Equal(sizes.RamBlock("world_activation").Address + 18, sizeSymbols["world activation.WidthLow"]);
        // Blocks of any alignment come before those that need one, so no padding takes user storage.
        Assert.True(sizes.RamBlock("collision").Address < sizes.RamBlock("redraw_queue").Address);
        Assert.Equal(7, kinds.RamBlock("collision").Bytes);
        Assert.DoesNotContain("collision.RowEnd", MasterSystemSymbolFileProjection.Symbols(kinds).Keys);
    }

    // A program that records a follow's hold on its scene and never shows a held one has no commit that reads the hold
    // (#4872): it compiles, and keeps no byte for it.
    [Fact]
    public void A_held_scene_the_program_never_shows_reserves_no_display_hold()
    {
        const string sample = "samples/tile-switches";
        var source = File.ReadAllText(TestRepository.Path($"{sample}/gate.rcs"));
        var follows = Compile(source, TestRepository.Path(sample));
        var holds = Compile(source.Replace("Camera.Follow(runner);", "portable2d_world_hold();", StringComparison.Ordinal), TestRepository.Path(sample));

        Assert.Contains("display_hold", follows.LibraryRam.Select(block => block.Name));
        Assert.Contains("world_activation", holds.LibraryRam.Select(block => block.Name));
        Assert.DoesNotContain("display_hold", holds.LibraryRam.Select(block => block.Name));
    }

    // The sprites keep their state in RAM blocks Portable2D reserves for the program that draws them (#4919): the
    // passes, the table's and the draw's state for a program that draws, the recolored entries' state for one whose draws
    // show Flash, and the paged sprites' queue and the records of their instances for one that pages sprites.
    [Fact]
    public void Only_a_program_that_draws_sprites_reserves_their_ram_under_portable2d()
    {
        string Drawing(string effect) => $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Sprite.Draw(Hero, 24, 64, 0, effect: {{effect}});
                    Video.WaitVBlank();
                }
            }
            """;
        var fixture = ManagedGameFixture.DirectoryPath("transitions");
        var plain = Compile("void Main() { while (true) { } }", null);
        var drawing = Compile(Drawing("Effect.None"), fixture);
        var flashing = Compile(Drawing("Effect.Flash"), fixture);
        var paging = MasterSystemManagedGame.CompileProject("benchmarks/frost-arena", profile: Profile);

        Assert.Empty(plain.LibraryRam);
        Assert.Equal<string>(["sprite_draw", "sprite_passes", "sprite_table"], SpriteBlocks(drawing));
        Assert.Equal<string>(["sprite_draw", "sprite_effect", "sprite_passes", "sprite_table"], SpriteBlocks(flashing));
        Assert.Contains("paged_sprites", SpriteBlocks(paging));
        // The effects' colors go through vblank_palette_write, whose CRAM shadow the target reserves; the rest is Portable2D's.
        Assert.Equal<string>(
            ["RetroSharp.MasterSystem palette writes"],
            flashing.LibraryRam.Where(block => block.Library != "RetroSharp.Portable2D").Select(block => $"{block.Library} {block.Name}"));
        // The pass table is the first block, at the storage pool's start rounded up to its alignment, and its entries lie
        // a page after its marks.
        var passes = drawing.RamBlock("sprite_passes");
        Assert.Equal((0xC240, 320), (passes.Address, passes.Bytes));
        Assert.Equal(passes.Address, drawing.LibraryRam.Min(block => block.Address));
        Assert.Equal(passes.Address + 0x100, drawing.RamAddress("sprites.PassEntries"));
        Assert.Equal(drawing.UserStorageRange.Start, drawing.LibraryRam.Max(block => block.EndExclusive));
        // The paged sprites' queue starts on the next page boundary after the passes and their instances' records the next one, 8 bytes each.
        var paged = paging.RamBlock("paged_sprites");
        Assert.InRange(paged.Address - paging.RamBlock("sprite_passes").EndExclusive, 0, 0xFF);
        Assert.Equal(0, paged.Address & 0xFF);
        Assert.Equal(paged.Address + 0x100, paging.RamAddress("paged sprites.Slots"));
        Assert.Equal(0, (paged.Bytes - 0x100) % 8);
        Assert.InRange(paged.Bytes, 0x100 + 8, 0x100 + (64 * 8));
    }

    private static string[] SpriteBlocks(MasterSystemCompileResult build) =>
        [.. build.LibraryRam.Select(block => block.Name).Where(name => name.StartsWith("sprite_", StringComparison.Ordinal) || name == "paged_sprites").Order(StringComparer.Ordinal)];

    [Fact]
    public void Fixed_banks_that_leave_no_room_for_the_continuation_stub_are_a_capacity_error_naming_the_target()
    {
        // 130 read-only tables of 256 bytes, read with a runtime index, stay in the fixed banks.
        var tables = string.Join("\n", Enumerable.Range(0, 130).Select(table =>
            $"const u8 T{table}[] = [{string.Join(", ", Enumerable.Range(0, 256))}];"));
        var reads = string.Join(" ", Enumerable.Range(0, 130).Select(table => $"sum += T{table}[i];"));
        var source = $"{tables}\nvoid Main() {{ u8 i = 0; u8 sum = 0; {reads} }}";

        var exception = Assert.Throws<CapacityExceededException>(() => Compile(source, null));

        DiagnosticAssert.Program(exception, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(MasterSystemCapacityReportProjection.FixedBankName, exception.Resource);
        Assert.Contains(Profile.DisplayName + " " + MasterSystemCapacityReportProjection.FixedBankName + " is exhausted", exception.Message, StringComparison.Ordinal);
    }

    private MasterSystemCompileResult Compile(string source, string? directory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: Profile);
}

public sealed class MasterSystemCapacityReportTests : MasterSystemFamilyCapacityReportTests
{
    internal override MasterSystemProfile Profile => MasterSystemProfile.MasterSystem;
}

public sealed class GameGearCapacityReportTests : MasterSystemFamilyCapacityReportTests
{
    internal override MasterSystemProfile Profile => MasterSystemProfile.GameGear;
}
