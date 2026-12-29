namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.GameBoy;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoySdkOperationBoundaryTests;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

/// <summary>
/// Sprite draws on the Game Boy: the cases every target shares come from <see cref="SdkSpriteLoweringTests"/>;
/// these are the Game Boy's own sprite limits, tables and palettes.
/// </summary>
public sealed class GameBoySdkSpriteLoweringTests : SdkSpriteLoweringTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Sprite_draw_skipped_in_a_frame_does_not_republish_its_previous_slots()
    {
        var baseDirectory = WriteVariableCompositionSpritePng();
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Shot = Sprite.Asset("shot.png", 32, 16, 1, 16, 16, 8, 0);
                              void Main() {
                                  Video.Init();
                                  u8 tick = 0;
                                  u8 x = 40;
                                  while (true) {
                                      Sprite.Draw(Shot, 24, 32, 0);
                                      if ((tick & 1) == 0) {
                                          Sprite.Draw(Shot, x, 64, 0);
                                      }
                                      Video.WaitVBlank();
                                      tick = tick + 1;
                                      x = x + 1;
                                  }
                              }
                              """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(12);

        static bool Visible(byte[] snapshot, int slot) => snapshot[slot * 4] is > 0 and < 160;
        var snapshots = cpu.OamDmaTransfers.Take(16).Select(transfer => transfer.SourceSnapshot).ToArray();
        Assert.True(snapshots.Length >= 8, $"Expected at least 8 OAM publications, got {snapshots.Length}.");
        Assert.All(snapshots, snapshot => Assert.True(Visible(snapshot, 0), "The unconditional draw must stay visible."));

        var blinking = snapshots.Select(snapshot => Visible(snapshot, 1) ? snapshot[1 * 4 + 1] : (byte?)null).ToArray();
        Assert.Contains(blinking, x => x is null);
        var shown = blinking.OfType<byte>().ToArray();
        Assert.True(shown.Length >= 3, "The conditional draw must still be published on frames that run it.");
        Assert.Equal(shown.Distinct().ToArray(), shown);
        Assert.All(
            blinking.Zip(blinking.Skip(1)),
            pair => Assert.False(pair.First is not null && pair.Second is not null, "A skipped draw republished its previous pose."));
    }

    [Fact]
    public void Actor_slots_skip_a_slot_so_far_off_the_screen_that_its_sprite_would_wrap_onto_it()
    {
        // A 16x16 box drawn from its top-left, two 8x16 pieces. Game Boy places a sprite by the low
        // byte of its position, so the box of slot 1, 300 px right, and of slot 2, 300 px down, would
        // show at x 44 and y 44 if they were drawn. Slot 3 crosses the left edge: its right piece shows
        // and its left one, wholly off the screen, is hidden.
        var baseDirectory = WriteFrameLocalSpritePng("box.png", 16, 16, NumberedCells(16, 16, 0));
        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset BoxArt = Sprite.Asset("box.png", 16, 16);
            struct Box : IActor
            {
                bool on; i16 x; i16 y;
                pure bool IsActive() => on;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 sx, i16 sy) { Sprite.Draw(BoxArt, sx, sy, 0); }
            }
            struct Demo : IGame
            {
                ActorSlots<Box, 4> pool;
                void Start()
                {
                    pool.slots[0].on = true; pool.slots[0].x = 24; pool.slots[0].y = 40;
                    pool.slots[1].on = true; pool.slots[1].x = 300; pool.slots[1].y = 40;
                    pool.slots[2].on = true; pool.slots[2].x = 24; pool.slots[2].y = 300;
                    pool.slots[3].on = true; pool.slots[3].x = -12; pool.slots[3].y = 60;
                }
                void Update() { }
                void Draw() { pool.Draw(0, 0); }
            }
            void Main()
            {
                Demo game;
                Game.Run(ref game);
            }
            """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(8);

        var snapshot = cpu.OamDmaTransfers.Last().SourceSnapshot;
        var visible = VisibleSpriteSlots(snapshot);
        // Each slot has a band of two sprites. The passes start one slot later on each frame (#1373),
        // so slot 3's band is three after slot 0's, wrapping.
        const int band = 2;
        var slot0 = visible.First(sprite => snapshot[sprite * 4] == 40 + 16) / band;
        var slot3 = visible.First(sprite => snapshot[sprite * 4] == 60 + 16) / band;
        Assert.Equal(new[] { slot0 * band, slot0 * band + 1, slot3 * band + 1 }.Order(), visible);
        Assert.Equal((slot0 + 3) % 4, slot3);
        Assert.Equal(-12 + 8 + 8, snapshot[(slot3 * band + 1) * 4 + 1]);
    }

    [Fact]
    public void A_world_draw_in_a_counted_loop_clips_each_band_as_its_draws_outside_a_loop_do()
    {
        // A piece past a screen edge is hidden (#1685). A plain sheet of six
        // 16x32 frames (four pieces each) is drawn in runtime frames 1, 2 and 5: past the left edge,
        // past the right edge (X 168 and beyond) mirrored, and with its lower row below the bottom.
        var frames = Enumerable.Range(0, 6).Select(frame => NumberedCells(16, 32, frame)).ToArray();
        var baseDirectory = WriteFrameLocalSpritePng("sheet.png", 16, 32, frames);
        static string Program(string draws) => $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Sheet = Sprite.Asset("sheet.png", 16, 32);
            struct Thing { i16 x; i16 y; u8 frame; bool flipX; }
            void Main() {
                Video.Init();
                Thing things[3];
                things[0].x = -12; things[0].y = 40; things[0].frame = 1; things[0].flipX = false;
                things[1].x = 152; things[1].y = 72; things[1].frame = 2; things[1].flipX = true;
                things[2].x = 64; things[2].y = 136; things[2].frame = 5; things[2].flipX = false;
                while (true) {
                    {{draws}}
                    Video.WaitVBlank();
                }
            }
            """;
        const string draw = "Sprite.DrawWorld(Sheet, things[I].x, things[I].y, things[I].frame, things[I].flipX);";

        static byte[] Published(string source, string baseDirectory)
        {
            var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
            cpu.RunFrames(8);
            return cpu.OamDmaTransfers.Last().SourceSnapshot;
        }

        // The same three draws one after the other, outside any loop, write fixed addresses.
        var expected = Published(
            Program(string.Join("\n", Enumerable.Range(0, 3).Select(index => draw.Replace("[I]", $"[{index}]")))),
            baseDirectory);
        var banded = Published(Program("for (u8 i in 0..3) { " + draw.Replace("[I]", "[i]") + " }"), baseDirectory);

        // The pieces shown, at their screen positions (OAM X less 8, OAM Y less 16): one column of
        // the first thing, one of the mirrored second, and the upper row of the third.
        var shown = Enumerable.Range(0, 40)
            .Where(slot => expected[slot * 4] is >= 1 and <= 159 && expected[slot * 4 + 1] is >= 1 and <= 167)
            .Select(slot => (X: expected[slot * 4 + 1] - 8, Y: expected[slot * 4] - 16))
            .Order()
            .ToArray();
        Assert.True(
            shown.SequenceEqual(new[] { (-4, 40), (-4, 56), (64, 136), (72, 136), (152, 72), (152, 88) }),
            "The three draws no longer clip a column past the left and right edges and a row below the bottom: the test no longer clips both axes in a band.");
        Assert.Equal(expected, banded);
    }

    [Fact]
    public void A_banded_loop_shares_sprites_with_an_arm_outside_it()
    {
        var baseDirectory = WriteVariableCompositionSpritePng();
        // The arms of the outer if never run in the same frame, so the loop's bands may reuse the
        // sprites of the then arm's thirteen draws; reserving both would pass the 40-sprite limit.
        var unrolled = string.Concat(Enumerable.Range(0, 13).Select(row => $"Sprite.Draw(Shot, 8, {8 + row * 8}, 1);\n"));
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Shot = Sprite.Asset("shot.png", 32, 16, 1, 16, 16, 8, 0);
                       void Main() {
                           Video.Init();
                           u8 mode = 0;
                           while (true) {
                               Input.Poll();
                               if (Input.IsDown(Button.A)) { mode = 1; }
                               if (mode == 0) {
                                   {{unrolled}}
                               } else {
                                   for (u8 i in 0..13) {
                                       u8 y = 8 + i * 8;
                                       Sprite.Draw(Shot, 100, y, 1);
                                   }
                               }
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory);

        Assert.NotEmpty(rom);
    }

    private static int[] VisibleSpriteSlots(byte[] snapshot) =>
        Enumerable.Range(0, 40).Where(slot => snapshot[slot * 4] is > 0 and < 160).ToArray();

    [Fact]
    public void Skipped_draws_hide_every_slot_of_if_else_arms_that_split_a_shared_reservation()
    {
        var baseDirectory = WriteVariableCompositionSpritePng();
        // Both arms start at sprite 0: the then-arm reserves three as one runtime-frame draw, and the
        // else-arm's first one-piece draw, which starts there too, takes that stride and hides its spare
        // (#4516), so its second takes the entry after them. Tick 0 runs the then-arm, tick 1 the
        // else-arm, which shows entries 0 and 3 and hides 1 and 2, and later ticks draw nothing.
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Shot = Sprite.Asset("shot.png", 32, 16, 1, 16, 16, 8, 0);
                              void Main() {
                                  Video.Init();
                                  u8 tick = 0;
                                  u8 frame = 1;
                                  while (true) {
                                      if (tick < 2) {
                                          if (tick == 0) {
                                              Sprite.Draw(Shot, 40, 40, frame);
                                          } else {
                                              Sprite.Draw(Shot, 80, 80, 0);
                                              Sprite.Draw(Shot, 100, 100, 0);
                                          }
                                      }
                                      Video.WaitVBlank();
                                      if (tick < 255) {
                                          tick = tick + 1;
                                      }
                                  }
                              }
                              """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(12);

        static int[] VisibleSlots(byte[] snapshot) => VisibleSpriteSlots(snapshot);
        var snapshots = cpu.OamDmaTransfers.Take(8).Select(transfer => transfer.SourceSnapshot).ToArray();
        var whole = Array.FindIndex(snapshots, snapshot => VisibleSlots(snapshot).SequenceEqual([0, 1, 2]));
        Assert.True(whole >= 0, "The tick that ran the then-arm did not publish its three pieces.");
        var drawn = whole + 1;
        Assert.True(drawn < snapshots.Length, "No publication followed the then-arm's tick.");
        Assert.Equal(new[] { 0, 3 }, VisibleSlots(snapshots[drawn]));
        Assert.True(snapshots.Length - drawn >= 3, $"Expected publications after the drawing ticks, got {snapshots.Length - drawn - 1}.");
        Assert.All(
            snapshots.Skip(drawn + 1),
            snapshot => Assert.Empty(VisibleSlots(snapshot)));
    }

    [Fact]
    public void Explicit_png_layout_resolves_palette_indexes_per_frame_without_changing_legacy_sheet_palette_indexing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var rgba = new byte[16 * 16 * 4];
        SetGray(rgba, x: 0, value: 100);
        SetGray(rgba, x: 1, value: 150);
        SetGray(rgba, x: 8, value: 200);
        SetGray(rgba, x: 9, value: 250);
        var path = Path.Combine(directory, "two-frames.png");
        File.WriteAllBytes(path, TestPng.EncodeRgba(16, 16, rgba));

        var explicitFrames = GameBoyPngSpriteSheet.ReadFrameLocal(path, 8, 16).Frames;
        var legacyFrames = GameBoyPngSpriteSheet.ReadSheet(path, 8, 16).Frames;

        Assert.StartsWith("31", explicitFrames[0][0], StringComparison.Ordinal);
        Assert.StartsWith("31", explicitFrames[1][0], StringComparison.Ordinal);
        Assert.StartsWith("32", legacyFrames[0][0], StringComparison.Ordinal);
        Assert.StartsWith("21", legacyFrames[1][0], StringComparison.Ordinal);

        static void SetGray(byte[] pixels, int x, byte value)
        {
            var offset = x * 4;
            pixels[offset] = value;
            pixels[offset + 1] = value;
            pixels[offset + 2] = value;
            pixels[offset + 3] = 0xFF;
        }
    }

    [Fact]
    public void Explicit_png_layout_uses_nonzero_alpha_without_changing_the_legacy_alpha_threshold()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var rgba = new byte[8 * 16 * 4];
        rgba[0] = 0x20;
        rgba[1] = 0x40;
        rgba[2] = 0x60;
        rgba[3] = 1;
        var path = Path.Combine(directory, "alpha.png");
        File.WriteAllBytes(path, TestPng.EncodeRgba(8, 16, rgba));

        var explicitFrame = Assert.Single(GameBoyPngSpriteSheet.ReadFrameLocal(path, 8, 16).Frames);
        var legacyFrame = Assert.Single(GameBoyPngSpriteSheet.ReadSheet(path, 8, 16).Frames);

        Assert.NotEqual('0', explicitFrame[0][0]);
        Assert.Equal('0', legacyFrame[0][0]);
    }

    [Fact]
    public void Explicit_png_layout_stores_only_frame_local_tiles_and_descriptors()
    {
        var directory = WriteVariableCompositionSpritePng();
        var asset = GameBoySpriteAssetCompiler.CompileFromFile(
            "Shot",
            Path.Combine(directory, "shot.png"),
            firstTile: 6,
            frameWidth: 32,
            frameHeight: 16,
            maxPaletteSlots: 1,
            logicalWidth: 16,
            logicalHeight: 16,
            logicalOriginX: 8,
            logicalOriginY: 0);

        Assert.Equal([1, 3], asset.Frames.Select(frame => frame.Pieces.Count));
        Assert.Equal([0], asset.Frames[0].Pieces.Select(piece => piece.TileOffset));
        Assert.Equal([2, 4, 6], asset.Frames[1].Pieces.Select(piece => piece.TileOffset));
        Assert.Equal(8, asset.TileCount);
        Assert.Equal(0, asset.TilesPerFrame);
    }

    // A sheet asset's pieces in OAM, as the draw places them: Y + 16, X + 8, the tile and the
    // attributes. A flip mirrors each piece's offset in the logical box, not the padded one, and
    // sets its OAM flip bit; palette slot 1 sets the OBP1 bit, for its own draw only; a frame picks
    // its own tiles. A piece off the screen, or every piece of a frame past the last, keeps a Y of 0.
    [Theory]
    [InlineData(16, 32, 1, "Sprite.Draw(Player, 72, 64, 0)", new[] { 80, 80, 6, 0, 80, 88, 8, 0, 96, 80, 10, 0, 96, 88, 12, 0 })]
    [InlineData(16, 32, 1, "Sprite.Draw(Player, 72, 64, 0, flipX)", new[] { 80, 88, 6, 0x20, 80, 80, 8, 0x20, 96, 88, 10, 0x20, 96, 80, 12, 0x20 })]
    [InlineData(16, 32, 1, "Sprite.DrawTransformed(Player, 72, 64, 0, false, true)", new[] { 96, 80, 6, 0x40, 96, 88, 8, 0x40, 80, 80, 10, 0x40, 80, 88, 12, 0x40 })]
    [InlineData(16, 32, 1, "Sprite.Draw(Player, 72, 64, 0, false, 1)", new[] { 80, 80, 6, 0x10, 80, 88, 8, 0x10, 96, 80, 10, 0x10, 96, 88, 12, 0x10 })]
    [InlineData(16, 32, 1, "Sprite.Draw(Player, 72, 64, 0, true, 1)", new[] { 80, 88, 6, 0x30, 80, 80, 8, 0x30, 96, 88, 10, 0x30, 96, 80, 12, 0x30 })]
    [InlineData(18, 16, 1, "Sprite.Draw(Player, 72, 64, 0, flipX)", new[] { 80, 90, 6, 0x20, 80, 82, 8, 0x20, 80, 74, 10, 0x20 })]
    [InlineData(8, 16, 2, "Sprite.Draw(Player, 72, 80, frame)", new[] { 96, 80, 8, 0 })]
    [InlineData(8, 16, 1, "Sprite.Draw(Player, 72, 64, 0, false, 1); Sprite.Draw(Player, 72, 96, 0)", new[] { 80, 80, 6, 0x10, 112, 80, 6, 0 })]
    [InlineData(16, 16, 1, "Sprite.Draw(Player, 156, 64, 0)", new[] { 80, 164, 6, 0, 0, 0, 0, 0 })]
    [InlineData(16, 16, 1, "Sprite.Draw(Player, -12, 64, 0)", new[] { 0, 0, 0, 0, 80, 4, 8, 0 })]
    [InlineData(16, 16, 1, "Sprite.Draw(Player, 72, 64, frame)", new[] { 0, 0, 0, 0, 0, 0, 0, 0 })]
    public void Sprite_draw_places_each_piece_of_a_sheet_asset_in_oam(int width, int height, int frames, string draw, int[] expected)
    {
        var baseDirectory = WriteSpritePngAsset("player.sprite.png", Enumerable.Range(0, frames).Select(frame => NumberedCells(width, height, frame)).ToArray());
        var source = $$"""
            SpriteAsset Player = Sprite.Asset("player.sprite.png", {{width}}, {{height}});
            void Main() {
                Video.Init();
                bool flipX = true;
                i16 frame = 1;
                while (true) {
                    {{draw}};
                    Video.WaitVBlank();
                }
            }
            """;

        Assert.Equal(expected, PublishedOamEntries(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory), expected.Length / 4));
    }

    [Fact]
    public void Sprite_draw_rejects_raw_oam_attribute_constants_in_portable_flip_argument()
    {
        var baseDirectory = WriteSpritePngAsset("player.sprite.png", SpriteFrames(Rows(16, 32)));
        const string source = """
                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Sprite.Draw(Player, 72, 64, 0, 32);
                              }
                              """;

        var exception = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        Assert.Equal(DiagnosticCodes.BoolConversion, exception.Diagnostics[0].Code);

        // flipX is a bool, and a bool is always 0 or 1, so the language rejects a raw OAM attribute first.
        Assert.StartsWith("Cannot store an integer in bool parameter 'flipX'", exception.Message);
    }

    [Fact]
    public void Collects_sprite_draw_with_runtime_operands()
    {
        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  i16 y = 80;
                                  i16 frame = 1;
                                  bool flipX = true;
                                  Sprite.Draw(PlayerRun, 72, y, frame, flipX, 1);
                              }
                              """;

        var operation = Assert.Single(GameBoyRomCompiler.CollectSdkOperations(source, WriteSpriteAsset()));
        var draw = Assert.IsType<SpriteDraw>(operation);

        Assert.Equal("PlayerRun", draw.SpriteId);
        Assert.Equal(new SdkWordExpression.Constant(72), draw.X);
        Assert.Equal(WordLocal("y"), draw.Y);
        Assert.Equal(Local("frame"), draw.Frame);
        Assert.Equal(Local("flipX"), draw.FlipX);
        Assert.Equal(1, draw.PaletteSlot);
        Assert.Equal(SpriteTransform.None, draw.StaticTransform);
    }

    [Fact]
    public void Collects_sprite_draw_from_compile_time_operand_intrinsic()
    {
        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  i16 y = 80;
                                  i16 frame = 1;
                                  bool flipX = true;
                                  Sprite.Draw(PlayerRun, 72, y, frame, flipX, 1);
                              }
                              """;

        var operation = Assert.Single(GameBoyRomCompiler.CollectSdkOperations(source, WriteSpriteAsset()));
        var draw = Assert.IsType<SpriteDraw>(operation);

        Assert.Equal("PlayerRun", draw.SpriteId);
        Assert.Equal(new SdkWordExpression.Constant(72), draw.X);
        Assert.Equal(WordLocal("y"), draw.Y);
        Assert.Equal(Local("frame"), draw.Frame);
        Assert.Equal(Local("flipX"), draw.FlipX);
        Assert.Equal(1, draw.PaletteSlot);
    }

    // Measure the extra work of indexing separately for the four stores and the draw.
    [Fact]
    public void Sprite_draw_at_a_runtime_struct_index_keeps_its_values_and_stays_within_budget()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123")));

        var runtime = GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(PoseDrawSource("i"), baseDirectory));
        var constant = GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(PoseDrawSource("1"), baseDirectory));

        foreach (var run in new[] { runtime, constant })
        {
            run.AssertValues("poses[1].x=32 poses[1].y=48 poses[1].flipX=1");
            Assert.Equal(64, run.Machine.Oam(0xFE00));
            Assert.Equal(40, run.Machine.Oam(0xFE01));
            Assert.Equal(0x20, run.Machine.Oam(0xFE03));
        }

        var stores = runtime.SpanCycles(1) - constant.SpanCycles(1);
        var draw = runtime.SpanCycles(3) - constant.SpanCycles(3);
        Assert.True(stores <= 90, $"the four stores through a runtime index cost {stores} T-cycles more than through a constant one");
        Assert.True(draw <= 130, $"the draw through a runtime index costs {draw} T-cycles more than through a constant one");
    }

    // Four stores, then a draw every frame, through poses[index]; done after the third frame.
    private static string PoseDrawSource(string index) => $$"""
        struct Pose {
            u8 x;
            u8 y;
            u8 frame;
            bool flipX;
        }

        SpriteAsset Player = Sprite.Asset("player.sprite.png");
        void Main() {
            Video.Init();
            u8 mark = 0;
            u8 done = 0;
            u8 frames = 0;
            Pose poses[2];
            u8 i = 1;
            mark = 1;
            poses[{{index}}].x = 32;
            poses[{{index}}].y = 48;
            poses[{{index}}].frame = 0;
            poses[{{index}}].flipX = true;
            mark = 2;
            while (true) {
                mark = 3;
                Sprite.Draw(Player, poses[{{index}}].x, poses[{{index}}].y, poses[{{index}}].frame, poses[{{index}}].flipX);
                mark = 4;
                Video.WaitVBlank();
                frames += 1;
                if (frames == 3) {
                    done = 1;
                }
            }
        }
        """;

    [Fact]
    public void Sprite_draw_does_not_reuse_runtime_struct_offsets_for_different_indices()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123")));
        const string source = """
                              struct Pose {
                                  u8 x;
                                  u8 y;
                                  u8 frame;
                                  bool flipX;
                              }

                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  u8 done = 0;
                                  u8 frames = 0;
                                  Pose poses[2];
                                  poses[0].x = 24;
                                  poses[0].y = 99;
                                  poses[1].x = 77;
                                  poses[1].y = 56;
                                  u8 i = 0;
                                  u8 j = 1;
                                  while (true) {
                                      Sprite.Draw(Player, poses[i].x, poses[j].y, 0, false);
                                      Video.WaitVBlank();
                                      frames += 1;
                                      if (frames == 3) {
                                          done = 1;
                                      }
                                  }
                              }
                              """;

        var run = GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory));

        // x from poses[0] and y from poses[1]: one element's offset used for the other would draw at
        // x 77 or y 99.
        Assert.Equal(56 + 16, run.Machine.Oam(0xFE00));
        Assert.Equal(24 + 8, run.Machine.Oam(0xFE01));
    }

    [Fact]
    public void Sprite_draw_runtime_struct_offset_reuse_ends_with_each_operation()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(8, 16, "01230123")));
        const string source = """
                              struct Pose {
                                  u8 x;
                                  u8 y;
                                  u8 frame;
                                  bool flipX;
                              }

                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  u8 done = 0;
                                  u8 frames = 0;
                                  Pose poses[2];
                                  poses[0].x = 24;
                                  poses[0].y = 40;
                                  poses[1].x = 88;
                                  poses[1].y = 72;
                                  u8 i = 0;
                                  while (true) {
                                      i = 0;
                                      Sprite.Draw(Player, poses[i].x, poses[i].y, 0, false);
                                      i = 1;
                                      Sprite.Draw(Player, poses[i].x, poses[i].y, 0, false);
                                      Video.WaitVBlank();
                                      frames += 1;
                                      if (frames == 3) {
                                          done = 1;
                                      }
                                  }
                              }
                              """;

        var run = GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory));

        // The second draw computes its own offset: the first one's would draw it over the first sprite.
        Assert.Equal(40 + 16, run.Machine.Oam(0xFE00));
        Assert.Equal(24 + 8, run.Machine.Oam(0xFE01));
        Assert.Equal(72 + 16, run.Machine.Oam(0xFE04));
        Assert.Equal(88 + 8, run.Machine.Oam(0xFE05));
    }

    [Fact]
    public void Sprite_draw_initializes_runtime_struct_offset_before_internal_flip_branches()
    {
        var baseDirectory = WriteSpritePngAsset(
            "player.sprite.png",
            SpriteFrames(Rows(16, 32)));
        const string source = """
                              struct Pose {
                                  u8 x;
                                  u8 frame;
                              }

                              SpriteAsset Player = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Video.Init();
                                  Pose poses[2];
                                  poses[1].x = 32;
                                  poses[1].frame = 0;
                                  u8 i = 1;
                                  bool flipX = false;
                                  Sprite.Draw(Player, poses[i].x, 48, poses[i].frame, flipX);
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory);
        var rom = build.Rom;
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(2);

        Assert.Equal(40, cpu.Oam(0xFE01));
    }

    internal static string WriteFrameLocalSpritePng(
        string fileName,
        int frameWidth,
        int frameHeight,
        params string[][] frames)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var width = frameWidth * frames.Length;
        var rgba = new byte[width * frameHeight * 4];
        for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
        {
            for (var y = 0; y < frameHeight; y++)
            {
                for (var x = 0; x < frameWidth; x++)
                {
                    if (frames[frameIndex][y][x] == '0')
                    {
                        continue;
                    }

                    var offset = (y * width + frameIndex * frameWidth + x) * 4;
                    rgba[offset] = 0x20;
                    rgba[offset + 1] = 0x40;
                    rgba[offset + 2] = 0x60;
                    rgba[offset + 3] = 0xFF;
                }
            }
        }

        File.WriteAllBytes(Path.Combine(directory, fileName), TestPng.EncodeRgba(width, frameHeight, rgba));
        return directory;
    }

    // A paged sheet stores every frame's tiles whole, so a pose that lies a pixel lower shares none: the sheet is cut from
    // its first row, and takes the bytes of one whose poses are all different.
    [Fact]
    public void A_paged_sheet_with_a_pose_a_pixel_lower_takes_the_bytes_of_one_without()
    {
        string[][] poses = [.. Enumerable.Range(0, 200).Select(NumberedDrawing)];
        TargetBuild Build(string[] last)
        {
            var build = Target.Build(
                """
                import RetroSharp.Portable2D;
                SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
                void Main() {
                    Video.Init();
                    u8 f = 0;
                    bool flipX = false;
                    bool flipY = false;
                    while (true) {
                        Video.WaitVBlank();
                        Sprite.DrawTransformed(Hero, 40, 48, f, flipX, flipY);
                    }
                }
                """,
                WritePng("hero.png", 16, 16, [.. poses[..199], last]));
            Assert.Equal("paged", Assert.Single(build.ReportSections.Sprites().Assets).Residency);
            return build;
        }

        Assert.Equal(Build(poses[199]).CodeBytes, Build(Lowered(poses[0])).CodeBytes);
    }

    // Two sheets of two hundred frames hold two poses, whose tiles are resident, beside one that is paged, so the program
    // spans banks: the frames of a pose share its list of pieces, where one for each frame and orientation would not fit
    // the fixed bank.
    [Fact]
    public void Frames_that_hold_a_pose_share_its_list_of_pieces()
    {
        var directory = WritePng("hero.png", 16, 16, [.. Enumerable.Range(0, 200).Select(frame => NumberedDrawing(frame % 2))]);
        File.Move(Path.Combine(WritePng("foe.png", 16, 16, [.. Enumerable.Range(2, 200).Select(NumberedDrawing)]), "foe.png"), Path.Combine(directory, "foe.png"));

        var build = Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
            SpriteAsset Twin = Sprite.Asset("hero.png", 16, 16);
            SpriteAsset Foe = Sprite.Asset("foe.png", 16, 16);
            void Main() {
                Video.Init();
                u8 f = 0;
                bool flipX = false;
                bool flipY = false;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.DrawTransformed(Hero, 40, 48, f, flipX, flipY);
                    Sprite.DrawTransformed(Twin, 80, 48, f, flipX, flipY);
                    Sprite.Draw(Foe, 120, 48, f);
                }
            }
            """,
            directory);

        Assert.Equal(["resident", "resident", "paged"], build.ReportSections.Sprites().Assets.Select(asset => asset.Residency));
    }

    private static string WriteVariableCompositionSpritePng()
    {
        var normal = new string('0', 8) + new string('1', 8) + new string('0', 16);
        var wide = new string('1', 24) + new string('0', 8);
        return WriteFrameLocalSpritePng(
            "shot.png",
            32,
            16,
            Enumerable.Repeat(normal, 16).ToArray(),
            Enumerable.Repeat(wide, 16).ToArray());
    }
}
