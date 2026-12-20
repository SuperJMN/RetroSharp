namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The NES packed-camera profile performs two independent pieces of work inside one hardware
/// VBlank: the packed background column commit and the retained-OAM publication. Each used to
/// carry its own isolated cap and neither was checked against the other, so a program could be
/// emitted whose joint commit overran VBlank and wrote to <c>$2007</c>/OAM on rendered
/// scanlines. On hardware that is visible corruption.
/// <para>
/// These tests hold the terminal condition: every shipping NES sample completes its video-safe
/// work inside VBlank while the camera is actually streaming, and a configuration that cannot
/// is rejected at build time instead of emitted silently.
/// </para>
/// <para>
/// The cases that build the shipping samples through the CLI live in
/// <c>RetroSharp.Cli.Tests</c>' <c>NesSampleVideoSafeBudgetTests</c>.
/// </para>
/// </summary>
public sealed class NesVideoSafeBudgetTests(ITestOutputHelper output)
{
    /// <summary>
    /// A streaming band that is tall enough to overrun VBlank on its own, driven by held input so
    /// the camera actually commits every few frames. The camera starts 160 pixels in, so that it runs
    /// past the 64 columns the nametables hold from boot while it is observed and its lead streams
    /// the columns ahead of it.
    /// </summary>
    [Fact]
    public void Tall_streaming_band_with_retained_sprites_publishes_only_inside_vblank()
    {
        var directory = TestRepository.Directory("samples/phase-banked-frame");
        var scene = File.ReadAllText(Path.Combine(directory, "src", "scene.rcs"))
            .Replace("const i16 StreamHeight = 4;", "const i16 StreamHeight = 30;", StringComparison.Ordinal)
            .Replace("cameraX = 0;", "cameraX = 160;", StringComparison.Ordinal);
        Assert.Contains("StreamHeight = 30;", scene, StringComparison.Ordinal);
        Assert.Contains("cameraX = 160;", scene, StringComparison.Ordinal);
        var source = scene + Environment.NewLine + File.ReadAllText(Path.Combine(directory, "src", "control.rcs"));
        var built = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var observation = NesVideoSafeObserver.Observe(built.Rom, ["right", "b"]);
        output.WriteLine($"streamHeight=30 {observation}");
        Assert.True(observation.MaximumDataWrites > 30, "The band must actually commit while streaming.");
        Assert.True(observation.MaximumOamWrites > 0, "Retained sprites must share the same window.");
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.NewResets);
    }

    [Fact]
    public void Maximum_static_band_and_sixty_sprite_shape_is_accepted()
    {
        // The nes-oam-dma-v1 high-sprite publication, paired with the maximum static column band.
        var fullBandAndSprites = NesFramePlan.Create(
            NesPhysicalFrameScheduler.CodeBankedProfileName,
            hasFrameBoundary: true,
            retainedOamByteCount: 240,
            usesPackedColumns: true,
            useSequentialOamPublication: false,
            useFourScreenNametables: true);
        fullBandAndSprites.RequireVideoSafeBudget(
            new NesPackedColumnCommit(0, NesPackedCameraBudget.MaximumColumnPayloadTiles),
            "nes-oam-dma-v1");

        // A sprite-only frame with the largest hardware OAM page publication.
        var sprites = NesFramePlan.Create(
            NesPhysicalFrameScheduler.CodeBankedProfileName,
            hasFrameBoundary: true,
            retainedOamByteCount: 256,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        sprites.RequireVideoSafeBudget(null, "sprite-only");
    }

    /// <summary>
    /// The camera of a world kept whole in ROM commits its column in the vertical blank too (#1579): the
    /// build prices it, the plain and the word-cursor read alike, and refuses a commit that does not fit
    /// beside the frame's sprites, with the offending numbers.
    /// </summary>
    [Fact]
    public void Mapper0_column_commit_is_priced_and_refused_when_it_cannot_fit_vblank()
    {
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 256,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var narrow = new NesRawColumnCommit(30, 8, WordCursor: false, ActiveWorlds: 0, WrappedColumnCheck: true);
        var wide = narrow with { WordCursor = true };
        var activated = new NesRawColumnCommit(30, 0, WordCursor: false, ActiveWorlds: 4, WrappedColumnCheck: false);

        output.WriteLine($"narrow {narrow.Cycles}, wide {wide.Cycles}, four activated scenes {activated.Cycles} cycles; window {plan.VideoSafeCycleLimit}");
        Assert.True(wide.Cycles > narrow.Cycles, "The word cursor's reads are no longer priced above the plain ones.");
        Assert.True(
            (narrow with { TileRuns = 2 }).Cycles > narrow.Cycles,
            "The PPUADDR pair of a column's run in the nametable below (#1585) is no longer priced.");
        plan.RequireVideoSafeBudget(narrow.Cycles, narrow.Rows, narrow.AttributeRows, "a 30-row band over a narrow scene");
        plan.RequireVideoSafeBudget(wide.Cycles, wide.Rows, wide.AttributeRows, "a 30-row band over a scene wider than 255 columns");
        var error = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => plan.RequireVideoSafeBudget(activated.Cycles, activated.Rows, activated.AttributeRows, "a 30-row band over four activated scenes"),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        output.WriteLine(error.Message);
        Assert.Contains("a 30-row band over four activated scenes", error.Message, StringComparison.Ordinal);
        Assert.Contains("30 column tiles", error.Message, StringComparison.Ordinal);
        Assert.Contains("256 retained OAM bytes", error.Message, StringComparison.Ordinal);
        Assert.Contains(plan.VideoSafeCycleCost(activated.Cycles).ToString(), error.Message, StringComparison.Ordinal);
        Assert.Contains(plan.VideoSafeCycleLimit.ToString(), error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// In a program whose tiles change, the plain camera builds each column in RAM before the vertical blank and its
    /// commit copies it (#4717). The crowded edges game walks over its level inside the price the build gives that
    /// commit, and its vertical blanks end no later than those of the same walk in a program that changes no tile,
    /// which reads the column from ROM.
    /// </summary>
    [Fact]
    public void A_staged_plain_column_s_commit_walks_inside_its_price_and_no_deeper_than_the_commit_from_rom()
    {
        var staged = SetTilePrograms.CrowdedEdgesLevelGame;
        const string column = "Scene.SetTile(1024, nextY, \"coin\")";
        const string row = "Scene.SetTile(nextX, 208, \"coin\")";
        Assert.Contains(column, staged, StringComparison.Ordinal);
        Assert.Contains(row, staged, StringComparison.Ordinal);
        var unstaged = staged.Replace(column, "true", StringComparison.Ordinal).Replace(row, "true", StringComparison.Ordinal);
        var directory = SetTilePrograms.CrowdedEdgesNarrowWorldsDirectory;

        long Deepest(string source)
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.False(
                build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel),
                "The scene is no longer kept whole in ROM: the camera streams it through the packed camera.");
            var cpu = new NesTestCpu(build.Rom);
            cpu.RunFrames(700);
            var rendered = cpu.PpuWrites.Where(write => write.RenderingEnabled).ToArray();
            Assert.True(rendered.Count(write => write.Register == 0x2007) >= 80 * 30, "The camera no longer streams the level's columns.");
            Assert.DoesNotContain(rendered, cpu.IsUnsafe);
            return rendered.Max(write => NesVideoSafeObserver.VBlankCyclesElapsed(cpu, write.Cycle));
        }

        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            staged,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var commit = NesLibraryStaticSetup.RawColumnCommit(new NesCameraConfig(144, 30, 0, 30, UseFourScreenNametables: false), program);
        Assert.True(commit.StagedTiles, "The build no longer prices the column of a program whose tiles change as a staged one.");
        Assert.True(commit.Cycles < (commit with { StagedTiles = false }).Cycles, "A staged column is no longer priced under the same column read from ROM.");
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var price = plan.VideoSafeCycleCost(commit.Cycles);
        var deepest = Deepest(staged);
        var fromRom = Deepest(unstaged);
        output.WriteLine($"A staged column: the last PPU write of a vertical blank came at most {deepest} CPU cycles after it started, {fromRom} with the column read from ROM; the build prices the staged frame at {price}.");
        Assert.True(deepest <= price, $"The frame reached {deepest} CPU cycles into the vertical blank, past the {price} the build prices it at.");
        Assert.True(
            deepest <= fromRom,
            $"A staged column's frame reached {deepest} CPU cycles into the vertical blank, and the same column read from ROM {fromRom}: the staged commit grew.");
    }

    /// <summary>
    /// The check runs where the camera is configured, and its price holds on the ROM: worlds kept whole in
    /// ROM and activated in turn, under a camera that streams their columns, read each tile through a dispatch
    /// over the worlds. Two of them walk inside the price; five would take the column past the vertical blank,
    /// and fail the build instead (#1579).
    /// </summary>
    [Fact]
    public void A_camera_over_activated_worlds_walks_inside_its_price_and_too_many_worlds_fail_the_build()
    {
        const int width = 40;
        const int height = 30;
        var data = Enumerable.Range(0, width * height).Select(cell => 1 + (cell % 2)).ToArray();

        static string Source(int worlds) =>
            string.Concat(Enumerable.Range(0, worlds).Select(world => $"SceneAsset World{world} = Scene.Load(\"world{world}.tmj\");\n")) + $$"""
            void Main()
            {
                u16 targetX = 0;
                Video.Init();
                Camera.Init({{width}}, 0, {{height}});
                Scene.BeginActivate(World{{worlds - 1}});
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true)
                {
                    Camera.SetPosition((i16)targetX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (targetX < {{(width - 32) * 8}}) { targetX += 2; }
                }
            }
            """;

        string Worlds(int worlds) => CollectiblePrograms.Worlds(
            "tile-pieces",
            8,
            width,
            height,
            Enumerable.Range(0, worlds).Select(world => ($"world{world}.tmj", data, (object[]?)null)).ToArray());

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            Source(2),
            Worlds(2),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.False(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel),
            "The scenes are no longer kept whole in ROM: the camera streams them through the packed camera.");
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(400);
        Assert.True(
            NesNameTableRing.CameraX(cpu, build.Report) == (width - 32) * 8,
            $"The camera no longer walks to the right end of the scene (it stopped at x {NesNameTableRing.CameraX(cpu, build.Report)}).");
        var rendered = cpu.PpuWrites.Where(write => write.RenderingEnabled).ToArray();
        Assert.True(rendered.Count(write => write.Register == 0x2007) >= (width - 32) * height, "The camera no longer streams the scene's columns.");
        Assert.DoesNotContain(rendered, cpu.IsUnsafe);
        var deepest = rendered.Max(write => NesVideoSafeObserver.VBlankCyclesElapsed(cpu, write.Cycle));
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            Source(2),
            Worlds(2),
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var commit = NesLibraryStaticSetup.RawColumnCommit(new NesCameraConfig(width, height, 0, height, UseFourScreenNametables: false), program);
        Assert.True(commit.ActiveWorlds == 2, $"The commit no longer dispatches its reads over the two scenes ({commit.ActiveWorlds}).");
        var price = plan.VideoSafeCycleCost(commit.Cycles);
        output.WriteLine($"Two activated scenes: the last PPU write of a vertical blank came at most {deepest} CPU cycles after it started; the build prices the frame at {price}.");
        Assert.True(deepest <= price, $"The frame reached {deepest} CPU cycles into the vertical blank, past the {price} the build prices it at.");

        var error = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                Source(5),
                Worlds(5),
                sdkLibraryImports: [Portable2DTestLibrary.Import]),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        output.WriteLine(error.Message);
        Assert.Contains(
            $"NES camera over a {width}-column scene kept whole in ROM streaming columns of {height} rows does not fit the NTSC video-safe window",
            error.Message,
            StringComparison.Ordinal);
    }
}
