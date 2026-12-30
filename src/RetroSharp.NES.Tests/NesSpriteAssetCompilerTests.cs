namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesSpriteAssetCompilerTests
{
    [Fact]
    public void Png_single_frame_preserves_hardware_cell_layout()
    {
        var directory = NesTestAssets.WriteSpritePng("hero.sprite.png", 1, 1, ["1"]);
        var path = Path.Combine(directory, "hero.sprite.png");

        var asset = NesSpriteAssetCompiler.Compile(SpriteSheet.Read("hero", "hero", path));

        Assert.Equal(1, asset.TilesPerFrame);
        Assert.Equal(16, asset.TileData.Length);
        Assert.Equal(0x80, asset.TileData[0]);
        Assert.All(asset.TileData.Skip(1), value => Assert.Equal(0, value));
    }

    // On the NES the list of each frame is code, so every frame shows the same pieces unless a list for each takes fewer
    // hardware sprites in the frame with most.
    [Theory]
    [InlineData("11111111" + "11111111", "11111111" + "00000000", 2, false)]
    [InlineData("11111111" + "00000000", "00000000" + "11111111", 1, true)]
    public void Each_frame_lists_its_own_pieces_only_when_that_saves_hardware_sprites(string first, string second, int pieces, bool listed)
    {
        var directory = NesTestAssets.WriteSprite(
            "hero.aseprite", NesTestAssets.Tones, [[.. Enumerable.Repeat(first, 8)], [.. Enumerable.Repeat(second, 8)]]);

        var asset = NesSpriteAssetCompiler.Compile(AsepriteFile.Read(Path.Combine(directory, "hero.aseprite")).Sheet("hero", "Hero"));

        Assert.Equal((pieces, listed), (asset.Pieces.Count, asset.ListsEachFrame));
    }

    [Fact]
    public void Flip_aware_deduplication_cuts_chr_tiles_and_xors_oam_flips_in_emulator()
    {
        var directory = CreateTempDirectory();
        // Two-frame 16x16 sprite sheet built from TWO distinct asymmetric 8x8 base tiles (A and B) and
        // their X/Y/XY flips (8 authored tiles -> 2 unique CHR tiles: tA and tB).
        // Frame 0 pieces: [(tA, 0x00), (tB, 0x00), (tA, 0x80), (tB, 0xC0)]
        // Frame 1 pieces: [(tB, 0x40), (tA, 0x40), (tB, 0xC0), (tA, 0x80)]
        // Every piece differs in BOTH tile index and flip between frames 0 and 1, exercising both tile
        // and flip lookup tables across inline, shared subroutine, and banded loop paths.
        WriteTwoTileSymmetricTwoFrame16x16(Path.Combine(directory, "gem.aseprite"));

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Gem = Sprite.Asset("gem.aseprite");

            void Main()
            {
                Video.Init();
                u8 frame = 1;
                bool flipX = true;
                bool flipY = true;
                while (true)
                {
                    Video.WaitVBlank();
                    // Slots 0..3: constant frame 0, unflipped ->
                    // tiles [tA, tB, tA, tB], flips [0x00, 0x00, 0x80, 0xC0]
                    Sprite.DrawTransformed(Gem, 32, 40, 0, false, false, 0);
                    // Slots 4..7: non-shared runtime frame 1, runtime flipX=true & flipY=true ->
                    // tiles [tB, tA, tB, tA], flips [0x40, 0x40, 0xC0, 0x80] XOR 0xC0 = [0x80, 0x80, 0x00, 0x40]
                    Sprite.DrawTransformed(Gem, 80, 40, frame, flipX, flipY, 0);
                    // Slots 8..15: two identical-shape runtime-frame draws exercise EmitSharedDrawLogicalSpriteSubroutine
                    // tiles [tB, tA, tB, tA], flips [0x40, 0x40, 0xC0, 0x80] XOR 0x40 = [0x00, 0x00, 0x80, 0xC0]
                    Sprite.Draw(Gem, 32, 80, frame, flipX, 0);
                    Sprite.Draw(Gem, 80, 80, frame, flipX, 0);
                    // Slots 16..23: banded loop (2 passes) with runtime frame & flipX
                    for (u8 i in 0..2)
                    {
                        Sprite.DrawTransformed(Gem, 120 + (i * 24), 80, i, flipX, false, 0);
                    }
                }
            }
            """;

        var (program, _) = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null);
        Assert.Equal(2, Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.PeakTileCount);
        var tA = (byte)Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.FirstTile;
        var tB = (byte)(Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.FirstTile + 1);

        // Verify setup: the banded loop reserves 2 bands, the shared subroutine is emitted, and the
        // lookup tables carry their own build-report owner.
        var placement = Portable2DNesSpritePatterns.Of(program.ObjectPatterns).Placement;
        Assert.True(
            placement.Draws.Values.Any(draw => draw.Bands == 2),
            "The loop draw no longer reserves 2 sprite bands, so this test no longer exercises the banded deduplicated path.");

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var owners = build.Report.CodeOwners.Select(range => range.Owner).ToHashSet(StringComparer.Ordinal);
        Assert.True(
            owners.Contains("nes_sdk_shared_draw_logical_sprite_0"),
            "The repeated draws no longer emit a shared subroutine, so this test no longer exercises the shared deduplicated path.");
        Assert.True(
            owners.Contains("nes_sprite_tile_tables"),
            "The build no longer emits deduplicated sprite lookup tables under nes_sprite_tile_tables.");

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.NotEmpty(cpu.OamDmaTransfers);
        var oam = cpu.OamDmaTransfers[^1].SourceSnapshot;

        byte[] Tiles(int firstSlot) => Enumerable.Range(firstSlot, 4).Select(p => oam[(p * 4) + 1]).ToArray();
        byte[] Flips(int firstSlot) => Enumerable.Range(firstSlot, 4).Select(p => (byte)(oam[(p * 4) + 2] & 0xC0)).ToArray();

        // Constant frame 0, unflipped:
        Assert.Equal(new[] { tA, tB, tA, tB }, Tiles(0));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0xC0 }, Flips(0));

        // Non-shared runtime frame 1, runtime flipX=true & flipY=true:
        Assert.Equal(new[] { tB, tA, tB, tA }, Tiles(4));
        Assert.Equal(new byte[] { 0x80, 0x80, 0x00, 0x40 }, Flips(4));

        // Shared draw subroutine (slots 8..11 and 12..15): frame=1, flipX=true:
        Assert.Equal(new[] { tB, tA, tB, tA }, Tiles(8));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0xC0 }, Flips(8));
        Assert.Equal(new[] { tB, tA, tB, tA }, Tiles(12));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0xC0 }, Flips(12));

        // Banded loop pass 0 (frame=0, flipX=true) and pass 1 (frame=1, flipX=true):
        Assert.Equal(new[] { tA, tB, tA, tB }, Tiles(16));
        Assert.Equal(new byte[] { 0x40, 0x40, 0xC0, 0x80 }, Flips(16));
        Assert.Equal(new[] { tB, tA, tB, tA }, Tiles(20));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0xC0 }, Flips(20));

        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }

    [Fact]
    public void Flip_aware_dedup_of_two_assets_shares_chr_tile_across_palettes()
    {
        var directory = CreateTempDirectory();
        // Asset A (warm red) and Asset B (cool blue, horizontally mirrored) share the same
        // 2bpp silhouette after palette mapping and must collapse to 1 CHR tile while keeping distinct palettes.
        TestPng.Write(Path.Combine(directory, "left.png"), 8, 8, (x, y) => (x, y) switch
        {
            (0, 0) => (0xFF, 0x00, 0x00),
            (1, 0) => (0xFF, 0x88, 0x00),
            (0, 2) => (0x88, 0x00, 0x00),
            _ => null,
        });
        TestSprite.Write(Path.Combine(directory, "right.aseprite"), 8, 8, 1, (x, y) => (7 - x, y) switch
        {
            (0, 0) => (0x00, 0x44, 0xFF),
            (1, 0) => (0x00, 0xAA, 0xFF),
            (0, 2) => (0x00, 0x00, 0x88),
            _ => null,
        });

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Left = Sprite.Asset("left.png", 1);
            SpriteAsset Right = Sprite.Asset("right.aseprite", 1);

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Left, 24, 40, 0, false, 0);
                    Sprite.Draw(Right, 48, 40, 0, false, 1);
                }
            }
            """;

        var (program, _) = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null);
        Assert.Equal(1, Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.PeakTileCount);

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(8);
        var oam = cpu.OamDmaTransfers[^1].SourceSnapshot;

        Assert.Equal((byte)Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.FirstTile, oam[1]);
        Assert.Equal((byte)Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.FirstTile, oam[5]);
        Assert.Equal(0x00, oam[2] & 0xC0); // Left: unflipped
        Assert.Equal(0x40, oam[6] & 0xC0); // Right: FlipX from canonical Left tile
        Assert.NotEqual(oam[2] & 0x03, oam[6] & 0x03); // Distinct derived palette slots
    }

    [Fact]
    public void Scene_map_column_referencing_sprite_tile_keeps_background_chr_copy()
    {
        var directory = TestRepository.Path("samples/cross-target-camera");
        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Marker = Sprite.Asset("assets/sprites/marker.png");

            void Main()
            {
                Video.Init();
                Scene.Column(0, 6, 1, 2, 3);
                Scene.Map(1, 0, 4);
                while (true)
                {
                    Camera.SetPosition(0, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;

        var (program, _) = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null);
        // Marker is not drawn as a sprite, so sprite CHR holds 0 sprite tiles, while ADR 0012 keeps its
        // pattern in background CHR tile 6 because Scene.Column places tile 6.
        Assert.Equal(0, Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.PeakTileCount);

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);
        var chrStart = 16 + (rom[4] * 16 * 1024);
        var backgroundTile6 = rom.AsSpan(chrStart + (6 * 16), 16).ToArray();
        Assert.Contains(backgroundTile6, b => b != 0);
    }

    [Fact]
    public void Overflowing_nes_sprite_tiles_reports_compiler_diagnostic_instead_of_invalid_operation_exception()
    {
        var directory = CreateTempDirectory();
        WriteDistinctFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 140, seed: 0);
        var bossPath = Path.Combine(directory, "boss.aseprite");
        WriteDistinctFrames(bossPath, frameCount: 120, seed: 200);

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            SpriteAsset Boss = Sprite.Asset("boss.aseprite");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    // Drawn in a 2-pass loop so neither multi-instance asset can be promoted to NES R0 paging.
                    for (u8 i in 0..2)
                    {
                        Sprite.Draw(Hero, 16 + i * 16, 16, 0);
                        Sprite.Draw(Boss, 48 + i * 16, 16, 0);
                    }
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
            DiagnosticCodes.ResourceLimitExceeded,
            bossPath);

        Assert.Contains("NES", exception.Message, StringComparison.Ordinal);
        Assert.Contains("260", exception.Message, StringComparison.Ordinal);
        Assert.Contains("250", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Hero'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Boss'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("declared here", Assert.Single(exception.Diagnostics[0].Notes).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Overflowing_nes_background_sprite_tile_copy_reports_compiler_diagnostic()
    {
        var directory = CreateTempDirectory();
        // 80 identical 16x16 frames = 320 raw tiles (4 unique after flip-aware deduplication),
        // which fits the sprite pattern table but exceeds the 250-tile ADR 0012 sequential background copy from tile 6.
        var artPath = Path.Combine(directory, "same.aseprite");
        TestSprite.Write(artPath, 16, 16, 80, (x, y) =>
        {
            var lx = x % 16;
            return (lx < 8 && y < 8) ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : null;
        });

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Same = Sprite.Asset("same.aseprite");

            void Main()
            {
                Video.Init();
                Tilemap.Set(3, 3, 7);
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Same, 32, 40, 0);
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
            DiagnosticCodes.ResourceLimitExceeded,
            artPath);

        Assert.Contains("NES", exception.Message, StringComparison.Ordinal);
        Assert.Contains("320", exception.Message, StringComparison.Ordinal);
        Assert.Contains("250", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Same'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("declared here", Assert.Single(exception.Diagnostics[0].Notes).Message, StringComparison.Ordinal);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-sprite-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void WriteTwoTileSymmetricTwoFrame16x16(string path)
    {
        // Two distinct asymmetric 8x8 tiles that cannot match each other under any flip.
        static (byte R, byte G, byte B)? PixelA(int x, int y) => (x, y) switch
        {
            (0, 0) => (0xFF, 0xFF, 0xFF),
            (1, 0) => (0xB8, 0xB8, 0xB8),
            (0, 2) => (0x55, 0x55, 0x55),
            _ => null,
        };

        static (byte R, byte G, byte B)? PixelB(int x, int y) => (x, y) switch
        {
            (0, 0) => (0xFF, 0xFF, 0xFF),
            (2, 0) => (0xB8, 0xB8, 0xB8),
            (0, 3) => (0x55, 0x55, 0x55),
            _ => null,
        };

        TestSprite.Write(path, 16, 16, 2, (x, y) =>
        {
            var frame = x / 16;
            var fx = x % 16;
            var cellX = fx / 8;
            var cellY = y / 8;
            var lx = fx % 8;
            var ly = y % 8;
            var cell = (cellY * 2) + cellX;
            var (useB, flipX, flipY) = (frame, cell) switch
            {
                (0, 0) => (false, false, false),
                (0, 1) => (true, false, false),
                (0, 2) => (false, false, true),
                (0, 3) => (true, true, true),
                (1, 0) => (true, true, false),
                (1, 1) => (false, true, false),
                (1, 2) => (true, true, true),
                (1, 3) => (false, false, true),
                _ => throw new InvalidOperationException(),
            };
            var sx = flipX ? 7 - lx : lx;
            var sy = flipY ? 7 - ly : ly;
            return useB ? PixelB(sx, sy) : PixelA(sx, sy);
        });
    }

    private static void WriteDistinctFrames(string path, int frameCount, int seed)
    {
        TestSprite.Write(path, 8, 8, frameCount, (x, y) =>
        {
            var tile = x / 8;
            var lx = x % 8;
            var id = seed + tile + 1;
            // Anchor top-left pixel (0,0) = color 1, (1,0) = color 2 so no mirror equals another tile,
            // and encode unique id bits across rows 1..3.
            if (lx == 0 && y == 0) return (0xFF, 0xFF, 0xFF);
            if (lx == 1 && y == 0) return (0xAA, 0xAA, 0xAA);
            if (y is 1 or 2)
            {
                var bit = ((y - 1) * 8) + lx;
                return ((id >> bit) & 1) != 0 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : null;
            }

            return null;
        });
    }
}
