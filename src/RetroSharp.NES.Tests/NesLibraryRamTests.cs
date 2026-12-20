extern alias targetNes;

namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>The RAM blocks Portable2D reserves on the NES for each program, and where the build shows them.</summary>
public sealed class NesLibraryRamTests
{
    // Each program reserves the blocks its own paths read: the bits and the redraw queue come with any tile change, the
    // change list only with Scene.SetTile, and the split of a change into the rows the scene shows with the scratch that
    // computes it, which a program that only reads the tiles' kinds keeps alone.
    [Theory]
    [InlineData("samples/collectibles", "coins.rcs", "collectibles 033C+32, tile_change_scratch 035C+27, tile_change_split 0377+24, redraw_queue 038F+77")]
    [InlineData("samples/tile-switches", "gate.rcs", "collectibles 033C+32, tile_change_scratch 035C+27, tile_change_split 0377+24, redraw_queue 038F+77, tile_changes 044C+90")]
    [InlineData("samples/tile-kinds", "kinds.rcs", "tile_change_scratch 031F+27, tile_change_split 033A+24")]
    [InlineData("samples/static-drawing", "drawing.rcs", "")]
    public void A_program_reserves_the_tile_change_blocks_its_calls_read(string sample, string source, string expected)
    {
        var build = BuildSample(sample, source);

        string[] names = ["collectibles", "tile_change_scratch", "tile_change_split", "redraw_queue", "tile_changes"];
        Assert.All(
            build.Report.Libraries.Ram.Where(block => names.Contains(block.Name)),
            block => Assert.Equal(("RetroSharp.Portable2D", "RAM"), (block.Library, block.MemoryClass)));
        Assert.Equal(expected, Blocks(build, names));
    }

