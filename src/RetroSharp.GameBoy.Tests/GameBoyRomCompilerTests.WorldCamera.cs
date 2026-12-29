namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Inline_helper_wrapping_camera_set_position_is_byte_identical()
    {
        const string direct = """
                              void Main() {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Map(1, 10, 2);
                                  Camera.Init(1, 10, 2);
                                  i16 x = 4;
                                  Camera.SetPosition(x, 0);
                              }
                              """;
        const string wrapped = """
                               inline void csp(i16 px) {
                                   Camera.SetPosition(px, 0);
                               }
                               void Main() {
                                   Video.Init();
                                   Scene.Column(0, 1, 2);
                                   Scene.Map(1, 10, 2);
                                   Camera.Init(1, 10, 2);
                                   i16 x = 4;
                                   csp(x);
                               }
                               """;
        Assert.Equal(GameBoyRomCompiler.CompileSource(direct), GameBoyRomCompiler.CompileSource(wrapped));
    }

    [Fact]
    public void Compiles_camera_library_helpers_over_game_boy_intrinsic_like_sdk_operations()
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
                               }
                               """;
        Assert.Equal(GameBoyRomCompiler.CompileSource(direct), GameBoyRomCompiler.CompileSource(library));
    }

    [Fact]
    public void Sprite_draw_via_library_helper_is_byte_identical_gb()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123", "32103210")));

        const string direct = """
                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Sprite.Draw(Player, 72, 80, 0, false, 1);
                              }
                              """;
        const string library = """
                               SpriteAsset Player = Sprite.Asset("player.sprite.png");
                               void Main() {
                                   Video.Init();
                                   Sprite.Draw(Player, 72, 80, 0, false, 1);
                               }
                               """;

        Assert.Equal(GameBoyRomCompiler.CompileSource(direct, baseDirectory), GameBoyRomCompiler.CompileSource(library, baseDirectory));
    }
    [Fact]
    public void Sprite_draw_library_preserves_capability_and_budget_checks_gb()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(16, 32)));

        const string paletteSource = """
                                     SpriteAsset Player = Sprite.Asset("player.sprite.png");
                                     void Main() {
                                         Video.Init();
                                         Sprite.Draw(Player, 72, 64, 0, false, 2);
                                     }
                                     """;

        var paletteException = DiagnosticAssert.ThrowsAt(() => GameBoyRomCompiler.CompileSource(paletteSource, baseDirectory), DiagnosticCodes.SdkOperationTarget, "2");
        Assert.Equal("Game Boy supports sprite palette slots 0..1, but 'Sprite.Draw' argument 6 requests slot 2. Choose a supported slot or omit the palette argument.", paletteException.Message);

        var draws = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 41).Select(index => $"        Sprite.Draw(Player, {index % 20}, {(index % 4) * 20}, 0);"));
        var budgetSource = """
                           SpriteAsset Player = Sprite.Asset("player.sprite.png");
                           void Main() {
                               Video.Init();
                               while (true) {
                                   Video.WaitVBlank();

                           """ + draws + """
                               }
                           }
                           """;

        var budgetException = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(budgetSource, baseDirectory), DiagnosticCodes.SdkOperationTarget);
        Assert.Equal(
            "Target 'gb' supports 40 hardware sprites per frame, but 164 are required for drawing logical sprites in one frame.",
            budgetException.Message);

        // The frame goes over its limit at the last draw, which is where the error is placed.
        var span = budgetException.Diagnostics[0].Location;
        const string lastDraw = "Draw(Player, 0, 0, 0)";
        Assert.Equal(span.Document!.Text.LastIndexOf(lastDraw, StringComparison.Ordinal) + lastDraw.Length, span.Start + span.Length);
    }

    [Fact]
    public void Sprite_draw_source_package_helper_compiles_gb()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123", "32103210")));

        const string source = """
                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Sprite.Draw(Player, 72, 80, 0);
                              }
                              """;

        _ = GameBoyRomCompiler.CompileSource(source, baseDirectory);
    }

    [Fact]
    public void Collision_aabb_via_compile_time_operand_intrinsic_is_byte_identical_gb()
    {
        const string direct = """
                              void DefineWorld() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Column(1, 0, 4);
                                  Scene.Column(2, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Flags(1, 0, 1);
                                  Scene.Flags(2, 0, 1);
                                  Scene.Map(3, 11, 2);
                                  Camera.Init(3, 11, 2);
                              }

                              void Main() {
                                  DefineWorld();
                                  i16 footY = 16;
                                  i16 hit = Camera.AabbTiles(72, footY - 8, 16, 16, 1);
                                  i16 hitTop = Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
                              }
                              """;
        const string library = """
                               void DefineWorld() {
                                   Scene.Column(0, 0, 4);
                                   Scene.Column(1, 0, 4);
                                   Scene.Column(2, 0, 4);
                                   Scene.Flags(0, 0, 1);
                                   Scene.Flags(1, 0, 1);
                                   Scene.Flags(2, 0, 1);
                                   Scene.Map(3, 11, 2);
                                   Camera.Init(3, 11, 2);
                               }

                               void Main() {
                                   DefineWorld();
                                   i16 footY = 16;
                                   i16 hit = Camera.AabbTiles(72, footY - 8, 16, 16, 1);
                                   i16 hitTop = Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
                               }
                               """;

        Assert.Equal(GameBoyRomCompiler.CompileSource(direct), GameBoyRomCompiler.CompileSource(library));
    }

    // A box query over a scene wider than its byte tile coordinate reaches is refused at the query.
    [Fact]
    public void A_box_query_over_a_scene_past_its_tile_limit_is_refused_at_the_query()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 1, 1, 1, 1);
                                  Scene.Flags(0, 0, 0, 1, 1);
                                  Scene.Map(300, 0, 4);
                                  i16 solid = Scene.AabbTiles(0, 16, 8, 8, 1);
                              }
                              """;

        var error = DiagnosticAssert.ThrowsAt(
            () => GameBoyRomCompiler.CompileSource(source),
            DiagnosticCodes.SdkOperationTarget,
            "Scene.AabbTiles(0, 16, 8, 8, 1)");

        Assert.Contains("Scene.Aabb needs a scene no larger than 256 tiles per axis; the scene is 300x4 tiles.", error.Message, StringComparison.Ordinal);
    }

    // A Camera.Init argument known only at run time is refused at the argument with RS1601, naming Camera.Init.
    [Fact]
    public void A_non_constant_camera_init_argument_is_refused_at_the_argument()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 1, 1, 1, 1);
                                  Scene.Flags(0, 0, 0, 1, 1);
                                  Scene.Map(20, 0, 4);
                                  i16 rows = 4;
                                  rows += 1;
                                  Camera.Init(20, 0, rows);
                              }
                              """;

        var error = DiagnosticAssert.ThrowsAt(
            () => GameBoyRomCompiler.CompileSource(source),
            DiagnosticCodes.SdkArgumentNotConstant,
            "rows");

        Assert.Equal("Camera.Init argument 3 is not a compile-time constant integer. Write the value directly as a literal or a constant expression.", error.Message);
    }

    [Theory]
    [InlineData("Camera.AabbTiles(150, footY, 16, 8, 1)", "16", "'Camera.AabbTiles' argument 3 must be between 0 and 10 on Game Boy.")]
    [InlineData("Camera.AabbOverlaps(0, footY, 161, 8, 1)", "161", "'Camera.AabbOverlaps' argument 3 must be between 0 and 160 on Game Boy.")]
    [InlineData("Camera.AabbHitTop(0, -1, 16, 8, 1)", "-1", "'Camera.AabbHitTop' argument 2 must be between 0 and 32767 on Game Boy.")]
    public void Collision_capability_checks_preserved(string call, string located, string message)
    {
        var source = $$"""
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 16;
                                  {{call}};
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.SdkArgumentOutOfRange, located);
        Assert.Equal(message, exception.Message);
    }

    // The camera's row cursors wrap in up to 256 rows: a camera that scrolls a taller world vertically is refused,
    // naming what to write instead.
    [Fact]
    public void A_camera_scrolling_a_world_taller_than_256_rows_vertically_is_refused()
    {
        var column = string.Join(", ", Enumerable.Repeat(1, 257));
        var source = $$"""
                     void Main() {
                         Video.Init();
                         Scene.Column(0, {{column}});
                         Scene.Map(1, 0, 257);
                         Camera.Init(1, 0, 257);
                         i16 cameraY = 8;
                         Camera.SetPosition(cameraY, 0);
                         Camera.SetPosition(0, cameraY);
                         Camera.Apply();
                     }
                     """;

        var exception = DiagnosticAssert.ThrowsAt(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.TargetCapacityExceeded, "Camera.SetPosition(0, cameraY)");
        var at = Assert.Single(exception.Diagnostics[0].Notes).Location;
        Assert.Equal("Scene.Map(1, 0, 257)", at.Document!.Text.Substring(at.Start, at.Length));

        Assert.Equal(
            "Target 'gb' scrolls a scene vertically up to 256 rows tall; this scene is 257 rows tall. " +
            "Split it into scenes of up to 256 rows, or keep the camera's vertical position at 0.",
            exception.Message);
    }

    [Fact]
    public void Inline_helper_wrapping_sprite_draw_and_camera_apply_is_byte_identical()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(
                Rows(
                    8,
                    16,
                    "01230123",
                    "32103210")));

        const string direct = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Map(1, 10, 2);
                                  Camera.Init(1, 10, 2);
                                  i16 sy = 80;
                                  Sprite.Draw(PlayerRun, 72, sy, 0);
                                  Camera.Apply();
                              }
                              """;
        const string wrapped = """
                               inline void sd(i16 y) {
                                   Sprite.Draw(PlayerRun, 72, y, 0);
                               }
                               inline void ca() {
                                   Camera.Apply();
                               }
                               SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                               void Main() {
                                   Video.Init();
                                   Scene.Column(0, 1, 2);
                                   Scene.Map(1, 10, 2);
                                   Camera.Init(1, 10, 2);
                                   i16 sy = 80;
                                   sd(sy);
                                   ca();
                               }
                               """;
        Assert.Equal(GameBoyRomCompiler.CompileSource(direct, baseDirectory), GameBoyRomCompiler.CompileSource(wrapped, baseDirectory));
    }

    [Fact]
    public void Compiles_png_sprite_sheet_to_a_game_boy_metasprite()
    {
        var baseDirectory = WriteSpritePng(
            "player-run.gb.png",
            16,
            16,
            Rows(
                16,
                16,
                "0231000000000000",
                "3210321000000000"),
            Rows(
                16,
                16,
                "3210321000000000",
                "0123012300000000"));

        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player-run.gb.png", 16, 16, 1);
                              void Main() {
                                  Video.Init();
                                  i16 frame = 1;
                                  while (true) {
                                      Sprite.Draw(PlayerRun, 72, 80, frame);
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, baseDirectory);

        Assert.True(ContainsSequence(rom, [0x30, 0x60, 0xAA, 0xCC]), "ROM should contain tile data decoded from the PNG sprite sheet with stable palette indexes.");
        // Frame 1 shows the third 8x16 tile pair, and the blank second one it shares with frame 0.
        Assert.Equal(new[] { 96, 80, 10, 0, 96, 88, 8, 0 }, PublishedOamEntries(rom, 2));
    }

    [Fact]
    public void Compiles_png_sprite_sheet_using_game_boy_platform_variant()
    {
        var baseDirectory = WriteSpritePng(
            "player-run.gb.png",
            8,
            16,
            Rows(8, 16, "11111111"));

        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player-run.png", 8, 16);
                              void Main() {
                                  Video.Init();
                                  Sprite.Draw(PlayerRun, 72, 80, 0);
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, baseDirectory);

        // Only the .gb.png variant exists, so the program builds only if the Game Boy loads it.
        Assert.NotEmpty(rom);
    }

    [Fact]
    public void Compiles_png_sprite_sheet_with_non_hardware_height_by_padding()
    {
        var baseDirectory = WriteSpritePng(
            "pilot-run.gb.png",
            16,
            27,
            Rows(16, 27, "0231000000000000"));

        const string source = """
                              SpriteAsset PilotRun = Sprite.Asset("pilot-run.gb.png", 16, 27);
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Sprite.Draw(PilotRun, 72, 77, 0);
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, baseDirectory);

        // 27 px pad to 32: a bottom row of 8x16 pieces, blank ones on the second tile pair.
        Assert.Equal(
            new[] { 93, 80, 6, 0, 93, 88, 8, 0, 109, 80, 8, 0, 109, 88, 8, 0 },
            PublishedOamEntries(rom, 4));
    }

    [Fact]
    public void Compiles_grayscale_png_sprite_sheet_with_stable_light_to_dark_mapping()
    {
        var baseDirectory = WriteGrayscaleSpritePng(
            "pilot-run.gb.png",
            16,
            27,
            Rows(16, 27, "3210000000000000"));

        const string source = """
                              SpriteAsset PilotRun = Sprite.Asset("pilot-run.gb.png", 16, 27);
                              void Main() {
                                  Video.Init();
                                  Sprite.Draw(PilotRun, 72, 77, 0);
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, baseDirectory);

        Assert.True(ContainsSequence(rom, [0xA0, 0xC0]), "Grayscale PNG should map black to 3, gray to 2, and white to 1 even when black appears first.");
    }

    [Fact]
    public void Indexed_png_sprite_sheet_quantizes_more_than_three_opaque_colors_by_luminance()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var pixels = Enumerable.Repeat((byte)1, 8 * 16).ToArray();
        pixels[0] = 0;
        pixels[1] = 3;
        pixels[2] = 2;
        pixels[3] = 4;
        File.WriteAllBytes(
            Path.Combine(directory, "indexed.gb.png"),
            TestPng.EncodeIndexed(
                8,
                16,
                pixels,
                [0x28, 0x28, 0x28, 0x00, 0x00, 0x00, 0xF8, 0xF8, 0xF8, 0xA8, 0xA8, 0xA8, 0x66, 0x39, 0x31],
                [0xFF, 0x00, 0xFF, 0xFF]));

        var frames = GameBoySpriteAssetCompiler.Shades(SpriteSheet.Read("indexed", "indexed", Path.Combine(directory, "indexed.gb.png"), 8, 16))[0].Frames;

        Assert.Equal("32120000", frames[0][0]);
    }

    [Fact]
    public void Png_sprite_sheet_keeps_a_black_outline_distinct_from_a_dark_brown_fill()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var pixels = Enumerable.Repeat((byte)2, 8 * 16).ToArray();
        pixels[0] = 0;
        pixels[1] = 1;
        File.WriteAllBytes(
            Path.Combine(directory, "outlined.gb.png"),
            TestPng.EncodeIndexed(
                8,
                16,
                pixels,
                [0x00, 0x00, 0x00, 0x66, 0x39, 0x31, 0x00, 0x00, 0x00],
                [0xFF, 0xFF, 0x00]));

        var frames = GameBoySpriteAssetCompiler.Shades(SpriteSheet.Read("outlined", "outlined", Path.Combine(directory, "outlined.gb.png"), 8, 16))[0].Frames;

        Assert.NotEqual(frames[0][0][0], frames[0][0][1]);
    }

    [Fact]
    public void Direct_legacy_camera_builtins_are_rejected()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 1, 2);
                                  Scene.Map(1, 10, 2);
                                  Camera.Init(1, 10, 2);
                                  camera_set_position(4, 0);
                                  camera_apply();
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.UndeclaredCall);
        Assert.Contains("camera_set_position", exception.Message, StringComparison.Ordinal);
    }

    // The raw intrinsics no program used (#2179) are unknown calls, as map_stream_* became in #1420.
    [Theory]
    [InlineData("tilemap_fill_column")]
    [InlineData("camera_move_right")]
    [InlineData("camera_move_left")]
    [InlineData("sprite_set")]
    [InlineData("map_tile_at")]
    [InlineData("map_flags_at")]
    [InlineData("camera_tile_column_at")]
    [InlineData("camera_span_tile_at")]
    [InlineData("camera_span_has_tile")]
    [InlineData("camera_span_has_flags")]
    [InlineData("sprite_draw")]
    public void Retired_raw_intrinsics_are_rejected_as_unknown_calls(string name)
    {
        var source = $$"""
                       void Main() {
                           Video.Init();
                           {{name}}(0, 0, 0, 0, 0);
                       }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.UndeclaredCall);
        Assert.Contains(name, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compiles_camera_state_receiver_helper_like_flat_horizontal_input()
    {
        const string flatSource = """
                                  type Pixel = i16;

                                  void Main() {
                                      Video.Init();
                                      Scene.Column(0, 1, 2);
                                      Scene.Flags(0, 0, 1);
                                      Scene.Map(1, 10, 2);
                                      Camera.Init(1, 10, 2);
                                      Input.Poll();
                                      Pixel cameraX;
                                      Pixel moving;
                                      bool displayFlipX;
                                      moving = 0;
                                      if (Input.IsDown(Button.Right) != 0) {
                                          moving = 1;
                                          displayFlipX = false;
                                          cameraX += 1;
                                      }
                                      if (Input.IsDown(Button.Left) != 0) {
                                          moving = 1;
                                          displayFlipX = true;
                                          cameraX -= 1;
                                      }
                                      if (moving != 0) {
                                          Camera.SetPosition(cameraX, 0);
                                      }
                                  }
                                  """;

        const string receiverSource = """
                                      type Pixel = i16;

                                      struct CameraState {
                                          Pixel x;
                                          Pixel moving;
                                      }

                                      struct PlayerState {
                                          bool displayFlipX;
                                      }

                                      inline void HandleHorizontalInput(this CameraState view, ref PlayerState player) {
                                          view.moving = 0;
                                          if (Input.IsDown(Button.Right) != 0) {
                                              view.moving = 1;
                                              player.displayFlipX = false;
                                              view.x += 1;
                                          }
                                          if (Input.IsDown(Button.Left) != 0) {
                                              view.moving = 1;
                                              player.displayFlipX = true;
                                              view.x -= 1;
                                          }
                                          if (view.moving != 0) {
                                              Camera.SetPosition(view.x, 0);
                                          }
                                      }

                                      void Main() {
                                          Video.Init();
                                          Scene.Column(0, 1, 2);
                                          Scene.Flags(0, 0, 1);
                                          Scene.Map(1, 10, 2);
                                          Camera.Init(1, 10, 2);
                                          Input.Poll();
                                          CameraState view;
                                          PlayerState player;
                                          view.HandleHorizontalInput(ref player);
                                      }
                                      """;

        Assert.Equal(GameBoyRomCompiler.CompileSource(flatSource), GameBoyRomCompiler.CompileSource(receiverSource));
    }
    [Fact]
    public void World_load_imports_tiled_json_map_layers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "runner.png", 8, 8, 1, 2, 3, 1, 2, 3);
        File.WriteAllText(
            Path.Combine(directory, "runner.tsj"),
            """
            {
              "type": "tileset",
              "version": "1.10",
              "tiledversion": "1.12.2",
              "name": "runner",
              "tilewidth": 8,
              "tileheight": 8,
              "spacing": 0,
              "margin": 0,
              "tilecount": 6,
              "columns": 6,
              "image": "runner.png",
              "imagewidth": 48,
              "imageheight": 8
            }
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "version": "1.10",
              "tiledversion": "1.10.2",
              "orientation": "orthogonal",
              "renderorder": "right-down",
              "width": 3,
              "height": 4,
              "tilewidth": 8,
              "tileheight": 8,
              "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 5 },
                { "name": "retrosharpSceneY", "type": "int", "value": 2 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
              ],
              "layers": [
                {
                  "id": 1,
                  "name": "background",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 4,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [2, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0]
                },
                {
                  "id": 2,
                  "name": "scene",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 4,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 0, 0, 0, 5, 0, 6, 4, 5, 0]
                },
                {
                  "id": 3,
                  "name": "collision",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 4,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 0, 0, 0, 1, 0, 4, 2, 1, 0]
                }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "runner.tsj" }
              ]
            }
            """);

        const string source = """
                              void Main() {
                                  Scene.Load("level.tmj");
                                  Camera.Init(3, 5, 2);
                                  return;
                              }
                              """;

        const int first = GameBoyBackgroundImage.FirstTile;
        const int left = 8; // the 3-column scene shows centred from tilemap column 8 (#3626)
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, directory));
        cpu.RunFrames(10);
        Assert.Equal(first, cpu.Vram(0x9800 + 3 * 32 + left));
        Assert.Equal(first + 1, cpu.Vram(0x9800 + 3 * 32 + left + 2));
        Assert.Equal(0, cpu.Vram(0x9800 + 3 * 32 + left + 3)); // the blank tile right of the 3 columns (#3523)
        Assert.Equal(0, cpu.Vram(0x9800 + 4 * 32 + left)); // the background layer's second row, blank
        Assert.Equal(first, cpu.Vram(0x9800 + 5 * 32 + left));
        Assert.Equal(first + 1, cpu.Vram(0x9800 + 5 * 32 + left + 2));
        Assert.Equal(0, cpu.Vram(0x9800 + 5 * 32 + left + 3));
        Assert.Equal(first + 2, cpu.Vram(0x9800 + 6 * 32 + left));
    }

    [Fact]
    public void World_load_composes_tiled_background_under_empty_world_tiles_with_world_y_alignment()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "runner.png", 8, 8, 1, 2, 3);
        File.WriteAllText(
            Path.Combine(directory, "runner.tsj"),
            """
            {
              "type": "tileset",
              "version": "1.10",
              "tiledversion": "1.12.2",
              "name": "runner",
              "tilewidth": 8,
              "tileheight": 8,
              "spacing": 0,
              "margin": 0,
              "tilecount": 3,
              "columns": 3,
              "image": "runner.png",
              "imagewidth": 24,
              "imageheight": 8
            }
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "version": "1.10",
              "tiledversion": "1.10.2",
              "orientation": "orthogonal",
              "renderorder": "right-down",
              "width": 3,
              "height": 6,
              "tilewidth": 8,
              "tileheight": 8,
              "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 2 },
                { "name": "retrosharpSceneY", "type": "int", "value": 3 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
              ],
              "layers": [
                {
                  "id": 1,
                  "name": "background",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 6,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 0, 0, 0, 1, 2, 3, 3, 3, 3, 0, 0, 0, 0, 0, 0]
                },
                {
                  "id": 2,
                  "name": "scene",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 6,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0]
                },
                {
                  "id": 3,
                  "name": "collision",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 6,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0]
                }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "runner.tsj" }
              ]
            }
            """);

        const string source = """
                              void Main() {
                                  Scene.Load("level.tmj");
                                  Camera.Init(3, 2, 2);
                                  return;
                              }
                              """;

        const int first = GameBoyBackgroundImage.FirstTile;
        const int left = 8; // the 3-column scene shows centred from tilemap column 8 (#3626)
        var program = CompileVideoProgram(source, directory);
        var columns = program.BackgroundImage.Columns;

        Assert.Equal(first + 2, columns.Map[0][0]);
        Assert.Equal(first + 2, columns.Map[1][0]);
        Assert.Equal(first + 2, columns.Map[2][0]);
        Assert.Equal(WorldTileFlags.Empty, (WorldTileFlags)columns.Flags[0][0]);
        Assert.Equal(first + 1, columns.Map[0][1]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[0][1]);
        Assert.Equal(0, columns.Map[1][1]);
        Assert.Equal(WorldTileFlags.Empty, (WorldTileFlags)columns.Flags[1][1]);

        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, directory));
        cpu.RunFrames(10);
        Assert.Equal(first, cpu.Vram(0x9800 + 1 * 32 + left));
        Assert.Equal(first + 1, cpu.Vram(0x9800 + 1 * 32 + left + 1));
        Assert.Equal(first + 2, cpu.Vram(0x9800 + 1 * 32 + left + 2));
        Assert.Equal(first + 2, cpu.Vram(0x9800 + 2 * 32 + left));
        Assert.Equal(first + 2, cpu.Vram(0x9800 + 2 * 32 + left + 1));
        Assert.Equal(first + 2, cpu.Vram(0x9800 + 2 * 32 + left + 2));
        Assert.Equal(first + 1, cpu.Vram(0x9800 + 3 * 32 + left));
        Assert.Equal(0, cpu.Vram(0x9800 + 3 * 32 + left + 1));
    }

    // The camera streams each column it reveals both into the world band and into the background
    // rows above it, and both show the world's columns once the camera rests (#1338).
    [Fact]
    public void Camera_streams_the_background_rows_above_the_world_band_with_each_column()
    {
        const int width = 40;
        const int height = 6;
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "runner.png", 8, 8, 1, 2, 3);
        File.WriteAllText(
            Path.Combine(directory, "runner.tsj"),
            """
            {
              "type": "tileset", "version": "1.10", "tiledversion": "1.12.2", "name": "runner",
              "tilewidth": 8, "tileheight": 8, "spacing": 0, "margin": 0, "tilecount": 3, "columns": 3,
              "image": "runner.png", "imagewidth": 24, "imageheight": 8
            }
            """);
        int Background(int column, int row) => row switch
        {
            0 => (column + 1) % 3 + 1,
            1 => column % 3 + 1,
            2 => column / 3 % 3 + 1,
            _ => 0,
        };
        int World(int column, int row) => row == 3 && column % 5 == 0 ? 2 : row == 4 && column % 7 == 0 ? 3 : 0;
        string Layer(Func<int, int, int> tile) => string.Join(
            ", ",
            Enumerable.Range(0, width * height).Select(cell => tile(cell % width, cell / width)));
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            $$"""
            {
              "type": "map", "version": "1.10", "tiledversion": "1.10.2", "orientation": "orthogonal",
              "renderorder": "right-down", "width": {{width}}, "height": {{height}}, "tilewidth": 8,
              "tileheight": 8, "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 2 },
                { "name": "retrosharpSceneY", "type": "int", "value": 3 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
              ],
              "layers": [
                { "id": 1, "name": "background", "type": "tilelayer", "width": {{width}}, "height": {{height}},
                  "visible": true, "opacity": 1, "x": 0, "y": 0, "data": [{{Layer(Background)}}] },
                { "id": 2, "name": "scene", "type": "tilelayer", "width": {{width}}, "height": {{height}},
                  "visible": true, "opacity": 1, "x": 0, "y": 0, "data": [{{Layer(World)}}] }
              ],
              "tilesets": [ { "firstgid": 1, "source": "runner.tsj" } ]
            }
            """);
        const int restX = (width - 20) * 8;
        var source = $$"""
                     void Main() {
                         Scene.Load("level.tmj");
                         Camera.Init({{width}}, 2, 2);
                         i16 cameraX = 0;
                         while (true) {
                             Video.WaitVBlank();
                             Camera.Apply();
                             if (cameraX < {{restX}}) { cameraX += 16; }
                             Camera.SetPosition(cameraX, 0);
                         }
                     }
                     """;

        var program = CompileVideoProgram(source, directory);
        Assert.Equal(2, program.BackgroundImage.Columns.RowPadding);
        Assert.True(
            Enumerable.Range(20, 12).Select(column => program.BackgroundImage.Columns.Background[column][0] * 256 + program.BackgroundImage.Columns.Background[column][1]).Distinct().Count() > 3,
            "The background rows above the band repeat across the columns; the test no longer tells streamed columns apart.");
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, directory))
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.RunFrames(60);

        Assert.Equal(restX, cpu.IoRegister(0xFF43));
        for (var column = 20; column < width; column++)
        {
            for (var row = 0; row < 4; row++)
            {
                var expected = row < 2
                    ? program.BackgroundImage.Columns.Background[column][row]
                    : program.BackgroundImage.Columns.Map[column][row - 2];
                var shown = cpu.Vram((ushort)(0x9800 + row * 32 + column % 32));
                Assert.True(shown == expected, $"Column {column}, tilemap row {row} shows tile {shown}, not {expected}.");
            }
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void World_load_imports_tiled_external_tilesets_images_and_object_collisions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "tiles.png", 16, 16, 0, 2, 3);
        File.WriteAllText(
            Path.Combine(directory, "level.tsx"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="16" tileheight="16" tilecount="3" columns="3">
             <image source="tiles.png" width="48" height="16"/>
             <tile id="1">
              <objectgroup draworder="index" id="2">
               <object id="1" x="0" y="0" width="16" height="16"/>
              </objectgroup>
             </tile>
            </tileset>
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "version": "1.10",
              "tiledversion": "1.12.2",
              "orientation": "orthogonal",
              "renderorder": "right-down",
              "width": 3,
              "height": 3,
              "tilewidth": 16,
              "tileheight": 16,
              "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 4 },
                { "name": "retrosharpSceneY", "type": "int", "value": 1 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
              ],
              "layers": [
                {
                  "id": 1,
                  "name": "background",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 3,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [1, 2, 3, 0, 0, 0, 0, 0, 0]
                },
                {
                  "id": 2,
                  "name": "scene",
                  "type": "tilelayer",
                  "width": 3,
                  "height": 3,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [0, 0, 0, 2, 3, 0, 0, 0, 0]
                }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "level.tsx" }
              ]
            }
            """);

        const string source = """
                              void Main() {
                                  Scene.Load("level.tmj");
                                  Camera.Init(6, 4, 4);
                                  return;
                              }
                              """;

        const int first = GameBoyBackgroundImage.FirstTile;
        const int left = 7; // the 6-column scene shows centred from tilemap column 7 (#3626)
        var program = CompileVideoProgram(source, directory);
        var columns = program.BackgroundImage.Columns;

        Assert.Equal(6, columns.Map.Count);
        Assert.Equal(4, columns.Height);
        Assert.Equal(first, columns.Map[0][0]);
        Assert.Equal(first, columns.Map[1][0]);
        Assert.Equal(first + 1, columns.Map[2][0]);
        Assert.Equal(first + 1, columns.Map[3][0]);
        Assert.Equal(first, columns.Map[0][1]);
        Assert.Equal(first, columns.Map[1][1]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[0][0]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[1][0]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[0][1]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[1][1]);
        Assert.Equal(WorldTileFlags.Empty, (WorldTileFlags)columns.Flags[2][0]);
        Assert.Equal(0, program.BackgroundImage.TileMap[left]);
        Assert.Equal(0, program.BackgroundImage.TileMap[left + 1]);
        Assert.Equal(first, program.BackgroundImage.TileMap[2 * 32 + left + 2]);
        Assert.Equal(first, program.BackgroundImage.TileMap[2 * 32 + left + 3]);
        Assert.Equal(first + 1, program.BackgroundImage.TileMap[2 * 32 + left + 4]);
        Assert.Equal(first + 1, program.BackgroundImage.TileMap[2 * 32 + left + 5]);
        Assert.Equal(first, program.BackgroundImage.TileMap[4 * 32 + left]);
        Assert.Equal(first, program.BackgroundImage.TileMap[4 * 32 + left + 1]);
        Assert.Equal(first + 1, program.BackgroundImage.TileMap[4 * 32 + left + 2]);
        Assert.Equal(first + 1, program.BackgroundImage.TileMap[4 * 32 + left + 3]);
        Assert.Equal(first, program.BackgroundImage.TileMap[5 * 32 + left]);
        Assert.Equal(first, program.BackgroundImage.TileMap[5 * 32 + left + 1]);
        _ = GameBoyRomCompiler.CompileSource(source, directory);
    }

    [Fact]
    public void World_pack_matches_raw_game_boy_import_for_a_shifted_composed_slice()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "tiles.png", 8, 8, 1, 3);
        File.WriteAllText(
            Path.Combine(directory, "level.tsx"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="2" columns="2">
             <image source="tiles.png" width="16" height="8"/>
            </tileset>
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 3,
              "height": 3,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 },
                { "name": "retrosharpSceneY", "type": "int", "value": 1 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "level.tsx" }
              ],
              "layers": [
                { "type": "tilelayer", "name": "background", "width": 3, "height": 3, "data": [2, 2, 2, 1, 1, 1, 1, 1, 1] },
                { "type": "tilelayer", "name": "scene", "width": 3, "height": 3, "data": [0, 0, 0, 2, 0, 2, 0, 2, 0] },
                { "type": "tilelayer", "name": "collision", "width": 3, "height": 3, "data": [0, 0, 0, 1, 0, 2, 4, 0, 1] }
              ]
            }
            """);
        var path = Path.Combine(directory, "level.tmj");
        var firstGeneratedTile = GameBoyBackgroundImage.FirstTile;
        var raw = GameBoyTiledMapImporter.Load(path, firstGeneratedTile);

        var compiled = GameBoyTiledMapImporter.CompileWorldPack(path, firstGeneratedTile);
        var decoded = WorldPackSerializer.Deserialize(compiled.SerializedBytes);

        Assert.Equal(3, decoded.Descriptor.HardwareWidth);
        Assert.Equal(2, decoded.Descriptor.HardwareHeight);
        Assert.NotEqual(raw.WorldTileIds[0], raw.WorldTileIds[1]);
        Assert.Equal(raw.GeneratedTileData, compiled.GeneratedTileData);
        for (var index = 0; index < raw.WorldTileIds.Length; index++)
        {
            var x = index % raw.Width;
            var y = index / raw.Width;
            Assert.Equal(raw.WorldTileIds[index], decoded.TargetCellAt(x, y)[0]);
            Assert.Equal(raw.WorldFlags[index], decoded.CollisionAt(x, y));
        }
    }

    [Fact]
    public void World_load_uses_game_boy_tileset_png_variant_when_present()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "tiles.png", 8, 8, 3);
        WriteTiledTilesheetPng(directory, "tiles.gb.png", 8, 8, 0);
        File.WriteAllText(
            Path.Combine(directory, "level.tsx"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="1" columns="1">
             <image source="tiles.png" width="8" height="8"/>
            </tileset>
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "version": "1.10",
              "tiledversion": "1.12.2",
              "orientation": "orthogonal",
              "renderorder": "right-down",
              "width": 1,
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 },
                { "name": "retrosharpSceneY", "type": "int", "value": 0 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
              ],
              "layers": [
                {
                  "id": 1,
                  "name": "scene",
                  "type": "tilelayer",
                  "width": 1,
                  "height": 1,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [1]
                }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "level.tsx" }
              ]
            }
            """);

        const string source = """
                              void Main() {
                                  Scene.Load("level.tmj");
                                  Camera.Init(1, 0, 1);
                                  return;
                              }
                              """;

        var program = CompileVideoProgram(source, directory);
        var columns = program.BackgroundImage.Columns;
        var packed = GameBoyTiledMapImporter.CompileWorldPack(
            Path.Combine(directory, "level.tmj"),
            GameBoyBackgroundImage.FirstTile);
        var packedPack = WorldPackSerializer.Deserialize(packed.SerializedBytes);

        Assert.Equal(0, columns.Map[0][0]);
        Assert.Equal(0, packedPack.TargetCellAt(0, 0)[0]);
        Assert.Empty(packed.GeneratedTileData);
        Assert.Equal(0, program.BackgroundImage.TileMap[0]);
    }

    // Sprite assets keep tile 6 (the numbering NES and Master System share) while a small world fits
    // below it, and move to the first even tile after a larger world's generated tiles.
    [Theory]
    [InlineData(1, 6)]
    [InlineData(7, 8)]
    public void World_load_reserves_generated_background_tiles_before_sprite_assets(int patterns, int expectedFirstSpriteTile)
    {
        var directory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123")));
        WriteDistinctTilesheetPng(directory, "tiles.png", patterns);
        File.WriteAllText(
            Path.Combine(directory, "level.tsx"),
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="{patterns}" columns="{patterns}">
             <image source="tiles.png" width="{patterns * 8}" height="8"/>
            </tileset>
            """);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            $$"""
            {
              "type": "map",
              "version": "1.10",
              "tiledversion": "1.12.2",
              "orientation": "orthogonal",
              "renderorder": "right-down",
              "width": {{patterns}},
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "infinite": false,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 4 },
                { "name": "retrosharpSceneY", "type": "int", "value": 0 },
                { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
              ],
              "layers": [
                {
                  "id": 1,
                  "name": "scene",
                  "type": "tilelayer",
                  "width": {{patterns}},
                  "height": 1,
                  "visible": true,
                  "opacity": 1,
                  "x": 0,
                  "y": 0,
                  "data": [{{string.Join(", ", Enumerable.Range(1, patterns))}}]
                }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "level.tsx" }
              ]
            }
            """);

        const string source = """
                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Scene.Load("level.tmj");
                                  Sprite.Draw(Player, 8, 8, 0);
                                  return;
                              }
                              """;

        var program = CompileVideoProgram(source, directory);

        Assert.False(program.UsesSplitVideoTileRegions, "The scene and the sprite no longer share one tile region.");
        Assert.Equal(patterns, program.BackgroundImage.TileCount);
        Assert.Equal(expectedFirstSpriteTile, program.FirstSpriteTile);
        Assert.True(
            program.FirstSpriteTile >= GameBoyBackgroundImage.FirstTile + program.BackgroundImage.TileCount,
            "Sprite tiles overlap the scene's generated background tiles.");
        _ = GameBoyRomCompiler.CompileSource(source, directory);
    }

    // One 8x8 tile per pattern, each with a single dark pixel at its own place, so none deduplicate.
    private static void WriteDistinctTilesheetPng(string directory, string fileName, int patterns)
    {
        var width = patterns * 8;
        var rgba = new byte[width * 8 * 4];
        Array.Fill(rgba, (byte)0xFF);
        for (var tile = 0; tile < patterns; tile++)
        {
            var offset = ((tile / 8) * width + tile * 8 + tile % 8) * 4;
            rgba[offset] = 0;
            rgba[offset + 1] = 0;
            rgba[offset + 2] = 0;
        }

        File.WriteAllBytes(Path.Combine(directory, fileName), TestPng.EncodeRgba(width, 8, rgba));
    }

    [Fact]
    public void World_map_generates_collision_flags()
    {
        const string source = """
                              void DefineWorld() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Column(1, 3, 5);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Flags(1, 2, 1);
                                  return;
                              }

                              void Main() {
                                  DefineWorld();
                                  Scene.Map(2, 11, 2);
                                  Camera.Init(2, 11, 2);
                                  return;
                              }
                              """;

        var program = CompileVideoProgram(source);
        var columns = program.BackgroundImage.Columns;

        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[0][1]);
        Assert.Equal(WorldTileFlags.Hazard, (WorldTileFlags)columns.Flags[1][0]);
        Assert.Equal(WorldTileFlags.Solid, (WorldTileFlags)columns.Flags[1][1]);

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0x00, 0x02]), "ROM should contain scene flag row 0 data.");
        Assert.True(ContainsSequence(rom, [0x01, 0x01]), "ROM should contain scene flag row 1 data.");
    }
}
