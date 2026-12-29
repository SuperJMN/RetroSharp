namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using Compiler = ExplicitPortable2DTestHost.GameBoy;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyTypedSpriteResourceDeclarationTests
{
    [Fact]
    public void World_before_local_sprite_declaration_correctly_splits_video_tile_regions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var mapName = CreateUniqueWorldMap(directory, "stage", tileCount: 100);
        var spriteName = CreateSpriteFrames(directory, "hero", tileCount: 160);

        var localSource = $$"""
                            import RetroSharp.Portable2D;

                            SceneAsset Stage = Scene.Load("{{mapName}}");

                            void Main()
                            {
                                Video.Init();
                                SpriteAsset hero = Sprite.Asset("{{spriteName}}", 8, 16);
                                Sprite.Draw(hero, 0, 0, 0);
                            }
                            """;

        var program = Compiler.PrepareVideoProgram(
            localSource,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

        Assert.True(program.UsesSplitVideoTileRegions);
        Assert.Equal(0, program.FirstSpriteTile); // sprites of more than 128 tiles start at tile 0 under a split
        Assert.Equal(160, program.SpriteTileCount);
        Assert.Equal(100, program.BackgroundImage.TileCount);

        var globalSource = $$"""
                             import RetroSharp.Portable2D;

                             SpriteAsset Hero = Sprite.Asset("{{spriteName}}", 8, 16);
                             SceneAsset Stage = Scene.Load("{{mapName}}");

                             void Main()
                             {
                                 Video.Init();
                                 Sprite.Draw(Hero, 0, 0, 0);
                             }
                             """;

        var globalProgram = Compiler.PrepareVideoProgram(
            globalSource,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

        Assert.True(globalProgram.UsesSplitVideoTileRegions);
        Assert.Equal(program.FirstSpriteTile, globalProgram.FirstSpriteTile);
        Assert.Equal(program.SpriteTileCount, globalProgram.SpriteTileCount);
        Assert.Equal(program.BackgroundImage.TileCount, globalProgram.BackgroundImage.TileCount);
    }

    [Fact]
    public void World_before_local_sprite_declaration_preserves_physical_error_precedence()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        // Precedence 1: the background's room beside the sprites, 183 tiles beside 200, exceeded when split regions are
        // forced, whether the sprite is declared before the scene or after it.
        var overflowMap = CreateUniqueWorldMap(directory, "stage_overflow", tileCount: 190);
        var spriteName = CreateSpriteFrames(directory, "hero", tileCount: 200);

        var localBackgroundOverflowSource = $$"""
                                              import RetroSharp.Portable2D;

                                              SceneAsset Stage = Scene.Load("{{overflowMap}}");

                                              void Main()
                                              {
                                                  Video.Init();
                                                  SpriteAsset hero = Sprite.Asset("{{spriteName}}", 8, 16);
                                                  Sprite.Draw(hero, 0, 0, 0);
                                                  Sprite.Draw(hero, 16, 0, 0);
                                              }
                                              """;

        var localBgException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                localBackgroundOverflowSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, overflowMap));

        Assert.StartsWith(
            "Game Boy scene 'Stage' draws with more than the 183 background tiles the Game Boy holds beside 200 sprite tiles",
            localBgException.Diagnostics[0].Message,
            StringComparison.Ordinal);

        var globalBackgroundOverflowSource = $$"""
                                               import RetroSharp.Portable2D;

                                               SpriteAsset Hero = Sprite.Asset("{{spriteName}}", 8, 16);
                                               SceneAsset Stage = Scene.Load("{{overflowMap}}");

                                               void Main()
                                               {
                                                   Video.Init();
                                                   Sprite.Draw(Hero, 0, 0, 0);
                                                   Sprite.Draw(Hero, 16, 0, 0);
                                               }
                                               """;

        var globalBgException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                globalBackgroundOverflowSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, overflowMap));

        Assert.Equal(localBgException.Diagnostics[0].Message, globalBgException.Diagnostics[0].Message);

        // Precedence 2: VRAM index range exceeded (256 tiles) when background fits.
        var smallMap = CreateUniqueWorldMap(directory, "small_stage", tileCount: 10);
        var giantSprite = CreateSpriteFrames(directory, "giant_hero", tileCount: 258);

        var localVramOverflowSource = $$"""
                                        import RetroSharp.Portable2D;

                                        SceneAsset Stage = Scene.Load("{{smallMap}}");

                                        void Main()
                                        {
                                            Video.Init();
                                            SpriteAsset hero = Sprite.Asset("{{giantSprite}}", 8, 16);
                                            Sprite.Draw(hero, 0, 0, 0);
                                            Sprite.Draw(hero, 16, 0, 0);
                                        }
                                        """;

        var localVramException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                localVramOverflowSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, giantSprite));

        Assert.Contains("256 tile VRAM index range", localVramException.Diagnostics[0].Message, StringComparison.Ordinal);

        var globalVramOverflowSource = $$"""
                                         import RetroSharp.Portable2D;

                                         SpriteAsset GiantHero = Sprite.Asset("{{giantSprite}}", 8, 16);
                                         SceneAsset Stage = Scene.Load("{{smallMap}}");

                                         void Main()
                                         {
                                             Video.Init();
                                             Sprite.Draw(GiantHero, 0, 0, 0);
                                             Sprite.Draw(GiantHero, 16, 0, 0);
                                         }
                                         """;

        var globalVramException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                globalVramOverflowSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, giantSprite));

        Assert.Single(globalVramException.Diagnostics[0].Notes);
        Assert.Contains("256 tile VRAM index range", globalVramException.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Multiworld_with_sprite_rebases_sprite_to_hardware_offset()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var stage1 = CreateUniqueWorldMap(directory, "stage1", tileCount: 16);
        var stage2 = CreateUniqueWorldMap(directory, "stage2", tileCount: 16);
        var sprite = CreateSpriteFrames(directory, "hero", tileCount: 4);

        var source = $$"""
                       import RetroSharp.Portable2D;

                       SceneAsset Stage1 = Scene.Load("{{stage1}}");
                       SceneAsset Stage2 = Scene.Load("{{stage2}}");
                       SpriteAsset Player = Sprite.Asset("{{sprite}}", 8, 16);

                       void Main()
                       {
                           Video.Init();
                           Sprite.Draw(Player, 0, 0, 0);
                       }
                       """;

        var program = Compiler.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

        Assert.True(GameBoyLibraryStaticSetup.Of(program).ActivationProgram.RequiresTargetAdapter);
        Assert.True(program.FirstSpriteTile > 0);
    }

    [Fact]
    public void Typed_physical_overflow_takes_precedence_over_subsequent_legacy_deferred_diagnostic()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var overflowMap = CreateUniqueWorldMap(directory, "stage_overflow", tileCount: 190);
        var spriteName = CreateSpriteFrames(directory, "hero", tileCount: 200);

        var localSource = $$"""
                            import RetroSharp.Portable2D;

                            SceneAsset Stage = Scene.Load("{{overflowMap}}");

                            void Main()
                            {
                                Video.Init();
                                SpriteAsset hero = Sprite.Asset("{{spriteName}}", 8, 16);
                                Palette.Background(0, 0, 1, 2);
                                Sprite.Draw(hero, 0, 0, 0);
                                Sprite.Draw(hero, 16, 0, 0);
                            }
                            """;

        var localException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                localSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, overflowMap));

        var globalSource = $$"""
                             import RetroSharp.Portable2D;

                             SpriteAsset Hero = Sprite.Asset("{{spriteName}}", 8, 16);
                             SceneAsset Stage = Scene.Load("{{overflowMap}}");

                             void Main()
                             {
                                 Video.Init();
                                 Palette.Background(0, 0, 1, 2);
                                 Sprite.Draw(Hero, 0, 0, 0);
                                 Sprite.Draw(Hero, 16, 0, 0);
                             }
                             """;

        var globalException = DiagnosticAssert.ThrowsInFile(() =>
            Compiler.PrepareVideoProgram(
                globalSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, overflowMap));

        Assert.Equal(localException.Diagnostics[0].Message, globalException.Diagnostics[0].Message);
    }

    [Fact]
    public void Scenes_and_sprites_past_256_tiles_split_the_video_tile_regions_observable_in_hardware_oam()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var home = CreateUniqueWorldMap(directory, "home", tileCount: 10);
        var stageA = CreateUniqueWorldMap(directory, "stage-a", tileCount: 110);
        var stageB = CreateUniqueWorldMap(directory, "stage-b", tileCount: 110);
        var sprite = CreateSpriteFrames(directory, "hero", tileCount: 150);

        // The program draws frame 3 of 8x16 pixels, so the sprite table holds its first tile, tile 6 of the sprite's,
        // whose 150 tiles, past 128, start at tile 0 (#4485).
        var source = $$"""
                       import RetroSharp.Portable2D;

                       SceneAsset Home = Scene.Load("{{home}}");
                       SceneAsset StageA = Scene.Load("{{stageA}}");
                       SceneAsset StageB = Scene.Load("{{stageB}}");
                       SpriteAsset Player = Sprite.Asset("{{sprite}}", 8, 16);

                       void Main()
                       {
                           Video.Init();
                           Sprite.Draw(Player, 8, 16, 3);
                           Video.WaitVBlank();

                           Scene.BeginActivate(Home);
                           while (!Scene.AdvanceActivation()) { }
                           Scene.BeginActivate(StageA);
                           while (!Scene.AdvanceActivation()) { }
                           Scene.BeginActivate(Home);
                           while (!Scene.AdvanceActivation()) { }
                           Scene.BeginActivate(StageB);
                           while (!Scene.AdvanceActivation()) { }
                           Scene.BeginActivate(Home);
                           while (!Scene.AdvanceActivation()) { }
                       }
                       """;

        var program = Compiler.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

        var activations = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        // The background holds the largest scene's tiles, not every scene's: 110 beside 150 sprite tiles pass 256.
        Assert.Equal(110, activations.Maps.Max(map => map.Patterns.Length / 16));
        Assert.Equal(150, program.SpriteTileCount);
        Assert.True(program.UsesSplitVideoTileRegions);
        Assert.Equal(0, program.FirstSpriteTile); // sprites of more than 128 tiles start at tile 0 under a split

        // Observable verification via shadow OAM, hardware DMA transfer, and physical OAM state
        var rom = GameBoyRomBuilder.Build(program);

        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };

        cpu.RunUntilWramEquals((ushort)(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + 2), 6);
        Assert.Equal(6, cpu.Wram((ushort)(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + 2)));

        // The frame wait publishes the draw before the activations, whose commits empty the OAM.
        for (var step = 0; cpu.OamDmaTransfers.Count == 0 || cpu.Cycles < cpu.OamDmaTransfers[0].EndCycle; step++)
        {
            Assert.True(step < 1_000_000, "The frame wait publishes no OAM.");
            cpu.StepInstruction();
        }

        Assert.Equal(6, cpu.Oam(0xFE02));
        var dmaTransfer = Assert.Single(cpu.OamDmaTransfers);
        Assert.Equal(6, dmaTransfer.SourceSnapshot[2]);
        Assert.Contains(cpu.OamWrites, write => write.Address == 0xFE02 && write.Value == 6);
    }

    internal static string CreateUniqueWorldMap(string directory, string name, int tileCount)
    {
        var pngPath = Path.Combine(directory, $"{name}.png");
        var width = tileCount * 8;
        var height = 8;
        var rgba = new byte[width * height * 4];
        var palette = new[]
        {
            (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF),
            (R: (byte)0xB8, G: (byte)0xB8, B: (byte)0xB8),
            (R: (byte)0x68, G: (byte)0x68, B: (byte)0x68),
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00),
        };

        for (var tile = 0; tile < tileCount; tile++)
        {
            var c1 = (tile % 3) + 1;
            var c2 = ((tile / 3) % 3) + 1;
            var c3 = ((tile / 9) % 3) + 1;
            var c4 = ((tile / 27) % 3) + 1;
            var c5 = ((tile / 81) % 3) + 1;

            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var colorIndex = x switch
                    {
                        0 => c1,
                        1 => c2,
                        2 => c3,
                        3 => c4,
                        4 => c5,
                        _ => 0,
                    };
                    var color = palette[colorIndex];
                    var offset = (y * width + tile * 8 + x) * 4;
                    rgba[offset] = color.R;
                    rgba[offset + 1] = color.G;
                    rgba[offset + 2] = color.B;
                    rgba[offset + 3] = 0xFF;
                }
            }
        }

        File.WriteAllBytes(pngPath, TestPng.EncodeRgba(width, height, rgba));

        var tsjPath = Path.Combine(directory, $"{name}.tsj");
        File.WriteAllText(
            tsjPath,
            $$"""
            {
              "type": "tileset",
              "name": "{{name}}",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": {{tileCount}},
              "columns": {{tileCount}},
              "image": "{{name}}.png",
              "imagewidth": {{width}},
              "imageheight": {{height}}
            }
            """);

        var gids = string.Join(",", Enumerable.Range(1, tileCount));
        var tmjPath = Path.Combine(directory, $"{name}.tmj");
        File.WriteAllText(
            tmjPath,
            $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": {{tileCount}},
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ { "firstgid": 1, "source": "{{name}}.tsj" } ],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": {{tileCount}},
                  "height": 1,
                  "data": [{{gids}}]
                }
              ]
            }
            """);

        return $"{name}.tmj";
    }

    // 8x16 frames whose tiles all differ: their left edge, and their number across two rows.
    internal static string CreateSpriteFrames(string directory, string name, int tileCount)
    {
        var frames = Enumerable.Range(0, tileCount / 2)
            .Select(frame => Enumerable.Range(0, 16).Select(row => row switch { 1 => $"1{frame % 128:B7}", 2 => $"1{frame / 128:B7}", _ => "10000000" }).ToArray())
            .ToArray();

        var fileName = $"{name}.png";
        GameBoyTestSupport.WriteSpritePngFile(Path.Combine(directory, fileName), frames);
        return fileName;
    }
}