    // A program that activates scenes keeps their state, its upload and the display hold in Portable2D's blocks, in the
    // runs the target's own state leaves; one whose boot holds rendering keeps the hold, and one that writes a band of the
    // scene's rows, a dialogue box's, keeps the band's. A program that does none of them reserves none.
    [Theory]
    [InlineData("samples/world-activation/world-activation.retrosharp.json", "world_activation 0320+5, world_activation_upload 0325+36, display_hold 0349+1")]
    [InlineData("samples/dialogue-box/dialogue-box.retrosharp.json", "display_hold 03C8+1, scene_rows 03CB+4")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void A_program_reserves_the_activation_and_scene_rows_blocks_its_calls_read(string project, string expected)
    {
        var build = NesSampleProjectBuilds.Build(project);

        Assert.Equal(expected, Blocks(build, "world_activation", "world_activation_upload", "display_hold", "scene_rows"));
    }

    // A program that prints at run time keeps its cells in a Portable2D block, in the bytes past the staging its scenes
    // use, where the frame boundary's feed and the page read them; a program that prints none reserves none.
    [Theory]
    [InlineData("samples/text-runtime/text.rcs", "text_cells 0327+130")]
    [InlineData("samples/pause-screen/pause-screen.retrosharp.json", "text_cells 0598+162")]
    [InlineData("samples/dialogue-box/dialogue-box.retrosharp.json", "text_cells 0598+200")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void A_program_that_prints_at_run_time_keeps_its_cells_in_a_portable2d_block(string project, string expected)
    {
        var build = NesSampleProjectBuilds.Build(project);

        Assert.Equal(expected, Blocks(build, "text_cells"));
        Assert.All(
            build.Report.Libraries.Ram.Where(block => block.Name == "text_cells"),
            block => Assert.Equal(("RetroSharp.Portable2D", "RAM", (int)block.Address), (block.Library, block.MemoryClass, (int)build.RamAddress("text cells.Changed"))));
    }

    // A program that draws sprites keeps the draw's operands, which cross the call into the draw routine, in a Portable2D
    // block of work RAM, and one that recolors them with Flash or Glow keeps the effect's state in another; a program that
    // draws no sprite reserves neither.
    [Theory]
    [InlineData("samples/sprite-draw/sprite.rcs", "draw_operands 0309+7")]
    [InlineData("samples/effects/effects.rcs", "draw_operands 0309+7, sprite_effect 0310+3")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void A_program_that_draws_sprites_keeps_their_operands_and_effects_in_portable2d_blocks(string project, string expected)
    {
        var build = NesSampleProjectBuilds.Build(project);

        Assert.Equal(expected, Blocks(build, "draw_operands", "sprite_effect"));
        Assert.All(
            build.Report.Libraries.Ram.Where(block => block.Name is "draw_operands" or "sprite_effect"),
            block => Assert.Equal(("RetroSharp.Portable2D", "RAM"), (block.Library, block.MemoryClass)));
    }

    // A program that covers its scene keeps the page's state and what the first name table holds in a Portable2D block of
    // zero page, which the target's scroll split and scroll write read as the first name table shown from its corner, and
    // one whose page shows over a band of rows, a dialogue box, keeps the band's rows in the work RAM. A program that covers
    // nothing reserves neither.
    [Theory]
    [InlineData("samples/pause-screen/pause-screen.retrosharp.json", "scene_page ZP 00EE+2")]
    [InlineData("samples/dialogue-box/dialogue-box.retrosharp.json", "scene_page ZP 00EE+2, scene_page_band RAM 03C9+2")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void A_program_that_covers_its_scene_keeps_the_page_in_portable2d_blocks(string project, string expected)
    {
        var build = NesSampleProjectBuilds.Build(project);

        Assert.Equal(
            expected,
            string.Join(
                ", ",
                build.Report.Libraries.Ram
                    .Where(block => block.Library == "RetroSharp.Portable2D" && block.Name.StartsWith("scene_page", StringComparison.Ordinal))
                    .Select(block => $"{block.Name} {block.MemoryClass} {block.Address:X4}+{block.Bytes}")));
    }

    // A program with a camera keeps its position and edges, which its stepping indexes through, in a Portable2D block of
    // zero page taken from the top of the program's locals, and the rest of its state in the work RAM; the capacity report
    // counts the locals the block leaves. A program without a camera reserves neither and keeps every byte of user-locals.
    [Fact]
    public void A_program_with_a_camera_keeps_it_in_a_zero_page_block_below_the_target_s_own()
    {
        var camera = BuildSample("samples/cross-target-camera", "camera.rcs");
        var still = BuildSample("samples/static-drawing", "drawing.rcs");

        Assert.Equal("camera 00F0+8, camera_control 0309+14", Blocks(camera, "camera", "camera_control"));
        Assert.Equal(("RetroSharp.Portable2D", "ZP"), (camera.RamBlock("camera").Library, camera.RamBlock("camera").MemoryClass));
        Assert.Equal((0x00F0, 0x0309), (camera.RamAddress("camera.X"), camera.RamAddress("camera.PendingStreamFlags")));
        Assert.Equal(240, NesCapacityReportProjection.Create(camera).Locals.CapacityBytes);
        Assert.Equal("", Blocks(still, "camera", "camera_control"));
        Assert.Equal(248, NesCapacityReportProjection.Create(still).Locals.CapacityBytes);
    }

    // A program that plays audio keeps the streams' pointers, which its player indexes through, in a Portable2D block of
    // zero page taken from the top of the program's locals, and the player's state in the work RAM; a program that plays
    // none reserves neither and keeps every byte of user-locals.
    [Fact]
    public void A_program_that_plays_audio_keeps_its_player_in_portable2d_blocks()
    {
        var music = BuildSample("samples/music-switch", "music-switch.rcs");
        var still = BuildSample("samples/static-drawing", "drawing.rcs");

        Assert.Equal("audio 00F0+8, audio_state 0309+16", Blocks(music, "audio", "audio_state"));
        Assert.Equal(("RetroSharp.Portable2D", "ZP"), (music.RamBlock("audio").Library, music.RamBlock("audio").MemoryClass));
        Assert.Equal((0x00F0, 0x030B), (music.RamAddress("audio.SfxPointerLow"), music.RamAddress("audio.SfxActive")));
        Assert.Equal(240, NesCapacityReportProjection.Create(music).Locals.CapacityBytes);
        Assert.Equal("", Blocks(still, "audio", "audio_state"));
    }

    // The scene's shape takes bytes only in a program whose scenes differ in it: the rooms of samples/top-down-rooms differ
    // in width, start and top, and the two stages of samples/world-activation in none of them, which keep the five bytes of
    // the activation's state alone.
    [Fact]
    public void The_activation_block_holds_the_shape_fields_the_program_s_scenes_vary_in()
    {
        var rooms = NesSampleProjectBuilds.Build("samples/top-down-rooms/top-down-rooms.retrosharp.json");
        var stages = NesSampleProjectBuilds.Build("samples/world-activation/world-activation.retrosharp.json");

        Assert.Contains(rooms.Report.Libraries.RamSymbols, symbol => symbol.Name == "world activation.ActiveWidthLow");
        Assert.DoesNotContain(stages.Report.Libraries.RamSymbols, symbol => symbol.Name.StartsWith("world activation.ActiveWidth", StringComparison.Ordinal));
        Assert.Equal(5, stages.RamBlock("world_activation").Bytes);
    }

    // A program whose camera streams a packed world keeps the camera's staging, its two column slots and the scroll it
    // shows in a Portable2D block of work RAM, from which the tile transfer reads the shown scroll, and the
    // packed world's reader in Portable2D blocks too: the columns it stages from the start of a page, sized to the
    // program's scenes, its state, the cell a query converts and the active scene's tables. A camera without a packed
    // world that streams a column of changed tiles stages just that column, and a program that stages no column, packed
    // scene or not, reserves none.
    [Theory]
    [InlineData(
        "validation/fixtures/emberwick-v1/emberwick.retrosharp.json",
        "world_pack_staging 0400+408, world_pack 0345+57, cell_query 037E+4, world_pack_tables 0382+19, packed_camera 039C+79")]
    [InlineData("samples/tile-switches/gate.rcs", "column_slot 0400+76")]
    [InlineData("samples/tile-kinds/kinds.rcs", "")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void A_program_whose_camera_streams_a_world_keeps_its_staging_in_portable2d_blocks(string project, string expected)
    {
        var build = NesSampleProjectBuilds.Build(project);

        Assert.Equal(expected, Blocks(build, "world_pack_staging", "column_slot", "world_pack", "cell_query", "world_pack_tables", "packed_camera"));
    }

    [Fact]
    public void The_capacity_and_build_reports_the_symbols_and_the_abi_show_the_reserved_blocks()
    {
        var build = BuildSample("samples/tile-switches", "gate.rcs");

        var capacity = NesCapacityReportProjection.Create(build);
        Assert.Equal(build.Report.Libraries.Ram, capacity.LibraryRam);
        Assert.Contains(capacity.Notes, note => note.StartsWith("libraryRam lists each RAM block", StringComparison.Ordinal));

        using var report = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        Assert.Equal(
            ["camera", "camera_control", "column_slot", "draw_operands", "collectibles", "tile_change_scratch", "tile_change_split", "redraw_queue", "tile_changes", "world_activation", "world_activation_upload", "display_hold"],
            report.RootElement.GetProperty("libraryRam").EnumerateArray()
                .Where(block => block.GetProperty("library").GetString() == "RetroSharp.Portable2D")
                .Select(block => block.GetProperty("name").GetString()!));

        using var abi = JsonDocument.Parse(NesRuntimeAbiProjection.Serialize(build));
        Assert.Contains(
            abi.RootElement.GetProperty("ranges").EnumerateArray(),
            range => range.GetProperty("id").GetString() == "RetroSharp.Portable2D.tile_changes" && range.GetProperty("start").GetInt32() == 0x044C);
        Assert.Contains(
            abi.RootElement.GetProperty("addresses").EnumerateArray(),
            address => address.GetProperty("name").GetString() == "tile changes.Count"
                && address.GetProperty("owner").GetString() == "RetroSharp.Portable2D.tile_changes");

        var symbols = targetNes::RetroSharp.NES.NesSymbolFileProjection.Symbols(build);
        Assert.Equal((0x044C, 0x033C), ((int)symbols["tile changes.Count"], (int)symbols["collectibles.Bits"]));
    }

    // A block's start is published beside the program's variables, whose names a game chooses.
    [Fact]
    public void A_variable_named_like_a_reserved_block_keeps_its_own_symbol()
    {
        var directory = TestRepository.Directory("samples/collectibles");
        var source = File.ReadAllText(Path.Combine(directory, "coins.rcs"));
        var named = source.Replace("    CoinsGame game;\n", "    u8 collectibles = 3;\n    while (collectibles > 0) { collectibles--; }\n    CoinsGame game;\n", StringComparison.Ordinal);
        Assert.NotEqual(source, named);

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(named, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var symbols = targetNes::RetroSharp.NES.NesSymbolFileProjection.Symbols(build);
        Assert.Equal(Assert.Single(build.Report.UserVariables, variable => variable.Name == "collectibles").Address, symbols["collectibles"]);
        Assert.Equal(build.RamBlock("collectibles").Address, symbols["RetroSharp.Portable2D.collectibles"]);
    }

    [Fact]
    public void A_block_the_program_did_not_reserve_throws_when_it_is_read()
    {
        var ram = new Portable2DNesRam(new());
        ram.ReserveTileChangeScratch(new NesRamAllocator(
            NesRuntimeMemoryLayout.UserLocals,
            NesRuntimeMemoryLayout.UserStorage,
            NesRuntimeMemoryLayout.FreeWorkRam(0, queuesCellWrites: false)).ForLibrary("RetroSharp.Portable2D"));

        Assert.Equal(0x0309, (int)(ushort)ram.TileChangeScratch.Required().XLow);
        Assert.Throws<InternalCompilerError>(() => ram.Collectibles.Required().Bits);
        Assert.Throws<InternalCompilerError>(() => ram.TileChanges.Required().Count);
    }

    private static string Blocks(NesRomBuildResult build, params string[] names) =>
        string.Join(", ", build.Report.Libraries.Ram
            .Where(block => names.Contains(block.Name))
            .Select(block => $"{block.Name} {block.Address:X4}+{block.Bytes}"));

    private static NesRomBuildResult BuildSample(string sample, string source)
    {
        var directory = TestRepository.Directory(sample);
        return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, source)), directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }
}
