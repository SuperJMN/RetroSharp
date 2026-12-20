namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesSdkCameraStreamingLoweringTests
{
    // The nametables hold 60 rows, so a camera over a world of more rows would stream them; the build refuses it, naming the 60 rows and what to write instead.
    [Fact]
    public void A_camera_over_a_world_of_more_than_60_rows_fails_the_build()
    {
        var columns = string.Join(Environment.NewLine, Enumerable.Range(0, 32).Select(column =>
            $"    Scene.Column({column}, {string.Join(", ", Enumerable.Range(0, 61).Select(row => 1 + (column + 3 * row) % 7))});"));
        var source = $$"""
            void Main() {
                Video.Init();
            {{columns}}
                Scene.Map(32, 0, 61);
                Camera.Init(32, 0, 61);
                u16 targetX = 0;
                u16 targetY = 0;
                while (true) {
                    Video.WaitVBlank();
                    Camera.SetPosition((i16)targetX, (i16)targetY);
                    Camera.Apply();
                }
            }
            """;
        var failure = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source));
        Assert.Contains("that would stream rows, since the scene's 61 rows are more than the 60 the nametables hold", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Keep the scene at most 60 rows tall", failure.Message, StringComparison.Ordinal);
    }

    // #3655: the packed camera's column lead reads CameraStreaming.StreamsColumns, not mere presence of Camera.SetPosition.
    // A packed scene whose only placement holds X at constant 0 does not emit the unused column lead, while a
    // horizontally moving placement over the same packed scene keeps it.
    [Fact]
    public void Packed_camera_column_lead_follows_description_column_streaming_not_constant_placement()
    {
        const int width = 122;
        const int height = 30;
        var directory = NesRightEndAttributeTests.OddWidthWorld(width, height);
        static string Program(string setPositionArgs) => $$"""
            void Main() {
                u16 targetX = 0;
                Video.Init();
                Scene.Load("collectibles.tmj");
                Camera.Init({{width}}, 0, {{height}});
                while (true) {
                    Camera.SetPosition({{setPositionArgs}});
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;

        var constantXSource = Program("0, 0");
        var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            constantXSource,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var packed = prepared.LibraryMap()
            ?? throw new InvalidOperationException("The 122x30 scene no longer compiles to a WorldPack.");
        Assert.False(prepared.BackgroundImage.StreamsColumns, "The constant-X program must not report horizontal column streaming.");

        var scrollingSource = Program("(i16)targetX, 0");
        var scrollingPrepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            scrollingSource,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        Assert.True(scrollingPrepared.BackgroundImage.StreamsColumns, "The horizontally scrolling program must report column streaming in the description.");

        var constantXBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            constantXSource,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: packed.SerializedBytes);
        Assert.False(
            constantXBuild.Report.FixedSymbols.ContainsKey(Portable2DNesCamera.ColumnLeadFillLabel),
            "A packed camera that holds X at constant 0 must not emit the unused column lead.");

        var cpu = new NesTestCpu(constantXBuild.Rom);
        cpu.RunFrames(6);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        NesNameTableRing.AssertShowsTheWorld(cpu, packed.LoweredWorld, 0, "Constant X=0 frame");

        var scrollingBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            scrollingSource,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: packed.SerializedBytes);
        Assert.True(
            scrollingBuild.Report.FixedSymbols.ContainsKey(Portable2DNesCamera.ColumnLeadFillLabel),
            "A packed camera that scrolls horizontally must still emit its column lead.");
        Assert.True(
            constantXBuild.Report.FixedPayloadBytes < scrollingBuild.Report.FixedPayloadBytes,
            $"Dropping the unused column lead must shrink fixed PRG payload (got constant={constantXBuild.Report.FixedPayloadBytes}, scrolling={scrollingBuild.Report.FixedPayloadBytes}).");

        var targetXAddr = scrollingBuild.Report.UserVariables.Single(v => v.Name.EndsWith("targetX", StringComparison.Ordinal)).Address;
        var scrollingCpu = new NesTestCpu(scrollingBuild.Rom);
        scrollingCpu.RunFrames(4);
        for (var x = 8; x <= 128; x += 8)
        {
            scrollingCpu.SetRam(targetXAddr, (byte)(x & 0xFF));
            scrollingCpu.SetRam((ushort)(targetXAddr + 1), (byte)(x >> 8));
            scrollingCpu.RunFrames(scrollingCpu.PhysicalFrames + 2);
        }

        Assert.DoesNotContain(scrollingCpu.PpuWrites, scrollingCpu.IsUnsafe);
        Assert.Equal(128, NesNameTableRing.CameraX(scrollingCpu, scrollingBuild.Report));
        NesNameTableRing.AssertShowsTheWorld(scrollingCpu, packed.LoweredWorld, 128, "Scrolled X=128 frame");
    }

    // The streaming belongs to the camera: the raw streaming calls are no longer part of the language.
    [Theory]
    [InlineData("map_stream_column(20, 0, 0, 11);")]
    [InlineData("map_stream_row(0, 0, 0, 20);")]
    public void The_retired_raw_streaming_calls_are_unknown_functions(string call)
    {
        var source = $$"""
                       void Main() {
                           Video.Init();
                           Scene.Column(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
                           Scene.Map(1, 0, 11);
                           {{call}}
                       }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(source), DiagnosticCodes.UndeclaredCall);

        Assert.StartsWith($"Function '{call[..call.IndexOf('(')]}' called in function 'Main' is not declared;", exception.Message, StringComparison.Ordinal);
    }

    private static int WalkedTile(int column, int row) => 1 + (column + 3 * row) % 7;

    // A program whose camera follows the targets the test sets in RAM over a world of tiles WalkedTile gives, with the
    // given number of retained sprites drawn every frame.
    private static string WalkedWorldSource(int width, int height, int band, int sprites, bool horizontalOnly = false)
    {
        var columns = string.Join(Environment.NewLine, Enumerable.Range(0, width).Select(column =>
            $"    Scene.Column({column}, {string.Join(", ", Enumerable.Range(0, height).Select(row => WalkedTile(column, row)))});"));
        var draws = string.Join(Environment.NewLine, Enumerable.Range(0, sprites).Select(index => $"        Sprite.Draw(marker, {8 + index * 9}, {20 + index * 7}, 0, false, 0);"));
        return $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Marker = Sprite.Asset("assets/sprites/actor.png");
            void Main() {
                Video.Init();
            {{columns}}
                Scene.Map({{width}}, 0, {{height}});
                Camera.Init({{width}}, 0, {{band}});
                u16 targetX = 0;
                u16 targetY = 0;
                while (true) {
                    Video.WaitVBlank();
            {{draws}}
                    Camera.SetPosition((i16)targetX, {{(horizontalOnly ? "0" : "(i16)targetY")}});
                    Camera.Apply();
                }
            }
            """;
    }

    // A raw camera whose columns hold every row of a 44-row world stops at the world's bottom, Y 112, like a packed one
    // (#2110): the Y limit is not the 255 of a byte, past which the screen would show the nametables' rows 0 and 1 again
    // from Y 240.
    [Fact]
    public void A_camera_whose_raw_columns_cover_the_world_stops_at_the_worlds_bottom_whatever_Y_the_program_asks_for()
    {
        const int width = 80;
        const int height = 44;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            WalkedWorldSource(width, height, height, 0), TestRepository.Path("samples/actor-framework"), sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True((build.Rom[6] & 0x08) != 0, "The camera no longer takes four-screen nametables, so the test no longer asks about Y 240.");
        var cpu = new NesTestCpu(build.Rom.ToArray());
        const int worldBottom = (height - 30) * 8;
        var walk = new NesShownWorldWalk(cpu, build.Report, width, height, firstRow: 0, (column, row) => WalkedTile(column, row), (_, _) => new NesPaletteCell(0, true))
        {
            ShownY = requestedY => Math.Min(requestedY, worldBottom),
        };
        walk.Start();
        walk.To((width - NesNameTableRing.ScreenColumns) * 8, 0, 4);
        walk.To(0, 255, 4);

        Assert.True(walk.ColumnsStreamed, "The camera no longer streams columns, so the test no longer exercises the raw column.");
        Assert.True(
            walk.StopsReached == 2 && walk.LowestCameraY == worldBottom,
            $"The camera reached {walk.StopsReached} of 2 stops and went down to Y {walk.LowestCameraY}; it should stop at the scene's bottom, Y {worldBottom}.");
        Assert.True(walk.Wrong.Count == 0, $"{walk.Wrong.Count} wrong cells:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
    }

    // A camera over a world kept whole in ROM follows a target that walks to the world's corners: right, down, left
    // and back up. On every frame, with the display on, every row the picture shows, the overscans' included, holds the
    // world's tiles and palettes, and the rows below a world shorter than the screen hold the empty tile; the camera
    // streams the columns over the nametable cells they replace, writing them only in vertical blanks, each of which
    // ends its writes within the window. A band shorter than the screen still has the world's rows below it, which each
    // step down brings into view at the screen's bottom (#1788), and which each column streamed past the ring's 64
    // columns covers (#1800).
    [Theory]
    [InlineData(80, 40, 20, 4, 0, 0)]
    [InlineData(300, 40, 20, 8, 0, 0)]
    [InlineData(80, 28, 20, 4, 0, 0)]
    [InlineData(80, 44, 36, 4, 0, 48)]
    [InlineData(80, 44, 30, 4, 0, 0)]
    [InlineData(80, 70, 36, 4, 0, 0, true)]
    public void A_camera_walking_a_world_shows_every_row_the_screen_shows(int width, int height, int band, int pixelsPerFrame, int sprites, int bottom, bool horizontalOnly = false)
    {
        var source = WalkedWorldSource(width, height, band, sprites, horizontalOnly);
        // A camera that stays on row 0 over a world taller than the nametables holds still takes the fixed columns when a
        // cartridge with four-screen nametables (MMC3's CHR ROM) carries it.
        var build = horizontalOnly
            ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                source, TestRepository.Path("samples/actor-framework"), sdkLibraryImports: [Portable2DTestLibrary.Import])
            : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source, TestRepository.Path("samples/actor-framework"), sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True((build.Rom[6] & 0x08) != 0, "The camera no longer takes four-screen nametables, so the test no longer streams rows into them.");
        var cpu = new NesTestCpu(build.Rom.ToArray());
        var walk = new NesShownWorldWalk(cpu, build.Report, width, height, firstRow: 0, (column, row) => WalkedTile(column, row), (_, _) => new NesPaletteCell(0, true))
        {
            OverscanInset = NesShownWorldWalk.OverscanInsetOf(firstRow: 0, band),
            ChecksBottomOverscan = true,
        };
        walk.Start();
        var start = walk.Frame;
        var shownFrames = 0;
        walk.OnFrame = _ => shownFrames++;
        var right = (width - NesNameTableRing.ScreenColumns) * 8;
        (int X, int Y)[] stops = [(right, 0), (right, bottom), (0, bottom), (0, 0)];
        var rightStart = walk.Frame;
        walk.To(stops[0].X, stops[0].Y, pixelsPerFrame);
        var horizontalFrames = walk.Frame - rightStart - NesShownWorldWalk.SettleFrames;
        var horizontalPixels = right;
        var verticalFrames = 0;
        var deepestColumnWrite = cpu.PpuWrites.Where(write => write.RenderingEnabled)
            .Select(write => NesVideoSafeObserver.VBlankCyclesElapsed(cpu, write.Cycle))
            .DefaultIfEmpty()
            .Max();
        long deepestLeftWrite = 0;
        foreach (var (x, y) in stops.Skip(1))
        {
            var before = walk.Frame;
            var writesBefore = cpu.PpuWrites.Count;
            walk.To(x, y, pixelsPerFrame);
            var legDepth = cpu.PpuWrites.Skip(writesBefore).Where(write => write.RenderingEnabled)
                .Select(write => NesVideoSafeObserver.VBlankCyclesElapsed(cpu, write.Cycle))
                .DefaultIfEmpty()
                .Max();
            if (x < stops[0].X && y == bottom)
            {
                horizontalFrames += walk.Frame - before - NesShownWorldWalk.SettleFrames;
                horizontalPixels += right;
                deepestLeftWrite = legDepth; // the columns at the world's bottom
            }

            if (x == stops[0].X || x == 0 && y == 0)
            {
                verticalFrames += walk.Frame - before - NesShownWorldWalk.SettleFrames;
            }
        }

        Assert.True(walk.ColumnsStreamed == width > NesNameTableRing.RingColumns, "The walk no longer streams columns past the ring's 64 exactly when the scene is wider.");

        // The walk right streams columns: its vertical blanks end their writes inside the cycles the build prices the
        // frame of a column at (NesRawColumnCommit).
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: true);
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            TestRepository.Path("samples/actor-framework"),
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var price = plan.VideoSafeCycleCost(NesLibraryStaticSetup.RawColumnCommit(new NesCameraConfig(width, height, 0, Math.Min(band, 2 * NesPackedCameraRuntime.NameTableRows), UseFourScreenNametables: true), program).Cycles);
        Assert.True(
            deepestColumnWrite <= price,
            $"Walking right, a vertical blank ended its writes {deepestColumnWrite} CPU cycles in, past the {price} the build prices its frame at.");
        Assert.True(
            deepestLeftWrite <= price,
            $"Walking left at the bottom, a vertical blank ended its writes {deepestLeftWrite} CPU cycles in, past the {price} the build prices its frame at.");
        // No write of the walk leaves the nametables.
        Assert.DoesNotContain(
            cpu.PpuWrites,
            write => write.RenderingEnabled && write.Register == 0x2007 && write.VramAddress is { } address && address is < 0x2000 or >= 0x3000 and < 0x3F00);
        // Down and up the world the camera keeps at least the speed the NES guarantees it, 4 pixels a frame (or the
        // target's own when it is slower).
        var verticalPixels = 2 * bottom;

        var guaranteed = Math.Min(pixelsPerFrame, 4);
        Assert.True(
            horizontalPixels == 0 || horizontalFrames <= (horizontalPixels / guaranteed) + 12,
            $"The camera walked {horizontalPixels} pixels right and left in {horizontalFrames} frames, {(double)horizontalPixels / horizontalFrames:F2} a frame; it must keep {guaranteed}.");
        Assert.True(
            verticalPixels == 0 || verticalFrames <= (verticalPixels / guaranteed) + 12,
            $"The camera walked {verticalPixels} pixels down and up in {verticalFrames} frames, {(double)verticalPixels / verticalFrames:F2} a frame; it must keep {guaranteed}.");

        Assert.True(shownFrames == walk.Frame - start, $"The display went off on {walk.Frame - start - shownFrames} frames of the walk.");
        Assert.True(walk.StopsReached == stops.Length, $"The picture reached {walk.StopsReached} of the walk's {stops.Length} stops; it stopped at {NesShownCamera.Read(cpu, build.Report)}.");
        Assert.True(walk.Wrong.Count == 0, $"{walk.Wrong.Count} wrong cells:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
        var nmiToLastWrite = NesColumnLeadTests.NmiToLastWrite(cpu);
        Assert.True(
            nmiToLastWrite.Max() <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow,
            $"A vertical blank ended its PPU writes {nmiToLastWrite.Max()} cycles after the NMI, past the {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow}-cycle window.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // A camera whose target lies far away walks there a tile a frame at most instead of jumping there, on every frame
    // toward it: also 128 pixels or more away on an axis whose position fits a byte, which does not wrap at 256. It
    // walks from its start, above a scene shorter than the screen (#3666): 8 rows above the 14-row one, 12 above the
    // 4-row one.
    [Theory]
    [InlineData(32, 14, 0, 56, -64)]
    [InlineData(32, 60, 0, 200, 0)]
    [InlineData(57, 4, 200, 0, -96)]
    public void A_camera_walks_to_a_far_target_instead_of_jumping(int width, int height, int targetX, int targetY, int startY)
    {
        var column = string.Join(", ", Enumerable.Range(0, height).Select(row => row % 4 + 1));
        var source = $$"""
                       void Main() {
                           Video.Init();
                           Scene.Column(0, {{column}});
                           Scene.Map({{width}}, 0, {{height}});
                           Camera.Init({{width}}, 0, {{height}});
                           while (true) {
                               Video.WaitVBlank();
                               Camera.SetPosition({{targetX}}, {{targetY}});
                               Camera.Apply();
                           }
                       }
                       """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var cpu = new NesTestCpu(build.Rom);
        var shown = new List<(int X, int Y)>();
        for (var frame = 1; frame <= 80; frame++)
        {
            cpu.RunFrames(frame);
            cpu.RunUntilScanline(240);
            if (cpu.RenderingEnabled)
            {
                shown.Add(NesShownCamera.Read(cpu, build.Report));
            }
        }

        // The first frame with the display on shows the scroll left from before the camera's first frame.
        shown.RemoveAt(0);
        Assert.True(
            shown[0] == (0, startY)
            && shown[^1] == (targetX, targetY)
            && shown.Zip(shown.Skip(1)).All(pair => pair.Second.X - pair.First.X is >= 0 and <= 8 && pair.Second.Y - pair.First.Y is >= 0 and <= 8),
            $"The picture's camera went {string.Join(", ", shown)}, not to ({targetX}, {targetY}) by a tile a frame at most.");
    }

    // Scene.Map puts the world's rows from its own stream row, and the camera of a world kept whole in ROM writes the
    // columns it streams from camera_init's (#1608): over the two visible nametables, as over four-screen ones, the two
    // must be one row. The camera at the world's row builds.
    [Theory]
    [InlineData(10, null)]
    [InlineData(12, "Camera.Init(40, 12, 4) must start its stream area at the scene's stream row, 10")]
    [InlineData(0, "Camera.Init(40, 0, 4) must start its stream area at the scene's stream row, 10")]
    public void A_world_map_camera_starts_its_stream_area_at_the_world_maps_row(int streamY, string? message)
    {
        var source = $$"""
                       void Main() {
                           Scene.Column(0, 1, 2, 3, 4);
                           Scene.Map(40, 10, 4);
                           Camera.Init(40, {{streamY}}, 4);
                           while (true) {
                               Camera.SetPosition(8, 0);
                               Camera.Apply();
                           }
                       }
                       """;

        if (message is null)
        {
            var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
            Assert.True((rom[6] & 0x08) == 0, "The camera no longer takes the two visible nametables, so the case no longer covers them.");
            return;
        }

        var exception = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source),
            DiagnosticCodes.SdkArgumentOutOfRange,
            $"Camera.Init(40, {streamY}, 4)");
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_vertical_camera_stream_start_outside_four_screen_buffer()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 1);
                                  Scene.Map(1, 0, 1);
                                  Camera.Init(1, 60, 1);
                                  while (true) {
                                      Camera.SetPosition(0, 1);
                                      Camera.Apply();
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source),
            DiagnosticCodes.SdkArgumentOutOfRange,
            "Camera.Init(1, 60, 1)");

        Assert.Contains("NES four-screen free scroll stream area must fit within the 60-row four-screen height", exception.Message);
    }

}
