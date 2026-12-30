namespace RetroSharp.NES.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;
using Xunit.Abstractions;

public sealed class NesActorProjectileFunctionalAcceptanceTests(ITestOutputHelper output)
    : ActorProjectileFunctionalAcceptanceTests(output)
{
    [Fact]
    public void Exact_production_actor_framework_rom_preserves_actor_integrity() =>
        Exact_production_rom_preserves_actor_and_projectile_integrity("actor-framework");

    [Fact]
    public void Logical_sprite_draws_publish_one_retained_oam_dma_per_vblank()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Marker = Sprite.Asset("assets/sprites/actor.aseprite");
                              void Main() {
                                  Video.Init();
                                  u8 x = 12;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Marker, x, 20, 0, false, 0);
                                      Sprite.Draw(Marker, 40, 40, 0, false, 0);
                                      x += 1;
                                  }
                              }
                              """;
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            source,
            TestRepository.Path("samples/actor-framework"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(rom) { CaptureRamSnapshots = true };

        cpu.RunFrames(6);

        Assert.InRange(cpu.OamDmaTransfers.Count, 3, 7);
        Assert.All(cpu.OamDmaTransfers, transfer =>
        {
            Assert.Equal(0x02, transfer.SourcePage);
            Assert.Equal(transfer.SourceSnapshot, transfer.RamSnapshot[0x200..0x300]);
            Assert.True(!transfer.RenderingEnabled || cpu.PpuTiming(transfer.Cycle, true).Phase == "vblank");
        });
        Assert.All(
            cpu.OamDmaTransfers.Skip(1).Zip(cpu.OamDmaTransfers.Skip(2)),
            pair => Assert.True(pair.Second.Cycle - pair.First.Cycle > 20_000));
        var latest = cpu.OamDmaTransfers[^1];
        Assert.Equal(latest.SourceSnapshot, Enumerable.Range(0, 256).Select(index => cpu.Oam((byte)index)));
        var publishedX = cpu.OamDmaTransfers
            .Select(transfer => transfer.SourceSnapshot[3])
            .Where(value => value != 0xFF)
            .ToArray();
        Assert.True(publishedX.Length >= 2);
        Assert.All(publishedX.Zip(publishedX.Skip(1)), pair => Assert.Equal((byte)(pair.First + 1), pair.Second));
    }

    [Fact]
    public void Unreachable_logical_sprite_draw_does_not_enable_per_frame_oam_dma()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Marker = Sprite.Asset("assets/sprites/actor.aseprite");
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      continue;
                                      Sprite.Draw(Marker, 12, 20, 0, false, 0);
                                  }
                              }
                              """;
        var baseDirectory = TestRepository.Path("samples/actor-framework");
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            source,
            baseDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(6);

        Assert.Single(cpu.OamDmaTransfers);
    }

    [Fact]
    public void Retained_oam_hide_reaches_past_the_signed_index_range()
    {
        var draws = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 33).Select(index =>
                $"Sprite.Draw(Marker, 8, {index * 7}, 0, false, 0);"));
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Marker = Sprite.Asset("assets/sprites/actor.aseprite");
                       void Main() {
                           Video.Init();
                           u8 frame = 0;
                           while (true) {
                               Video.WaitVBlank();
                               if (frame == 0) {
                                   {{draws}}
                               }
                               frame = 1;
                           }
                       }
                       """;
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            source,
            TestRepository.Path("samples/actor-framework"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(8);

        // A sprite is hidden by its Y byte alone, $FF below the screen.
        static IEnumerable<byte> ReservedY(byte[] snapshot) =>
            Enumerable.Range(0, 33).Select(sprite => snapshot[sprite * 4]);
        var populatedTransfer = cpu.OamDmaTransfers.FindIndex(transfer =>
            ReservedY(transfer.SourceSnapshot).Any(value => value != 0xFF));
        Assert.True(populatedTransfer >= 0);
        Assert.Contains(
            cpu.OamDmaTransfers.Skip(populatedTransfer + 1),
            transfer => ReservedY(transfer.SourceSnapshot).All(value => value == 0xFF));
    }

    internal override string Extension => "nes";

    internal override ActorProjectileBuild Build(SdkProjectSources source, string directory)
    {
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            null,
            [Portable2DTestLibrary.Import],
            null).VideoProgram;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        return new(
            build.Rom,
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            Portable2DNesSpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName.ToDictionary(
                pair => pair.Key,
                pair => new ActorProjectileAsset(
                    pair.Value.Frames.Select(frame => (IReadOnlyList<ActorProjectilePiece>)frame.Pieces
                        .Select(piece => new ActorProjectilePiece(
                            piece.XOffset,
                            piece.YOffset,
                            piece.TileOffset,
                            piece.PaletteSlotOffset
                            | (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipX) ? 0x40 : 0)
                            | (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipY) ? 0x80 : 0)))
                        .ToArray()).ToArray())),
            rom => new Machine(rom, build, program));
    }

    internal override IFunctionalRomAdapter Adapter(IFunctionalRomMachineFactory factory, FunctionalAdapterCapabilities capabilities) =>
        new NesFunctionalRomAdapter(factory, capabilities);

    private sealed class Machine(byte[] rom, NesRomBuildResult build, NesVideoProgram program) : ActorProjectileMachine
    {
        private readonly NesTestCpu cpu = new(rom) { CaptureRamSnapshots = true };
        private int processedPpuWrites;
        private int processedOamWrites;

        public override int Transfers => cpu.OamDmaTransfers.Count;

        // The world line the name tables' row 0 shows: 0, or the start above a scene shorter than the playfield where
        // the image holds it (#3666), from which the scroll and the camera's bytes count.
        private int ImageStartY => program.BackgroundImage.ImageStartRow * 8;

        public override (int X, int Y) ScrollCamera =>
            (cpu.ScrollX + ((cpu.PpuControl & 1) != 0 ? 256 : 0), cpu.ScrollY + ((cpu.PpuControl & 2) != 0 ? 240 : 0) + ImageStartY);

        public override (int X, int Y) RequestedCamera => PublishedCamera(Memory);

        public override int SpriteCount => 64;

        public override int EmptyOamByte => 255;

        public override bool TakesSpriteEntriesAsDrawsRun => false;

        public override int ScreenWidth => 256;

        public override long Ticks => cpu.VBlankWaitCompletions;

        public override long AudioTicks => 0;

        public override int Resets => cpu.ResetCount;

        public override bool DisplayOn => cpu.RenderingEnabled;

        public override void Run(int frame, IReadOnlySet<string> held)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(held);
            cpu.RunFrames(frame);
        }

        public override byte Memory(int address) => cpu.Ram((ushort)address);

        public override Func<int, byte> TransferMemory(int transfer)
        {
            var ram = cpu.OamDmaTransfers[transfer].RamSnapshot;
            return address => ram[address & 0x07FF];
        }

        public override IReadOnlyList<byte> TransferSource(int transfer) => cpu.OamDmaTransfers[transfer].SourceSnapshot;

        public override (int X, int Y) PublishedCamera(Func<int, byte> memory) => (
            memory(build.RamAddress("camera.X")) | (memory(build.RamAddress("camera.XHigh")) << 8),
            (memory(build.RamAddress("camera.Y")) | (memory(build.RamAddress("camera.YHigh")) << 8)) + ImageStartY);

        public override int Oam(int offset) => cpu.Oam((byte)offset);

        // A signed draw hides a piece past a screen edge.
        public override bool OnScreen(int x, int y) => x is >= 0 and < 256 && y is >= 0 and < 240;

        public override IEnumerable<int> PieceOam(ActorProjectilePiece piece, int tile, (int X, int Y)? shownAt) =>
            [((shownAt?.Y - 1) ?? 239) & 0xFF, tile, piece.Palette, (shownAt?.X ?? piece.XOffset) & 0xFF];

        public override bool PieceVisible(int[] oam) => oam[0] < 239;

        public override IReadOnlyList<FunctionalBackgroundObservation> ShownBackground((int X, int Y) camera) =>
            Cells(camera, (location, address) => new FunctionalBackgroundObservation(location, cpu.PpuVram(address), PaletteIdentity(cpu.PpuVram, address)));

        public override IReadOnlyList<FunctionalBackgroundExpectation> ExpectedBackground((int X, int Y) camera) =>
            Cells(camera, (location, address) => new FunctionalBackgroundExpectation(location, program.BackgroundImage.NameTables[address - 0x2000], PaletteIdentity(ProgramByte, address)));

        public override IReadOnlyList<FunctionalVideoWriteObservation> TakeVideoWrites()
        {
            var writes = cpu.PpuWrites.Skip(processedPpuWrites)
                .Where(write => write.Register is 0x2000 or 0x2005 or 0x2006 or 0x2007)
                .Select(write =>
                {
                    var timing = Timing(write.Cycle, write.RenderingEnabled);
                    return new FunctionalVideoWriteObservation($"nes-ppu-${write.Register:X4}", write.VramAddress ?? write.Register, !cpu.IsUnsafe(write), timing);
                })
                .ToArray();
            processedPpuWrites = cpu.PpuWrites.Count;
            return writes;
        }

        public override IReadOnlyList<FunctionalOamWriteObservation> TakeOamWrites()
        {
            var writes = cpu.OamWrites.Skip(processedOamWrites)
                .Select(write =>
                {
                    var timing = Timing(write.Cycle, write.RenderingEnabled);
                    return new FunctionalOamWriteObservation(write.Address, !cpu.IsUnsafe(write), timing);
                })
                .ToArray();
            processedOamWrites = cpu.OamWrites.Count;
            return writes;
        }

        private FunctionalWriteTimingObservation Timing(long cycle, bool renderingEnabled)
        {
            var timing = cpu.PpuTiming(cycle, renderingEnabled);
            return new(cycle, timing.Scanline, timing.Dot, timing.Phase, renderingEnabled);
        }

        private byte ProgramByte(ushort address) => address >= 0x3F00
            ? program.BackgroundImage.PaletteRam[(address - 0x3F00) & 0x1F]
            : program.BackgroundImage.NameTables[address - 0x2000];

        // The name-table cells on the screen under this camera, with their PPU address.
        private T[] Cells<T>((int X, int Y) camera, Func<string, ushort, T> cell)
        {
            var width = camera.X % 8 == 0 ? 32 : 33;
            return Enumerable.Range(0, 30)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    cell($"screen:{x:D2},{y:D2}", BackgroundAddress((camera.X / 8) + x, ((camera.Y - ImageStartY) / 8) + y))))
                .ToArray();
        }

        private static int PaletteIdentity(Func<ushort, byte> read, ushort tileAddress)
        {
            var offset = tileAddress - 0x2000;
            var table = offset / 0x400;
            var within = offset % 0x400;
            var row = within / 32;
            var column = within % 32;
            var attributeAddress = (ushort)(0x2000 + (table * 0x400) + 0x3C0 + (row / 4 * 8) + (column / 4));
            var shift = ((row & 2) != 0 ? 4 : 0) + ((column & 2) != 0 ? 2 : 0);
            var slot = (read(attributeAddress) >> shift) & 3;
            var colors = Enumerable.Range(0, 4).Select(index => (int)read((ushort)(0x3F00 + (slot * 4) + index))).ToArray();
            return slot | colors[0] << 2 | colors[1] << 8 | colors[2] << 14 | colors[3] << 20;
        }

        private static ushort BackgroundAddress(int x, int y)
        {
            x = ((x % 64) + 64) % 64;
            y = ((y % 60) + 60) % 60;
            return (ushort)(0x2000 + (y / 30 * 0x800) + (x / 32 * 0x400) + (y % 30 * 32) + (x % 32));
        }
    }
}
