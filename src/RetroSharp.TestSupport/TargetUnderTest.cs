namespace RetroSharp.TestSupport;

using RetroSharp.AI.Host;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>The names a build gives the static fields of Portable2D's <c>Input</c>, its pad state.</summary>
internal static class InputState
{
    public const string Held = "RetroSharp_Portable2D_Input::held";
    public const string Previous = "RetroSharp_Portable2D_Input::previous";

    /// <summary>The hold count of the portable button with this ordinal, an element of <c>Input.holds</c>.</summary>
    public static string Hold(int button) => $"RetroSharp_Portable2D_Input::holds[{button}]";
}

/// <summary>A byte of the Portable2D library's state, at the address the build gives its static field.</summary>
internal enum RuntimeByte
{
    /// <summary>The buttons of the poll before it (<c>Input.previous</c>): one write per input snapshot.</summary>
    InputPrevious,
}

/// <summary>
/// An 8x8 cell of a sprite the screen shows, in screen pixels: the sprite table entry it belongs to, its
/// top-left corner, the tile it shows and its mirroring (read false on a target that mirrors through tile
/// copies). A sprite the hardware draws 16 lines tall gives a cell for each half, and a cell whose tile is
/// blank or that lies wholly off the screen is left out, so the same picture reads the same on every target.
/// The tile is the index of the cell's 8x8 pattern in the target's video memory, so it compares only within
/// one target.
/// </summary>
internal readonly record struct ShownCell(int Slot, int X, int Y, int Tile, bool FlipX, bool FlipY);

/// <summary>
/// A target's build of a source: its ROM, the variables its report placed, the upper bound of the
/// CPU work its report gives, when it knows one, and the bytes its code and data segments take.
/// </summary>
internal sealed record TargetBuild(byte[] Rom, IReadOnlyList<CodegenVariable> Variables, long? CpuWorkUpper, int CodeBytes)
{
    /// <summary>The warnings the build printed.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The sections the library adds to the build report, such as <c>sprites</c>.</summary>
    public IReadOnlyList<BuildReportSection> ReportSections { get; init; } = [];

    /// <summary>The debugger symbol file <c>--symbols-out</c> writes for this build.</summary>
    public string Symbols { get; init; } = "";

    /// <summary>
    /// When battery-backed cartridge RAM is partitioned between <c>Save</c> and volatile work storage, the byte offset
    /// and size of the <c>Save</c> partition reported by the build; null when the whole battery RAM belongs to <c>Save</c>.
    /// </summary>
    public (int Start, int Bytes)? SavePartition { get; init; }

    /// <summary>
    /// The post-link plugin sidecars rendered for this build, keyed by suffix (for example the AI plugin's game catalog,
    /// <c>.ai-catalog</c>), as the CLI's build writes them beside the ROM named <see cref="RomFileName"/>.
    /// </summary>
    public IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginSidecar> Sidecars { get; private init; } =
        new Dictionary<string, RetroSharp.Sdk.Plugin.SdkPluginSidecar>(StringComparer.Ordinal);

    /// <summary>The file name of the ROM <see cref="Sidecars"/> were rendered for; empty when none were.</summary>
    public string RomFileName { get; private init; } = "";

    /// <summary>
    /// This build with its declared plugin sidecars, rendered for the ROM named <paramref name="romFileName"/> through
    /// the production <see cref="SdkTrackedStorageResolver.RenderSidecars"/> path.
    /// </summary>
    public TargetBuild WithSidecars(
        string targetId,
        string romFileName,
        IReadOnlyList<RetroSharp.Sdk.Plugin.SdkPluginMemoryRegion> regions,
        Func<IReadOnlyDictionary<string, ushort>> symbols,
        SdkTrackedStorageBindings trackedStorage,
        IReadOnlyList<SdkDeclaredSidecar> sidecars,
        IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> libraryStorage) =>
        this with
        {
            RomFileName = romFileName,
            Sidecars = SdkTrackedStorageResolver.RenderSidecars(targetId, romFileName, regions, symbols, trackedStorage, sidecars, libraryStorage)
                .ToDictionary(entry => entry.Suffix, entry => entry.Content, StringComparer.Ordinal),
        };

