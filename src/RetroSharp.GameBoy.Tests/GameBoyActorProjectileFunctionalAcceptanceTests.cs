namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.Sdk;
using Xunit;
using Xunit.Abstractions;

public sealed class GameBoyActorProjectileFunctionalAcceptanceTests(ITestOutputHelper output)
    : ActorProjectileFunctionalAcceptanceTests(output)
{
    private const ushort OamShadow = GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart;

    [Fact]
    public void Exact_production_actor_framework_rom_preserves_actor_integrity() =>
        Exact_production_rom_preserves_actor_and_projectile_integrity("actor-framework");

    [Fact]
    public void Logical_sprite_draws_publish_shadow_oam_once_at_the_vblank_boundary()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Marker = Sprite.Asset("assets/sprites/actor.png");
                              void Main() {
                                  Video.Init();
                                  u8 x = 12;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Marker, x, 20, 0, false, 0);
                                      x += 1;
                                  }
                              }
                              """;
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(
            source,
            TestRepository.Path("samples/actor-framework")))
        {
            CycleAccurateLy = true,
            CaptureWramSnapshots = true,
        };

        cpu.RunFrames(4);

        var dmaWrites = cpu.IoWrites.Where(write => write.Register == 0xFF46).ToArray();
        Assert.NotEmpty(dmaWrites);
        Assert.Equal(cpu.OamDmaTransfers.Count, dmaWrites.Length);
        Assert.Equal(
            cpu.OamDmaTransfers.Count,
            cpu.OamDmaTransfers.Select(transfer => transfer.StartCycle / GameBoyTestCpu.DmgCyclesPerFrame).Distinct().Count());
        Assert.All(cpu.OamDmaTransfers, transfer => Assert.Equal(640, transfer.EndCycle - transfer.StartCycle));
        Assert.All(dmaWrites, write => Assert.Equal(GameBoyRuntimeMemoryLayout.Sprites.OamShadowPage, write.Value));
        var latestTransfer = cpu.OamDmaTransfers[^1];
        Assert.Equal(latestTransfer.SourceSnapshot, latestTransfer.WramSnapshot[(OamShadow - 0xC000)..(OamShadow - 0xC000 + 0xA0)]);
        Assert.Equal(latestTransfer.SourceSnapshot, Enumerable.Range(0, 160).Select(offset => cpu.Oam((ushort)(0xFE00 + offset))));
        Assert.Equal(36, cpu.Wram(OamShadow));
        Assert.Equal(6, cpu.Wram((ushort)(OamShadow + 2)));
        Assert.Equal(0, cpu.Wram((ushort)(OamShadow + 3)));
        Assert.Equal(cpu.Oam(0xFE01) + 1, cpu.Wram((ushort)(OamShadow + 1)));
        Assert.NotEmpty(cpu.OamWrites);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    [Fact]
    public void Packed_camera_publishes_the_shadow_oam_once_a_frame_in_the_vertical_blank()
    {
        var source = File.ReadAllText(TestRepository.Path("samples/actor-framework/actors.rcs"));
        var rom = GameBoyRomCompiler.CompileSource(source, TestRepository.Path("samples/actor-framework"));
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        cpu.Held.Add("right");

        cpu.RunFrames(80);

        Assert.NotEmpty(cpu.OamDmaTransfers);
        Assert.Equal(
            cpu.OamDmaTransfers.Count,
            cpu.OamDmaTransfers.Select(transfer => transfer.StartCycle / GameBoyTestCpu.DmgCyclesPerFrame).Distinct().Count());
        Assert.All(cpu.OamDmaTransfers, transfer =>
        {
            Assert.Equal(640, transfer.EndCycle - transfer.StartCycle);
            Assert.InRange((transfer.StartCycle / 456) % 154, 144, 152);
            Assert.InRange(((transfer.EndCycle - 1) / 456) % 154, 144, 153);
        });
    }

    [Fact]
    public void Game_boy_build_report_exposes_user_variables_for_runtime_oracles()
    {
        var property = typeof(GameBoyRomBuildReport).GetProperty("UserVariables");

        Assert.NotNull(property);
        Assert.Equal("IReadOnlyList`1", property.PropertyType.Name);
        Assert.Equal("GameBoyRuntimeUserVariable", property.PropertyType.GenericTypeArguments.Single().Name);
    }

    internal override string Extension => "gb";

    internal override ActorProjectileBuild Build(SdkProjectSources source, string directory)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        return new(
            build.Rom,
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName.ToDictionary(
                pair => pair.Key,
                pair => new ActorProjectileAsset(
                    pair.Value.Frames.Select((_, frameIndex) => (IReadOnlyList<ActorProjectilePiece>)pair.Value.Pieces
                        .Select(piece => new ActorProjectilePiece(
                            piece.XOffset,
                            piece.YOffset,
                            pair.Value.FirstTile + (frameIndex * pair.Value.TilesPerFrame) + piece.TileOffset,
                            0))
                        .ToArray()).ToArray())),
            rom => new Machine(rom, program, build));
    }

    internal override IFunctionalRomAdapter Adapter(IFunctionalRomMachineFactory factory, FunctionalAdapterCapabilities capabilities) =>
        new GameBoyFunctionalRomAdapter(factory, capabilities);

    private sealed class Machine(byte[] rom, GameBoyVideoProgram program, GameBoyRomBuildResult build) : ActorProjectileMachine
    {
        private readonly GameBoyTestCpu cpu = new(rom)
        {
            AudioUpdateAddress = build.AudioUpdateAddress(),
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            CaptureWramSnapshots = true,
        };

        private int processedVramWrites;
        private int processedOamWrites;

        public override int Transfers => cpu.OamDmaTransfers.Count;

        // The camera SCY 0 shows: 0, or, where the image holds the camera's start above a scene shorter than the
        // playfield, that start, which actor-framework's two rows have (#3636).
        private readonly int imageY = 8 * GameBoyLibraryStaticSetup.Of(program).Start.ImageRow;

        public override (int X, int Y) ScrollCamera => (cpu.IoRegister(0xFF43), cpu.IoRegister(0xFF42) + imageY);

        // Signed words: the camera starts above a scene shorter than the playfield (#3636).
        public override (int X, int Y) RequestedCamera => (
            (short)(cpu.Wram(build.RamAddress("camera.XLow")) | (cpu.Wram(build.RamAddress("camera.XHigh")) << 8)),
            (short)(cpu.Wram(build.RamAddress("camera.YLow")) | (cpu.Wram(build.RamAddress("camera.YHigh")) << 8)));

        public override int SpriteCount => 40;

        public override int EmptyOamByte => 0;

        public override bool TakesSpriteEntriesAsDrawsRun => true;

        public override int ScreenWidth => 160;

        public override long Ticks => cpu.VBlankWaitCompletions;

        public override long AudioTicks => cpu.AudioUpdateCalls;

        public override int Resets => cpu.ResetCount;

        public override bool DisplayOn => (cpu.IoRegister(0xFF40) & 0x80) != 0;

        // The machine starts at frame 0 with nothing run.
        public override void Run(int frame, IReadOnlySet<string> held)
        {
            if (frame == 0)
            {
                return;
            }

            cpu.Held.Clear();
            cpu.Held.UnionWith(held.Select(button => button.ToLowerInvariant()));
            cpu.RunFrames(frame);
        }

        public override byte Memory(int address) => cpu.Wram((ushort)address);

        public override Func<int, byte> TransferMemory(int transfer)
        {
            var wram = cpu.OamDmaTransfers[transfer].WramSnapshot;
            return address => wram[address - 0xC000];
        }

        public override IReadOnlyList<byte> TransferSource(int transfer) => cpu.OamDmaTransfers[transfer].SourceSnapshot;

        // The frame wait writes SCX and SCY from the camera's scroll shadow right after the DMA, so the
        // screen shows its sprites with that scroll (#1566).
        public override (int X, int Y) PublishedCamera(Func<int, byte> memory) =>
            (memory(GameBoyRuntimeMemoryLayout.VBlankScroll.X), memory(GameBoyRuntimeMemoryLayout.VBlankScroll.Y) + imageY);

        public override int Oam(int offset) => cpu.Oam((ushort)(0xFE00 + offset));

        // A piece is on the screen as PieceVisible reads it when its OAM X (x + 8) is 1-167 and its OAM
        // Y (y + 16) is 1-159. Game Boy draws 8x16 pieces, so an 8x8 asset fills the top half of one,
        // which shows from y -7; the OAM Y test also counts the blank lower half from y -15.
        public override bool OnScreen(int x, int y) => x is >= -7 and < 160 && y is >= -15 and < 144;

        public override IEnumerable<int> PieceOam(ActorProjectilePiece piece, int tile, (int X, int Y)? shownAt) =>
            shownAt is { } at ? [at.Y + 16, at.X + 8, tile, 0] : [160, piece.XOffset + 8, tile, 0];

        public override bool PieceVisible(int[] oam) => oam[0] is > 0 and < 160 && oam[1] is > 0 and < 168;

        public override IReadOnlyList<FunctionalBackgroundObservation> ShownBackground((int X, int Y) camera) =>
            Cells((camera.X, camera.Y - imageY), (location, physical) => new FunctionalBackgroundObservation(location, cpu.Vram((ushort)(0x9800 + physical)), cpu.IoRegister(0xFF47)));

        public override IReadOnlyList<FunctionalBackgroundExpectation> ExpectedBackground((int X, int Y) camera) =>
            Cells((camera.X, camera.Y - imageY), (location, physical) => new FunctionalBackgroundExpectation(location, program.BackgroundImage.TileMap[physical], program.BackgroundImage.Bgp));

        public override IReadOnlyList<FunctionalVideoWriteObservation> TakeVideoWrites()
        {
            var writes = cpu.VramWrites.Skip(processedVramWrites)
                .Select(write => new FunctionalVideoWriteObservation("gb-vram", write.Address, !write.Unsafe, Timing(write.Cycles, write.Ly, write.LcdEnabled)))
                .ToArray();
            processedVramWrites = cpu.VramWrites.Count;
            return writes;
        }

        public override IReadOnlyList<FunctionalOamWriteObservation> TakeOamWrites()
        {
            var writes = cpu.OamWrites.Skip(processedOamWrites)
                .Select(write => new FunctionalOamWriteObservation(write.Address, !write.Unsafe, Timing(write.Cycles, write.Ly, write.LcdEnabled)))
                .ToArray();
            processedOamWrites = cpu.OamWrites.Count;
            return writes;
        }

        private static FunctionalWriteTimingObservation Timing(long cycles, byte ly, bool lcdEnabled) => new(
            cycles,
            ly,
            (int)(cycles % 456),
            !lcdEnabled ? "lcd-off" : ly >= 144 ? "vblank" : "visible",
            lcdEnabled);

        // The 0x9800 map's cells on the screen under this scroll, with their index in the map.
        private static T[] Cells<T>((int X, int Y) camera, Func<string, int, T> cell)
        {
            var width = camera.X % 8 == 0 ? 20 : 21;
            var height = camera.Y % 8 == 0 ? 18 : 19;
            return Enumerable.Range(0, height)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    cell($"screen:{x:D2},{y:D2}", ((((camera.Y / 8) + y) & 31) * 32) + (((camera.X / 8) + x) & 31))))
                .ToArray();
        }
    }
}
