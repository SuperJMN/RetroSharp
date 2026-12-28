namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;
using GbCompiler = ExplicitPortable2DTestHost.GameBoy;
using NesCompiler = ExplicitPortable2DTestHost.Nes;

public sealed class WorldActivationTracerTests
{
    [Fact]
    public void Shared_preparation_preserves_worlds_and_the_stage1_stage2_stage1_lifecycle_on_both_targets()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              SceneAsset Stage2 = Scene.Load("stage2.tmj");

                              void Main()
                              {
                                  Scene.BeginActivate(Stage1);
                                  bool stage1Ready = Scene.AdvanceActivation();
                                  Scene.BeginActivate(Stage2);
                                  bool stage2Ready = Scene.AdvanceActivation();
                                  Scene.BeginActivate(Stage1);
                                  bool stage1ReadyAgain = Scene.AdvanceActivation();
                              }
                              """;

        var gameBoy = PrepareGameBoy(source);
        var nes = PrepareNes(source);

        Assert.Equal(
            ["Stage1:stage1.tmj", "Stage2:stage2.tmj"],
            gameBoy.WorldActivationProgram.Catalog.Worlds.Select(WorldSummary));
        Assert.Equal(
            gameBoy.WorldActivationProgram.Catalog.Worlds.Select(WorldSummary),
            nes.WorldActivationProgram.Catalog.Worlds.Select(WorldSummary));
        Assert.Null(gameBoy.WorldActivationProgram.Catalog.StartupWorld);
        Assert.Null(nes.WorldActivationProgram.Catalog.StartupWorld);

        string[] expectedLifecycle =
        [
            "begin:Stage1",
            "advance",
            "begin:Stage2",
            "advance",
            "begin:Stage1",
            "advance",
        ];
        Assert.Equal(expectedLifecycle, gameBoy.WorldActivationProgram.Operations.Select(OperationSummary));
        Assert.Equal(
            gameBoy.WorldActivationProgram.Operations.Select(OperationSummary),
            nes.WorldActivationProgram.Operations.Select(OperationSummary));
    }

    [Fact]
    public void One_world_keeps_the_existing_automatic_startup_path_on_both_targets()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("assets/maps/stage1-short.tmj");

                              void Main()
                              {
                                  Video.Init();
                              }
                              """;
        var baseDirectory = TestRepository.Path("samples/tiled-hscroll");
        var gameBoy = PrepareGameBoy(source, baseDirectory);
        var nes = PrepareNes(source, baseDirectory);

