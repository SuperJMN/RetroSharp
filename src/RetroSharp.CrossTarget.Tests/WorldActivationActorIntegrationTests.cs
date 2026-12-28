namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class WorldActivationActorIntegrationTests
{
    // An ActorSlots pool of a game-owned actor that Tiled spawns can fill.
    private const string Walker = """
                                  struct Walker : IActor
                                  {
                                      i16 x;
                                      i16 y;
                                      pure bool IsActive() => true;
                                      pure i16 X() => x;
                                      pure i16 Y() => y;
                                      void Draw(i16 screenX, i16 screenY) { }
                                      void Spawn(i16 spawnX, i16 spawnY) { x = spawnX; y = spawnY; }
                                  }
                                  """;

    [Fact]
    public void Targets_publish_the_internal_world_active_query_with_their_runtime_status()
    {
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        foreach (var (baseCatalog, expectedStatus) in new[]
                 {
                     (RetroSharp.GameBoy.GameBoyTarget.Intrinsics, TargetIntrinsicImplementationStatus.Supported),
                     (RetroSharp.NES.NesTarget.Intrinsics, TargetIntrinsicImplementationStatus.Supported),
                 })
        {
            Assert.False(baseCatalog.TryResolve(Portable2DPlugin.WorldIsActiveOperationId, out _));
            var catalog = baseCatalog.WithSdkPlugins(plugins);
            Assert.True(catalog.TryResolve(Portable2DPlugin.WorldIsActiveOperationId, out var descriptor));
            Assert.True(descriptor.IsPluginOperation);
            Assert.Equal(Portable2DPlugin.WorldIsActiveOperationId, descriptor.IntrinsicId);
            Assert.Equal(TargetIntrinsicReturnKind.Bool, descriptor.ReturnKind);
            Assert.Equal(expectedStatus, descriptor.ImplementationStatus);
            var operand = Assert.Single(descriptor.CompileTimeOperands);
            Assert.Equal(TargetIntrinsicOperandRole.AssetRef, operand.Role);
        }
    }

    [Fact]
    public void User_source_cannot_call_the_compiler_internal_world_active_query()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              SceneAsset Stage1 = Scene.Load("actors.tmj");
                              void Main()
                              {
                                  bool active = portable2d_world_is_active(Stage1);
                              }
                              """;

        foreach (var prepare in Preparers())
        {
            var error = DiagnosticAssert.Throws(() => prepare(source), DiagnosticCodes.PluginSourceError, source, "portable2d_world_is_active(Stage1)");
            Assert.Equal("The active-scene query is compiler-internal and cannot be called from user source.", error.Diagnostics[0].Message);
        }
    }

    public static TheoryData<string, string> InvalidWorldOperands => new()
    {
        {
            "SpriteAsset Player = Sprite.Asset(\"player.png\");",
            "enemies.SpawnLayer(Player, \"actors\", 0, 0);"
        },
        {
            "",
            "i16 selectedWorld = 0; enemies.SpawnLayer(selectedWorld, \"actors\", 0, 0);"
        },
    };

    [Theory]
    [MemberData(nameof(InvalidWorldOperands))]
    public void Spawn_layers_reject_non_world_and_runtime_operands_on_both_targets(
        string declaration,
        string spawn)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SceneAsset Stage1 = Scene.Load("actors.tmj");
                       {{declaration}}
                       {{Walker}}
                       void Main()
                       {
                           ActorSlots<Walker, 2> enemies;
                           {{spawn}}
                       }
                       """;

        foreach (var prepare in Preparers())
        {
            var exception = DiagnosticAssert.ThrowsCode(() => prepare(source), DiagnosticCodes.PluginSourceError);
            Assert.Contains("SpawnLayer reads the spawns of its scene when the game compiles, so it takes a SceneAsset the game declares", exception.Message, StringComparison.Ordinal);
        }
    }

    private static IEnumerable<Func<string, PreparedTargetProgram>> Preparers()
    {
        yield return PrepareGameBoy;
        yield return PrepareNes;
    }

    private static PreparedTargetProgram PrepareGameBoy(string source) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)
        {
            BaseDirectory = ActorSampleDirectory(),
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static PreparedTargetProgram PrepareNes(string source) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities)
        {
            BaseDirectory = ActorSampleDirectory(),
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static string ActorSampleDirectory() =>
        Path.GetDirectoryName(TestRepository.File("samples/actor-framework/assets/maps/actors.tmj"))!;
}
