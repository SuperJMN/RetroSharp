extern alias targetNes;

namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The NES for the scenarios every target project runs (<see cref="ITargetUnderTest"/>): a program
/// runs on <see cref="NesTestCpu"/>, whose power-on counts as its first reset, and a video write is
/// safe only in vertical blank or with rendering off.
/// </summary>
internal sealed class NesUnderTest : ITargetUnderTest
{
    // A value a program sets in a frame's work shows by the end of the next frame or two; a program
    // that computes before it sets one, such as a language test's checks, can take some hundred frames, and a
    // camera test that waits out three world activations some thousand.
    private const int FramesToReachAValue = 3_000;

    public static NesUnderTest Instance { get; } = new();

    public string Name => "NES";

    public string Id => "nes";

    public int ScreenWidth => 256;

    public int ScreenHeight => 240;

    // OAM keeps x as an unsigned byte, so a sprite cannot start left of the screen.
    public int LeftmostSpriteX => 0;

    public bool MirrorsSpritesInTable => true;

    public bool TakesSpriteEntriesAsDrawsRun => false;

    public int SpritePaletteSlots => 4;

    public int SmallRomBytes => 49152;

    public TargetIntrinsicCatalog Intrinsics => NesTarget.Intrinsics;

    public int ExpectedSpriteColor(byte r, byte g, byte b) =>
        NesPalette.HardwarePalette.Nearest(new RetroSharp.Sdk.Portable2D.PaletteRgb(r, g, b)).Id;