    /// <summary>The bytes the variables under <paramref name="root"/> take: the root itself, its fields and its elements.</summary>
    public int StorageSpan(string root) =>
        Variables
            .Where(variable => variable.Name == root
                               || variable.Name.StartsWith(root + ".", StringComparison.Ordinal)
                               || variable.Name.StartsWith(root + "[", StringComparison.Ordinal))
            .SelectMany(variable => Enumerable.Range(variable.Address, variable.Size))
            .Distinct()
            .Count();

    /// <summary>The distance between the first fields of an array's elements 0 and 1.</summary>
    public int StorageStride(string array)
    {
        int Start(int index) => Variables
            .Where(variable => variable.Name.StartsWith($"{array}[{index}].", StringComparison.Ordinal))
            .Min(variable => variable.Address);
        return Start(1) - Start(0);
    }
}

/// <summary>
/// One target as the tests that the target projects run alike see it (#1395): it compiles a source
/// with Portable2D composed explicitly, as <c>ExplicitPortable2DTestHost</c> does, and runs the ROM
/// on the target's test CPU (<see cref="ProgramRun"/>). Each project implements it
/// (<c>GameBoyUnderTest</c>, <c>NesUnderTest</c>, <c>MasterSystemUnderTest</c>), and the shared
/// scenarios run against it (<see cref="KinematicControllerScenario"/>, <see cref="ManagedGameTests"/>,
/// <see cref="InputIsDownCases"/> and the language tests under <c>LanguageTests/</c>), so a
/// behaviour common to the targets is written once.
/// </summary>
internal interface ITargetUnderTest
{
    /// <summary>The target's name as diagnostics spell it: <c>Game Boy</c>, <c>NES</c>, <c>Master System</c>.</summary>
    string Name { get; }

    /// <summary>The target's id as a <c>[target(...)]</c> attribute spells it: <c>gb</c>, <c>nes</c>, <c>sms</c>.</summary>
    string Id { get; }

    int ScreenWidth { get; }

    int ScreenHeight { get; }

    /// <summary>The left column of the leftmost sprite the target shows: one further left is hidden whole.</summary>
    int LeftmostSpriteX { get; }

    /// <summary>Whether the target's sprite table holds mirror bits; false where the compiler draws mirrored copies of the tiles instead.</summary>
    bool MirrorsSpritesInTable { get; }

    /// <summary>
    /// Whether the draws take the sprite table's entries in the order they run (#4516); false where each draw site keeps
    /// the hardware sprites it reserves, in the order the compiler meets the sites.
    /// </summary>
    bool TakesSpriteEntriesAsDrawsRun { get; }

    /// <summary>The sprite palette slots a draw can pick, from slot 0.</summary>
    int SpritePaletteSlots { get; }

    /// <summary>The ROM size a small program stays within: the target's unbanked cartridge.</summary>
    int SmallRomBytes { get; }

    /// <summary>The target's intrinsics, which its SDK library source is merged over.</summary>
    TargetIntrinsicCatalog Intrinsics { get; }

    /// <summary>Hardware color value that <see cref="ProgramRun.SpritePixelColor"/> returns for an authored RGB sprite pixel.</summary>
    int ExpectedSpriteColor(byte r, byte g, byte b);

    /// <summary>Compiles a source to a ROM, or throws <see cref="InvalidOperationException"/> with its diagnostic.</summary>
    byte[] Compile(SdkProjectSources source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null);

    /// <summary>Compiles a source with these libraries and imports and no SDK product composed, not even Portable2D.</summary>
    byte[] CompileWithoutSdkPlugins(string source, SdkLibraryRegistry libraries, IReadOnlyList<string> imports);

    /// <summary>Compiles a source with its build report, or throws <see cref="InvalidOperationException"/> with its diagnostic.</summary>
    TargetBuild Build(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null, SdkPluginRegistry? plugins = null, string? romFileName = null);

    /// <summary>The program the frontend hands this target once it has lowered a source's language features.</summary>
    ProgramSyntax Lower(string source, string? baseDirectory = null);

    /// <summary>
    /// The bodies a source's build emits once as a routine that its call sites call, instead of expanding them inline
    /// (<see cref="SharedBodyNames"/>).
    /// </summary>
    IReadOnlyCollection<string> CalledFunctions(string source);

