namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The price of each job the vertical blank shares, in T-cycles, against the cycles the test CPU measures over the span
/// the price claims to cover (ADR 0017 D3). The build counts them by hand to admit a job only while the rest of the
/// blank holds it, so each must bound the job at its worst: a price below what a job takes lets it write video memory
/// while the picture is drawn. The prices only go up by a measurement. The animated tile upload's own prices are
/// <see cref="GameBoyTiledAnimationTests"/>'s.
/// </summary>
public sealed class GameBoyVBlankPriceTests
{
    private const string SafeLabel = "packed_column_vblank_safe";
    private const ushort Scy = 0xFF42;

    // The sprite publication's CALL into the DMA routine to the end of the scroll's last store: what a frame wait
    // spends before its video work.
    [Fact]
    public void The_publication_of_the_sprites_and_the_scroll_takes_no_more_than_its_price()
    {
        var build = GameBoyFramePlanTests.RetainedSpritesBuild();
        var plan = new GameBoyFramePlan { WaitsForFrames = true, UsesSpriteTable = true, SetsVBlankScroll = true };

        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        var starts = new List<long>();
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter == GameBoyRuntimeMemoryLayout.Sprites.DmaRoutineAddress)
            {
                starts.Add(step.Cycle - 24); // the CALL that entered it
            }
        };
        cpu.RunFrames(40);

        var spans = starts.Select(start => cpu.IoWrites.First(write => write.Register == Scy && write.Cycles > start).Cycles - start).ToArray();
        Assert.True(spans.Length >= 30, $"Only {spans.Length} publications ran.");
        AssertBounds(plan.PublicationCycles, spans.Max(), "the publication");
    }

    // The packed camera's commit, from the end of its entry (the vertical blank it admitted, sprites published) to its
    // last tilemap write: one column, and both axes at a diagonal speed, with and without frame waits.
    [Theory]
    [InlineData("column", true)]
    [InlineData("diagonal", true)]
    [InlineData("diagonal", false)]
    public void A_packed_camera_commit_takes_no_more_than_its_price(string edge, bool waitsForFrames)
    {
        var (setPosition, cameraHeight) = edge switch
        {
            "column" => ("Camera.SetPosition(cameraX, 0);", 18),
            _ => ("Camera.SetPosition(cameraX, cameraY);", 30),
        };
        // The column starts on stream row 14, the worst for the low-byte carries and the tilemap wrap.
        var cameraStreamRow = edge == "column" ? 14 : 10;
        var speed = edge == "diagonal" ? 8 : 4;
        var source = $$"""
            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/stage1.tmx");
                Camera.Init(312, {{cameraStreamRow}}, {{cameraHeight}});
                i16 cameraX = 0;
                i16 cameraY = 0;
                while (true)
                {
                    {{(waitsForFrames ? "Video.WaitVBlank();" : string.Empty)}}
                    if (cameraX < 2200) { cameraX += {{speed}}; cameraY += {{speed}}; }
                    {{setPosition}}
                    Camera.Apply();
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            DiagonalScrollCadenceFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var safe = build.Report.CodeSymbols
            .Where(symbol => symbol.Name.StartsWith(SafeLabel, StringComparison.Ordinal))
            .Select(symbol => symbol.Address)
            .ToHashSet();
        Assert.NotEmpty(safe);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var starts = new List<long>();
        cpu.OnStep = executed =>
        {
            if (safe.Contains(executed.ProgramCounter))
            {
                starts.Add(executed.Cycle);
            }
        };
        cpu.RunFrames(400);

        var spans = starts
            .Select(start => cpu.VramWrites.Where(write => write.Address >= 0x9800 && write.Cycles > start && write.Cycles < start + 4_560).ToArray()
                .Select(write => write.Cycles - start).ToArray())
            .Where(writes => writes.Length > 0)
            .ToArray();
        var commits = spans.Where(writes => edge == "diagonal" ? writes.Length > 30 : writes.Length <= 30).ToArray();
        Assert.True(commits.Length >= 20, $"Only {commits.Length} commits of a {edge} wrote tiles; commits: {spans.Length}, starts: {starts.Count}, writes: {string.Join(",", spans.Take(20).Select(w => w.Length))}.");
        if (edge == "column")
        {
            var wraps = starts.Any(start =>
            {
                var addresses = cpu.VramWrites
                    .Where(write => write.Address >= 0x9800 && write.Cycles > start && write.Cycles < start + 4_560)
                    .Select(write => write.Address)
                    .ToArray();
                return addresses.Any(address => address >= 0x9BE0) && addresses.Any(address => address < 0x9820);
            });
            Assert.True(wraps, "No column commit writes both the last tilemap row and the first: the case no longer crosses the wrap.");
        }

        var price = Portable2DGameBoyCamera.PackedDiagonalCommitTCycleBound(publishesCameraScroll: waitsForFrames);
        AssertBounds(price, commits.Max(writes => writes.Max()), $"the {edge} commit (frame waits: {waitsForFrames})");
    }

    // A Tilemap.Set cell of the queue the frame boundary drains: from one write to the next.
    [Fact]
    public void A_tilemap_set_cell_takes_no_more_than_its_price()
    {
        const string name = "a loop that fills the queue waits for a vertical blank";
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            RuntimeTilemapSetCases.Source(name, GameBoyTarget.Capabilities.TilemapQueueCapacity),
            RuntimeTilemapSetCases.Directory(name),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        AssertBounds(GameBoySdkOperationLowerer.TilemapDrainWriteTCycles, LargestWriteGap(build, frames: 60), "a Tilemap.Set cell");
    }

    // A queued redraw of a changed tile: from one write to the next, in a program that redraws columns only and in one
    // whose camera streams rows too. Both follow a camera, which makes the drain run its stamps' tests.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_redraw_write_takes_no_more_than_its_price(bool streamsRows)
    {
        var source = SetTilePrograms.QueueGame
            .Replace("struct QueueGame : IGame\n{", "struct Target : ICameraTarget\n{\n    i16 x;\n    i16 y;\n    pure i16 X() => x;\n    pure i16 Y() => y;\n}\n\nstruct QueueGame : IGame\n{\n    Target target;")
            .Replace("void Start() { }", "void Start() { target.x = 16; target.y = 16; Camera.Follow(target); }");
        Assert.Contains("Camera.Follow", source);

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            streamsRows ? SetTilePrograms.RowWorldDirectory : SetTilePrograms.ColumnWorldDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == "collect_row_list") == streamsRows,
            "The camera no longer streams (or now streams) rows, so the test does not exercise the redraw it names.");
        var stamped = build.Report.CodeSymbols
            .Where(symbol => symbol.Name.StartsWith("collect_drain_stamped", StringComparison.Ordinal))
            .Select(symbol => symbol.Address)
            .ToHashSet();
        Assert.NotEmpty(stamped);
        var ranStamped = false;
        var measured = LargestWriteGap(build, frames: 80, executed => ranStamped |= stamped.Contains(executed.ProgramCounter));
        Assert.True(ranStamped, "The drain never ran its stamped loop: the case does not exercise the redraw write it names.");
        AssertBounds(Portable2DGameBoyTileChanges.CollectDrainWriteTCycles(streamsRows), measured, $"a redraw write (streams rows: {streamsRows})");
    }

    // Paged sprite VBlank copy job (#4586): from paged_sprite_upload entry (OR A; RET Z after EmitWritesWithRoomToA)
    // to first VRAM write, between consecutive 8x8 tiles, and from first to last write of one tile, for both ROM-only
    // inline and MBC1 banked paged sprite data, plus resumed 2-tile-half upload across VBlanks.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_paged_sprite_upload_takes_no_more_than_its_price_constants_and_not_much_under(bool banked)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-paged-price-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            // 64-frame 16x16 Hero (256 tiles, each column's number across its top row) + 4-frame Coin forces paging.
            TestSprite.Write(Path.Combine(directory, "hero.aseprite"), 16, 16, 64, (x, y) =>
                (y == 0 ? (x / 8) >> (x % 8) & 1 : (x + y) & 1) != 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
            TestSprite.Write(Path.Combine(directory, "coin.aseprite"), 16, 16, 4, (x, y) =>
                ((x + y) & 1) != 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)170, (byte)170, (byte)170));
            var mapJson = """
                {
                  "compressionlevel": -1, "width": 20, "height": 18, "tilewidth": 8, "tileheight": 8,
                  "orientation": "orthogonal", "renderorder": "right-down", "type": "map", "version": "1.10",
                  "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                  "tilesets": [{ "firstgid": 1, "name": "bg", "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1, "image": "bg.png", "imagewidth": 8, "imageheight": 8 }],
                  "layers": [{ "id": 1, "name": "scene", "type": "tilelayer", "width": 20, "height": 18, "visible": true, "data": [
                """ + string.Join(",", Enumerable.Repeat(1, 20 * 18)) + "] }] }";
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), mapJson);
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), mapJson);

            // Multi-scene triggers bankReadOnlyData (MBC1 banked paged data); single-scene fits 32 KiB ROM-only.
            var source = banked
                ? """
                  import RetroSharp.Portable2D;
                  SceneAsset RoomA = Scene.Load("room_a.tmj");
                  SceneAsset RoomB = Scene.Load("room_b.tmj");
                  SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                  SpriteAsset Coin = Sprite.Asset("coin.aseprite");
                  void Main()
                  {
                      Video.Init();
                      Scene.BeginActivate(RoomA);
                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                      u8 f = 0;
                      u8 hold = 0;
                      while (true)
                      {
                          Sprite.Draw(Hero, 32, 48, f);
                          Sprite.Draw(Coin, 80, 48, 0);
                          Video.WaitVBlank();
                          hold = hold + 1;
                          if (hold >= 3) { hold = 0; f = (f + 1) & 63; }
                      }
                  }
                  """
                : """
                  import RetroSharp.Portable2D;
                  SceneAsset RoomA = Scene.Load("room_a.tmj");
                  SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                  SpriteAsset Coin = Sprite.Asset("coin.aseprite");
                  void Main()
                  {
                      Video.Init();
                      u8 f = 0;
                      u8 hold = 0;
                      while (true)
                      {
                          Sprite.Draw(Hero, 32, 48, f);
                          Sprite.Draw(Coin, 80, 48, 0);
                          Video.WaitVBlank();
                          hold = hold + 1;
                          if (hold >= 3) { hold = 0; f = (f + 1) & 63; }
                      }
                  }
                  """;

            var build = banked
                ? GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.Mbc1, directory)
                : ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            if (banked)
            {
                GameBoyBankCrossing.AssertMbc1(build);
                Assert.Contains(
                    build.Report.ReadOnlyDataPlan.Entries,
                    e => e.Label.StartsWith("paged_sprite_0_chunk_", StringComparison.Ordinal)
                         && e.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked);
            }
            else
            {
                Assert.Equal("gb-rom-only-current", build.Report.SelectedProfile);
            }

            var entry = build.Report.CodeSymbols.Single(s => s.Name == Portable2DGameBoyPagedSprites.UploadLabel).Address;

            // 1) Full 4-tile upload: measure setup, per-tile, and last-write T-cycles.
            var fullCalls = MeasurePagedUploadCalls(build.Rom, entry, roomOverride: null);
            var fullCall = fullCalls.First(call => call.Tiles.Count == 4);
            var setup = fullCall.Tiles[0].FirstWrite - fullCall.Entry;
            var tile = fullCall.Tiles.Zip(fullCall.Tiles.Skip(1), (a, b) => b.FirstWrite - a.FirstWrite).Max();
            var lastWrite = fullCall.Tiles.Max(t => t.LastWrite - t.FirstWrite);

            var expectedSetup = banked
                ? Portable2DGameBoyPagedSprites.BankedSetupTCycles
                : Portable2DGameBoyPagedSprites.InlineSetupTCycles;
            AssertBoundsClose(expectedSetup, setup, 24, $"paged sprite setup (banked: {banked})");
            AssertBoundsClose(Portable2DGameBoyPagedSprites.TileTCycles, tile, 8, $"paged sprite tile (banked: {banked})");
            AssertBoundsClose(Portable2DGameBoyPagedSprites.LastWriteTCycles, lastWrite, 8, $"paged sprite last write (banked: {banked})");

            // 2) Resumed 2-tile-half upload (room patched to 2): every half stays within the exact same bounds.
            var splitCalls = MeasurePagedUploadCalls(build.Rom, entry, roomOverride: 2);
            var twoTileCalls = splitCalls.Where(call => call.Tiles.Count == 2).ToArray();
            Assert.True(twoTileCalls.Length >= 4, $"Only {twoTileCalls.Length} 2-tile-half paged uploads ran.");
            AssertBoundsClose(expectedSetup, twoTileCalls.Max(c => c.Tiles[0].FirstWrite - c.Entry), 24, $"resumed paged sprite setup (banked: {banked})");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static IReadOnlyList<UploadCall> MeasurePagedUploadCalls(
        IReadOnlyList<byte> built,
        ushort entry,
        byte? roomOverride)
    {
        var rom = built.ToArray();
        if (roomOverride is { } room)
        {
            Assert.True(rom[entry] == 0xB7 && rom[entry + 1] == 0xC8, "paged_sprite_upload no longer starts with OR A; RET Z.");
            rom[entry] = 0x3E;
            rom[entry + 1] = room;
        }

        var entries = new List<long>();
        var exits = new List<long>();
        var entrySp = -1;
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter == entry)
            {
                entries.Add(step.Cycle);
                entrySp = cpu.StackPointer;
            }
            else if (entrySp >= 0 && cpu.StackPointer > entrySp)
            {
                exits.Add(step.Cycle);
                entrySp = -1;
            }
        };
        cpu.RunFrames(40);

        var calls = new List<UploadCall>();
        for (var i = 0; i < entries.Count; i++)
        {
            var end = i < exits.Count ? exits[i] : long.MaxValue;
            var tiles = cpu.VramWrites
                .Where(w => w.LcdEnabled && w.Cycles >= entries[i] && w.Cycles < end && w.Address is >= 0x8000 and < 0x9000)
                .GroupBy(w => w.Address / 16)
                .Select(g => new UploadTile(g.Min(w => w.Cycles), g.Max(w => w.Cycles)))
                .OrderBy(t => t.FirstWrite)
                .ToArray();
            if (tiles.Length > 0)
            {
                calls.Add(new UploadCall(entries[i], tiles));
            }
        }

        return calls;
    }

    private static void AssertBoundsClose(int price, long measured, int tolerance, string what)
    {
        Assert.True(
            measured <= price && measured > price - tolerance,
            $"{what} took {measured} T; its price is {price} T (may be up to {tolerance} T under).");
    }

    // The most T-cycles between two tilemap writes of one drain, over the frames the program runs: a gap of a line or
    // more is two drains.
    private static long LargestWriteGap(GameBoyRomBuildResult build, int frames, Action<GameBoyCpuStep>? onStep = null)
    {
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, OnStep = onStep };
        cpu.RunFrames(frames);
        var writes = cpu.VramWrites.Where(write => write.LcdEnabled && write.Address >= 0x9800).Select(write => write.Cycles).ToArray();
        var gaps = writes.Zip(writes.Skip(1), (first, next) => next - first).Where(gap => gap < 456).ToArray();
        Assert.True(gaps.Length >= 6, $"Only {gaps.Length} writes followed another in a drain.");
        return gaps.Max();
    }

    private static void AssertBounds(long price, long measured, string what)
    {
        Assert.True(measured <= price, $"{what} took {measured} T; its price is {price} T.");
    }

    private sealed record UploadTile(long FirstWrite, long LastWrite);

    private sealed record UploadCall(long Entry, IReadOnlyList<UploadTile> Tiles);
}
