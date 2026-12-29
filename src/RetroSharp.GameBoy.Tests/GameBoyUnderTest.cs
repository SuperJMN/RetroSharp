extern alias targetGameBoy;

namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Game Boy for the scenarios every target project runs (<see cref="ITargetUnderTest"/>): a
/// program runs on <see cref="GameBoyTestCpu"/> with LY timed to the cycle and video writes outside
/// the blanking periods dropped, so an unsafe write is both recorded and visible.
/// </summary>
internal sealed class GameBoyUnderTest : ITargetUnderTest
{
    private const int IdleFrames = 76;

    public static GameBoyUnderTest Instance { get; } = new();

    public string Name => "Game Boy";

    public string Id => "gb";

    public int ScreenWidth => 160;

    public int ScreenHeight => 144;

    // OAM keeps x + 8, so a sprite whose x is -7 still shows its right column.
    public int LeftmostSpriteX => -7;

    public bool MirrorsSpritesInTable => true;

    public bool TakesSpriteEntriesAsDrawsRun => true;

    public int SpritePaletteSlots => 2;

    public int SmallRomBytes => 32768;

    public TargetIntrinsicCatalog Intrinsics => GameBoyTarget.Intrinsics;

    public int ExpectedSpriteColor(byte r, byte g, byte b) =>
        RetroSharp.Sdk.Portable2D.TargetColorPalette.Grayscale4.Nearest(new RetroSharp.Sdk.Portable2D.PaletteRgb(r, g, b)).Id;

    public byte[] Compile(SdkProjectSources source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory, sdkLibraryRegistry: libraries, sdkPluginRegistry: plugins);

