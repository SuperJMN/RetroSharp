extern alias targetGameBoy;
extern alias targetNes;

namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using System.Collections.Concurrent;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using GbCompiler = ExplicitPortable2DTestHost.GameBoy;
using static NesTestAssets;
using Xunit;

[LongRunning]
public sealed class CrossTargetTypedSpriteResourceDeclarationTests
{
    [Fact]
    public void Typed_sprite_resource_declaration_binds_explicit_layout_named_arguments()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset PlayerRun = Sprite.Asset(
                                  path: "player.png",
                                  sourceFrameWidth: 32,
                                  sourceFrameHeight: 16,
                                  maxPaletteSlots: 1,
                                  logicalWidth: 16,
                                  logicalHeight: 16,
                                  logicalOriginX: 8,
                                  logicalOriginY: 0);

                              void Main() { }
                              """;

        var prepared = Prepare(
            source,
            null,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var asset = Assert.Single(prepared.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>()).Descriptor;

        Assert.Equal("player.png", asset.DeclaredPath);
        Assert.Equal((32, 16), (asset.SourceFrameWidth, asset.SourceFrameHeight));
        Assert.Equal(1, asset.MaxPaletteSlots);
        Assert.Equal((16, 16), (asset.LogicalWidth, asset.LogicalHeight));
        Assert.Equal((8, 0), (asset.LogicalOriginX, asset.LogicalOriginY));
        Assert.True(asset.HasExplicitLayout);
    }

    [Theory]
    [InlineData(
        "SpriteAsset PlayerRun = Sprite.Asset(\"player.png\", 32, 16, 1, 0, 16, 8, 0); void Main() { }",
        "Sprite asset 'PlayerRun' logicalWidth must be a positive compile-time integer constant.")]
    [InlineData(
        "SpriteAsset PlayerRun = Sprite.Asset(\"player.png\", 32, 16, 1, 16, 16, -1, 0); void Main() { }",
        "Sprite asset 'PlayerRun' logicalOriginX must be a non-negative compile-time integer constant.")]
    [InlineData(
        "SpriteAsset PlayerRun = Sprite.Asset(\"player.png\", 32, 16, 1, 16, 16, 24, 0); void Main() { }",
        "Sprite asset 'PlayerRun' logical rectangle at (24, 0) with size 16x16 must fit inside source frame 32x16.")]
    public void Typed_sprite_resource_declaration_rejects_invalid_explicit_layout(string body, string expected)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        var exception = DiagnosticAssert.ThrowsCode(() => Prepare(
            source,
            null,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities), DiagnosticCodes.PluginSourceError);

        Assert.Equal(expected, exception.Message);
    }

    [Fact]
    public void Typed_sprite_resource_declaration_is_erased_and_shared_by_both_frontends()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset PlayerRun = Sprite.Asset("marker.png");

                              void Main()
                              {
                                  Video.Init();
                                  Sprite.Draw(PlayerRun, 8, 16, 0);
                              }
                              """;

        var gameBoy = Prepare(
            source,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var nes = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);

