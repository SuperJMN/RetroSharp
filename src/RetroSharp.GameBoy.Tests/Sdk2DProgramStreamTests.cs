namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Language.Frontend;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Sdk2DProgramStreamTests
{
    private const string Source = """
        void tick() {
            Video.WaitVBlank();
            Input.Poll();
            u8 pad = 1;
            pad += 2;
            pad += 3;
            pad += 4;
            pad += 5;
            pad += 6;
            pad += 7;
            pad += 8;
            pad += 9;
            pad += 10;
            pad += 11;
            pad += 12;
            pad += 13;
            pad += 14;
            pad += 15;
            pad += 16;
            pad += 17;
            pad += 18;
            pad += 19;
            pad += 20;
            pad += 21;
            pad += 22;
            pad += 23;
            pad += 24;
            pad += 25;
            pad += 26;
            pad += 27;
            pad += 28;
            pad += 29;
        }

        void Main() {
            Video.Init();
            while (true) {
                tick();
                tick();
            }
        }
        """;

    private static GameBoyVideoProgram Compile()
    {
        return Compile(Source);
    }

    private static GameBoyVideoProgram Compile(string source) =>
        ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, null, null, null, null);

    [Fact]
    public void Empty_subroutine_set_is_byte_identical_to_legacy_collect()
    {
        var program = Compile();
        var legacy = Portable2DAnalysis.Collect(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, SdkResourceDeclarationRegistry.Default));
        var streamed = Portable2DAnalysis.CollectProgram(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities,
            SharedBodyPlan.None,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, SdkResourceDeclarationRegistry.Default),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).FrameRegions,
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).StaticSetup);

        Assert.Empty(streamed.Subroutines);
        var flattened = streamed.Main.Select(item => Assert.IsType<SpriteStreamItem.Op>(item).Operation).ToList();
        Assert.Equal(legacy, flattened);
    }

    // Checked at the collection: no shipped target's capabilities reject a camera move, so no compile reaches it.
    [Fact]
    public void A_camera_move_the_target_cannot_scroll_is_rejected_when_the_program_is_collected_for_it()
    {
        var program = Compile("""
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                i16 x = 4;
                Camera.SetPosition(x, 0);
            }
            """);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Portable2DAnalysis.CollectProgram(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities with { SupportsFineScrollX = false },
            SharedBodyPlan.None,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).FrameRegions,
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).StaticSetup));

        Assert.Contains("Target 'gb' does not support horizontal fine scrolling.", error.Message);
    }

    [Fact]
    public void Every_portable2d_box_query_is_collected_as_its_operation()
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            """
            import RetroSharp.Portable2D;
            void Main() {
                Scene.Column(0, 1, 2);
                Scene.Map(1, 0, 2);
                i16 x = 8;
                i16 y = 16;
                bool inWorld = Scene.AabbTiles(x, y + 2, 8, 8, 1);
                i16 worldTop = Scene.AabbHitTop(x, y, 8, 8, 2);
                i16 inCamera = Camera.AabbTiles(x, y, 8, 8, 4);
                i16 cameraTop = Camera.AabbHitTop(x, y - 1, 8, 8, 3);
            }
            """,
            baseDirectory: null,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));

        var collected = Portable2DAnalysis.CollectProgram(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities,
            SharedBodyPlan.None,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).FrameRegions,
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).StaticSetup);

        Assert.Collection(
            collected.CollisionProgram.InCallOrder(),
            operation =>
            {
                var query = Assert.IsType<SdkWorldAabbCall>(operation);
                Assert.False(query.HitTop);
                Assert.Equal((2, WorldTileFlags.Solid), (query.WorldYOffset, query.Flags));
            },
            operation =>
            {
                var query = Assert.IsType<SdkWorldAabbCall>(operation);
                Assert.True(query.HitTop);
                Assert.Equal(WorldTileFlags.Hazard, query.Flags);
            },
            operation =>
            {
                var query = Assert.IsType<SdkCameraAabbCall>(operation);
                Assert.False(query.HitTop);
                Assert.Equal(WorldTileFlags.Platform, query.Flags);
            },
            operation =>
            {
                var query = Assert.IsType<SdkCameraAabbCall>(operation);
                Assert.True(query.HitTop);
                Assert.Equal((-1, WorldTileFlags.Solid | WorldTileFlags.Hazard), (query.WorldYOffset, query.Flags));
            });
    }

    [Fact]
    public void Subroutined_function_body_is_collected_once_and_referenced_by_call_markers()
    {
        var program = Compile();
        var streamed = Portable2DAnalysis.CollectProgram(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities,
            program.SharedBodyPlan,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, SdkResourceDeclarationRegistry.Default),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).FrameRegions,
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).StaticSetup);

        // The two tick() calls become CallSubroutine markers in the main stream
        // instead of inlining tick's body twice.
        var markers = streamed.Main.OfType<SpriteStreamItem.CallSubroutine>().ToList();
        Assert.Equal(2, markers.Count);
        Assert.All(markers, marker => Assert.Equal("tick", marker.Name));

        Assert.Empty(streamed.Subroutines["tick"]);
    }

    // Preparing the program collects its SDK calls. The diagnostic is placed in the merged text that its span
    // names, where the author's identifiers carry the import's prefix.
    private static void PrepareExpecting(string source, string code, string located)
    {
        var error = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, FullStage1ValidationFixture.Directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()])), code);

        var span = error.Diagnostics[0].Location;
        Assert.NotNull(span.Document);
        Assert.Equal(located, span.Document!.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void A_scene_box_with_flags_out_of_range_is_placed_on_the_flags_argument() =>
        PrepareExpecting(
            "import RetroSharp.Portable2D; void Main() { i16 hit = Scene.AabbTiles(0, 0, 8, 8, 4096); }",
            DiagnosticCodes.SdkArgumentOutOfRange,
            "4096");

    // A frame over its limit through two nested loops is reported at the draw inside them.
    [Fact]
    public void A_draw_in_two_nested_loops_is_placed_on_the_draw() =>
        PrepareExpecting(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Art = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.png", 18, 32);
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    for (u8 t in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, t * 40 + c * 20, 0); } }
                }
            }
            """,
            Portable2DDiagnosticCodes.SdkDrawPasses,
            "Sprite.Draw(Art, 24, t * 40 + c * 20, 0)");

    // Each copy of a call a program holds has a site of its own (#3849), by which a target finds what a plan says of
    // the call it emits: a call written twice, and the one call of a helper expanded where two calls of it stand.
    [Theory]
    [InlineData("void Main() { Scene.Column(0, 1, 2); Scene.Map(1, 10, 2); Camera.Init(1, 10, 2); Camera.Init(1, 10, 2); }")]
    [InlineData("inline void Start() { Camera.Init(1, 10, 2); } void Main() { Scene.Column(0, 1, 2); Scene.Map(1, 10, 2); Start(); Start(); }")]
    public void Each_copy_of_a_call_has_a_site_of_its_own(string source)
    {
        var sites = Portable2DGameBoyLowering.OperationsOf(Compile(source).MachineExtensions).CameraProgram.InitsInCallOrder().Select(init => init.Site).ToList();

        Assert.Equal(2, sites.Count);
        Assert.Equal(2, sites.Distinct().Count());
    }
}
