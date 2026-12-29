namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using static RetroSharp.NES.Tests.NesTestAssets;
using Xunit;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Compiles_camera_library_helpers_over_nes_intrinsic_like_sdk_operations()
    {
        const string direct = """
                              void Main() {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Map(1, 10, 2);
                                  Camera.Init(1, 10, 2);
                                  i16 x = 4;
                                  Camera.SetPosition(x, 0);
                                  Camera.Apply();
                                  return;
                              }
                              """;
        const string library = """
                               void Main() {
                                   Video.Init();
                                   Scene.Column(0, 1, 2);
                                   Scene.Map(1, 10, 2);
                                   Camera.Init(1, 10, 2);
                                   i16 x = 4;
                                   Camera.SetPosition(x, 0);
                                   Camera.Apply();
                                   return;
                               }
                               """;
        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(direct), ExplicitPortable2DTestHost.Nes.CompileSource(library));
    }

    [Fact]
    public void Sprite_draw_via_library_helper_is_byte_identical_nes()
    {
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            """
            {
              "platforms": {
                "nes": {
                  "frames": [
                    [
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111"
                    ]
                  ]
                }
              }
            }
            """);

        const string direct = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, false, 2);
                                  }
                              }
                              """;
        const string library = """
                               SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                               void Main() {
                                   Video.Init();
                                   while (true) {
                                       Video.WaitVBlank();
                                       Sprite.Draw(Hero, 24, 32, 0, false, 2);
                                   }
                               }
                               """;

        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(direct, baseDirectory), ExplicitPortable2DTestHost.Nes.CompileSource(library, baseDirectory));
    }
    [Fact]
    public void Sprite_draw_library_preserves_capability_and_budget_checks_nes()
    {
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            """
            {
              "platforms": {
                "nes": {
                  "frames": [
                    [
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111"
                    ]
                  ]
                }
              }
            }
            """);

        const string paletteSource = """
                                     SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                                     void Main() {
                                         while (true) {
                                             Sprite.Draw(Hero, 24, 32, 0, false, 4);
                                         }
                                     }
                                     """;

        var paletteException = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.Nes.CompileSource(paletteSource, baseDirectory), DiagnosticCodes.SdkOperationTarget, "Sprite.Draw(Hero, 24, 32, 0, false, 4)");
        Assert.Equal("Target 'nes' supports sprite palette slots 0..3, but slot 4 was requested. Choose a supported slot or omit the palette argument.", paletteException.Message);

        var draws = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 9).Select(index => $"        Sprite.Draw(Hero, {index * 8}, 24, 0);"));
        var budgetSource = """
                           SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                           void Main() {
                               Video.Init();
                               while (true) {
                                   Video.WaitVBlank();

                           """ + draws + """
                               }
                           }
                           """;

        var budgetException = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(budgetSource, baseDirectory), DiagnosticCodes.SdkOperationTarget);
        Assert.Equal(
            "Target 'nes' supports 8 hardware sprites per scanline, but 9 are required on scanline 24 for drawing logical sprites in one frame.",
            budgetException.Message);
    }

    [Fact]
    public void Sprite_draw_source_package_helper_compiles_nes()
    {
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            """
            {
              "platforms": {
                "nes": {
                  "frames": [
                    [
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111"
                    ]
                  ]
                }
              }
            }
            """);

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0);
                                  }
                              }
                              """;

        _ = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
    }

    [Fact]
    public void Nes_sdk_library_keeps_world_tile_flags_helper_target_gated()
    {
        // Scene.TileFlagsAt(...) is gated to Game Boy in source, then removed by
        // target selection before NES duplicate-name and intrinsic resolution.
        Assert.True(NesTestAssets.Portable2DRegistry.TryResolve(Portable2DTestLibrary.Import, out var portable2D));
        var library = string.Concat(portable2D!.SourceSetForTarget(NesTarget.Intrinsics).Files.Select(file => file.Source));

        Assert.Contains("[target(\"gb\")]", library, StringComparison.Ordinal);
        Assert.Contains("[intrinsic(\"RetroSharp.Portable2D.WorldTileFlagsAt\")]", library, StringComparison.Ordinal);
    }

    [Fact]
    public void Nes_sdk_dot_calls_accept_vertical_camera_on_four_screen_target()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Column(1, 3, 4);
                                  Scene.Map(2, 10, 2);
                                  Camera.Init(2, 10, 2);
                                  Camera.SetPosition(4, 1);
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        Assert.Equal(0x08, rom[6] & 0x08);
    }

    [Fact]
    public void Compiles_png_sprite_sheet_using_nes_platform_variant()
    {
        var baseDirectory = WriteSpritePng(
            "hero.nes.png",
            8,
            8,
            Rows(8, 8, Enumerable.Repeat("33333333", 8).ToArray()));

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8);
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, 0, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var chr = rom.Skip(16 + 32 * 1024).Take(8 * 1024).ToArray();
        var spriteTile = chr.Skip((4 * 1024) + (6 * 16)).Take(16).ToArray();

        Assert.Equal(Enumerable.Repeat((byte)0xFF, 16), spriteTile);
    }

    [Fact]
    public void Colored_png_sprite_sheet_splits_extra_colors_into_optional_overlay_pieces()
    {
        var baseDirectory = WriteSpritePng(
            "hero.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0xFC, G: (byte)0xBC, B: (byte)0xB0, A: (byte)0xFF),
                (R: (byte)0xD8, G: (byte)0x28, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11111111",
                "11111111",
                "22222222",
                "22222222",
                "33333333",
                "33333333",
                "11114411",
                "11114411"));

        var asset = NesSpriteAssetCompiler.CompileFromFile(
            "hero",
            Path.Combine(baseDirectory, "hero.nes.png"),
            6,
            8,
            8);

        Assert.Equal(2, asset.Pieces.Count);
        Assert.False(asset.Pieces[0].Optional);
        Assert.True(asset.Pieces[1].Optional);
        Assert.Equal(0, asset.Pieces[0].PaletteSlotOffset);
        Assert.Equal(1, asset.Pieces[1].PaletteSlotOffset);
        Assert.Equal(2, asset.TilesPerFrame);

        var baseTile = asset.TileData.Take(16).ToArray();
        var overlayTile = asset.TileData.Skip(16).Take(16).ToArray();
        Assert.Equal(0, TileColor(baseTile, 4, 6));
        Assert.NotEqual(0, TileColor(baseTile, 0, 6));
        Assert.NotEqual(0, TileColor(overlayTile, 4, 6));
        Assert.Equal(0, TileColor(overlayTile, 0, 6));
    }

    [Fact]
    public void Colored_png_sprite_sheet_can_quantize_extra_colors_into_one_palette_slot()
    {
        var baseDirectory = WriteSpritePng(
            "hero.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0xFC, G: (byte)0xBC, B: (byte)0xB0, A: (byte)0xFF),
                (R: (byte)0xD8, G: (byte)0x28, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11111111",
                "11111111",
                "22222222",
                "22222222",
                "33333333",
                "33333333",
                "11114411",
                "11114411"));

        var asset = NesSpriteAssetCompiler.CompileFromFile(
            "hero",
            Path.Combine(baseDirectory, "hero.nes.png"),
            6,
            8,
            8,
            maxPaletteSlots: 1);

        Assert.Single(asset.Pieces);
        Assert.False(asset.Pieces[0].Optional);
        Assert.Equal(0, asset.MaxPaletteSlotOffset);
        Assert.Equal(1, asset.TilesPerFrame);
        Assert.NotEqual(0, TileColor(asset.TileData, 4, 6));
    }

    [Fact]
    public void Compact_png_sprite_sheet_keeps_a_black_outline_distinct_from_a_dark_brown_fill()
    {
        var baseDirectory = WriteSpritePng(
            "outlined.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x66, G: (byte)0x39, B: (byte)0x31, A: (byte)0xFF),
                (R: (byte)0xDF, G: (byte)0x71, B: (byte)0x26, A: (byte)0xFF),
                (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11111111",
                "12222221",
                "12222221",
                "12222221",
                "12222221",
                "12222221",
                "12222221",
                "11111111"),
            Rows(
                8,
                8,
                "03344330",
                "03344330"));

        var asset = NesSpriteAssetCompiler.CompileFromFile(
            "outlined",
            Path.Combine(baseDirectory, "outlined.nes.png"),
            6,
            8,
            8,
            maxPaletteSlots: 1);
        var outlinedTile = asset.TileData.Take(16).ToArray();

        Assert.NotEqual(TileColor(outlinedTile, 0, 0), TileColor(outlinedTile, 1, 1));
    }
}
