namespace RetroSharp.NES.Tests;

using System.Security.Cryptography;
using System.Text;
using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// A packed camera that moves vertically takes four-screen nametables, 64 columns by 60 rows. Its picture holds only
/// while it streams no rows and every column it streams is a static band's (#1601, #1615): one that starts at the
/// world's stream row, where the world's upload put its rows. Rows would be written 32 columns wide, and the rows of a world taller than 60 rows would land with the wrong
/// palettes and, past row 60, on the wrong nametable rows. The build refuses a camera that streams rows and one whose stream row is not the world's; the cameras next to them, which keep
/// their picture, still build and show the world on every frame. A static band shorter than the world keeps its camera
/// inside the band (#1605).
/// </summary>
[LongRunning]
public sealed class NesFourScreenPackedCameraTests(ITestOutputHelper output)
{
    private const int ScreenColumns = NesNameTableRing.ScreenColumns;
    private const int ScreenRows = NesPackedCameraRuntime.NameTableRows;

    /// <summary>The camera's placements: both axes, or only the vertical one.</summary>
    public enum Moves
    {
        BothAxes,
        Vertically,
        Horizontally,
    }

    private static string Source(int columns, int streamY, int height, Moves moves, string y = "(i16)targetY") => $$"""
        void Main() {
            u16 targetX = 0;
            u16 targetY = 0;
            Video.Init();
            Scene.Load("collectibles.tmj");
            Camera.Init({{columns}}, {{streamY}}, {{height}});
            while (true) {
                Camera.SetPosition({{(moves == Moves.Vertically ? "0" : "(i16)targetX")}}, {{(moves == Moves.Horizontally ? "0" : y)}});
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    /// <summary>
    /// Each camera that would show tiles and palettes of other world positions or stream rows: one over a world taller than
    /// the nametables, wider than the ring or not. The build names what the camera does and the cameras it supports.
    /// </summary>
    [Theory]
    [InlineData(122, 96, 0, 96, "a camera on four-screen nametables that would stream rows, since the scene's 96 rows are more than the 60")]
    [InlineData(64, 96, 0, 96, "a camera on four-screen nametables that would stream rows, since the scene's 96 rows are more than the 60")]
    [InlineData(122, 96, 0, 30, "a packed camera on four-screen nametables that moves horizontally over a scene of 96 rows, more than the 60 the nametables hold", Moves.Horizontally)]
    public void A_four_screen_packed_camera_that_cannot_keep_its_picture_fails_the_build(int columns, int rows, int streamY, int height, string reason, Moves moves = Moves.BothAxes)
    {
        var directory = NesRightEndAttributeTests.OddWidthWorld(columns, rows);
        var source = Source(columns, streamY, height, moves);
        var world = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap()?.LoweredWorld;
        Assert.True(
            world is { } lowered && lowered.Width == columns && lowered.Height == rows,
            $"The {columns}x{rows} scene no longer compiles to a WorldPack of that size, so its camera is no longer the packed one.");

        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]));

        output.WriteLine(error.Message);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The cameras next to the refused ones: a static band of 40 rows from row 0, a 60-row band the camera moves over
    /// both ways (the whole four-screen height, bottom rows included), and a 60-row world as narrow as the ring, so no column streams. A camera that streams no columns over a band shorter than the world, in a world as narrow
    /// as the ring or moved only vertically, keeps the nametables the world was uploaded with, so it is not held inside
    /// its band (#1605) and reaches the world's bottom. Each builds, takes the packed camera on four-screen nametables,
    /// walks to the world's corners and back, and shows the world's tiles and palettes in every visible cell, the partly
    /// visible row and column included, on every frame.
    /// </summary>
    [Theory]
    [InlineData(122, 40, 0, 40, Moves.BothAxes)]
    [InlineData(122, 60, 0, 60, Moves.BothAxes)]
    [InlineData(122, 60, 0, 60, Moves.Vertically)]
    [InlineData(64, 60, 0, 60, Moves.BothAxes)]
    [InlineData(64, 50, 0, 30, Moves.BothAxes)]
    [InlineData(122, 50, 0, 30, Moves.Vertically)]
    [InlineData(64, 28, 0, 28, Moves.Vertically)]
    public void A_four_screen_packed_camera_next_to_the_refused_ones_builds_and_shows_the_world(int columns, int rows, int streamY, int height, Moves moves)
    {
        var directory = NesRightEndAttributeTests.OddWidthWorld(columns, rows);
        var source = Source(columns, streamY, height, moves);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap()
            ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the test cannot read its cells.");
        var world = pack.LoweredWorld;
        Assert.True(
            world.Width == columns && world.Height == rows,
            $"The scene now lowers to {world.Width}x{world.Height} cells; the test reads it as {columns}x{rows}.");

        var build = BuildPackedCamera(source, directory, pack, rows);
        var cpu = new NesTestCpu(build.Rom);
        var walk = Walk(cpu, world, build.Report, height, requestedY => requestedY);
        walk.Start();
        var right = moves == Moves.BothAxes ? (columns - ScreenColumns) * 8 : 0;
        var bottom = Math.Max(0, rows - ScreenRows) * 8;
        // A camera that streams no columns takes any Y, as these cases of at most a screen's rows do, so it walks on past
        // the world's bottom and back; the screen keeps showing the ring's rows at the camera's Y.
        var pastBottom = rows <= ScreenRows ? new[] { (0, 100), (0, 232), (0, 0) } : [];
        var stops = new[] { (right, bottom), (right, 0), (0, bottom), (0, 0) }.Concat(pastBottom).ToArray();
        foreach (var (x, y) in stops)
        {
            walk.To(x, y, pixelsPerFrame: 4);
        }

        output.WriteLine($"{walk.Frame} frames, {walk.CellsChecked} cells checked, {walk.Wrong.Count} wrong.");
        var streamsColumns = moves == Moves.BothAxes && columns > NesNameTableRing.RingColumns;
        Assert.True(
            walk.StopsReached == stops.Length && walk.ColumnsStreamed == streamsColumns,
            $"The camera reached {walk.StopsReached} of the walk's {stops.Length} stops and {(walk.ColumnsStreamed ? "showed" : "did not show")} columns past the ring's first 64, " +
            "so the test no longer walks the whole scene the way its case names.");
        Assert.True(
            walk.Wrong.Count == 0,
            $"The screen showed cells that are not the scene's:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    /// <summary>
    /// A static band shorter than the world (#1605, #1363): the column a packed camera streams holds the band's rows
    /// from its stream row, the screen's at the least and at most the 60 a column stages, so the camera stays where those
    /// rows cover the screen, at most the nametables' 60 rows less the screen's 30 down (240 pixels), whatever Y the program asks for: a variable walked to the world's
    /// bottom corners, or a constant past it. Every visible cell shows the world's tile and palette, and below a world
    /// shorter than the screen the empty tile. It walks the corners and the Y one pixel past the limit, streams columns
    /// past the ring's first 64, and checks every visible cell on every frame, so under a 20-row band it checks rows 30
    /// to 39 too. A world of 30 rows or fewer keeps the camera at Y 0.
    /// The camera of a world kept whole in ROM writes every row of its columns instead and walks the whole world
    /// (#1800, NesSdkCameraStreamingLoweringTests).
    /// </summary>
    [Theory]
    [InlineData(122, 44, 40, "(i16)targetY")]
    [InlineData(122, 50, 30, "(i16)targetY")]
    [InlineData(122, 40, 30, "(i16)targetY")]
    [InlineData(122, 44, 20, "(i16)targetY")]
    [InlineData(122, 28, 20, "(i16)targetY")]
    [InlineData(122, 44, 40, "100")]
    [InlineData(122, 44, 40, "48")]
    public void A_four_screen_camera_stays_inside_a_static_band_shorter_than_the_world(int columns, int rows, int height, string y)
    {
        var directory = NesRightEndAttributeTests.OddWidthWorld(columns, rows);
        var source = Source(columns, 0, height, Moves.BothAxes, y);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap()
            ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the test cannot read its cells.");
        var world = pack.LoweredWorld;
        var bandBottom = Math.Max(0, Math.Min(rows, Math.Min(Math.Max(height, ScreenRows), NesPackedCameraRuntime.MaximumColumnPayloadLength)) - ScreenRows) * 8;
        var config = new NesCameraConfig(columns, rows, 0, height, UseFourScreenNametables: true);
        Assert.True(
            world.Width == columns && world.Height == rows && rows > height && config.UsesStaticColumnBand,
            $"The {columns}x{rows} scene and its {height}-row band from row 0 are no longer a static band shorter than the scene.");

        var build = BuildPackedCamera(source, directory, pack, rows);
        var cpu = new NesTestCpu(build.Rom);
        var constantY = int.TryParse(y, out var value) ? value : (int?)null;
        var walk = Walk(cpu, world, build.Report, height, requestedY => Math.Min(constantY ?? requestedY, bandBottom));
        walk.Start();
        var right = (columns - ScreenColumns) * 8;
        var worldBottom = Math.Max(0, rows - ScreenRows) * 8;
        // The walk asks for the Y one pixel past the band's bottom too, the first Y the camera must not take.
        var stops = new[] { (right, worldBottom), (right, 0), (0, bandBottom + 1), (0, worldBottom), (0, 0) };
        foreach (var (x, requestedY) in stops)
        {
            walk.To(x, requestedY, pixelsPerFrame: 4);
        }

        output.WriteLine($"{walk.Frame} frames, {walk.CellsChecked} cells checked, {walk.Wrong.Count} wrong, lowest camera Y {walk.LowestCameraY}.");
        Assert.True(
            walk.ColumnsStreamed,
            "The camera no longer shows columns past the ring's first 64, so its band's columns are no longer streamed.");
        Assert.True(
            walk.Wrong.Count == 0,
            $"The screen showed {walk.Wrong.Count} cells that are not the scene's:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
        Assert.True(
            walk.StopsReached == stops.Length && walk.LowestCameraY == Math.Min(constantY ?? bandBottom, bandBottom) + walk.OverscanInset,
            $"The camera reached {walk.StopsReached} of the walk's {stops.Length} stops and went down to Y {walk.LowestCameraY}; " +
            $"it should stop at the band's bottom, Y {bandBottom}, or at the constant Y above it.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    /// <summary>
    /// The camera of a world kept whole in ROM writes the world's rows of each column it streams from its own stream
    /// row, while the world's upload put them from the world's stream row (#1608): a camera that names another row
    /// shows the world shifted by the difference past the ring's first 64 columns. The build refuses it and names the
    /// world's row, and the same camera at the world's row builds, over a world from row 0 or from another row.
    /// </summary>
    [Theory]
    [InlineData(0, 2, 28)]
    [InlineData(0, 2, 30)]
    [InlineData(0, 1, 31)]
    [InlineData(2, 0, 28)]
    public void A_camera_of_a_world_kept_whole_in_rom_that_names_another_stream_row_fails_the_build(int worldStreamY, int streamY, int height)
    {
        const int columns = 122;
        const int rows = 32;
        var directory = WorldFromRow(columns, rows, worldStreamY);
        var atWorldRow = Source(columns, worldStreamY, height, Moves.BothAxes);
        var world = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            atWorldRow,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap()?.LoweredWorld;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(atWorldRow, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            world is { Width: columns, Height: rows } && world.StreamY == worldStreamY
            && !build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel)
            && (build.Rom[6] & 0x08) != 0,
            $"The {columns}x{rows} scene from row {worldStreamY} no longer builds the camera of a scene kept whole in ROM on four-screen nametables at its own row.");

        var error = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                Source(columns, streamY, height, Moves.BothAxes),
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]),
            DiagnosticCodes.SdkArgumentOutOfRange,
            $"Camera.Init({columns}, {streamY}, {height})");

        output.WriteLine(error.Message);
        Assert.Contains(
            $"Camera.Init({columns}, {streamY}, {height}) must start its stream area at the scene's stream row, {worldStreamY}",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A packed camera over a world whose rows start below background row 0 (#1615) keeps a static band from the
    /// world's row: each column it streams writes the world's rows at the nametable rows the world's upload put them,
    /// with attribute bytes grouped as the nametables group those rows, the twelve groups of a 40-row band from an odd
    /// row included. It walks to the world's corners and back, past the ring's first 64 columns, stops at the band's
    /// bottom in a world taller than the band, and shows the world's tiles and palettes in every visible cell on every
    /// frame, whether the world's pack is placed in MMC3 banks or not.
    /// </summary>
    [Theory]
    [InlineData(122, 40, 2, 40)]
    [InlineData(122, 28, 2, 28)]
    [InlineData(122, 40, 3, 40)]
    [InlineData(122, 44, 2, 40)]
    public void A_four_screen_packed_camera_over_a_world_from_a_lower_row_shows_the_world(int columns, int rows, int streamY, int height)
    {
        var directory = WorldFromRow(columns, rows, streamY);
        var source = Source(columns, streamY, height, Moves.BothAxes);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap()
            ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the test cannot read its cells.");
        var world = pack.LoweredWorld;
        Assert.True(
            world.Width == columns && world.Height == rows && world.StreamY == streamY,
            $"The scene now lowers to {world.Width}x{world.Height} cells from row {world.StreamY}; the test reads it as {columns}x{rows} from row {streamY}.");

        var build = BuildPackedCamera(source, directory, pack, rows);
        var cpu = new NesTestCpu(build.Rom);
        var worldBottom = Math.Max(0, (streamY + rows - ScreenRows) * 8);
        var bandBottom = Math.Max(0, (streamY + height - ScreenRows) * 8);
        var walk = Walk(cpu, world, build.Report, height, requestedY => Math.Min(requestedY, bandBottom));
        walk.Start();
        var right = (columns - ScreenColumns) * 8;
        // In a world taller than the band the walk asks for the Y one pixel past the band's bottom too.
        var stops = rows > height
            ? new[] { (right, worldBottom), (right, 0), (0, bandBottom + 1), (0, worldBottom), (0, 0) }
            : new[] { (right, worldBottom), (right, 0), (0, worldBottom), (0, 0) };
        foreach (var (x, requestedY) in stops)
        {
            walk.To(x, requestedY, pixelsPerFrame: 4);
        }

        output.WriteLine($"{walk.Frame} frames, {walk.CellsChecked} cells checked, {walk.Wrong.Count} wrong, lowest camera Y {walk.LowestCameraY}.");
        Assert.True(
            walk.ColumnsStreamed,
            "The camera no longer shows columns past the ring's first 64, so its band's columns are no longer streamed.");
        Assert.True(
            walk.Wrong.Count == 0,
            $"The screen showed {walk.Wrong.Count} cells that are not the scene's:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
        Assert.True(
            walk.StopsReached == stops.Length && walk.LowestCameraY == bandBottom + walk.OverscanInset,
            $"The camera reached {walk.StopsReached} of the walk's {stops.Length} stops and went down to Y {walk.LowestCameraY}; " +
            $"it should reach the scene's bottom or stop at the band's, Y {bandBottom}.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    /// <summary>
    /// A packed camera writes the world's rows from its own stream row, so that row must be the world's (#1615), as the
    /// camera of a world kept whole in ROM's must (#1608): a camera from row 0 over a world from row 2, or from another
    /// row over a world from row 0, would show the world shifted by the difference past the ring's first 64 columns.
    /// The build refuses it and names the world's row, whether the pack is placed in MMC3 banks or not.
    /// </summary>
    [Theory]
    [InlineData(2, 40, 0, 40)]
    [InlineData(2, 28, 0, 28)]
    [InlineData(0, 28, 2, 20)]
    [InlineData(0, 38, 2, 38)]
    [InlineData(0, 50, 2, 28)]
    [InlineData(0, 50, 5, 30)]
    public void A_packed_camera_that_names_another_stream_row_than_the_world_fails_the_build(int worldStreamY, int rows, int streamY, int height)
    {
        const int columns = 122;
        var directory = WorldFromRow(columns, rows, worldStreamY);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            Source(columns, worldStreamY, height, Moves.BothAxes),
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram.LibraryMap();
        Assert.True(
            pack?.LoweredWorld is { Width: columns } world && world.Height == rows && world.StreamY == worldStreamY,
            $"The {columns}x{rows} scene from row {worldStreamY} no longer compiles to a WorldPack of that size and row, so its camera is no longer the packed one.");

        var error = DiagnosticAssert.ThrowsAt(
            () => BuildPackedCamera(Source(columns, streamY, height, Moves.BothAxes), directory, pack, rows),
            DiagnosticCodes.SdkArgumentOutOfRange,
            $"Camera.Init({columns}, {streamY}, {height})");

        output.WriteLine(error.Message);
        Assert.Contains(
            $"Camera.Init({columns}, {streamY}, {height}) must start its stream area at the scene's stream row, {worldStreamY}",
            error.Message,
            StringComparison.Ordinal);
    }

    // The world of NesRightEndAttributeTests.OddWidthWorld, with its rows from nametable row worldStreamY.
    private static string WorldFromRow(int columns, int rows, int worldStreamY)
    {
        var directory = NesRightEndAttributeTests.OddWidthWorld(columns, rows);
        if (worldStreamY == 0)
        {
            return directory;
        }

        const string fromRow0 = """{"name":"retrosharpStreamY","type":"int","value":0}""";
        var json = File.ReadAllText(Path.Combine(directory, CollectiblePrograms.MapFileName));
        Assert.Contains(fromRow0, json, StringComparison.Ordinal);
        // The world keeps the map's rows from its top: without retrosharpSceneY it would start at the stream row.
        json = json.Replace(
            fromRow0,
            $$"""{"name":"retrosharpStreamY","type":"int","value":{{worldStreamY}}},{"name":"retrosharpSceneY","type":"int","value":0}""",
            StringComparison.Ordinal);
        var shifted = Path.Combine(
            TestTemp.Directory("world-stream-row"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16]);
        // The map names its art beside it.
        Directory.CreateDirectory(shifted);
        foreach (var art in Directory.EnumerateFiles(directory, "*.png").Where(art => !File.Exists(Path.Combine(shifted, Path.GetFileName(art)))))
        {
            var copied = Path.Combine(shifted, $"{Guid.NewGuid():N}.tmp");
            File.Copy(art, copied);
            File.Move(copied, Path.Combine(shifted, Path.GetFileName(art)), overwrite: true);
        }

        var path = Path.Combine(shifted, CollectiblePrograms.MapFileName);
        if (!File.Exists(path))
        {
            var written = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(written, json);
            File.Move(written, path, overwrite: true);
        }

        return shifted;
    }

    // A world this short is kept whole in ROM unless its pack is placed in MMC3 banks, as a taller one's is.
    private static NesRomBuildResult BuildPackedCamera(string source, string directory, NesTiledWorldPack pack, int rows)
    {
        var build = rows > NesTarget.Capabilities.MaxBackgroundTileWritesPerFrame
            ? ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import])
            : ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel) && (build.Rom[6] & 0x08) != 0,
            "The program no longer takes the packed camera on four-screen nametables.");
        return build;
    }

    // Walks the program's camera over the world, which the nametables hold from the world's stream row.
    private static NesShownWorldWalk Walk(NesTestCpu cpu, NesTiledWorld world, NesRomBuildReport report, int height, Func<int, int> shownY) =>
        new(
            cpu,
            report,
            world.Width,
            world.Height,
            world.StreamY,
            (x, y) => world.WorldTileIds[(y * world.Width) + x],
            (x, y) => new NesPaletteCell(NesNameTableRing.WorldSlot(world, x, y), world.WorldSourceTiles[(y * world.Width) + x] != 0))
        {
            ShownY = shownY,
            OverscanInset = NesShownWorldWalk.OverscanInsetOf(world.StreamY, height),
            ChecksBottomOverscan = true,
        };
}