    public byte[] Compile(SdkProjectSources source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null) =>
        ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory, sdkLibraryRegistry: libraries, sdkPluginRegistry: plugins);

    public byte[] CompileWithoutSdkPlugins(string source, SdkLibraryRegistry libraries, IReadOnlyList<string> imports) =>
        targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            sdkLibraryRegistry: libraries,
            sdkLibraryImports: imports,
            sdkPluginRegistry: SdkPluginRegistry.Empty).Rom;

    public TargetBuild Build(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null, string? romFileName = null)
        => Of(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, baseDirectory, sdkLibraryRegistry: libraries, sdkPluginRegistry: plugins), romFileName);

    /// <summary>The build a compile with its report gives, as the shared tests see it.</summary>
    internal static TargetBuild Of(NesRomBuildResult build, string? romFileName = null) =>
        new TargetBuild(
            build.Rom,
            [.. build.Report.UserVariables.Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))],
            build.Report.CpuWork.KnownUpper,
            build.Report.Segments.Sum(segment => segment.Length))
        {
            Warnings = [.. build.Report.PerformanceWarnings.Select(warning => warning.Message)],
            ReportSections = build.Report.ExtensionSections,
            Symbols = targetNes::RetroSharp.NES.NesSymbolFileProjection.Serialize(build),
            SavePartition = build.Report.PrgRam?.Regions.FirstOrDefault(region => region.Name == "save") is { } saveRegion
                ? (saveRegion.Start - targetNes::RetroSharp.NES.NesBatteryRam.Start, saveRegion.Bytes)
                : null,
        }.WithSidecars(
            "nes",
            romFileName ?? "test.nes",
            targetNes::RetroSharp.NES.NesSymbolFileProjection.RegionsFor(build),
            () => targetNes::RetroSharp.NES.NesSymbolFileProjection.Symbols(build),
            build.TrackedStorage,
            build.Sidecars,
            build.LibraryStorage);

    public ProgramSyntax Lower(string source, string? baseDirectory = null) =>
        ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, baseDirectory, null, null, null)
            .FrontendProgram.LoweredProgram;

    public IReadOnlyCollection<string> CalledFunctions(string source) =>
        ITargetUnderTest.SharedBodyNames(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source).Report.SharedBodies);

    public ProgramRun Run(TargetBuild build) => new Machine(Name, build.Rom, build.Variables, build.Symbols);

    public ProgramRun Run(TargetBuild build, byte[] battery) => new Machine(Name, build.Rom, build.Variables, build.Symbols, battery);

    /// <summary>The address of a symbol of the run's build, such as a library RAM field's.</summary>
    internal static ushort SymbolAddress(ProgramRun run, string name) => ((Machine)run).SymbolAddress(name);

    /// <summary>A byte of the run's camera state, by its field name.</summary>
    internal static int CameraByte(ProgramRun run, string field) => run.ByteAt(SymbolAddress(run, $"camera.{field}"));

    /// <summary>Where the run's camera stands, its X and Y words: the origin in a program without a camera.</summary>
    internal static (int X, int Y) Camera(ProgramRun run) =>
        ((Machine)run).HasSymbol("camera.X")
            ? (CameraByte(run, "X") | (CameraByte(run, "XHigh") << 8), CameraByte(run, "Y") | (CameraByte(run, "YHigh") << 8))
            : (0, 0);

    public void AssertIdleVideoSafe(byte[] rom)
    {
        var observation = NesVideoSafeObserver.Observe(rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
    }

    /// <summary>The test CPU a run of this target runs on, for what only the NES shows its own way.</summary>
    internal static NesTestCpu Cpu(ProgramRun run) => ((Machine)run).cpu;

    private sealed class Machine : ProgramRun
    {
        internal readonly NesTestCpu cpu;
        private readonly IReadOnlyDictionary<string, DebuggerSymbol> symbols;

        public Machine(string target, byte[] rom, IEnumerable<CodegenVariable> variables, string? symbolText = null, byte[]? battery = null)
            : base(target, rom, variables)
        {
            symbols = symbolText is not null
                ? SymbolFileProjection.ParseSymbols(symbolText)
                : new Dictionary<string, DebuggerSymbol>(StringComparer.Ordinal);
            cpu = new NesTestCpu(rom, battery);
            foreach (var cell in Enum.GetValues<RuntimeByte>())
            {
                if (Address(cell) is { } address)
                {
                    cpu.TracedRamBytes.Add((ushort)address);
                }
            }
        }

        public override ISet<string> Held => cpu.Held;

        internal ushort SymbolAddress(string name) => checked((ushort)symbols[name].Address);

        internal bool HasSymbol(string name) => symbols.ContainsKey(name);

        public override int Resets => Math.Max(0, cpu.ResetCount - 1);

        public override int ByteAt(int address) => cpu.Ram((ushort)address);

        public override void SetByteAt(int address, int value) => cpu.SetRam((ushort)address, (byte)value);

        public override byte[]? Battery => cpu.Battery;

        public override IReadOnlyList<(int Place, int Value)> BatteryWrites => cpu.CartridgeRamWrites;

        // The 6502 stack pointer starts at the top of page 1.
        public override int StackDepth => 0xFF - cpu.StackPointer;

        public override int Writes(RuntimeByte cell) => cpu.RamByteWrites.Count(write => write.Address == Address(cell));

        // $4003, whose write restarts the note.
        public override int NoteStarts => cpu.ApuWrites.Count(write => write.Register == 0x4003);

        public override int ShownScrollX => cpu.ScrollX;

        public override int ShownScrollY => cpu.ScrollY;

        // The four name tables with their attributes.
        public override IReadOnlyList<int> BackgroundCells => [.. Enumerable.Range(0x2000, 0x1000).Select(address => (int)cpu.PpuVram((ushort)address))];

        public override uint ScreenPixel(int x, int y) => cpu.BackgroundColor(x, y);

        public override uint ScreenRgb(int x, int y) => (uint)NesPalette.Rgb((byte)ScreenPixel(x, y)).Key;

        // A NES color is light from the third row of the palette on, but for its black and gray-black columns.
        public override bool BackdropIsLight => cpu.BackgroundColor(2, 2) is var color && (color & 0x30) >= 0x20 && (color & 0x0F) < 0x0D;

        public override bool DisplayOn => cpu.RenderingEnabled;

        // The palette's 32 entries, $3F00 on; $0F is black and $30 white.
        public override IReadOnlyList<int> ShownColors => [.. Enumerable.Range(0x3F00, 32).Select(address => cpu.PpuVram((ushort)address) & 0x3F)];

        public override int Black => 0x0F;

        public override int White => 0x30;

        public override int CameraTargetX => Camera(this).X;

        public override IReadOnlyList<IReadOnlyList<ShownCell>> PublishedSprites => [.. cpu.OamDmaTransfers.Select(Table)];

        public override IReadOnlyList<ShownCell> ShownSprites => Table(cpu.OamDmaTransfers[^1]);

        public override byte[] SpritePatternBytes(int tile) =>
            [.. Enumerable.Range(tile * 16, 16).Select(address => cpu.PpuVram((ushort)address))];

        public override IReadOnlyList<int> ShownSpritePalette => [.. Enumerable.Range(0x3F10, 16).Select(address => cpu.PpuVram((ushort)address) & 0x3F)];

        public override int SpritePixelColor(ShownCell cell, int localX, int localY)
        {
            var px = cell.FlipX ? 7 - localX : localX;
            var py = cell.FlipY ? 7 - localY : localY;
            var tile = SpritePatternBytes(cell.Tile);
            var lo = (tile[py] >> (7 - px)) & 1;
            var hi = (tile[py + 8] >> (7 - px)) & 1;
            var entry = lo | (hi << 1);
            if (entry == 0)
            {
                return -1;
            }

            var slot = cpu.OamDmaTransfers[^1].SourceSnapshot[(cell.Slot * 4) + 2] & 0x03;
            return cpu.PpuVram((ushort)(0x3F10 + (slot * 4) + entry)) & 0x3F;
        }

        public override void RunFrames(int frame) => cpu.RunFrames(frame);

        public override void AssertVideoSafe()
        {
            Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        }

        protected override IEnumerable<int> WorkRam =>
            cpu.HasPrgRam && cpu.Battery is null
                ? Enumerable.Range(0, 0x800).Concat(Enumerable.Range(0x6000, 0x2000))
                : cpu.IsNes2PrgRam
                    ? Enumerable.Range(0, 0x800).Concat(Enumerable.Range(0x6800, 0x1800))
                    : Enumerable.Range(0, 0x800);

        // OAM keeps y - 1, the tile, the attributes, whose bits 6 and 7 mirror the sprite, and x. PPUCTRL
        // bit 3 picks the pattern table of the 8x8 sprites. A cell's tile counts the 16-byte patterns of both
        // tables, from $0000.
        private IReadOnlyList<ShownCell> Table(NesOamDmaTransfer transfer)
        {
            var oam = transfer.SourceSnapshot;
            Assert.True((transfer.PpuControl & 0x20) == 0, "The NES runs 8x16 sprites; the reader reads 8x8 only. The change that makes the compiler pick them adds that reading with its test.");
            var table = (transfer.PpuControl & 0x08) != 0 ? 0x100 : 0;
            bool Blank(int pattern) => Enumerable.Range(pattern * 16, 16).All(address => cpu.PpuVram((ushort)address) == 0);
            return [.. Enumerable.Range(0, 64).SelectMany(slot =>
            {
                var tile = oam[(slot * 4) + 1];
                var attributes = oam[(slot * 4) + 2];
                return Cells(
                    slot, oam[(slot * 4) + 3], oam[slot * 4] + 1, (attributes & 0x40) != 0, (attributes & 0x80) != 0,
                    [table + tile], Blank, 256, 240);
            })];
        }

        // A banked address runs with its 8 KiB PRG bank mapped where it lies.
        public override void RunUntilExecuting(DebuggerSymbol symbol)
        {
            var end = cpu.PhysicalFrames + FramesToReachAnInstruction;
            while (cpu.ProgramCounter != symbol.Address || (symbol.Bank is { } bank && cpu.PrgBankAt(checked((ushort)symbol.Address)) != bank))
            {
                Assert.True(cpu.PhysicalFrames < end, $"{Target} never executed ${symbol.Address:X4} in {FramesToReachAnInstruction} frames.");
                cpu.StepInstruction();
            }
        }

        protected override void RunUntilByte(int address, byte value)
        {
            for (var attempts = 0; cpu.Ram((ushort)address) != value && attempts < FramesToReachAValue; attempts++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }
        }
    }
}