    /// <summary>
    /// The bodies a build report says are shared: each by its function, as its author spells it, and after <c>@</c> the
    /// storage it is compiled for, when it has one.
    /// </summary>
    static IReadOnlyCollection<string> SharedBodyNames(IEnumerable<RetroSharp.Language.Frontend.SharedBodyChoice> choices) =>
        [.. choices.Where(choice => choice.Shared).Select(choice => choice.Storage is null ? choice.Function : $"{choice.Function}@{string.Join(",", choice.Storage)}")];

    /// <summary>Powers a build's ROM on, stopped before its first instruction.</summary>
    ProgramRun Run(TargetBuild build);

    /// <summary>
    /// Powers a build's ROM on in a cartridge whose battery kept <paramref name="battery"/> while the console was off
    /// (<see cref="ProgramRun.Battery"/>), stopped before its first instruction.
    /// </summary>
    ProgramRun Run(TargetBuild build, byte[] battery) =>
        throw new NotSupportedException($"The {Name} test machine has no cartridge with battery-backed RAM.");

    /// <summary>Compiles a source and powers its ROM on, stopped before its first instruction.</summary>
    ProgramRun Run(string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null) =>
        Run(Build(source, baseDirectory, libraries));

    /// <summary>Runs a build from power-on until the program sets <c>done</c> to 1.</summary>
    ProgramRun RunToDone(TargetBuild build)
    {
        var run = Run(build);
        run.RunUntil("done", 1);
        return run;
    }

    /// <summary>Compiles a source and runs it from power-on until it sets <c>done</c> to 1.</summary>
    ProgramRun RunToDone(string source) => RunToDone(Build(source));

    /// <summary>
    /// Runs a ROM from power-on without input for a stretch of frames and asserts that it never resets and
    /// writes video memory only while the hardware allows it.
    /// </summary>
    void AssertIdleVideoSafe(byte[] rom);
}

/// <summary>
/// A compiled program running on a target's test CPU, read by the names its build report gives its
/// variables (<c>game.player.x</c>). Frames count from power-on on every target, and
/// <see cref="Resets"/> counts the resets after it.
/// </summary>
internal abstract class ProgramRun(string target, byte[] rom, IEnumerable<CodegenVariable> variables)
{
    /// <summary>The target's name, for messages.</summary>
    public string Target { get; } = target;

    public byte[] Rom { get; } = rom;