        var gameBoyAsset = Assert.Single(gameBoy.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>()).Descriptor;
        var nesAsset = Assert.Single(nes.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>()).Descriptor;
        Assert.Equal(gameBoyAsset, nesAsset);
        Assert.Equal("PlayerRun", Assert.Single(gameBoy.ResourceHandles).Name);
        Assert.Equal("PlayerRun", Assert.Single(nes.ResourceHandles).Name);
        Assert.Empty(gameBoy.LoweredProgram.TopLevelDeclarations);
        Assert.Empty(nes.LoweredProgram.TopLevelDeclarations);
        var runtimeSource = SyntaxString(gameBoy.LoweredProgram);
        Assert.DoesNotContain("marker.png", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SpriteAsset PlayerRun", runtimeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Block_local_sprite_resource_is_canonicalized_before_erasure_on_both_frontends()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  SpriteAsset playerRun = Sprite.Asset("marker.png");
                                  Video.Init();
                                  Sprite.Draw(playerRun, 8, 16, 0);
                              }
                              """;

        var gameBoy = Prepare(
            source,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var nes = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);

        var gameBoyHandle = Assert.Single(gameBoy.ResourceHandles);
        var nesHandle = Assert.Single(nes.ResourceHandles);
        Assert.Equal(gameBoyHandle, nesHandle);
        Assert.Equal("playerRun", gameBoyHandle.Name);
        Assert.Equal("function:Main/block", gameBoyHandle.LexicalOwnerPath);
        Assert.StartsWith(SdkResourceSymbol.Prefix, gameBoyHandle.Symbol, StringComparison.Ordinal);
        Assert.False(gameBoy.ResourceHandleResolver.TryResolve(gameBoyHandle.Name, out _));
        Assert.True(gameBoy.ResourceHandleResolver.TryResolve(gameBoyHandle.Symbol, out var resolved));
        Assert.Equal(gameBoyHandle, resolved);

        Assert.Equal(gameBoyHandle.Symbol, Assert.Single(SpriteDraws(gameBoy)).SpriteId);
        Assert.Equal(nesHandle.Symbol, Assert.Single(SpriteDraws(nes)).SpriteId);

        var runtimeSource = SyntaxString(gameBoy.LoweredProgram);
        Assert.DoesNotContain("marker.png", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SpriteAsset", runtimeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Block_local_and_top_level_sprite_canaries_are_byte_identical_per_target()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string topLevel = """
                                import RetroSharp.Portable2D;
                                SpriteAsset PlayerRun = Sprite.Asset("marker.png");
                                void Main()
                                {
                                    Video.Init();
                                    Sprite.Draw(PlayerRun, 8, 16, 0);
                                }
                                """;
        const string blockLocal = """
                                  import RetroSharp.Portable2D;
                                  void Main()
                                  {
                                      SpriteAsset playerRun = Sprite.Asset("marker.png");
                                      Video.Init();
                                      Sprite.Draw(playerRun, 8, 16, 0);
                                  }
                                  """;

        var topLevelGameBoy = GbCompiler.CompileSourceWithReport(topLevel, baseDirectory);
        var blockLocalGameBoy = GbCompiler.CompileSourceWithReport(blockLocal, baseDirectory);
        var topLevelNes = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(topLevel, baseDirectory);
        var blockLocalNes = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(blockLocal, baseDirectory);

        Assert.Equal(topLevelGameBoy.Rom, blockLocalGameBoy.Rom);
        Assert.Equal(topLevelNes.Rom, blockLocalNes.Rom);
        Assert.Equal(
            (topLevelGameBoy.Report.SelectedProfile, topLevelGameBoy.Report.RomSize),
            (blockLocalGameBoy.Report.SelectedProfile, blockLocalGameBoy.Report.RomSize));
        Assert.Equal(topLevelGameBoy.Report.OccupiedBanks, blockLocalGameBoy.Report.OccupiedBanks);
        Assert.Equal(
            topLevelGameBoy.Report.Segments.Select(segment => (segment.PhysicalStart, segment.Length, segment.Bank, segment.CpuAddress)),
            blockLocalGameBoy.Report.Segments.Select(segment => (segment.PhysicalStart, segment.Length, segment.Bank, segment.CpuAddress)));
        Assert.Equal(
            (
                topLevelNes.Report.SelectedProfile,
                topLevelNes.Report.PrgRomSize,
                topLevelNes.Report.ChrRomSize,
                topLevelNes.Report.FixedPayloadBytes,
                topLevelNes.Report.ProgramR6Bytes,
                topLevelNes.Report.FixedVeneerBytes,
                topLevelNes.Report.PinnedR7Bytes,
                topLevelNes.Report.BootR7Bytes,
                topLevelNes.Report.ResidentChrBytes,
                topLevelNes.Report.FixedHeadroomBytes),
            (
                blockLocalNes.Report.SelectedProfile,
                blockLocalNes.Report.PrgRomSize,
                blockLocalNes.Report.ChrRomSize,
                blockLocalNes.Report.FixedPayloadBytes,
                blockLocalNes.Report.ProgramR6Bytes,
                blockLocalNes.Report.FixedVeneerBytes,
                blockLocalNes.Report.PinnedR7Bytes,
                blockLocalNes.Report.BootR7Bytes,
                blockLocalNes.Report.ResidentChrBytes,
                blockLocalNes.Report.FixedHeadroomBytes));
        Assert.Equal(
            topLevelNes.Report.Segments.Select(segment =>
                (segment.Window, segment.RelativeOffset, segment.PhysicalStart, segment.Length, segment.PhysicalBank, segment.CpuAddress)),
            blockLocalNes.Report.Segments.Select(segment =>
                (segment.Window, segment.RelativeOffset, segment.PhysicalStart, segment.Length, segment.PhysicalBank, segment.CpuAddress)));
        Assert.Equal(
            topLevelGameBoy.Report.UserVariables.Select(variable => (variable.Name, variable.Type, variable.Address, variable.Size)),
            blockLocalGameBoy.Report.UserVariables.Select(variable => (variable.Name, variable.Type, variable.Address, variable.Size)));
        Assert.Equal(
            topLevelNes.Report.UserVariables.Select(variable => (variable.Name, variable.Type, variable.Address, variable.Size)),
            blockLocalNes.Report.UserVariables.Select(variable => (variable.Name, variable.Type, variable.Address, variable.Size)));
        Assert.Equal(
            topLevelNes.Report.RuntimeRegions.Select(region => (region.Name, region.Start, region.Length, region.Owner)),
            blockLocalNes.Report.RuntimeRegions.Select(region => (region.Name, region.Start, region.Length, region.Owner)));
        Assert.Equal(
            JsonSerializer.Serialize(topLevelGameBoy.Report.CpuWork),
            JsonSerializer.Serialize(blockLocalGameBoy.Report.CpuWork));
        Assert.Equal(
            JsonSerializer.Serialize(topLevelNes.Report.CpuWork),
            JsonSerializer.Serialize(blockLocalNes.Report.CpuWork));
        Assert.Equal(
            RetroSharp.GameBoy.GameBoyRuntimeAbiProjection.Serialize(topLevelGameBoy),
            RetroSharp.GameBoy.GameBoyRuntimeAbiProjection.Serialize(blockLocalGameBoy));
        Assert.Equal(
            NesRuntimeAbiProjection.Serialize(topLevelNes),
            NesRuntimeAbiProjection.Serialize(blockLocalNes));

        var topPreparedGameBoy = Prepare(
            topLevel,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var localPreparedGameBoy = Prepare(
            blockLocal,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var topPreparedNes = Prepare(
            topLevel,
            baseDirectory,
            NesTarget.Intrinsics,
            NesTarget.Capabilities);
        var localPreparedNes = Prepare(
            blockLocal,
            baseDirectory,
            NesTarget.Intrinsics,
            NesTarget.Capabilities);

        AssertPreparedCanaryEquivalent(topPreparedGameBoy, localPreparedGameBoy);
        AssertPreparedCanaryEquivalent(topPreparedNes, localPreparedNes);
    }

    [Fact]
    public void Homonymous_sibling_block_resources_stay_distinct_through_neutral_and_target_consumers()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  {
                                      SpriteAsset marker = Sprite.Asset("marker.png");
                                      Sprite.Draw(marker, 8, 16, 0);
                                  }
                                  {
                                      SpriteAsset marker = Sprite.Asset("marker.png");
                                      Sprite.Draw(marker, 24, 16, 0);
                                  }
                              }
                              """;

        var gameBoy = Prepare(
            source,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var nes = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);

