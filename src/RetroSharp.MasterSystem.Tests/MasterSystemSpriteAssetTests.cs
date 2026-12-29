namespace RetroSharp.MasterSystem.Tests;

using System.IO.Compression;
using System.Text;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemSpriteAssetTests
{
    private const int BootFrames = 10;
    private const int SpritePatterns = 0x2000;

    // CRAM %00BBGGRR.
    private const byte Red = 0x03;
    private const byte Green = 0x0C;
    private const byte Blue = 0x30;

    private static readonly (byte R, byte G, byte B) RedRgb = (0xFF, 0x00, 0x00);
    private static readonly (byte R, byte G, byte B) GreenRgb = (0x00, 0xFF, 0x00);
    private static readonly (byte R, byte G, byte B) BlueRgb = (0x00, 0x00, 0xFF);

    [Fact]
    public void Sprite_asset_loads_its_4bpp_tiles_and_planned_sprite_palette()
    {
        // A 16x8 frame: red on the left tile, green and blue on the right one; the rest transparent.
        var directory = WritePng("hero.png", 16, 8, (x, y) => x switch
        {
            < 8 when y < 4 => RedRgb,
            >= 8 and < 12 => GreenRgb,
            >= 12 when y == 7 => BlueRgb,
            _ => null,
        });
        var machine = new MasterSystemTestMachine(Compile(SpriteProgram("hero.png"), directory));
        machine.RunFrames(BootFrames);

        var spritePalette = machine.Cram(16, 16);
        Assert.Equal(0x3F, spritePalette[0]);
        Assert.Contains(Red, spritePalette);
        Assert.Contains(Green, spritePalette);
        Assert.Contains(Blue, spritePalette);

        // Tile 0 is the left 8x8 cell: its top-left pixel is red, its bottom row transparent.
        var leftTile = machine.Vram(SpritePatterns, 32);
        Assert.Equal(Red, spritePalette[PixelEntry(leftTile, 0, 0)]);
        Assert.Equal(0, PixelEntry(leftTile, 0, 7));
        // Tile 1 is the right cell: green on its left half, blue at the bottom of its right half.
        var rightTile = machine.Vram(SpritePatterns + 32, 32);
        Assert.Equal(Green, spritePalette[PixelEntry(rightTile, 0, 0)]);
        Assert.Equal(Blue, spritePalette[PixelEntry(rightTile, 4, 7)]);
        Assert.Equal(0, PixelEntry(rightTile, 4, 0));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Sprite_assets_load_with_the_display_off()
    {
        var directory = WritePng("hero.png", 8, 8, (_, _) => RedRgb);
        var machine = new MasterSystemTestMachine(Compile(SpriteProgram("hero.png"), directory));
        for (var frame = 0; frame < BootFrames + 10; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            var patternWrites = machine.LastFrameVramWrites.Where(write => write.Address < 0x3F00).ToArray();
            Assert.True(patternWrites.Length == 0 || !displayOnAtStart, $"Sprite pattern VRAM written in frame {frame} with the display on");
        }

        Assert.True(machine.DisplayEnabled);
    }

    // Sixteen colors that both palettes tell apart, one more than the sprite palette holds: the rarest shows as the
    // nearest one kept, and the others keep theirs.
    [Theory]
    [InlineData(false, "The sprites use more colors than the sprite palette of the Master System has room for, so 'Hero' shows #55AA00 as #55AA55.", ".sms.png")]
    [InlineData(true, "The sprites use more colors than the sprite palette of the Game Gear has room for, so 'Hero' shows #55AA00 as #55AA55.", ".gg.png")]
    public void Sprite_assets_that_need_more_than_fifteen_colors_show_the_nearest_ones_kept(bool gameGear, string loss, string variant)
    {
        (byte, byte, byte)[] colors =
        [
            (0, 0, 0), (255, 255, 255), (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 0), (255, 0, 255), (0, 255, 255),
            (170, 170, 170), (85, 85, 85), (170, 85, 0), (0, 85, 170), (85, 170, 85), (170, 0, 85), (255, 170, 170), (85, 170, 0),
        ];
        var directory = WritePng("hero.png", 16, 8, (x, y) => x == 15 && y > 0 ? null : colors[x]);
        var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;

        var build = target.Build(SpriteProgram("hero.png"), directory);
        var run = target.Run(build);
        run.RunFrames(BootFrames);

        var shown = colors[..15].Append(colors[12]).Select(color => target.ExpectedSpriteColor(color.Item1, color.Item2, color.Item3));
        var cells = run.ShownSprites.OrderBy(cell => cell.X).ToArray();
        Assert.Equal(shown, Enumerable.Range(0, 16).Select(x => run.SpritePixelColor(cells[x / 8], x % 8, 0)));
        var warning = Assert.Single(build.Warnings, warning => warning.Contains(loss, StringComparison.Ordinal));
        Assert.Contains(variant, warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Sheet_frames_become_pieces_with_shared_tiles_and_offsets()
    {
        // Two 16x16 frames; frame 0 has red in its top-left cell and green in its bottom-right one,
        // frame 1 repeats the red cell at its top-right. Empty cells make no pieces.
        var source = SpriteSheet.Read("hero", "hero", WritePngFile(32, 16, (x, y) => (x, y) switch
        {
            (< 8, < 8) => RedRgb,
            (>= 8 and < 16, >= 8) => GreenRgb,
            (>= 24, < 8) => RedRgb,
            _ => null,
        }), 16, 16);

        var planned = MasterSystemSpritePalette.PlanProgram(
            MasterSystemProfile.MasterSystem,
            [source],
            new Dictionary<string, RetroSharp.Sdk.Portable2D.SpriteResidency> { [source.Symbol] = RetroSharp.Sdk.Portable2D.SpriteResidency.Resident },
            new Dictionary<string, IReadOnlyList<SpriteTransform>>());
        var asset = Assert.Single(planned.Assets);

        Assert.Equal(2, asset.Frames.Count);
        Assert.Equal(
            [new MasterSystemSpritePiece(0, 0, 0), new MasterSystemSpritePiece(8, 8, 1)],
            asset.Frames[0].Pieces);
        Assert.Equal([new MasterSystemSpritePiece(8, 0, 0)], asset.Frames[1].Pieces);
        Assert.Equal(2, planned.TilePlan.PeakTileCount);
        Assert.Equal(2, asset.MaxPieceCount);
    }

    [Fact]
    public void Sprite_assets_share_the_sprite_palette_and_follow_each_other_in_the_pattern_table()
    {
        var directory = WritePng("hero.png", 8, 8, (_, _) => RedRgb);
        File.Copy(WritePngFile(16, 8, (x, _) => x < 8 ? GreenRgb : BlueRgb), Path.Combine(directory, "coin.png"));
        var source = SpriteProgram("hero.png")
            .Replace(
                "SpriteAsset Hero = Sprite.Asset(\"hero.png\");",
                "SpriteAsset Hero = Sprite.Asset(\"hero.png\");\nSpriteAsset Coin = Sprite.Asset(\"coin.png\");",
                StringComparison.Ordinal)
            .Replace(
                "Sprite.Draw(Hero, 0, 0, 0);",
                "Sprite.Draw(Hero, 0, 0, 0);\n        Sprite.Draw(Coin, 16, 0, 0);",
                StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));
        machine.RunFrames(BootFrames);

        var spritePalette = machine.Cram(16, 16);
        Assert.Equal(spritePalette[PixelEntry(machine.Vram(SpritePatterns, 32), 0, 0)], Red);
        Assert.Equal(spritePalette[PixelEntry(machine.Vram(SpritePatterns + 32, 32), 0, 0)], Green);
        Assert.Equal(spritePalette[PixelEntry(machine.Vram(SpritePatterns + 64, 32), 0, 0)], Blue);
    }

    [Fact]
    public void A_frame_that_needs_more_hardware_sprites_than_the_vdp_fails_with_a_diagnostic()
    {
        // 72 opaque 8x8 cells in one frame, more than the 64 hardware sprites.
        var directory = WritePng("wide.png", 72, 64, (_, _) => RedRgb);

        var exception = DiagnosticAssert.ThrowsInFile(() => Compile(SpriteProgram("wide.png"), directory), DiagnosticCodes.ResourceLimitExceeded, Path.Combine(directory, "wide.png"));
        Assert.Contains("needs 72 hardware sprites in one frame, but the VDP has 64", exception.Message, StringComparison.Ordinal);
        Assert.Contains("declared here", Assert.Single(exception.Diagnostics[0].Notes).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_sprite_palettes_override_the_planned_colors()
    {
        var directory = WritePng("hero.png", 8, 8, (_, _) => RedRgb);
        var source = SpriteProgram("hero.png").Replace("Video.Init();", "Video.Init();\n    Palette.Set(17, 48);", StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));
        machine.RunFrames(BootFrames);

        Assert.Equal(0x30, machine.Cram(17, 1)[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Logical_palette_declarations_project_gray_ramps_into_cram(bool typed)
    {
        // Tones lightest first: a background slot takes four entries from 4 x slot, a sprite slot
        // the three opaque ones after 16 + 4 x slot.
        var declarations = typed
            ? ("BackgroundPalette Back = Palette.Background(1, 0, 1, 2, 3);\nSpritePalette Front = Palette.Sprite(2, 0, 0, 1, 3);\n", "")
            : ("", "    Palette.Background(1, 0, 1, 2, 3);\n    Palette.Sprite(2, 0, 0, 1, 3);\n");
        var source = $$"""
            import RetroSharp.Portable2D;
            {{declarations.Item1}}
            void Main()
            {
            {{declarations.Item2}}    Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;
        var machine = new MasterSystemTestMachine(Compile(source, WritePng("unused.png", 8, 8, (_, _) => null)));
        machine.RunFrames(BootFrames);

        Assert.Equal(new byte[] { 0x3F, 0x2A, 0x15, 0x00 }, machine.Cram(4, 4));
        Assert.Equal(new byte[] { 0x00, 0x3F, 0x2A, 0x00 }, machine.Cram(24, 4));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Art_colors_take_the_sprite_entries_a_declaration_leaves_free()
    {
        // Four colors in quadrants beside a sprite declaration that fixes entries 17-19.
        var yellow = ((byte)0xFF, (byte)0xFF, (byte)0x00);
        var directory = WritePng("hero.png", 8, 8, (x, y) => (x < 4, y < 4) switch
        {
            (true, true) => RedRgb,
            (false, true) => GreenRgb,
            (true, false) => BlueRgb,
            _ => yellow,
        });
        var source = SpriteProgram("hero.png").Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D;\nSpritePalette Front = Palette.Sprite(0, 0, 0, 1, 3);", StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));
        machine.RunFrames(BootFrames);

        var spritePalette = machine.Cram(16, 16);
        Assert.Equal(new byte[] { 0x3F, 0x2A, 0x00 }, spritePalette[1..4]);
        var tile = machine.Vram(SpritePatterns, 32);
        var expected = new[] { (0, 0, Red), (4, 0, Green), (0, 4, Blue), (4, 4, (byte)0x0F) };
        foreach (var (x, y, color) in expected)
        {
            var entry = PixelEntry(tile, x, y);
            Assert.True(entry > 3, $"pixel ({x}, {y}) takes declared entry {entry}");
            Assert.Equal(color, spritePalette[entry]);
        }
    }

    [Fact]
    public void Art_colors_that_do_not_fit_beside_declared_entries_leave_them_their_tones()
    {
        // Thirteen colors, one more than the twelve entries the declaration leaves free.
        var directory = WritePng("busy.png", 13, 8, (x, y) => y == 0 ? ((byte)(x % 4 * 85), (byte)(x / 4 * 85), 0) : null);
        var source = SpriteProgram("busy.png").Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D;\nSpritePalette Front = Palette.Sprite(0, 0, 0, 1, 3);", StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));
        machine.RunFrames(BootFrames);

        Assert.Equal(new byte[] { 0x3F, 0x2A, 0x00 }, machine.Cram(16, 16)[1..4]);
        var tiles = machine.Vram(SpritePatterns, 64);
        Assert.All(Enumerable.Range(0, 13), x => Assert.InRange(PixelEntry(tiles[(x / 8 * 32)..], x % 8, 0), 4, 15));
    }

    [Fact]
    public void Art_colors_take_the_entries_between_four_declared_sprite_slots()
    {
        // Four sprite slots declare 12 of the 15 opaque entries; entries 4, 8 and 12 stay free.
        var directory = WritePng("hero.png", 8, 8, (_, _) => RedRgb);
        var declarations = string.Concat(Enumerable.Range(0, 4).Select(slot => $"\nSpritePalette Front{slot} = Palette.Sprite({slot}, 0, 0, 1, 3);"));
        var source = SpriteProgram("hero.png").Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D;" + declarations, StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));
        machine.RunFrames(BootFrames);

        var spritePalette = machine.Cram(16, 16);
        Assert.Equal(Red, spritePalette[PixelEntry(machine.Vram(SpritePatterns, 32), 0, 0)]);
        Assert.Contains(PixelEntry(machine.Vram(SpritePatterns, 32), 0, 0), new[] { 4, 8, 12 });
    }

    [Fact]
    public void Animation_frame_answers_the_clip_frame_for_constant_and_runtime_ticks()
    {
        // Frames 2, 3 and 4 last 3, 5 and 4 ticks, so the clip repeats every 12.
        var clip = new SpriteAnimationClip("run", firstFrame: 2, frameDurations: [3, 5, 4]);
        int[] ticks = [0, 2, 3, 7, 8, 11, 12, 200, 255];
        var declarations = string.Join("\n", ticks.Select((tick, index) => $"    u8 tick{index} = {tick};\n    u8 frame{index} = (u8)Animation.Frame(Run, tick{index});"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       AnimationClip Run = Animation.Clip(2, 3, 5, 4);

                       void Main()
                       {
                           Video.Init();
                       {{declarations}}
                           u8 constant = (u8)Animation.Frame(Run, 11);
                           u8 done = 1;
                           while (true)
                           {
                               Video.WaitVBlank();
                           }
                       }
                       """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.All(ticks.Select((tick, index) => (tick, index)), entry => Assert.Equal(
            clip.FrameAtTick(entry.tick % clip.DurationTicks),
            machine.Peek(variables[$"frame{entry.index}"])));
        Assert.Equal(clip.FrameAtTick(11), machine.Peek(variables["constant"]));
    }

    [Fact]
    public void Actor_slots_pool_that_could_draw_more_than_64_sprites_fails_with_a_diagnostic()
    {
        // A 16x8 enemy is two hardware sprites, so 33 slots drawing one each could need 66.
        var directory = WritePng("wide.png", 16, 8, (_, _) => RedRgb);
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Wide = Sprite.Asset("wide.png");

                              struct Crawler : IActor
                              {
                                  i16 x;
                                  pure bool IsActive() => true;
                                  pure i16 X() => x;
                                  pure i16 Y() => 40;
                                  void Draw(i16 screenX, i16 screenY) { Sprite.Draw(Wide, screenX, screenY, 0); }
                              }

                              void Main()
                              {
                                  Video.Init();
                                  ActorSlots<Crawler, 33> enemies;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      enemies.Draw(0, 0);
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, directory), DiagnosticCodes.SdkOperationTarget);

        Assert.StartsWith("Target 'sms' supports 64 hardware sprites per frame, but 66 are required", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "struct Crawler : IActor { i16 x; }\npure bool IsActive(this Crawler self) => true;\npure i16 X(this Crawler self) => self.x;\npure i16 Y(this Crawler self) => 40;\nvoid Draw(this Crawler self, i16 sx, i16 sy) { Sprite.Draw(Wide, sx, sy, 0); }",
        "ActorSlots<Crawler, 1> enemies;",
        "enemies.Draw(0, 0);",
        "Crawler")]
    [InlineData(
        "struct Boss<const K> : IActor { i16 x; pure bool IsActive() => true; pure i16 X() => x + K; pure i16 Y() => 40; void Draw(i16 sx, i16 sy) { Sprite.DrawTransformed(Wide, sx, sy, 0, true, false); } }",
        "ActorSlots<Boss<2>, 1> enemies;",
        "enemies.Draw(0, 0);",
        "Boss<2>")]
    [InlineData(
        "interface IWideActor : IActor { void Draw(i16 sx, i16 sy) { Sprite.Draw(Wide, sx, sy, 0); } }\nstruct Crawler : IWideActor { i16 x; pure bool IsActive() => true; pure i16 X() => x; pure i16 Y() => 40; }",
        "ActorSlots<Crawler, 1> enemies;",
        "enemies.Draw(0, 0);",
        "Crawler")]
    [InlineData(
        "struct Crawler : IActor { i16 x; pure bool IsActive() => true; pure i16 X() => x; pure i16 Y() => 40; void Draw(i16 sx, i16 sy) { Sprite.DrawWorld(Wide, sx, sy, 0); } }\ntype Enemy = Crawler;",
        "ActorSlots<Enemy, 1> enemies;",
        "for (u8 i in 0..1) { if (enemies.slots[i].IsActive()) { enemies.slots[i].Draw(enemies.slots[i].X(), enemies.slots[i].Y()); } }",
        "Crawler")]
    public void Actor_slots_single_draw_scanline_diagnostic_names_the_actor_across_language_forms(
        string declarations,
        string poolDeclaration,
        string drawCall,
        string expectedActor)
    {
        // A 72x8 sprite is nine hardware sprites side by side, one more than a line shows on SMS.
        var directory = WritePng("wide.png", 72, 8, (_, _) => RedRgb);
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Wide = Sprite.Asset("wide.png");

            {{declarations}}

            void Main()
            {
                Video.Init();
                {{poolDeclaration}}
                while (true)
                {
                    Video.WaitVBlank();
                    {{drawCall}}
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, directory), DiagnosticCodes.SdkOperationTarget);

        Assert.Contains(
            $"Target 'sms' supports 8 hardware sprites per scanline, but actor '{expectedActor}' sprite 'Wide' uses 9 hardware sprites on its busiest scanline.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Legacy_animation_clip_statement_answers_the_same_frames()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              AnimationClip Run = Animation.Clip(2, 3, 5, 4);
                              void Main()
                              {
                                  Video.Init();
                                  u8 tick = 8;
                                  u8 frame = (u8)Animation.Frame(Run, tick);
                                  u8 done = 1;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.Equal(4, machine.Peek(variables["frame"]));
    }

    // A screen coordinate is a byte: (u8)-6 is 250 on every target, written as a constant or passed
    // through a helper.
    [Theory]
    [InlineData("(u8)-6")]
    [InlineData("(u8)relative")]
    public void Byte_cast_sprite_coordinate_draws_at_its_byte_value(string argument)
    {
        var directory = WritePng("hero.png", 8, 8, (_, _) => RedRgb);
        var source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Hero = Sprite.Asset("hero.png");

                              void DrawAt(u8 x)
                              {
                                  Sprite.DrawTransformed(Hero, x, 40, 0, false, false, 0);
                              }

                              void Main()
                              {
                                  Video.Init();
                                  i16 relative = -6;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      DrawAt(ARGUMENT);
                                  }
                              }
                              """.Replace("ARGUMENT", argument, StringComparison.Ordinal);
        var machine = new MasterSystemTestMachine(Compile(source, directory));

        machine.RunFrames(BootFrames);

        Assert.Equal(39, machine.Vram(0x3F00, 1)[0]);
        Assert.Equal(250, machine.Vram(0x3F80, 1)[0]);
    }

    // The explicit layout form: a 16x16 source frame whose 8x8 logical box has its origin at (0, 8).
    // Pieces sit from that origin, and a mirrored frame mirrors inside the logical box, as Game Boy
    // places them (mirrored X = width - 8 - X).
    [Fact]
    public void Explicit_layout_places_pieces_from_the_logical_origin_and_mirrors_inside_the_logical_box()
    {
        var path = WritePngFile(16, 16, (x, y) => (x, y) switch
        {
            ( < 8, < 8) => RedRgb,
            ( >= 8, >= 8) => GreenRgb,
            _ => null,
        });
        var source = SpriteSheet.Read("hero", "hero", path, 16, 16) with
        {
            Box = new SpriteSheetBox(8, 8, 0, 8),
        };

        var planned = MasterSystemSpritePalette.PlanProgram(
            MasterSystemProfile.MasterSystem,
            [source],
            new Dictionary<string, RetroSharp.Sdk.Portable2D.SpriteResidency> { [source.Symbol] = RetroSharp.Sdk.Portable2D.SpriteResidency.Resident },
            new Dictionary<string, IReadOnlyList<SpriteTransform>> { [source.Symbol] = [SpriteTransform.FlipX, SpriteTransform.FlipY] });
        var asset = Assert.Single(planned.Assets);

        Assert.Equal((8, 8), (asset.LogicalWidth, asset.LogicalHeight));
        Assert.Equal([(0, -8), (8, 0)], asset.Frames[0].Pieces.Select(piece => (piece.XOffset, piece.YOffset)));
        Assert.Equal([(-8, 0), (0, -8)], asset.Mirrored[SpriteTransform.FlipX][0].Pieces.Select(piece => (piece.XOffset, piece.YOffset)).Order());
        Assert.Equal([(0, 8), (8, 0)], asset.Mirrored[SpriteTransform.FlipY][0].Pieces.Select(piece => (piece.XOffset, piece.YOffset)).Order());
    }

    // The same layout drawn: pieces above or left of the origin take negative offsets, which the
    // draw adds as signed bytes, so the head shows above the origin and the mirror stays in the box.
    // At x 4 the mirror's piece left of the origin lies past the left edge: it is hidden, never
    // brought back at x 252.
    [Fact]
    public void Explicit_layout_draws_pieces_above_and_left_of_the_origin()
    {
        var directory = WritePng("hero.png", 16, 16, (x, y) => (x, y) switch
        {
            ( < 8, < 8) => RedRgb,
            ( >= 8, >= 8) => GreenRgb,
            _ => null,
        });
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16, 1, 8, 8, 0, 8);

                              void Main()
                              {
                                  Video.Init();
                                  bool flip = true;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Sprite.DrawTransformed(Hero, 40, 80, 0, false, false, 0);
                                      Sprite.DrawTransformed(Hero, 120, 80, 0, flip, false, 0);
                                      Sprite.DrawTransformed(Hero, 4, 40, 0, flip, false, 0);
                                  }
                              }
                              """;
        var machine = new MasterSystemTestMachine(Compile(source, directory));

        machine.RunFrames(BootFrames);

        var y = machine.Vram(0x3F00, 64);
        var xn = machine.Vram(0x3F80, 128);
        var shown = Enumerable.Range(0, 64)
            .TakeWhile(slot => y[slot] != 0xD0)
            .Where(slot => y[slot] != 0xE0)
            .Select(slot => (X: (int)xn[slot * 2], Y: y[slot] + 1))
            .Order()
            .ToArray();
        Assert.Equal(new[] { (4, 32), (40, 72), (48, 80), (112, 80), (120, 72) }, shown.Select(piece => (piece.X, piece.Y)).ToArray());
    }

    private static string SpriteProgram(string path) => $$"""
                                                         import RetroSharp.Portable2D;

                                                         SpriteAsset Hero = Sprite.Asset("{{path}}");
                                                         void Main()
                                                         {
                                                             Video.Init();
                                                             Video.Present();
                                                             while (true)
                                                             {
                                                                 Video.WaitVBlank();
                                                                 Sprite.Draw(Hero, 0, 0, 0);
                                                             }
                                                         }
                                                         """;

    [Fact]
    public void Mirrored_frames_show_the_frame_flipped_inside_its_own_bounds()
    {
        // A 12x16 frame, so its right pieces are partial: red and green in the top-left cell, blue
        // in the partial right column, and a symmetric red cell at the bottom left.
        var source = SpriteSheet.Read("hero", "hero", WritePngFile(12, 16, (x, y) => (x, y) switch
        {
            (< 8, < 8) => x < 3 ? RedRgb : GreenRgb,
            (>= 8, < 8) when y > 2 => BlueRgb,
            (< 8, >= 8) => RedRgb,
            _ => null,
        }), 12, 16);
        SpriteTransform[] flips = [SpriteTransform.FlipX, SpriteTransform.FlipY, SpriteTransform.FlipX | SpriteTransform.FlipY];

        var planned = MasterSystemSpritePalette.PlanProgram(
            MasterSystemProfile.MasterSystem,
            [source],
            new Dictionary<string, RetroSharp.Sdk.Portable2D.SpriteResidency> { [source.Symbol] = RetroSharp.Sdk.Portable2D.SpriteResidency.Resident },
            new Dictionary<string, IReadOnlyList<SpriteTransform>> { [source.Symbol] = flips });
        var asset = Assert.Single(planned.Assets);
        var tilePlan = planned.TilePlan;

        var authored = Render(asset, tilePlan.ResidentTileData, SpriteTransform.None);
        foreach (var flip in flips)
        {
            var mirrored = Render(asset, tilePlan.ResidentTileData, flip);
            for (var y = 0; y < 16; y++)
            {
                for (var x = 0; x < 12; x++)
                {
                    var sourceX = flip.HasFlag(SpriteTransform.FlipX) ? 11 - x : x;
                    var sourceY = flip.HasFlag(SpriteTransform.FlipY) ? 15 - y : y;
                    Assert.True(authored[sourceY, sourceX] == mirrored[y, x], $"{flip} pixel ({x}, {y})");
                }
            }

            Assert.All(asset.FramesFor(flip)[0].Pieces, piece => Assert.True(piece.XOffset >= 0 && piece.YOffset >= 0));
        }

        // Mirrored in X, the 12-pixel frame's cells shift by 4 pixels into four pieces; mirrors that
        // match a tile already there share it: 3 authored tiles, then 4, 1 and 1 new ones.
        Assert.Equal(3, asset.Frames[0].Pieces.Count);
        Assert.Equal(4, asset.FramesFor(SpriteTransform.FlipX)[0].Pieces.Count);
        Assert.Equal(4, asset.MaxPieceCount);
        Assert.Equal(9, tilePlan.PeakTileCount);
    }

    [Fact]
    public void Mirrored_copies_past_the_sprite_pattern_table_stream_their_tiles()
    {
        // 100 distinct 16x16 frames of one 8x8 piece whose horizontal mirrors are all new: each sets
        // its top-left pixel, which no mirror does, and one other pixel off the top-right corner.
        var directory = WritePng("sheet.png", 1600, 16, (x, y) =>
        {
            var frame = x / 16;
            var marked = 1 + (frame % 50);
            var cell = (y * 8) + (x % 16);
            return x % 16 < 8 && y < 8 && (cell == 0 || cell == marked + (marked >= 7 ? 1 : 0))
                ? (frame < 50 ? RedRgb : GreenRgb)
                : null;
        });
        string Program(string flip) => $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Sheet = Sprite.Asset("sheet.png", 16, 16);
            void Main()
            {
                Video.Init();
                bool flip = false;
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Sheet, 40, 40, 0, {{flip}});
                }
            }
            """;

        // 100 tiles fit the 192 of the pattern table; with their 100 mirrored copies the asset pages in VBlank
        // (#4587) instead of failing.
        Compile(Program("false"), directory);
        Compile(Program("flip"), directory);
    }

    [Fact]
    public void Cross_asset_tile_deduplication_shares_identical_tiles_and_renders_both_sprites()
    {
        // Two 16x8 sprite assets sharing an identical left 8x8 tile (red pattern) and differing in their right tile.
        var directory = WritePng("hero.png", 16, 8, (x, y) => x switch
        {
            < 8 when y < 4 => RedRgb,
            >= 8 when y < 4 => GreenRgb,
            _ => null,
        });
        File.Copy(
            WritePngFile(16, 8, (x, y) => x switch
            {
                < 8 when y < 4 => RedRgb,
                >= 8 when y < 4 => BlueRgb,
                _ => null,
            }),
            Path.Combine(directory, "twin.png"));

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 8);
            SpriteAsset Twin = Sprite.Asset("twin.png", 16, 8);

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 32, 40, 0);
                    Sprite.Draw(Twin, 80, 40, 0);
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);

        // Four authored 8x8 cells collapse to 3 unique tiles (shared red tile + green + blue).
        var xn = machine.Vram(0x3F80, 8);
        var heroLeftTile = xn[1];
        var heroRightTile = xn[3];
        var twinLeftTile = xn[5];
        var twinRightTile = xn[7];
        Assert.Equal(heroLeftTile, twinLeftTile);
        Assert.NotEqual(heroRightTile, twinRightTile);

        var spritePalette = machine.Cram(16, 16);
        Assert.Equal(Red, spritePalette[PixelEntry(machine.Vram(SpritePatterns + (heroLeftTile * 32), 32), 0, 0)]);
        Assert.Equal(Green, spritePalette[PixelEntry(machine.Vram(SpritePatterns + (heroRightTile * 32), 32), 0, 0)]);
        Assert.Equal(Blue, spritePalette[PixelEntry(machine.Vram(SpritePatterns + (twinRightTile * 32), 32), 0, 0)]);
        // Fourth tile slot in VRAM stays empty because only 3 unique tiles were uploaded.
        Assert.All(machine.Vram(SpritePatterns + (3 * 32), 32), b => Assert.Equal(0, b));
        Assert.Equal(0, machine.ResetCount);
    }

    // The palette entry of every pixel of a frame, drawn from its pieces as the VDP draws them.
    private static int[,] Render(MasterSystemSpriteAsset asset, byte[] tileData, SpriteTransform flip)
    {
        var pixels = new int[asset.LogicalHeight + 8, asset.LogicalWidth + 8];
        foreach (var piece in asset.FramesFor(flip)[0].Pieces)
        {
            var tile = tileData.AsSpan(piece.TileOffset * MasterSystemVram.TileBytes, MasterSystemVram.TileBytes).ToArray();
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    pixels[piece.YOffset + y, piece.XOffset + x] |= PixelEntry(tile, x, y);
                }
            }
        }

        return pixels;
    }

    // The palette entry of a 4bpp pixel: one bit from each of the row's four plane bytes.
    private static int PixelEntry(byte[] tile, int x, int y) =>
        Enumerable.Range(0, 4).Sum(plane => ((tile[(y * 4) + plane] >> (7 - x)) & 1) << plane);

    private static byte[] Compile(string source, string baseDirectory) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    private static string WritePngFile(int width, int height, Func<int, int, (byte R, byte G, byte B)?> pixel) =>
        Path.Combine(WritePng("sheet.png", width, height, pixel), "sheet.png");

    internal static string WritePng(string fileName, int width, int height, Func<int, int, (byte R, byte G, byte B)?> pixel)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.MasterSystem.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestPng.Write(Path.Combine(directory, fileName), width, height, pixel);
        return directory;
    }
}
