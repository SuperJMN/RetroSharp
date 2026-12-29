namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.TestSupport.Portable2DTestLibrary;

/// <summary>
/// The Master System, or the Game Gear, for the scenarios every target project runs
/// (<see cref="ITargetUnderTest"/>): a program runs on <see cref="MasterSystemTestMachine"/> a whole
/// frame at a time. The backend reports no segments or frame cost, so a build's size is its flat image
/// (<see cref="MasterSystemCodegenRun.FlatProgramBytes"/>), or for a banked ROM the bytes its code map places, and its
/// CPU work is unknown. What no Master System test reads yet throws, and the change that first runs
/// a scenario reading it adds it with that test.
/// </summary>
internal sealed class MasterSystemUnderTest(MasterSystemProfile profile) : ITargetUnderTest
{
    // A value a program sets in a frame's work shows by the next frame or two; a program that
    // computes before it sets one, such as a language test's checks, can take some frames more.
    private const int FramesToReachAValue = 120;

    public static MasterSystemUnderTest MasterSystem { get; } = new(MasterSystemProfile.MasterSystem);

    public static MasterSystemUnderTest GameGear { get; } = new(MasterSystemProfile.GameGear);

    public string Name => profile.DisplayName;

    public string Id => profile.Id;

    public int ScreenWidth => profile.Capabilities.ScreenPixels.Width;

    public int ScreenHeight => profile.Capabilities.ScreenPixels.Height;

    // The SAT keeps x as an unsigned byte, and the program never shifts sprites left (register 0 bit 3); the Game Gear's
    // window lies inside the picture, so a sprite shows past its left edge in part.
    public int LeftmostSpriteX => Math.Max(-7, -profile.WindowX);

    public bool MirrorsSpritesInTable => false;

    public bool TakesSpriteEntriesAsDrawsRun => true;

    public int SpritePaletteSlots => profile.Capabilities.SpritePaletteSlots;

    // The unbanked 32 KiB cartridge, without the mapper.
    public int SmallRomBytes => 0x8000;

    public TargetIntrinsicCatalog Intrinsics => profile.Intrinsics;

    public int ExpectedSpriteColor(byte r, byte g, byte b) =>
        profile.CramFromIdentity(profile.ColorPalette.Nearest(new RetroSharp.Sdk.Portable2D.PaletteRgb(r, g, b)).Id);

    // A compile reads no build size, so a banked ROM compiles too.
    public byte[] Compile(SdkProjectSources source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null) =>
        ForThisMachine(CompileWithReport(source, baseDirectory, libraries, plugins).Rom);

    public byte[] CompileWithoutSdkPlugins(string source, SdkLibraryRegistry libraries, IReadOnlyList<string> imports) =>
        ForThisMachine(MasterSystemRomCompiler.CompileSource(
            source,
            sdkLibraryRegistry: libraries,
            sdkLibraryImports: imports,
            sdkPluginRegistry: SdkPluginRegistry.Empty,
            profile: profile));

    public TargetBuild Build(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null, string? romFileName = null) =>
        Of(CompileWithReport(source, baseDirectory, libraries, plugins), romFileName);