        Assert.Equal(2, gameBoy.ResourceHandles.Count);
        Assert.Equal(2, gameBoy.ResourceHandles.Select(handle => handle.Symbol).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, gameBoy.ResourceHandles.Select(handle => handle.LexicalOwnerPath).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            gameBoy.ResourceHandles.Select(handle => handle.Symbol),
            SpriteDraws(gameBoy).Select(operation => operation.SpriteId));
        Assert.Equal(
            nes.ResourceHandles.Select(handle => handle.Symbol),
            SpriteDraws(nes).Select(operation => operation.SpriteId));

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    [Fact]
    public void Ordinary_nested_runtime_shadow_restores_the_outer_compile_time_resource()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  SpriteAsset marker = Sprite.Asset("marker.png");
                                  Sprite.Draw(marker, 8, 16, 0);
                                  {
                                      i16 marker = 0;
                                      marker += 1;
                                  }
                                  Sprite.Draw(marker, 24, 16, 0);
                              }
                              """;

        var gameBoy = Prepare(
            source,
            baseDirectory,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var nes = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);
        var gameBoyHandle = Assert.Single(gameBoy.ResourceHandles);
        var nesHandle = Assert.Single(nes.ResourceHandles);
        var gameBoyDraws = SpriteDraws(gameBoy);
        var nesDraws = SpriteDraws(nes);

        Assert.Equal(2, gameBoyDraws.Count);
        Assert.Equal(2, nesDraws.Count);
        Assert.All(gameBoyDraws, draw => Assert.Equal(gameBoyHandle.Symbol, draw.SpriteId));
        Assert.All(nesDraws, draw => Assert.Equal(nesHandle.Symbol, draw.SpriteId));
        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    [Theory]
    [InlineData("SpriteAsset PlayerRun = Sprite.Asset(\"samples/shared/platformer-assets/sprites/pilot-player.png\", 18, 32);")]
    [InlineData("SpriteAsset PlayerRun = Sprite.Asset(\"samples/shared/platformer-assets/sprites/pilot-player.png\", 18, 32, 2);")]
    public void Typed_sprite_resource_declaration_png_forms_materialize_on_both_targets(string declaration)
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("RetroSharp.sln"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       {{declaration}}

                       void Main()
                       {
                           Video.Init();
                           Sprite.Draw(PlayerRun, 8, 16, 0);
                       }
                       """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    [Fact]
    public void Typed_sprite_resource_declaration_is_accepted_by_actor_sprite_references_on_both_targets()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset CrawlerSprite = Sprite.Asset("marker.png");

                              struct Crawler : IActor
                              {
                                  i16 x;
                                  pure bool IsActive() => true;
                                  pure i16 X() => x;
                                  pure i16 Y() => 40;
                                  void Draw(i16 screenX, i16 screenY) { Sprite.Draw(CrawlerSprite, screenX, screenY, 0); }
                              }

                              void Main()
                              {
                                  Video.Init();
                                  ActorSlots<Crawler, 1> enemies;
                                  enemies.Draw(0, 0);
                              }
                              """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    public static TheoryData<string, string> TypedResourceDiagnostics => new()
    {
        {
            "SpriteAsset player_run = Sprite.Asset(\"marker.png\"); void Main() { }",
            "Resource symbol 'player_run' must use PascalCase and contain no underscores."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\"); SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\"); void Main() { }",
            "Resource symbol 'PlayerRun' is declared more than once."
        },
        {
            "i16 PlayerRun = Sprite.Asset(\"marker.png\"); void Main() { }",
            "Resource declaration 'PlayerRun' must use type 'SpriteAsset' for factory 'Sprite.Asset'."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8); void Main() { }",
            "Sprite.Asset for 'PlayerRun' expects 1, 3, 4, or 8 arguments; got 2."
        },
        {
            "u8 Width() => 8; SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", Width(), 8); void Main() { }",
            "Sprite asset 'PlayerRun' frameWidth is not a compile-time constant integer."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"\"); void Main() { }",
            "Sprite asset 'PlayerRun' path must not be empty."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 0, 8); void Main() { }",
            "Sprite asset 'PlayerRun' frameWidth must be a positive compile-time integer constant."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 0); void Main() { }",
            "Sprite asset 'PlayerRun' frameHeight must be a positive compile-time integer constant."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 2, 8, 0, 0, 0); void Main() { }",
            "Sprite asset 'PlayerRun' logicalHeight must be a positive compile-time integer constant."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 2, 8, 8, 0, -1); void Main() { }",
            "Sprite asset 'PlayerRun' logicalOriginY must be a non-negative compile-time integer constant."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 2, 8, 8, 0, 1); void Main() { }",
            "Sprite asset 'PlayerRun' logical rectangle at (0, 1) with size 8x8 must fit inside source frame 8x8."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 3); void Main() { }",
            "Sprite asset 'PlayerRun' maxPaletteSlots must be 1 or 2; got 3."
        },
        {
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 0); void Main() { }",
            "Sprite asset 'PlayerRun' maxPaletteSlots must be at least 1; got 0."
        },
        {
            "void Main() { SpriteAsset Player = Sprite.Asset(\"marker.png\"); }",
            "Block-local resource symbol 'Player' must use camelCase and contain no underscores."
        },
    };

    [Theory]
    [MemberData(nameof(TypedResourceDiagnostics))]
    public void Typed_sprite_resource_declaration_shared_diagnostics_match_on_both_targets(string body, string expected)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => GbCompiler.CompileSource(source)).Message);
        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source)).Message);
    }

    [Theory]
    [InlineData("u8 run = 0; Animation.Clip(run, 0, 4);", "Resource call 'Animation.Clip' with name 'run' as its first argument does not declare a resource; declare it at top level instead: 'AnimationClip Run = Animation.Clip(...);'.")]
    public void Resource_statement_form_is_rejected_with_the_declaration_to_write(string statement, string expected)
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset PlayerRun = Sprite.Asset("marker.png");
                       void Main() { {{statement}} }
                       """;

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, baseDirectory), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    [Theory]
    [InlineData("i16 copy = PlayerRun;", "Resource symbol 'PlayerRun' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one.", "PlayerRun")]
    [InlineData("u8 count = countof(PlayerRun);", "Resource symbol 'PlayerRun' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one.", "PlayerRun")]
    [InlineData("u8 frame = PlayerRun.frames[0];", "Resource symbol 'PlayerRun' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one.", "PlayerRun")]
    [InlineData("u8 pick = 0; u8 value = pick switch { PlayerRun => 1, _ => 0 };", "Resource symbol 'PlayerRun' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one.", "PlayerRun")]
    public void Typed_sprite_resource_declaration_rejects_invalid_handle_use_on_both_targets(string use, string expected, string located)
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset PlayerRun = Sprite.Asset("marker.png");
                       void Main() { Video.Init(); {{use}} }
                       """;

        var errors = new[]
        {
            DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, baseDirectory), DiagnosticCodes.ResourceSymbolUse),
            DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory), DiagnosticCodes.ResourceSymbolUse),
        };

        foreach (var error in errors)
        {
            var span = error.Diagnostics[0].Location;
            Assert.Equal(expected, error.Message);
            Assert.Equal(located, span.Document!.Text.Substring(span.Start, span.Length));
        }
    }

    public static TheoryData<string, string> BlockLocalResourceDiagnostics => new()
    {
        {
            "Sprite.Draw(marker, 8, 16, 0); SpriteAsset marker = Sprite.Asset(\"marker.png\");",
            "Use of undeclared variable 'marker' in 'Main'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it."
        },
        {
            "if (true) { SpriteAsset marker = Sprite.Asset(\"marker.png\"); }",
            "Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main."
        },
    };

    [Theory]
    [MemberData(nameof(BlockLocalResourceDiagnostics))]
    public void Block_local_sprite_resource_fails_closed_outside_the_first_tracer(string body, string expected)
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        var source = $"import RetroSharp.Portable2D; void Main() {{ Video.Init(); {body} }}";

        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => GbCompiler.CompileSource(source, baseDirectory)).Message);
        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory)).Message);
    }

    public static TheoryData<string, string> ForbiddenResourceEscapes => new()
    {
        {
            // A field of a type with no declared handle builds while unused; selecting out of it is reported.
            "struct Holder { SpriteAsset sprite; } void Main() { Holder holder; Sprite.Draw(holder.sprite, 8, 16, 0); }",
            "'holder.sprite' holds one of the program's top-level SpriteAsset declarations, but the program declares none."
        },
        {
            "SpriteAsset MakeSprite() { return 0; } void Main() { }",
            "Resource type 'SpriteAsset' is compile-time only and cannot be returned by function 'MakeSprite'."
        },
        {
            // So does a parameter, which holds what its calls pass; passing it a value is reported.
            "void DrawSprite(SpriteAsset sprite) { } void Main() { DrawSprite(0); }",
            "SpriteAsset parameter 'DrawSprite.sprite' takes one of the program's top-level SpriteAsset declarations, but the program declares none."
        },
        {
            "void Main() { SpriteAsset marker = Sprite.Asset(\"marker.png\"); SpriteAsset copies[1]; }",
            "Resource type 'SpriteAsset' is compile-time only and cannot be stored in local 'copies'."
        },
        {
            "void Main() { SpriteAsset marker = Sprite.Asset(\"marker.png\"); i16 copy = marker; }",
            "Resource symbol 'marker' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one."
        },
        {
            "void Main() { SpriteAsset marker = Sprite.Asset(\"marker.png\"); marker = marker; }",
            "Resource symbol 'marker' is a SpriteAsset: pass it where a call takes a SpriteAsset, store it in a SpriteAsset field, local or parameter, or compare it with one."
        },
        {
            "void Main() { { SpriteAsset marker = Sprite.Asset(\"marker.png\"); } Sprite.Draw(marker, 8, 16, 0); }",
            "Use of variable 'marker' outside the block that declares it."
        },
        {
            "void Main() { while (false) { SpriteAsset marker = Sprite.Asset(\"marker.png\"); } }",
            "Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main."
        },
    };

    [Theory]
    [MemberData(nameof(ForbiddenResourceEscapes))]
    public void Resource_storage_and_escape_forms_fail_in_shared_binding_on_both_targets(string body, string expected)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => GbCompiler.CompileSource(source)).Message);
        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source)).Message);
    }

    [Fact]
    public void Block_local_sprite_resource_cannot_cross_an_authored_helper_parameter()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;
                              inline void DrawMarker(i16 value) { Sprite.Draw(value, 8, 16, 0); }
                              void Main()
                              {
                                  SpriteAsset marker = Sprite.Asset("marker.png");
                                  Video.Init();
                                  DrawMarker(marker);
                              }
                              """;
        const string expected =
            "Resource symbol 'marker' is compile-time only and cannot be passed through function parameter 'DrawMarker'.";

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, baseDirectory), DiagnosticCodes.ResourceSymbolUse).Message);
        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    [Fact]
    public void Sprite_residency_concurrency_distinguishes_single_owner_exclusive_arms_waited_loops_exits_wraparound_and_multi_instance_loops()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset HeroSingle = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroExclusive = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroSequential = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroSeparatedLoops = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroWrapAround = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroBreak = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroContinue = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroEarlyReturn = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset HeroLocation = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset EnemyFor = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset EnemyWaitedFor = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset EnemyUnbounded = Sprite.Asset("marker.png", 8, 8);

            void StepEarlyReturn(u8 f)
            {
                Sprite.Draw(HeroEarlyReturn, 40, 48, 0);
                if (f == 40)
                {
                    return;
                }
                Video.WaitVBlank();
            }

            void DrawLocationPair()
            {
                Sprite.Draw(HeroLocation, 16, 64, 0);
                Sprite.Draw(HeroLocation, 24, 64, 0);
            }

            void Main()
            {
                Video.Init();
                u8 mode = 0;
                u8 phase = 0;

                // Title loop: draws HeroSeparatedLoops once per frame, then waits.
                while (phase < 2)
                {
                    Sprite.Draw(HeroSeparatedLoops, 16, 16, 0);
                    Video.WaitVBlank();
                    phase = phase + 1;
                }

                // Counted loop that waits every pass -> 1 instance per frame.
                for (u8 k in 0..4)
                {
                    Sprite.Draw(EnemyWaitedFor, 16, 16, 0);
                    Sprite.Draw(HeroLocation, 8, 64, 0);
                    Video.WaitVBlank();
                }

                // Break before WaitVBlank leaves HeroBreak drawn in the same frame as the following draw.
                while (true)
                {
                    Sprite.Draw(HeroBreak, 40, 48, 0);
                    phase = phase + 1;
                    if (phase == 40)
                    {
                        break;
                    }
                    Video.WaitVBlank();
                }

                // Continue before WaitVBlank lets another pass draw HeroContinue in the same frame.
                while (phase < 50)
                {
                    Sprite.Draw(HeroContinue, 40, 48, 0);
                    phase = phase + 1;
                    if (phase == 45)
                    {
                        continue;
                    }
                    Video.WaitVBlank();
                }

                while (true)
                {
                    Sprite.Draw(HeroBreak, 80, 48, 0);
                    Sprite.Draw(HeroSingle, 8, 8, 0);

                    if (mode == 0)
                    {
                        Sprite.Draw(HeroExclusive, 16, 8, 0);
                    }
                    else
                    {
                        Sprite.Draw(HeroExclusive, 24, 8, 0);
                    }

                    Sprite.Draw(HeroSequential, 8, 24, 0);
                    Sprite.Draw(HeroSequential, 16, 24, 0);

                    Sprite.Draw(HeroSeparatedLoops, 32, 16, 0);
                    DrawLocationPair();

                    StepEarlyReturn(mode);
                    Sprite.Draw(HeroEarlyReturn, 80, 48, 0);

                    for (u8 i in 0..4)
                    {
                        Sprite.Draw(EnemyFor, 8 + i * 8, 32, 0);
                    }

                    u8 j = 0;
                    while (j < mode)
                    {
                        Sprite.Draw(EnemyUnbounded, 8, 48, 0);
                        j = j + 1;
                    }

                    Sprite.Draw(HeroWrapAround, 8, 56, 0);
                    Video.WaitVBlank();
                    Sprite.Draw(HeroWrapAround, 16, 56, 0);
                }
            }
            """;

        var prepared = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);
        var byName = prepared.ResourceHandles
            .ToDictionary(handle => handle.Name, handle => prepared.SpriteResidency.Assets[handle.Symbol], StringComparer.Ordinal);

        Assert.Equal(1, byName["HeroSingle"].MaxConcurrentInstances);
        Assert.Equal(1, byName["HeroExclusive"].MaxConcurrentInstances);
        Assert.Equal(1, byName["HeroSeparatedLoops"].MaxConcurrentInstances);
        Assert.Equal(1, byName["EnemyWaitedFor"].MaxConcurrentInstances);

        Assert.Equal(2, byName["HeroSequential"].MaxConcurrentInstances);
        Assert.NotEmpty(byName["HeroSequential"].MultiInstanceDraws!);

        Assert.Equal(2, byName["HeroWrapAround"].MaxConcurrentInstances);

        // Exits before WaitVBlank (break, continue, early return) carry pending draws into the next draw.
        Assert.Equal(2, byName["HeroBreak"].MaxConcurrentInstances);
        Assert.Equal(int.MaxValue, byName["HeroContinue"].MaxConcurrentInstances);
        Assert.Equal(2, byName["HeroEarlyReturn"].MaxConcurrentInstances);

        // MultiInstanceDraws for HeroLocation reports DrawLocationPair, never the waited for-loop draw in Main.
        Assert.Equal(2, byName["HeroLocation"].MaxConcurrentInstances);
        Assert.All(byName["HeroLocation"].MultiInstanceDraws!, draw => Assert.Equal("DrawLocationPair", draw.EnclosingFunction));

        Assert.Equal(4, byName["EnemyFor"].MaxConcurrentInstances);
        Assert.NotEmpty(byName["EnemyFor"].MultiInstanceDraws!);

        Assert.Equal(int.MaxValue, byName["EnemyUnbounded"].MaxConcurrentInstances);
    }

    public static IEnumerable<object[]> FrameRegionAgreementScenarios()
    {
        yield return
        [
            "break-exit",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 phase = 0;
                while (true)
                {
                    Sprite.Draw(Hero, 8, 8, 0);
                    phase = phase + 1;
                    if (phase == 4) { break; }
                    Video.WaitVBlank();
                }
                Sprite.Draw(Hero, 16, 8, 0);
                Video.WaitVBlank();
            }
            """,
            new (string Asset, int Expected)[] { ("Hero", 2) },
            2,
            0,
        ];

        yield return
        [
            "early-return",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("marker.png", 8, 8);
            void Step(u8 f)
            {
                Sprite.Draw(Hero, 8, 8, 0);
                if (f == 1) { return; }
                Video.WaitVBlank();
            }
            void Main()
            {
                Video.Init();
                u8 mode = 0;
                Step(mode);
                Sprite.Draw(Hero, 16, 8, 0);
                Video.WaitVBlank();
            }
            """,
            new (string Asset, int Expected)[] { ("Hero", 2) },
            2,
            0,
        ];

        yield return
        [
            "one-arm-wait",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 mode = 0;
                Sprite.Draw(Hero, 8, 8, 0);
                if (mode == 0)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 16, 8, 0);
                }
                Sprite.Draw(Hero, 24, 8, 0);
                Video.WaitVBlank();
            }
            """,
            new (string Asset, int Expected)[] { ("Hero", 2) },
            2,
            0,
        ];

        yield return
        [
            "skip-continue",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 mode = 0;
                while (mode < 4)
                {
                    if (mode == 1)
                    {
                        mode = mode + 1;
                        continue;
                    }
                    Sprite.Draw(Hero, 8, 8, 0);
                    Video.WaitVBlank();
                    mode = mode + 1;
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Hero", 1) },
            1,
            0,
        ];

        // Non-waiting continue pass and waited pass hold distinct draw sites: all six sites show in one frame (budget 6),
        // while residency marks the unwaited-pass asset unbounded and keeps the waited-only asset single-owner.
        yield return
        [
            "unwaited-pass-distinct-sites",
            """
            import RetroSharp.Portable2D;
            SpriteAsset PassA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset PassB = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 again = 0;
                while (true)
                {
                    if (again == 0)
                    {
                        Sprite.Draw(PassA, 8, 64, 0);
                        Sprite.Draw(PassA, 24, 64, 0);
                        Sprite.Draw(PassA, 40, 64, 0);
                        again = 1;
                        continue;
                    }
                    Sprite.Draw(PassB, 56, 64, 0);
                    Sprite.Draw(PassB, 72, 64, 0);
                    Sprite.Draw(PassB, 88, 64, 0);
                    again = 0;
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("PassA", int.MaxValue), ("PassB", 3) },
            6,
            0,
        ];

        // Non-waiting continue pass re-runs the exact same draw site: hardware sprite reservations are reused (budget 1),
        // while residency still marks the asset unbounded because each pass could draw a different animation frame.
        yield return
        [
            "unwaited-pass-shared-site",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 again = 0;
                while (true)
                {
                    Sprite.Draw(Hero, 8, 64, 0);
                    if (again == 0)
                    {
                        again = 1;
                        continue;
                    }
                    again = 0;
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Hero", int.MaxValue) },
            1,
            0,
        ];

        yield return
        [
            "conditional-wait-counted-for",
            """
            import RetroSharp.Portable2D;
            SpriteAsset BeforeWait = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset AfterWait = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 mode = 0;
                for (u8 i in 0..4)
                {
                    Sprite.Draw(BeforeWait, 8 + i * 8, 8, 0);
                    if (mode == 1) { continue; }
                    Video.WaitVBlank();
                    Sprite.Draw(AfterWait, 8 + i * 8, 16, 0);
                }
                Video.WaitVBlank();
            }
            """,
            new (string Asset, int Expected)[] { ("BeforeWait", 4), ("AfterWait", 1) },
            4,
            4,
        ];

        yield return
        [
            "banded-pair",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Enemy = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset Snowball = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 layers = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    for (u8 i in 0..2)
                    {
                        if (layers == 0)
                        {
                            Sprite.Draw(Enemy, 8 + i * 16, 16, 0);
                        }
                        else
                        {
                            Sprite.Draw(Snowball, 8 + i * 16, 16, 0);
                        }
                    }
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Enemy", 2), ("Snowball", 2) },
            2,
            2,
        ];

        // Two sites before an unwaited continue, followed by exclusive arms of two sites each: budget is 4 (not 6
        // and not 2), exercising partial SequenceRegion and ChoiceRegion tail accounting in EvalExtraBudget.
        yield return
        [
            "unwaited-pass-then-exclusive-arms",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Pre = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset ArmA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset ArmB = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 a = 0;
                u8 b = 0;
                while (true)
                {
                    Sprite.Draw(Pre, 8, 64, 0);
                    Sprite.Draw(Pre, 24, 64, 0);
                    a = a + 1;
                    if (a == 3) { continue; }
                    if (b == 0)
                    {
                        Sprite.Draw(ArmA, 40, 64, 0);
                        Sprite.Draw(ArmA, 56, 64, 0);
                    }
                    else
                    {
                        Sprite.Draw(ArmB, 72, 64, 0);
                        Sprite.Draw(ArmB, 88, 64, 0);
                    }
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Pre", int.MaxValue), ("ArmA", 2), ("ArmB", 2) },
            4,
            0,
        ];

        // One site before an unwaited continue, then an inner uncounted non-waiting loop over one site plus two more
        // sites before WaitVBlank: budget is 4, exercising nested LoopRepeatRegion inside EvalExtraBudget.
        yield return
        [
            "unwaited-pass-with-inner-uncounted-loop",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Outer = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset Inner = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset Tail = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 a = 0;
                u8 n = 0;
                while (true)
                {
                    Sprite.Draw(Outer, 8, 64, 0);
                    a = a + 1;
                    if (a == 3) { continue; }
                    n = 0;
                    while (n < 3)
                    {
                        Sprite.Draw(Inner, 24, 64, 0);
                        n = n + 1;
                    }
                    Sprite.Draw(Tail, 40, 64, 0);
                    Sprite.Draw(Tail, 56, 64, 0);
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Outer", int.MaxValue), ("Inner", int.MaxValue), ("Tail", 2) },
            4,
            0,
        ];

        // Counted 3-pass band shared by an unwaited continue and the waiting pass, plus two distinct tail sites:
        // budget is 5 (3 reused bands + 2 extra sites), residency marks the banded asset unbounded and extra as 2.
        yield return
        [
            "unwaited-counted-band-plus-extra-tail-sites",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Banded = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset Extra = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 a = 0;
                while (true)
                {
                    for (u8 i in 0..3)
                    {
                        Sprite.Draw(Banded, 8 + i * 16, 64, 0);
                    }
                    a = a + 1;
                    if (a == 3) { continue; }
                    Sprite.Draw(Extra, 72, 64, 0);
                    Sprite.Draw(Extra, 88, 64, 0);
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Banded", int.MaxValue), ("Extra", 2) },
            5,
            0,
        ];

        // Two separate unwaited continue exits in the same loop (u1 shape): their draw sites come from separate
        // statements (ExitMergeRegion) and do not share hardware sprite reservations, so all 6 sites add (budget 6).
        yield return
        [
            "two-separate-unwaited-continues",
            """
            import RetroSharp.Portable2D;
            SpriteAsset StepA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset StepB = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 step = 0;
                while (true)
                {
                    if (step == 0)
                    {
                        Sprite.Draw(StepA, 8, 64, 0);
                        Sprite.Draw(StepA, 24, 64, 0);
                        Sprite.Draw(StepA, 40, 64, 0);
                        step = 1;
                        continue;
                    }
                    if (step == 1)
                    {
                        Sprite.Draw(StepB, 56, 64, 0);
                        Sprite.Draw(StepB, 72, 64, 0);
                        Sprite.Draw(StepB, 88, 64, 0);
                        step = 2;
                        continue;
                    }
                    step = 0;
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("StepA", int.MaxValue), ("StepB", int.MaxValue) },
            6,
            0,
        ];

        // Arms of one if/else inside a single continuing pass (u2 shape): their hardware sprite reservations are
        // shared (ChoiceRegion -> Join, budget 3), while residency still marks both assets unbounded.
        yield return
        [
            "if-else-inside-unwaited-continue",
            """
            import RetroSharp.Portable2D;
            SpriteAsset ArmA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset ArmB = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 step = 0;
                while (true)
                {
                    if (step < 2)
                    {
                        if (step == 0)
                        {
                            Sprite.Draw(ArmA, 8, 64, 0);
                            Sprite.Draw(ArmA, 24, 64, 0);
                            Sprite.Draw(ArmA, 40, 64, 0);
                        }
                        else
                        {
                            Sprite.Draw(ArmB, 56, 64, 0);
                            Sprite.Draw(ArmB, 72, 64, 0);
                            Sprite.Draw(ArmB, 88, 64, 0);
                        }
                        step = step + 1;
                        continue;
                    }
                    step = 0;
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("ArmA", int.MaxValue), ("ArmB", int.MaxValue) },
            3,
            0,
        ];

        // Overlapping exclusive arms in tail: ArmA runs before an unwaited continue inside one arm of an if/else,
        // exercising EvalExtraBudget's ChoiceRegion branch (budget 3 = ArmA + Join(ArmA2, ArmB0+ArmB1)).
        yield return
        [
            "unwaited-pass-overlapping-exclusive-arms",
            """
            import RetroSharp.Portable2D;
            SpriteAsset ArmA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset ArmA2 = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset ArmB = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 a = 0;
                u8 b = 0;
                while (true)
                {
                    if (b == 0)
                    {
                        Sprite.Draw(ArmA, 8, 64, 0);
                        if (a == 0) { a = 1; continue; }
                        Sprite.Draw(ArmA2, 24, 64, 0);
                    }
                    else
                    {
                        Sprite.Draw(ArmB, 40, 64, 0);
                        Sprite.Draw(ArmB, 56, 64, 0);
                    }
                    a = 0;
                    Video.WaitVBlank();
                }
            }
            """,
            new (string Asset, int Expected)[] { ("ArmA", int.MaxValue), ("ArmA2", 1), ("ArmB", 2) },
            3,
            0,
        ];

        // Inner uncounted loop whose unwaited break feeds the outer loop's unwaited continue (which also draws
        // OuterExtra) while its pre-wait tail draws InnerC, exercising EvalExtraBudget's nested LoopRepeatRegion
        // branch (budget 3 = InnerA + OuterExtra + InnerC, vs 2 if inner tail is dropped).
        yield return
        [
            "unwaited-pass-overlapping-inner-uncounted-loop",
            """
            import RetroSharp.Portable2D;
            SpriteAsset InnerA = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset InnerC = Sprite.Asset("marker.png", 8, 8);
            SpriteAsset OuterExtra = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 a = 0;
                u8 n = 0;
                while (true)
                {
                    n = 0;
                    while (n < 3)
                    {
                        Sprite.Draw(InnerA, 8, 64, 0);
                        if (a == 0) { a = 1; break; }
                        if (n == 0) { n = 1; continue; }
                        Sprite.Draw(InnerC, 24, 64, 0);
                        Video.WaitVBlank();
                        return;
                    }
                    if (a == 1)
                    {
                        Sprite.Draw(OuterExtra, 40, 64, 0);
                        a = 2;
                        continue;
                    }
                    a = 0;
                }
            }
            """,
            new (string Asset, int Expected)[] { ("InnerA", int.MaxValue), ("InnerC", 1), ("OuterExtra", int.MaxValue) },
            3,
            0,
        ];

        yield return
        [
            "step-1-max-valid-u8-bound",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Enemy = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    for (u8 i = 252; i < 255; i += 1)
                    {
                        Sprite.Draw(Enemy, 8 + (i - 252) * 16, 16, 0);
                    }
                }
            }
            """,
            new (string Asset, int Expected)[] { ("Enemy", 3) },
            3,
            3,
        ];
    }

    [Theory]
    [MemberData(nameof(FrameRegionAgreementScenarios))]
    public void Frame_budget_loop_bands_and_sprite_residency_agree_across_exits_branches_and_loops(
        string scenario,
        string source,
        (string Asset, int Expected)[] expectedConcurrency,
        int expectedMaxFrameSprites,
        int expectedUniformBands)
    {
        Assert.False(string.IsNullOrWhiteSpace(scenario));
        var baseDirectory = Path.Combine(TestRepository.Root(), "samples", "cross-target-camera", "assets", "sprites");
        var prepared = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);
        var byName = ResidencyByName(prepared);
        foreach (var (asset, expected) in expectedConcurrency)
        {
            Assert.Equal(expected, byName[asset].MaxConcurrentInstances);
        }

        Assert.Equal(expectedMaxFrameSprites, MaxFrameSprites(prepared));

        if (expectedUniformBands > 0)
        {
            var program = MaterializeNes(prepared);
            var placement = Portable2DNesSpritePatterns.Of(program.ObjectPatterns).Placement;
            Assert.NotEmpty(placement.Draws);
            Assert.All(placement.Draws.Values, draw => Assert.Equal(expectedUniformBands, draw.Bands));
        }
    }

    public static IEnumerable<object[]> UnbandedLoopRejectionScenarios()
    {
        yield return
        [
            "unwaited-break-nested-for",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Enemy = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 mode = 0;
                while (true)
                {
                    for (u8 outer in 0..2)
                    {
                        for (u8 inner in 0..2)
                        {
                            Sprite.Draw(Enemy, 8 + inner * 8, 16, 0);
                            if (mode == 1) { break; }
                            Video.WaitVBlank();
                        }
                    }
                }
            }
            """,
        ];

        yield return
        [
            "runtime-bound-for-unconditional-break",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Enemy = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                u8 limit = 2;
                while (true)
                {
                    Video.WaitVBlank();
                    for (u8 i = 0; i < limit; i += 1)
                    {
                        Sprite.Draw(Enemy, 8, 16, 0);
                        break;
                    }
                }
            }
            """,
        ];

        yield return
        [
            "step-1-wrapping-u8-bound",
            """
            import RetroSharp.Portable2D;
            SpriteAsset Enemy = Sprite.Asset("marker.png", 8, 8);
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    for (u8 i = 253; i < 256; i += 1)
                    {
                        Sprite.Draw(Enemy, 8, 16, 0);
                    }
                }
            }
            """,
        ];
    }

    [Theory]
    [MemberData(nameof(UnbandedLoopRejectionScenarios))]
    public void Frame_region_summary_rejects_unbanded_non_waiting_for_loops(string scenario, string source)
    {
        Assert.False(string.IsNullOrWhiteSpace(scenario));
        var baseDirectory = Path.Combine(TestRepository.Root(), "samples", "cross-target-camera", "assets", "sprites");
        var prepared = Prepare(source, baseDirectory, NesTarget.Intrinsics, NesTarget.Capabilities);
        DiagnosticAssert.ThrowsCode(
            () => MaterializeNes(prepared),
            Portable2DDiagnosticCodes.SdkDrawPasses);
    }

    [Fact]
    public void Shared_body_calling_value_helper_with_loop_collects_without_missing_loop_facts()
    {
        var saveDir = TestRepository.Directory("samples/save");
        var saveMain = Path.Combine(saveDir, "save.rcs");
        var sources = RetroSharp.Sdk.SdkProjectSources.Plain([
            new RetroSharp.Sdk.PhysicalNamespaceSourceFile(saveMain, File.ReadAllText(saveMain)),
        ]);

        var gbPrepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            sources,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)
        {
            BaseDirectory = saveDir,
            BaseLibraryRegistry = Portable2DRegistry,
            LibraryImports = ["RetroSharp.Portable2D"],
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });
        var gbProgram = MaterializeGameBoy(gbPrepared);
        Assert.Contains(gbProgram.SharedBodyPlan.Bodies, body => body.Function.Name.Contains("Save::Find", StringComparison.Ordinal));

        var nesPrepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            sources,
            NesTarget.Intrinsics,
            NesTarget.Capabilities)
        {
            BaseDirectory = saveDir,
            BaseLibraryRegistry = Portable2DRegistry,
            LibraryImports = ["RetroSharp.Portable2D"],
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });
        var nesProgram = MaterializeNes(nesPrepared);
        Assert.Contains(nesProgram.SharedBodyPlan.Bodies, body => body.Function.Name.Contains("Save::Find", StringComparison.Ordinal));
    }

    private static readonly ConcurrentDictionary<(string ProjectDir, bool UsesAi, TargetIntrinsicCatalog Intrinsics), Lazy<PreparedTargetProgram>> PreparedProjects = new();

    private static PreparedTargetProgram PrepareProject(
        string projectDir,
        bool usesAi,
        TargetIntrinsicCatalog intrinsics,
        RetroSharp.Sdk.CompilerModel.Target2DCapabilities capabilities) =>
        PreparedProjects.GetOrAdd((projectDir, usesAi, intrinsics), _ => new(() =>
        {
            var dir = TestRepository.Directory(projectDir);
            var mainPath = Path.Combine(dir, "src", "main.rcs");
            var sources = RetroSharp.Sdk.SdkProjectSources.Plain([
                new RetroSharp.Sdk.PhysicalNamespaceSourceFile(mainPath, File.ReadAllText(mainPath)),
            ]);
            var libraries = usesAi
                ? RetroSharp.Sdk.SdkLibraryRegistry.FromDirectories(
                [
                    TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                    TestRepository.Directory("sdk/RetroSharp.AI"),
                ])
                : Portable2DRegistry;
            string[] imports = usesAi ? ["RetroSharp.Portable2D", "RetroSharp.AI"] : ["RetroSharp.Portable2D"];
            return TargetFrontendPreparation.Prepare(new FrontendRequest(sources, intrinsics, capabilities)
            {
                BaseDirectory = dir,
                BaseLibraryRegistry = libraries,
                LibraryImports = imports,
                PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
            });
        })).Value;

    // Hero stays Resident while scene-scoped enemies stay Scene.
    [Fact]
    public void Emberwick_sprite_residency_keeps_hero_resident_and_scene_enemies_scoped()
    {
        var nesPrepared = PrepareProject(
            "benchmarks/emberwick",
            usesAi: false,
            NesTarget.Intrinsics,
            NesTarget.Capabilities);
        var nesByName = ResidencyByName(nesPrepared);
        Assert.Equal(SpriteResidency.Resident, nesByName["Hero"].Residency);
        Assert.Equal(SpriteResidency.Scene, nesByName["SlimeArt"].Residency);
        Assert.Equal(SpriteResidency.Scene, nesByName["BatArt"].Residency);
        Assert.Equal(SpriteResidency.Scene, nesByName["TurretArt"].Residency);
        Assert.Equal(SpriteResidency.Scene, nesByName["BossArt"].Residency);
        _ = MaterializeNes(nesPrepared);

        var gbPrepared = PrepareProject(
            "benchmarks/emberwick",
            usesAi: false,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        Assert.Equal(SpriteResidency.Resident, ResidencyByName(gbPrepared)["Hero"].Residency);
        _ = MaterializeGameBoy(gbPrepared);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Managed_camera_follow_with_scene_activation_keeps_single_draw_hero_single_owner(bool withSceneLoaded)
    {
        var transitionsDir = TestRepository.Directory("validation/fixtures/portable2d-managed-game-v1/transitions");
        var source = File.ReadAllText(Path.Combine(transitionsDir, "main.rcs"));
        if (withSceneLoaded)
        {
            source = source
                .Replace("struct RoomsGame : IGame", "struct RoomsGame : IGame, ISceneLoaded", StringComparison.Ordinal)
                .Replace("void Start()", "void OnSceneLoaded() { player.x = 72; }\n\n    void Start()", StringComparison.Ordinal);
        }

        var nesPrepared = Prepare(source, transitionsDir, NesTarget.Intrinsics, NesTarget.Capabilities);
        var nesHeroSymbol = nesPrepared.ResourceHandles.Single(handle => handle.Name == "Hero").Symbol;
        Assert.Equal(1, ResidencyByName(nesPrepared)["Hero"].MaxConcurrentInstances);
        Assert.Equal(1, nesPrepared.FrameRegions.EvaluateSpriteConcurrency()[nesHeroSymbol].Count);

        var gbPrepared = Prepare(
            source,
            transitionsDir,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var gbHeroSymbol = gbPrepared.ResourceHandles.Single(handle => handle.Name == "Hero").Symbol;
        Assert.Equal(1, ResidencyByName(gbPrepared)["Hero"].MaxConcurrentInstances);
        Assert.Equal(1, gbPrepared.FrameRegions.EvaluateSpriteConcurrency()[gbHeroSymbol].Count);
    }

    [Theory]
    [InlineData("benchmarks/emberwick", false)]
    [InlineData("samples/emberwick-ai", true)]
    public void Emberwick_keeps_hero_single_owner_on_game_boy_and_nes(string projectDir, bool usesAi)
    {
        foreach (var prepared in new[]
        {
            PrepareProject(projectDir, usesAi, NesTarget.Intrinsics, NesTarget.Capabilities),
            PrepareProject(
                projectDir,
                usesAi,
                RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
                RetroSharp.GameBoy.GameBoyTarget.Capabilities),
        })
        {
            var heroSymbol = prepared.ResourceHandles.Single(handle => handle.Name == "Hero").Symbol;
            Assert.Equal(1, ResidencyByName(prepared)["Hero"].MaxConcurrentInstances);
            Assert.Equal(1, prepared.FrameRegions.EvaluateSpriteConcurrency()[heroSymbol].Count);
        }
    }

    private static Dictionary<string, SpriteAssetResidency> ResidencyByName(PreparedTargetProgram prepared) =>
        prepared.ResourceHandles
            .Where(handle => prepared.SpriteResidency.Assets.ContainsKey(handle.Symbol))
            .ToDictionary(handle => handle.Name, handle => prepared.SpriteResidency.Assets[handle.Symbol], StringComparer.Ordinal);

    private static int MaxFrameSprites(PreparedTargetProgram prepared)
    {
        var budgets = Portable2DAnalysis.CollectFrameBudgets(
            _ => new Sdk2DFrameBudget(hardwareSprites: 1),
            new Sdk2DCollectionOptions(prepared.TargetIntrinsics, prepared.ResourceDeclarations)
            {
                Declarations = prepared.ProgramIndex.Declarations,
                SkipUnreachableStatements = true,
            },
            prepared.FrameRegions);
        return budgets.Count == 0 ? 0 : budgets.Max(budget => budget.HardwareSprites);
    }

    private static PreparedTargetProgram Prepare(
        string source,
        string? baseDirectory,
        TargetIntrinsicCatalog intrinsics,
        RetroSharp.Sdk.CompilerModel.Target2DCapabilities capabilities) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(source, intrinsics, capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static targetGameBoy::RetroSharp.GameBoy.GameBoyVideoProgram MaterializeGameBoy(PreparedTargetProgram prepared) =>
        targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.MaterializeVideoProgram(
            prepared, null, SharedBodyRoom.All,
            machineExtensions: RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.CreateExtensions());

    private static NesVideoProgram MaterializeNes(PreparedTargetProgram prepared) =>
        targetNes::RetroSharp.NES.NesRomCompiler.MaterializeVideoProgram(
            prepared, null, SharedBodyRoom.All,
            machineExtensions: RetroSharp.Sdk.Portable2D.NES.Portable2DNesLowering.CreateExtensions());

    private static string SyntaxString(ProgramSyntax program)
    {
        var visitor = new PrintNodeVisitor();
        program.Accept(visitor);
        return visitor.ToString();
    }

    private static IReadOnlyList<SpriteDraw> SpriteDraws(PreparedTargetProgram prepared) =>
        SdkOperations(prepared)
            .ToArray();

    private static IReadOnlyList<SpriteDraw> SdkOperations(PreparedTargetProgram prepared)
    {
        var functions = LanguageFrontend.FunctionsByName(prepared.LoweredProgram);
        var main = functions["Main"];
        return Portable2DAnalysis.Collect(
                main.Block,
                functions,
                prepared.Capabilities,
                new Sdk2DCollectionOptions(prepared.TargetIntrinsics, prepared.ResourceDeclarations))
            .ToArray();
    }

    private static void AssertPreparedCanaryEquivalent(
        PreparedTargetProgram topLevel,
        PreparedTargetProgram blockLocal)
    {
        Assert.Equal(
            topLevel.StaticSetupPlan.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>().Select(SpriteShape),
            blockLocal.StaticSetupPlan.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>().Select(SpriteShape));
        Assert.Equal(
            NormalizeSdkOperations(SdkOperations(topLevel)),
            NormalizeSdkOperations(SdkOperations(blockLocal)));
    }

    private static SpriteDraw[] NormalizeSdkOperations(IEnumerable<SpriteDraw> operations) =>
        operations.Select(draw => draw with { SpriteId = "<resource>" })
            .ToArray();

    private static object SpriteShape(SdkPluginSpriteAssetResourceDeclaration declaration) => new
    {
        declaration.Descriptor.DeclaredPath,
        declaration.Descriptor.SourceFrameWidth,
        declaration.Descriptor.SourceFrameHeight,
        declaration.Descriptor.MaxPaletteSlots,
        declaration.Descriptor.LogicalWidth,
        declaration.Descriptor.LogicalHeight,
        declaration.Descriptor.LogicalOriginX,
        declaration.Descriptor.LogicalOriginY,
    };
}