    public IReadOnlyDictionary<string, CodegenVariable> Variables { get; } =
        variables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);

    /// <summary>The buttons held down, by the lower-case names the test CPUs use (<c>a</c>, <c>right</c>).</summary>
    public abstract ISet<string> Held { get; }

    /// <summary>The resets after power-on: 0 for a program that never resets.</summary>
    public abstract int Resets { get; }

    public abstract int ByteAt(int address);

    /// <summary>A reader of the whole CPU bus, when the target's test machine provides one (the Game Boy).</summary>
    public virtual Func<int, int>? BusReader => null;

    /// <summary>
    /// A copy of what the cartridge's battery-backed RAM holds now, which it keeps while the console is off; null for a
    /// cartridge without one.
    /// </summary>
    public virtual byte[]? Battery => null;

    /// <summary>The bytes the program wrote to the cartridge's battery-backed RAM since power-on, in order, each by its place from the RAM's first byte.</summary>
    public virtual IReadOnlyList<(int Place, int Value)> BatteryWrites => [];

    public abstract void SetByteAt(int address, int value);

    /// <summary>The bytes left on the stack: 0 when every call the program made has returned.</summary>
    public abstract int StackDepth { get; }

    /// <summary>The writes to a runtime byte since power-on.</summary>
    public abstract int Writes(RuntimeByte cell);

    /// <summary>The notes the first square channel started since power-on, as its trigger writes count them.</summary>
    public abstract int NoteStarts { get; }

    /// <summary>The low byte of the horizontal scroll the screen shows: the camera x's.</summary>
    public abstract int ShownScrollX { get; }

    /// <summary>The low byte of the vertical scroll the screen shows.</summary>
    public abstract int ShownScrollY { get; }

    /// <summary>Every cell of the background's tile maps, as video memory holds them.</summary>
    public abstract IReadOnlyList<int> BackgroundCells { get; }

    /// <summary>The background pixel value shown at screen pixel (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public abstract uint ScreenPixel(int x, int y);

    /// <summary>The 24-bit RGB color shown at screen pixel (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public virtual uint ScreenRgb(int x, int y) => ScreenPixel(x, y);

    /// <summary>Whether the screen shows a light color at its top-left corner, where a program that draws nothing there shows its backdrop.</summary>
    public abstract bool BackdropIsLight { get; }

    /// <summary>Whether the display shows a picture: the Game Boy's LCD, the NES's rendering or the VDP's display is on.</summary>
    public abstract bool DisplayOn { get; }

    /// <summary>
    /// The colors the screen shows, as the hardware holds them without the bits it ignores: the Game Boy's three
    /// palette registers, the NES's 32 palette entries, the Master System's or the Game Gear's 32 CRAM entries.
    /// </summary>
    public abstract IReadOnlyList<int> ShownColors { get; }

    /// <summary>The value every one of <see cref="ShownColors"/> holds on an all-black screen.</summary>
    public abstract int Black { get; }

    /// <summary>The value every one of <see cref="ShownColors"/> holds on an all-white screen.</summary>
    public abstract int White { get; }

    /// <summary>
    /// The world x the last <c>Camera.SetPosition</c> gave the camera, as the runtime keeps it: the x the
    /// camera is at, or walks toward on a target that scrolls there over frames.
    /// </summary>
    public abstract int CameraTargetX { get; }

    /// <summary>The sprite tables the program published since power-on, oldest first, each as the cells it shows in table order.</summary>
    public abstract IReadOnlyList<IReadOnlyList<ShownCell>> PublishedSprites { get; }

    /// <summary>
    /// The cells the last sprite table the program published shows, read alone, as a test that looks after
    /// every frame needs it.
    /// </summary>
    public abstract IReadOnlyList<ShownCell> ShownSprites { get; }

    /// <summary>
    /// Raw encoded pattern bytes currently mapped in video memory for <paramref name="tile"/> (a <see cref="ShownCell.Tile"/>
    /// returned by <see cref="ShownSprites"/>).
    /// </summary>
    public abstract byte[] SpritePatternBytes(int tile);

    /// <summary>
    /// Live hardware sprite color value shown at (<paramref name="localX"/>, <paramref name="localY"/>) inside
    /// <paramref name="cell"/>, decoded through the live pattern bytes and hardware sprite palette (-1 when transparent).
    /// </summary>
    public abstract int SpritePixelColor(ShownCell cell, int localX, int localY);

    /// <summary>Snapshot of the live hardware sprite palette registers/entries for the current frame.</summary>
    public abstract IReadOnlyList<int> ShownSpritePalette { get; }

    /// <summary>Runs until the given number of frames since power-on.</summary>
    public abstract void RunFrames(int frame);

    /// <summary>
    /// The run as the AI host and a player reach it, made at power-on: its RAM, its bus when its machine gives one, and the
    /// frame <paramref name="readFrame"/> reads, when given.
    /// </summary>
    public HeadlessMachine Headless(Func<AIFrame>? readFrame = null)
    {
        var frame = 0;
        return new HeadlessMachine(ByteAt, SetByteAt, Held, () => RunFrames(++frame), BusReader, readFrame);
    }

    /// <summary>
    /// Fills the work RAM with bytes drawn from <paramref name="seed"/>, as the hardware may hold it at power-on, where
    /// nothing defines it: called before the first instruction, it shows a program that reads RAM its boot never set.
    /// </summary>
    public void PowerOnWithUndefinedRam(int seed)
    {
        var random = new Random(seed);
        foreach (var address in WorkRam)
        {
            SetByteAt(address, random.Next(256));
        }
    }

    /// <summary>Asserts that no sprite or background write so far reached video memory while the picture was drawn.</summary>
    public abstract void AssertVideoSafe();

    public int Byte(string variable) => ByteAt(Variable(variable).Address);

    /// <summary>A little-endian word, unsigned.</summary>
    public int Word(string variable)
    {
        var address = Variable(variable).Address;
        return ByteAt(address) | (ByteAt(address + 1) << 8);
    }

    /// <summary>Writes a little-endian word.</summary>
    public void SetWord(string variable, int value)
    {
        var address = Variable(variable).Address;
        SetByteAt(address, value & 0xFF);
        SetByteAt(address + 1, (value >> 8) & 0xFF);
    }

    /// <summary>A byte or a word, sign-extended by its size.</summary>
    public int Signed(string variable) =>
        Variable(variable).Size == 1 ? unchecked((sbyte)Byte(variable)) : unchecked((short)Word(variable));

    /// <summary>
    /// A variable's value: one byte or a little-endian word by its size, sign-extended when its type is
    /// signed.
    /// </summary>
    public int Value(string variable) => CodegenVariables.Value(Variable(variable), ByteAt);

    /// <summary>A byte or a little-endian word by its size, unsigned whatever its type.</summary>
    public int Unsigned(string variable) => CodegenVariables.Unsigned(Variable(variable), ByteAt);

    /// <summary>Checks values written as <c>name=value</c> pairs separated by spaces.</summary>
    public void AssertValues(string expected) => CodegenVariables.AssertValues(Target, expected, Value);

    /// <summary>
    /// Runs until the CPU is about to execute the instruction at <paramref name="symbol"/>'s address, with its bank
    /// mapped there when it has one, as a debugger's breakpoint stops it, and fails if it does not within a bounded run.
    /// </summary>
    public abstract void RunUntilExecuting(DebuggerSymbol symbol);

    /// <summary>The frames <see cref="RunUntilExecuting"/> runs before it fails.</summary>
    protected const int FramesToReachAnInstruction = 120;

    /// <summary>Runs until a byte variable holds a value, and fails if it never does.</summary>
    public void RunUntil(string variable, int value) => RunUntilByteAt(Variable(variable).Address, value);

    /// <summary>Runs until the byte at an address holds a value, stopping as soon as it does where the target can, and fails if it never does.</summary>
    public void RunUntilByteAt(int address, int value)
    {
        RunUntilByte(address, (byte)value);
        Assert.Equal(value, ByteAt(address));
    }

    /// <summary>
    /// Runs a program that counts its failed checks in <c>failures</c>, and the last one's number in
    /// <c>lastFailure</c>, until it sets <c>done</c> to 1, and asserts that none failed.
    /// </summary>
    public void AssertChecksPassed()
    {
        RunUntil("done", 1);
        Assert.True(Byte("failures") == 0, $"{Byte("failures")} checks failed; the last was check {Byte("lastFailure")}.");
    }

    /// <summary>
    /// The cells a sprite table entry shows on a screen of <paramref name="width"/> by <paramref name="height"/>:
    /// <paramref name="tiles"/> are the entry's 8-line tiles from the top as the table stores them, and
    /// <paramref name="blank"/> tells whether a tile is blank; a vertical flip shows them bottom first.
    /// </summary>
    protected static IEnumerable<ShownCell> Cells(
        int slot, int x, int y, bool flipX, bool flipY, IReadOnlyList<int> tiles, Func<int, bool> blank, int width, int height) =>
        (flipY ? tiles.Reverse() : tiles)
            .Select((tile, row) => (Tile: tile, Y: y + (row * 8)))
            .Where(cell => !blank(cell.Tile) && x + 8 > 0 && x < width && cell.Y + 8 > 0 && cell.Y < height)
            .Select(cell => new ShownCell(slot, x, cell.Y, cell.Tile, flipX, flipY));

    /// <summary>Runs until a byte holds a value, as far as the target's frames or instructions allow.</summary>
    protected abstract void RunUntilByte(int address, byte value);

    /// <summary>The addresses of the work RAM, as <see cref="ByteAt"/> reads them.</summary>
    protected abstract IEnumerable<int> WorkRam { get; }

    /// <summary>The address of a byte of the library's state, or null in a program that does not store it.</summary>
    protected int? Address(RuntimeByte cell) =>
        Variables.TryGetValue(cell switch
        {
            RuntimeByte.InputPrevious => InputState.Previous,
            _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, null),
        }, out var variable) ? variable.Address : null;

    private CodegenVariable Variable(string name) => CodegenVariables.Find(Target, Variables, name);
}