    public ProgramSyntax Lower(string source, string? baseDirectory = null) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            profile.Intrinsics,
            profile.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = RegistryOrDefault(null),
            LibraryImports = ImportsFor(null, null),
            PluginRegistry = WithPortable2D(null),
        }).LoweredProgram;

    public IReadOnlyCollection<string> CalledFunctions(string source) =>
        ITargetUnderTest.SharedBodyNames(CompileWithReport(source, null, null, null).SharedBodies);

    public ProgramRun Run(TargetBuild build) => new Machine(Name, profile, build.Rom, build.Variables, build.Symbols);

    public ProgramRun Run(TargetBuild build, byte[] battery) => new Machine(Name, profile, build.Rom, build.Variables, build.Symbols, battery);

    /// <summary>Powers on a compiled program whose size no test reads, banked or not, stopped before its first instruction.</summary>
    internal ProgramRun Run(MasterSystemCompileResult compiled) =>
        new Machine(Name, profile, ForThisMachine(compiled.Rom), VariablesOf(compiled), MasterSystemSymbolFileProjection.Serialize(compiled));

    /// <summary>The address of a symbol of the run's build, such as a library RAM block's field (<c>camera.XLow</c>).</summary>
    internal static ushort SymbolAddress(ProgramRun run, string name) => ((Machine)run).SymbolAddress(name);

    // A run reads no build size, so a banked ROM runs too.
    public ProgramRun Run(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null)
    {
        var compiled = CompileWithReport(source, baseDirectory, libraries, null);
        return Run(compiled);
    }

    public void AssertIdleVideoSafe(byte[] rom) => throw NotReadYet(nameof(AssertIdleVideoSafe));

    /// <summary>
    /// The background the program's screen shows, a CRAM value a pixel, without the sprites: the name table's cells
    /// under the VDP's scroll, on the Game Gear those of the LCD's window.
    /// </summary>
    internal IReadOnlyList<int> ShownBackground(ProgramRun run)
    {
        var machine = ((Machine)run).machine;
        var vram = machine.Vram(0, 0x4000);
        var colors = run.ShownColors;
        var (scrollX, scrollY) = (run.ShownScrollX, run.ShownScrollY);
        var pixels = new int[ScreenWidth * ScreenHeight];
        for (var pixel = 0; pixel < pixels.Length; pixel++)
        {
            var (x, y) = NameTablePixel(pixel % ScreenWidth, pixel / ScreenWidth, scrollX, scrollY);
            var cell = 0x3800 + (((y / 8 * 32) + (x / 8)) * 2);
            var entry = vram[cell] | vram[cell + 1] << 8;
            var row = ((entry & 0x1FF) * 32) + (((entry & 0x400) != 0 ? 7 - (y & 7) : y & 7) * 4);
            var bit = (entry & 0x200) != 0 ? x & 7 : 7 - (x & 7);
            var index = Enumerable.Range(0, 4).Sum(plane => (vram[row + plane] >> bit & 1) << plane);
            pixels[pixel] = colors[((entry & 0x800) != 0 ? 16 : 0) + index];
        }

        return pixels;
    }

    /// <summary>
    /// The name table entry under the top-left pixel of each cell of the program's screen, row by row, as
    /// <see cref="ShownBackground"/> finds it under the VDP's scroll: what a test of text printed at screen cells reads.
    /// </summary>
    internal IReadOnlyList<int> ShownCells(ProgramRun run)
    {
        var cells = run.BackgroundCells;
        var (scrollX, scrollY) = (run.ShownScrollX, run.ShownScrollY);
        return
        [
            .. from row in Enumerable.Range(0, ScreenHeight / 8)
               from column in Enumerable.Range(0, ScreenWidth / 8)
               let pixel = NameTablePixel(column * 8, row * 8, scrollX, scrollY)
               select cells[(pixel.Y / 8 * 32) + (pixel.X / 8)],
        ];
    }

    // The name table's pixel the screen's pixel (x, y) shows under the scroll registers: on the Game Gear the LCD's
    // window starts inside the VDP's image.
    private (int X, int Y) NameTablePixel(int x, int y, int scrollX, int scrollY) =>
        ((profile.WindowX + x - scrollX) & 0xFF, (profile.WindowY + y + scrollY) % 224);

    private static NotSupportedException NotReadYet(string member, string? issue = null) =>
        new($"No Master System test reads {member} yet{(issue is null ? "" : $" ({issue} needs it)")}: add it with the first test that does.");

    private MasterSystemCompileResult CompileWithReport(SdkProjectSources source, string? baseDirectory, SdkLibraryRegistry? libraries, SdkPluginRegistry? plugins) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            baseDirectory,
            RegistryOrDefault(libraries),
            ImportsFor(libraries, null),
            WithPortable2D(plugins),
            profile: profile);

    // The header's region nibble names the machine the ROM is for: a build for the other one would
    // test the wrong machine.
    internal TargetBuild Of(MasterSystemCompileResult compiled, string? romFileName = null) =>
        new TargetBuild(
            ForThisMachine(compiled.Rom),
            VariablesOf(compiled),
            null,
            MasterSystemCodegenRun.FlatProgramBytes(compiled.Rom)
                ?? compiled.CodeMap?.OwnerRuns.Sum(run => run.Length)
                ?? throw new NotSupportedException($"The {Name} build placed no code, so the size of its banked ROM is unknown."))
        {
            Warnings = [.. compiled.Warnings.Select(warning => warning.Message)],
            ReportSections = compiled.ExtensionSections,
            Symbols = MasterSystemSymbolFileProjection.Serialize(compiled),
        }.WithSidecars(
            profile.Id,
            romFileName ?? "test." + profile.Id,
            MasterSystemSymbolFileProjection.Regions,
            () => MasterSystemSymbolFileProjection.Symbols(compiled),
            compiled.TrackedStorage,
            compiled.Sidecars,
            compiled.LibraryStorage);

    private byte[] ForThisMachine(byte[] rom) =>
        rom[0x7FFF] >> 4 == profile.Region >> 4
            ? rom
            : throw new InvalidOperationException($"The ROM's header region is {rom[0x7FFF] >> 4:X}: the build is not for the {Name}.");

    private static IReadOnlyList<CodegenVariable> VariablesOf(MasterSystemCompileResult compiled) =>
        [.. compiled.UserVariables.Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))];

    // The debugger symbols of the build (MasterSystemSymbolFileProjection) give the library RAM's addresses.
    private sealed class Machine(string target, MasterSystemProfile profile, byte[] rom, IEnumerable<CodegenVariable> variables, string symbolText, byte[]? battery = null)
        : ProgramRun(target, rom, variables)
    {
        private readonly IReadOnlyDictionary<string, DebuggerSymbol> symbols = SymbolFileProjection.ParseSymbols(symbolText);
        internal readonly MasterSystemTestMachine machine = Watching(new(rom, profile.IsGameGear, battery));
        private readonly HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<IReadOnlyList<ShownCell>> tables = [];
        private readonly List<string> unsafeWrites = [];
        private int frames;
        private uint[]? screen;

        public override ISet<string> Held => held;

        public override int Resets => machine.ResetCount;

        public override int ByteAt(int address) => machine.Peek((ushort)address);

        public override void SetByteAt(int address, int value) => machine.Poke((ushort)address, (byte)value);

        // Every cartridge of the Sega mapper has its RAM; a program that never saves leaves it as the emulator starts it.
        public override byte[]? Battery => machine.CartridgeRam;

        public override IReadOnlyList<(int Place, int Value)> BatteryWrites => machine.CartridgeRamWrites;

        public override int StackDepth => throw NotReadYet(nameof(StackDepth));

        public override int Writes(RuntimeByte cell) => throw NotReadYet(nameof(Writes));

        public override int NoteStarts => throw NotReadYet(nameof(NoteStarts));

        // The VDP's horizontal and vertical scroll, registers 8 and 9.
        public override int ShownScrollX => machine.VdpRegister(8);

        public override int ShownScrollY => machine.VdpRegister(9);

        // The name table's 32 by 28 cells, a little-endian word each, at 0x3800.
        public override IReadOnlyList<int> BackgroundCells => [.. machine.Vram(0x3800, 0x700).Chunk(2).Select(cell => cell[0] | cell[1] << 8)];

        // The machine's picture is the screen the player sees: the Game Gear's 160 by 144 window, the Master System's whole frame.
        public override uint ScreenPixel(int x, int y) =>
            (screen ??= machine.ScreenPixels())[(y * profile.Capabilities.ScreenPixels.Width) + x];

        public override bool DisplayOn => machine.DisplayEnabled;

        // CRAM: a byte of 2-bit components on the Master System, a little-endian word of 4-bit ones on the Game Gear.
        public override IReadOnlyList<int> ShownColors => profile.IsGameGear
            ? [.. machine.Cram(0, 64).Chunk(2).Select(word => (word[0] | word[1] << 8) & White)]
            : [.. machine.Cram(0, 32).Select(color => color & White)];

        public override int Black => 0;

        public override int White => profile.IsGameGear ? 0x0FFF : 0x3F;

        public override bool BackdropIsLight
        {
            get
            {
                var pixel = ScreenPixel(2, 2);
                return ((pixel >> 16 & 0xFF) + (pixel >> 8 & 0xFF) + (pixel & 0xFF)) / 3 >= 0xC0;
            }
        }

        public override int CameraTargetX => MasterSystemSampleObservation.Word(machine, SymbolAddress("camera.TargetXLow"));

        internal ushort SymbolAddress(string name) => checked((ushort)symbols[name].Address);

        // The VDP has no sprite DMA: the program publishes its sprites by uploading the SAT in the vertical blank,
        // which a frame has done by the time it ends at the first active line, so each frame's end gives a table.
        public override IReadOnlyList<IReadOnlyList<ShownCell>> PublishedSprites => tables;

        public override IReadOnlyList<ShownCell> ShownSprites => tables[^1];

        public override byte[] SpritePatternBytes(int tile) => machine.Vram(tile * 32, 32);

        public override IReadOnlyList<int> ShownSpritePalette => [.. ShownColors.Skip(16)];

        public override int SpritePixelColor(ShownCell cell, int localX, int localY)
        {
            var px = cell.FlipX ? 7 - localX : localX;
            var py = cell.FlipY ? 7 - localY : localY;
            var tile = SpritePatternBytes(cell.Tile);
            var entry = 0;
            for (var plane = 0; plane < 4; plane++)
            {
                entry |= ((tile[(py * 4) + plane] >> (7 - px)) & 1) << plane;
            }

            return entry == 0 ? -1 : ShownColors[16 + entry];
        }

        public override void RunFrames(int frame)
        {
            while (frames < frame)
            {
                RunFrame();
            }
        }

        public override void AssertVideoSafe()
        {
            Assert.True(unsafeWrites.Count == 0, $"{Target} wrote {string.Join(", ", unsafeWrites.Take(4))} with the display on.");
        }

        public override void RunUntilExecuting(DebuggerSymbol symbol) =>
            Assert.True(
                machine.RunUntilExecuting(checked((ushort)symbol.Address), symbol.Bank, FramesToReachAnInstruction),
                $"{Target} never executed ${symbol.Address:X4} in {FramesToReachAnInstruction} frames.");

        protected override void RunUntilByte(int address, byte value)
        {
            for (var attempt = 0; machine.Peek((ushort)address) != value && attempt < FramesToReachAValue; attempt++)
            {
                RunFrame();
            }
        }

        protected override IEnumerable<int> WorkRam => throw NotReadYet(nameof(WorkRam));

        private static MasterSystemTestMachine Watching(MasterSystemTestMachine machine)
        {
            machine.WatchVideoRegisterWrites();
            machine.WatchCartridgeRamWrites();
            return machine;
        }

        private void RunFrame()
        {
            machine.Held.Clear();
            machine.Held.UnionWith(held.Select(MasterSystemSampleObservation.PadButton));
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            screen = null;
            frames++;
            // Each write is judged by the display as the frame's earlier register 1 writes left it: a scene activation
            // that begins on an active line turns the display off there before it writes the name table (#4920).
            unsafeWrites.AddRange(MasterSystemVideoWriteSafety.InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn)
                .Where(judged => !MasterSystemVideoWriteSafety.IsSafe(judged.Write, judged.DisplayOn))
                .Select(judged => $"{judged.Write.Space} ${judged.Write.Address:X4} on line {judged.Write.Scanline}"));
            tables.Add(Table());
        }

        // The SAT's sprites in the program's screen pixels, read as the frame ends: on the Game Gear the LCD
        // window's offset is taken away.
        private IReadOnlyList<ShownCell> Table()
        {
            var screen = profile.Capabilities.ScreenPixels;
            bool Blank(int tile) => machine.Vram(tile * 32, 32).All(value => value == 0);
            return [.. MasterSystemSampleObservation.SatSprites(machine).SelectMany(sprite => Cells(
                sprite.Slot, sprite.X - profile.WindowX, sprite.Y - profile.WindowY, false, false,
                [sprite.Tile], Blank, screen.Width, screen.Height))];
        }
    }
}