    public byte[] CompileWithoutSdkPlugins(string source, SdkLibraryRegistry libraries, IReadOnlyList<string> imports) =>
        targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            sdkLibraryRegistry: libraries,
            sdkLibraryImports: imports,
            sdkPluginRegistry: SdkPluginRegistry.Empty).Rom;

    public TargetBuild Build(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null, string? romFileName = null)
        => Of(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory, sdkLibraryRegistry: libraries, sdkPluginRegistry: plugins), romFileName);

    /// <summary>The build a compile with its report gives, as the shared tests see it.</summary>
    internal static TargetBuild Of(GameBoyRomBuildResult build, string? romFileName = null) =>
        new TargetBuild(
            build.Rom,
            [.. build.Report.UserVariables.Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))],
            build.Report.CpuWork.KnownUpper,
            build.Report.Segments.Sum(segment => segment.Length))
        {
            Warnings = [.. build.Report.Warnings.Select(warning => warning.Message)],
            ReportSections = build.Report.ExtensionSections,
            Symbols = targetGameBoy::RetroSharp.GameBoy.GameBoySymbolFileProjection.Serialize(build),
        }.WithSidecars(
            "gb",
            romFileName ?? "test.gb",
            targetGameBoy::RetroSharp.GameBoy.GameBoySymbolFileProjection.Regions,
            () => targetGameBoy::RetroSharp.GameBoy.GameBoySymbolFileProjection.Symbols(build),
            build.TrackedStorage,
            build.Sidecars,
            build.LibraryStorage);

    public ProgramSyntax Lower(string source, string? baseDirectory = null) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = Portable2DTestLibrary.RegistryOrDefault(null),
            LibraryImports = Portable2DTestLibrary.ImportsFor(null, null),
            PluginRegistry = Portable2DTestLibrary.WithPortable2D(null),
        }).LoweredProgram;

    public IReadOnlyCollection<string> CalledFunctions(string source) =>
        ITargetUnderTest.SharedBodyNames(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source).Report.SharedBodies);

    public ProgramRun Run(TargetBuild build) => new Machine(Name, build.Rom, build.Variables, build.Symbols);

    internal static GameBoyTestCpu Cpu(ProgramRun run) => ((Machine)run).Cpu;

    internal static ushort SymbolAddress(ProgramRun run, string name) => ((Machine)run).SymbolAddress(name);

    public ProgramRun Run(TargetBuild build, byte[] battery) => new Machine(Name, build.Rom, build.Variables, build.Symbols, battery);

    public void AssertIdleVideoSafe(byte[] rom)
    {
        var idle = new Machine(Name, rom, []);
        idle.RunFrames(IdleFrames);
        idle.AssertVideoSafe();
        Assert.Equal(0, idle.Resets);
    }

    private sealed class Machine : ProgramRun
    {
        private readonly GameBoyTestCpu cpu;
        private readonly IReadOnlyDictionary<string, DebuggerSymbol> symbols;

        public Machine(string target, byte[] rom, IEnumerable<CodegenVariable> variables, string? symbolText = null, byte[]? battery = null)
            : base(target, rom, variables)
        {
            symbols = symbolText is not null
                ? SymbolFileProjection.ParseSymbols(symbolText)
                : new Dictionary<string, DebuggerSymbol>(StringComparer.Ordinal);
            cpu = new GameBoyTestCpu(rom, battery) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            foreach (var cell in Enum.GetValues<RuntimeByte>())
            {
                if (Address(cell) is { } address)
                {
                    cpu.TracedWramBytes.Add((ushort)address);
                }
            }
        }

        public override ISet<string> Held => cpu.Held;

        internal GameBoyTestCpu Cpu => cpu;

        internal ushort SymbolAddress(string name) => checked((ushort)symbols[name].Address);

        public override int Resets => cpu.ResetCount;

        public override int ByteAt(int address) => cpu.Wram((ushort)address);

        public override Func<int, int>? BusReader => address => cpu.Peek((ushort)address);

        public override byte[]? Battery => cpu.Battery;

        public override IReadOnlyList<(int Place, int Value)> BatteryWrites => cpu.CartridgeRamWrites;

        public override void SetByteAt(int address, int value) => cpu.SetWram((ushort)address, (byte)value);

        public override int StackDepth => GameBoyRuntimeMemoryLayout.InitialStackPointer - cpu.StackPointer;

        public override int Writes(RuntimeByte cell) => cpu.WramByteWrites.Count(write => write.Address == Address(cell));

        // NR14 with its trigger bit.
        public override int NoteStarts => cpu.ApuWrites.Count(write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);

        // SCX.
        public override int ShownScrollX => cpu.IoRegister(0xFF43);

        // SCY.
        public override int ShownScrollY => cpu.IoRegister(0xFF42);

        // Both tile maps.
        public override IReadOnlyList<int> BackgroundCells => [.. Enumerable.Range(0x9800, 0x800).Select(address => (int)cpu.Vram((ushort)address))];

        public override uint ScreenPixel(int x, int y) => cpu.ShownBackgroundShade(x, y);

        public override uint ScreenRgb(int x, int y) => (3 - ScreenPixel(x, y)) * 0x555555;

        // Shade 0 is the lightest.
        public override bool BackdropIsLight => cpu.BackgroundShade(2, 2) == 0;

        public override bool DisplayOn => (cpu.IoRegister(0xFF40) & 0x80) != 0;

        // BGP, OBP0 and OBP1: shade 3 is black, shade 0 white.
        public override IReadOnlyList<int> ShownColors => [cpu.IoRegister(0xFF47), cpu.IoRegister(0xFF48), cpu.IoRegister(0xFF49)];

        public override int Black => 0xFF;

        public override int White => 0x00;

        public override int CameraTargetX =>
            cpu.Wram(SymbolAddress("camera.SetPositionTarget")) | cpu.Wram(SymbolAddress("camera.SetPositionTargetHigh")) << 8;

        public override IReadOnlyList<IReadOnlyList<ShownCell>> PublishedSprites =>
            [.. cpu.OamDmaTransfers.Select(transfer => Table(transfer.SourceSnapshot))];

        public override IReadOnlyList<ShownCell> ShownSprites => Table(cpu.OamDmaTransfers[^1].SourceSnapshot);

        public override byte[] SpritePatternBytes(int tile) =>
            [.. Enumerable.Range(0x8000 + (tile * 16), 16).Select(address => cpu.Vram((ushort)address))];

        public override IReadOnlyList<int> ShownSpritePalette => [cpu.IoRegister(0xFF48), cpu.IoRegister(0xFF49)];

        public override int SpritePixelColor(ShownCell cell, int localX, int localY)
        {
            var px = cell.FlipX ? 7 - localX : localX;
            var py = cell.FlipY ? 7 - localY : localY;
            var tile = SpritePatternBytes(cell.Tile);
            var lo = (tile[py * 2] >> (7 - px)) & 1;
            var hi = (tile[(py * 2) + 1] >> (7 - px)) & 1;
            var entry = lo | (hi << 1);
            if (entry == 0)
            {
                return -1;
            }

            var attrs = cpu.OamDmaTransfers[^1].SourceSnapshot[(cell.Slot * 4) + 3];
            var obp = cpu.IoRegister((ushort)((attrs & 0x10) != 0 ? 0xFF49 : 0xFF48));
            return (obp >> (entry * 2)) & 0x03;
        }

        public override void RunFrames(int frame) => cpu.RunFrames(frame);

        public override void AssertVideoSafe()
        {
            Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        }

        protected override void RunUntilByte(int address, byte value) => cpu.RunUntilWramEquals((ushort)address, value);

        // A banked address runs with its bank switched into $4000-$7FFF.
        public override void RunUntilExecuting(DebuggerSymbol symbol)
        {
            var end = cpu.Cycles + (FramesToReachAnInstruction * GameBoyTestCpu.DmgCyclesPerFrame);
            while (cpu.ProgramCounter != symbol.Address || (symbol.Bank is { } bank && cpu.CurrentRomBank != bank))
            {
                Assert.True(cpu.Cycles < end, $"{Target} never executed ${symbol.Address:X4} in {FramesToReachAnInstruction} frames.");
                cpu.StepInstruction();
            }
        }

        // OAM keeps y + 16, x + 8, the tile and the attributes, whose bits 5 and 6 mirror the sprite. With
        // LCDC bit 2 every sprite is 8x16: the even tile of its pair above the odd one. Tiles are at $8000.
        private IReadOnlyList<ShownCell> Table(byte[] oam)
        {
            var tall = (cpu.IoRegister(0xFF40) & 0x04) != 0;
            bool Blank(int tile) => Enumerable.Range(0x8000 + (tile * 16), 16).All(address => cpu.Vram((ushort)address) == 0);
            return [.. Enumerable.Range(0, 40).SelectMany(slot =>
            {
                var tile = oam[(slot * 4) + 2];
                var attributes = oam[(slot * 4) + 3];
                int[] tiles = tall ? [tile & 0xFE, tile | 1] : [tile];
                return Cells(
                    slot, oam[(slot * 4) + 1] - 8, oam[slot * 4] - 16, (attributes & 0x20) != 0, (attributes & 0x40) != 0,
                    tiles, Blank, 160, 144);
            })];
        }

        // Work RAM and the high RAM after the OAM DMA routine, where the runtime keeps its hottest bytes.
        protected override IEnumerable<int> WorkRam => Enumerable.Range(0xC000, 0x2000).Concat(Enumerable.Range(0xFF8A, 0xFFFF - 0xFF8A));
    }
}