        Assert.Equal("Stage1", gameBoy.WorldActivationProgram.Catalog.StartupWorld?.Handle.Name);
        Assert.Equal("Stage1", nes.WorldActivationProgram.Catalog.StartupWorld?.Handle.Name);
        Assert.Empty(gameBoy.WorldActivationProgram.Operations);
        Assert.Empty(nes.WorldActivationProgram.Operations);
        Assert.False(gameBoy.WorldActivationProgram.RequiresTargetAdapter);
        Assert.False(nes.WorldActivationProgram.RequiresTargetAdapter);

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(NesCompiler.CompileSource(source, baseDirectory));
    }

    public static TheoryData<string, string> InvalidBeginOperands => new()
    {
        {
            """
            SceneAsset Stage1 = Scene.Load("stage1.tmj");
            SpriteAsset Player = Sprite.Asset("player.png");
            void Main() { Scene.BeginActivate(Player); }
            """,
            "SceneAsset parameter 'Scene.BeginActivate.scene' takes a SceneAsset, but 'Player' is a SpriteAsset."
        },
        {
            """
            SceneAsset Stage1 = Scene.Load("stage1.tmj");
            void Main() { Scene.BeginActivate("Stage1"); }
            """,
            "SceneAsset parameter 'Scene.BeginActivate.scene' takes a SceneAsset: a declared SceneAsset, such as Stage1, or another SceneAsset field, local or parameter."
        },
        {
            """
            SceneAsset Stage1 = Scene.Load("stage1.tmj");
            void Main() { Scene.BeginActivate(MissingWorld); }
            """,
            "Use of undeclared variable 'MissingWorld' in 'Main'"
        },
    };

    [Theory]
    [MemberData(nameof(InvalidBeginOperands))]
    public void Begin_activation_rejects_non_world_runtime_and_string_operands_on_both_targets(
        string body,
        string expectedMessage)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        foreach (var prepare in new Func<string, PreparedTargetProgram>[] { PrepareGameBoy, PrepareNes })
        {
            var exception = Assert.ThrowsAny<InvalidOperationException>(() => prepare(source));
            Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Helper_local_does_not_shadow_a_global_world_handle_after_the_helper_returns_on_either_target()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");

                              void Touch()
                              {
                                  i16 Stage1 = 0;
                                  Stage1 += 1;
                              }

                              void Main()
                              {
                                  Touch();
                                  Scene.BeginActivate(Stage1);
                              }
                              """;

        Assert.Equal("begin:Stage1", Assert.Single(PrepareGameBoy(source).WorldActivationProgram.Operations.Select(OperationSummary)));
        Assert.Equal("begin:Stage1", Assert.Single(PrepareNes(source).WorldActivationProgram.Operations.Select(OperationSummary)));
    }

    public static TheoryData<string> IndependentRuntimeScopes => new()
    {
        """
        SceneAsset Stage1 = Scene.Load("stage1.tmj");

        void Main()
        {
            if (true)
            {
                i16 Stage1 = 0;
                Stage1 += 1;
            }

            Scene.BeginActivate(Stage1);
        }
        """,
        """
        SceneAsset Stage1 = Scene.Load("stage1.tmj");

        void ActivateGlobal()
        {
            Scene.BeginActivate(Stage1);
        }

        void Main()
        {
            i16 Stage1 = 0;
            ActivateGlobal();
        }
        """,
    };

    [Theory]
    [MemberData(nameof(IndependentRuntimeScopes))]
    public void Nested_blocks_and_called_functions_keep_independent_runtime_identifier_scopes(string body)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        Assert.Equal("begin:Stage1", Assert.Single(PrepareGameBoy(source).WorldActivationProgram.Operations.Select(OperationSummary)));
        Assert.Equal("begin:Stage1", Assert.Single(PrepareNes(source).WorldActivationProgram.Operations.Select(OperationSummary)));
    }

    [Fact]
    public void A_number_a_helper_passes_where_a_scene_goes_is_reported_at_the_helper()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");

                              void Activate(i16 world)
                              {
                                  Scene.BeginActivate(world);
                              }

                              void Main()
                              {
                                  i16 selectedWorld = 0;
                                  Activate(selectedWorld);
                              }
                              """;

        foreach (var prepare in new Func<string, PreparedTargetProgram>[] { PrepareGameBoy, PrepareNes })
        {
            var exception = DiagnosticAssert.ThrowsCode(() => prepare(source), DiagnosticCodes.ResourceSymbolUse);
            Assert.Contains(
                "SceneAsset parameter 'Scene.BeginActivate.scene' takes a SceneAsset: a declared SceneAsset, such as Stage1, or another SceneAsset field, local or parameter.",
                exception.Message,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Both_target_catalogs_use_a_typed_world_resource_operand_and_bool_advance_result()
    {
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        foreach (var (baseCatalog, expectedStatus) in new[]
                 {
                     (RetroSharp.GameBoy.GameBoyTarget.Intrinsics, TargetIntrinsicImplementationStatus.Supported),
                     (RetroSharp.NES.NesTarget.Intrinsics, TargetIntrinsicImplementationStatus.Supported),
                 })
        {
            Assert.False(baseCatalog.TryResolve(Portable2DPlugin.WorldBeginActivateOperationId, out _));
            Assert.False(baseCatalog.TryResolve(Portable2DPlugin.WorldAdvanceActivationOperationId, out _));
            var catalog = baseCatalog.WithSdkPlugins(plugins);
            Assert.True(catalog.TryResolve(Portable2DPlugin.WorldBeginActivateOperationId, out var begin));
            Assert.True(begin.IsPluginOperation);
            Assert.Equal(Portable2DPlugin.WorldBeginActivateOperationId, begin.IntrinsicId);
            Assert.Equal(TargetIntrinsicReturnKind.Void, begin.ReturnKind);
            Assert.Equal(expectedStatus, begin.ImplementationStatus);
            var world = Assert.Single(begin.CompileTimeOperands);
            Assert.Equal(TargetIntrinsicOperandRole.AssetRef, world.Role);

            Assert.True(catalog.TryResolve(Portable2DPlugin.WorldAdvanceActivationOperationId, out var advance));
            Assert.True(advance.IsPluginOperation);
            Assert.Equal(Portable2DPlugin.WorldAdvanceActivationOperationId, advance.IntrinsicId);
            Assert.Equal(TargetIntrinsicReturnKind.Bool, advance.ReturnKind);
            Assert.Equal(expectedStatus, advance.ImplementationStatus);
            Assert.Equal(0, advance.Arity);
        }
    }

    // A non-inline helper that can be emitted once as a shared body keeps parameter-decided activation arms (#2880, #3486),
    // while expanded helpers such as Scene.BeginActivate still prune untaken constant scene branches.
    [Fact]
    public void A_non_inline_helper_that_can_be_shared_keeps_its_constant_branch_activation()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              static class Counter { static u8 n; }

                              void Maybe(bool activate)
                              {
                                  Counter.n += 1;
                                  Counter.n += 2;
                                  Counter.n += 3;
                                  Counter.n += 4;
                                  Counter.n += 5;
                                  Counter.n += 6;
                                  if (activate)
                                  {
                                      Scene.BeginActivate(Stage1);
                                  }
                              }

                              void Main()
                              {
                                  Maybe(false);
                                  Maybe(false);
                              }
                              """;

        Assert.True(PrepareGameBoy(source).WorldActivationProgram.RequiresTargetAdapter);
        Assert.True(PrepareNes(source).WorldActivationProgram.RequiresTargetAdapter);
    }

    // The scenes the programs declare, which the preparation reads for the camera (#3620).
    private static readonly string Assets = TestRepository.Path("validation/fixtures/world-activation-cross-target-v1/assets");

    private static PreparedTargetProgram PrepareGameBoy(string source) => PrepareGameBoy(source, Assets);

    private static PreparedTargetProgram PrepareGameBoy(string source, string baseDirectory) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static PreparedTargetProgram PrepareNes(string source) => PrepareNes(source, Assets);

    private static PreparedTargetProgram PrepareNes(string source, string baseDirectory) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static string WorldSummary(WorldAssetDeclaration world) =>
        $"{world.Handle.Name}:{world.DeclaredPath}";

    private static string OperationSummary(SdkWorldActivationOperation operation) => operation switch
    {
        SdkWorldActivationOperation.BeginActivate begin => $"begin:{begin.World.Name}",
        SdkWorldActivationOperation.AdvanceActivation => "advance",
        _ => throw new InvalidOperationException($"Unknown scene activation operation '{operation.GetType().Name}'."),
    };
}
