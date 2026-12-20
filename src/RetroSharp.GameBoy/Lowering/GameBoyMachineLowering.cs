namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Hardware primitives exposed by the Game Boy target to library-owned machine extensions without
/// referencing any library assembly. Every emitter delegates to the target's canonical routine.
/// </summary>
public interface IGameBoyHardwarePrimitives
{
    bool UsesBankedProgram { get; }

    bool UsesMbc1 { get; }

    /// <summary>Whether the extensions' streams sit in switchable banks (<see cref="GameBoyRomDataContext.AddStream"/>).</summary>
    bool UsesBankedStreams { get; }

    ushort ActualVisibleBankAddress { get; }

    string PayloadLabel { get; }

    string BankedMapColumnCopyLabel { get; }

    string MapDataLabel { get; }

    string MapFlagDataLabel { get; }

    string ProgramBankReadOnlyDataByteReaderLabel { get; }

    string MapRowPointerLowLabel { get; }

    string MapRowPointerHighLabel { get; }

    int PackedCommitWindowLastLine { get; }

    int FirstVBlankLine { get; }

    int LastVBlankLine { get; }

    int ScanlineTCycles { get; }

    void LoadHighRamA(byte offset);

    void StoreHighRamA(byte offset);

    /// <summary>With A = LCDC, waits for vertical blank (LY >= 144) when bit 7 is set so the LCD may safely turn off.</summary>
    void EmitWaitForVBlankWhileShown(string labelPrefix);

    /// <summary>Waits for the start of the next vertical blank.</summary>
    void EmitWaitVBlank(string labelPrefix, bool frameBoundary);

    /// <summary>Enters the current vertical blank while LY &lt;= <paramref name="lastAdmittedLine"/> or waits for the next one, then runs <paramref name="publish"/>.</summary>
    void EmitEnterVBlank(int lastAdmittedLine, bool lcdMayBeOff, Action? publish);

    /// <summary>Selects the MBC1 ROM bank in register A and updates the bank shadow.</summary>
    void EmitSelectRomBankFromA();

    /// <summary>Selects the bank of the running program again in a banked program; emits nothing otherwise.</summary>
    void EmitRestoreProgramBank();

    /// <summary>Copies BC bytes from DE to HL in a bounded SM83 loop.</summary>
    void EmitCopyLoop(string labelPrefix);

    /// <summary>
    /// Copies one 16-byte tile from DE to HL, unrolled: <c>LD A,(DE)</c>, <c>LD (HL+),A</c> and <c>INC DE</c> per byte,
    /// 384 T-cycles, leaving DE and HL past the tile. DE may cross a 256-byte page. Clobbers A.
    /// </summary>
    void EmitCopyTileFromDe();

    /// <summary>Copies the boot tilemap transfer into VRAM (used when restarting the camera).</summary>
    void EmitStartupTilemapCopy(string copyLabel);

    /// <summary>Writes SCX and SCY at boot (and the scroll shadow when <paramref name="publishesScroll"/> is true).</summary>
    void EmitBootScroll(bool publishesScroll, int x, int y);

    /// <summary>Copies the camera scroll shadow to hardware SCX and SCY.</summary>
    void EmitPublishScrollShadow();

    /// <summary>Clears hardware OAM ($FE00..$FE9F) and, when <paramref name="retainsSprites"/> is set, shadow OAM and ends the sprite period.</summary>
    void EmitClearOam(bool retainsSprites);

    /// <summary>Jumps to <paramref name="noRoom"/> unless the LCD is off or LY leaves enough VBlank room for <paramref name="edgeTCycleBound"/> T-cycles.</summary>
    void EmitRequireVBlankRoom(int edgeTCycleBound, string noRoom);

    /// <summary>Returns the last LY at which work bounded by <paramref name="edgeTCycleBound"/> T-cycles may start and finish before line 0.</summary>
    int LatestSafeEdgeStartLine(int edgeTCycleBound);

    /// <summary>Leaves in A how many queued writes of <paramref name="writeTCycles"/> T-cycles (after <paramref name="setupTCycles"/>) fit in the rest of VBlank, capped at <paramref name="capacity"/>.</summary>
    void EmitWritesWithRoomToA(int setupTCycles, int writeTCycles, int capacity);

    /// <summary>Measures fixed-bank routines emitted inside <paramref name="emit"/> under <paramref name="group"/> for fixed-bank overflow diagnostics.</summary>
    void MeasureFixedBankRoutines(string group, Action emit);

    /// <summary>Drops all queued entries in the hardware deferred cell-write queue.</summary>
    void EmitDiscardCellWriteQueue();

    /// <summary>Emits a call that enqueues HL = VRAM cell address, C = tile into the hardware deferred cell-write queue.</summary>
    void EmitQueueCellAtHlCall();

    /// <summary>Emits the hardware queue's plain-cell routine (<c>HL = y</c>, <c>DE = x</c>, <c>C = tile</c>).</summary>
    void EmitCellWriteQueueCellRoutine();

    /// <summary>The second tile map ($9C00), the window's, which the background shows too while LCDC bit 3 is set.</summary>
    ushort SecondTileMap { get; }

    /// <summary>
    /// NZ where the background shows the second tile map at some line, Z where it shows the first at every line; in a
    /// program that splits the background at a scanline, a jump to <paramref name="shown"/> where LCDC shows the second.
    /// Clobbers A.
    /// </summary>
    void EmitSecondMapShownToFlags(string shown);

    /// <summary>
    /// In a frame wait's vertical blank: the first tile map at every line, with the scroll shadow and the window on, and
    /// the split's interrupts off. Clobbers A.
    /// </summary>
    void EmitPublishFirstMap();

    /// <summary>
    /// In a frame wait's vertical blank: the second tile map from its row under the window's, unscrolled, over the whole
    /// screen or, in a program that splits the background at a scanline, below the line <paramref name="emitLineToA"/>
    /// leaves in A ($FF for none), the first map above it with the scroll shadow; in a program that may turn the window
    /// off, the window off where <paramref name="emitWindowOffToFlags"/> leaves NZ. The frame plan prices
    /// <paramref name="emitLineToA"/> at 16 T-cycles and <paramref name="emitWindowOffToFlags"/> at 24, each time it
    /// runs. Ends in a jump to <paramref name="done"/>. Clobbers A.
    /// </summary>
    void EmitPublishSecondMap(Action emitLineToA, Action emitWindowOffToFlags, string done);

    /// <summary>
    /// With A = LCDC: the split's interrupts off, and A = LCDC with the first tile map at every line and the window on.
    /// Clobbers the flags.
    /// </summary>
    void EmitFirstMapLcdcFromA();
}

/// <summary>
/// A second background map, optionally split at a scanline. At a wait, Publish chooses the map in place of
/// publishing the scroll shadow. The choice with its LCDC read takes at most 92 T-cycles, 112 with IE for a split.
/// </summary>
public sealed record GameBoySecondMap(bool Split, bool TurnsWindowOff, Action<GameBoyLoweringContext>? Publish);

/// <summary>One tile-animation definition's tile IDs supplied to preparation extensions for rebasing.</summary>
public sealed record GameBoyAnimationTileIds(
    IReadOnlyList<byte> StableTileIds,
    IReadOnlyList<byte[]> FrameSourceTileIds);

/// <summary>One ROM-to-VRAM copy entry associated with a runtime map ID.</summary>
public readonly record struct GameBoyMapTransfer(
    byte? RuntimeId,
    string SourceLabel,
    int Length,
    ushort Destination);

/// <summary>Inputs handed to <see cref="GameBoyMachineExtension.PrepareCellWrites"/> during Game Boy compilation.</summary>
public sealed class GameBoyCellWriteSetup
{
    internal GameBoyCellWriteSetup(
        Z80FamilyCellWriteQueueLayout queueLayout,
        bool isUsed,
        bool waitsForFrames,
        bool writesCells,
        int mapCount,
        bool hasMultiMap,
        IZ80FamilyRamAllocator ram)
    {
        QueueLayout = queueLayout;
        IsUsed = isUsed;
        WaitsForFrames = waitsForFrames;
        WritesCells = writesCells;
        MapCount = mapCount;
        HasMultiMap = hasMultiMap;
        Ram = ram;
    }

    public Z80FamilyCellWriteQueueLayout QueueLayout { get; }

    public bool IsUsed { get; }

    public bool WaitsForFrames { get; }

    public bool WritesCells { get; }

    public int MapCount { get; }

    public bool HasMultiMap { get; }

    public IZ80FamilyRamAllocator Ram { get; }
}

/// <summary>Inputs handed to <see cref="GameBoyMachineExtension.PrepareSprites"/> during Game Boy compilation.</summary>
public sealed class GameBoySpriteSetup
{
    internal GameBoySpriteSetup(
        IGameBoyObjectPatterns objectPatterns,
        IZ80FamilyRamAllocator ram)
    {
        ObjectPatterns = objectPatterns;
        Ram = ram;
    }

    /// <summary>The tenant of the object patterns, which knows what RAM its sprites need.</summary>
    public IGameBoyObjectPatterns ObjectPatterns { get; }

    public IZ80FamilyRamAllocator Ram { get; }
}

/// <summary>Library-reserved RAM addresses bridged to target boot routines while they remain in <c>RetroSharp.GameBoy</c>.</summary>
public readonly record struct GameBoyDisplayHoldAddresses(
    ushort SavedLcdc,
    ushort HoldsDisplay)
{
    /// <summary>The addresses of the extension that reserved them, the same for the boot and the runtime.</summary>
    internal static GameBoyDisplayHoldAddresses Required(MachineExtensionSet<GameBoyMachineExtension> extensions) =>
        extensions.Extensions
            .Select(extension => extension.DisplayHoldAddresses)
            .FirstOrDefault(addresses => addresses is not null)
        ?? throw new InternalCompilerError("Holding the Game Boy display requires an extension-reserved display-hold RAM block.");
}

/// <summary>
/// The boot image, transfers and publication routines available to a video extension.
/// </summary>
public sealed class GameBoyVideoServices
{
    internal GameBoyVideoServices(
        bool holdsDisplay,
        bool holdsBootDisplay,
        GameBoyBackgroundImage image,
        IReadOnlyList<GameBoyMapTransfer> transfers,
        bool retainsSprites,
        Action emitClearTileUploads,
        Action emitActivatedPalettes,
        Action emitFrameWaitPublication,
        Action<Action, Action?> emitUnlessDisplayHeld,
        Action emitVBlankJobs,
        GameBoySpriteDrawBridge sprites,
        bool holdsDisplayForPalettes,
        Action emitPaletteUpload)
    {
        HoldsDisplay = holdsDisplay;
        HoldsBootDisplay = holdsBootDisplay;
        Image = image;
        Transfers = transfers;
        RetainsSprites = retainsSprites;
        EmitClearTileUploads = emitClearTileUploads;
        EmitActivatedPalettes = emitActivatedPalettes;
        EmitFrameWaitPublication = emitFrameWaitPublication;
        EmitUnlessDisplayHeld = emitUnlessDisplayHeld;
        EmitVBlankJobs = emitVBlankJobs;
        Sprites = sprites;
        HoldsDisplayForPalettes = holdsDisplayForPalettes;
        EmitPaletteUpload = emitPaletteUpload;
    }

    public bool HoldsDisplay { get; }

    public bool HoldsBootDisplay { get; }

    public GameBoyBackgroundImage Image { get; }

    public IReadOnlyList<GameBoyMapTransfer> Transfers { get; }

    public bool RetainsSprites { get; }




    public Action EmitClearTileUploads { get; }

    public Action EmitActivatedPalettes { get; }

    public Action EmitFrameWaitPublication { get; }

    public Action<Action, Action?> EmitUnlessDisplayHeld { get; }

    public Action EmitVBlankJobs { get; }

    public GameBoySpriteDrawBridge Sprites { get; }

    /// <summary>
    /// A commit leaves the LCD off for the frame wait (or the follow's show) to turn on once it has written the palettes
    /// the shadow holds (<see cref="EmitPaletteUpload"/>), which the screen effect's source darkened after the commit
    /// (#4954): the scene's first picture shows its colors at the screen's level.
    /// </summary>
    public bool HoldsDisplayForPalettes { get; }

    /// <summary>Writes the palette registers from the shadow when a call changed it; with the LCD off it is safe at any time.</summary>
    public Action EmitPaletteUpload { get; }
}

/// <summary>Target machine services handed to a <see cref="GameBoyMachineExtension"/> during Game Boy compilation.</summary>
public sealed class GameBoyLoweringContext
{
    internal GameBoyLoweringContext(
        IZ80FamilyCodeBuilder builder,
        IZ80FamilyExpressionEmitter expressions,
        IZ80FamilyRomDataAllocator romData,
        IGameBoyHardwarePrimitives hardware,
        ProgramFunctions functions,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyList<DeclarationSymbol> declarations,
        GameBoyVideoServices video)
    {
        Builder = builder;
        Expressions = expressions;
        RomData = romData;
        Hardware = hardware;
        Functions = functions;
        Intrinsics = intrinsics;
        ResourceDeclarations = resourceDeclarations;
        Declarations = declarations;
        Video = video;
    }

    public IZ80FamilyCodeBuilder Builder { get; }

    public IZ80FamilyExpressionEmitter Expressions { get; }

    public IZ80FamilyRomDataAllocator RomData { get; }

    public IGameBoyHardwarePrimitives Hardware { get; }

    public ProgramFunctions Functions { get; }

    public TargetIntrinsicCatalog Intrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    public IReadOnlyList<DeclarationSymbol> Declarations { get; }

    public GameBoyVideoServices Video { get; }
}

/// <summary>
/// Context handed to <see cref="Z80FamilyMachineExtension{TContext, TRomDataContext}.CollectRomData"/> before the
/// Game Boy plans its read-only data: the allocator the extension adds its blobs to, and the tenant of the object
/// patterns.
/// </summary>
public sealed class GameBoyRomDataContext
{
    internal GameBoyRomDataContext(
        Z80FamilyRomDataAllocator romData,
        IGameBoyObjectPatterns objectPatterns)
    {
        Allocator = romData;
        ObjectPatterns = objectPatterns;
    }

    public IZ80FamilyRomDataAllocator RomData => Allocator;

    /// <summary>The tenant of the object patterns, whose library stores the patterns it copies while the program runs.</summary>
    public IGameBoyObjectPatterns ObjectPatterns { get; }

    internal Z80FamilyRomDataAllocator Allocator { get; }

    /// <summary>An extension asked for read-only data in switchable banks (<see cref="BankReadOnlyData"/>).</summary>
    internal bool BanksReadOnlyData { get; private set; }

    /// <summary>
    /// The extension reads its data through ROM bank selection: a cartridge with a mapper keeps the program's read-only
    /// data in switchable banks rather than in the fixed bank.
    /// </summary>
    public void BankReadOnlyData() => BanksReadOnlyData = true;

    private readonly List<GameBoyRomStream> streams = [];

    /// <summary>The streams the extensions added, in the order they added them (<see cref="AddStream"/>).</summary>
    internal IReadOnlyList<GameBoyRomStream> Streams => streams;

    /// <summary>
    /// Data a routine reads byte after byte from <paramref name="label"/>, which the build report shows as
    /// <paramref name="owner"/>: in a 32 KiB cartridge after the program's generated tables, where the label is its
    /// address; with a mapper after the banked read-only data, packed into switchable banks, or from a bank's start
    /// across consecutive banks when it is larger than one, where
    /// <see cref="IZ80FamilyRomDataAllocator.TryGetPlacement"/> answers its first bank and address and
    /// <see cref="IGameBoyHardwarePrimitives.UsesBankedStreams"/> is set.
    /// </summary>
    public void AddStream(string label, byte[] data, string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (streams.Any(stream => stream.Label == label))
        {
            throw new ArgumentException($"ROM stream label '{label}' is already registered.", nameof(label));
        }

        streams.Add(new GameBoyRomStream(label, data, owner));
    }
}

/// <summary>A stream an extension added (<see cref="GameBoyRomDataContext.AddStream"/>).</summary>
internal sealed record GameBoyRomStream(string Label, byte[] Data, string Owner);

/// <summary>
/// Library-neutral Game Boy machine-lowering extension. Implementations live in library-owned
/// per-target assemblies and plug into Game Boy compilation through
/// <see cref="MachineExtensionSet{TExtension}"/>.
/// </summary>
public abstract class GameBoyMachineExtension : Z80FamilyMachineExtension<GameBoyLoweringContext, GameBoyRomDataContext>
{
    public virtual IReadOnlyList<GameBoyAbiConstantGroup> AbiConstantGroups => [];

    public virtual IReadOnlyList<string> FixedSymbolLabels => [];

    public virtual GameBoyDisplayHoldAddresses? DisplayHoldAddresses => null;

    /// <summary>
    /// Whether the library keeps the sprite table: the Game Boy then publishes it at each frame boundary, charges that
    /// transfer to the frame and lets the library reserve the table's RAM. Read once the object patterns ran.
    /// </summary>
    public virtual bool UsesSpriteTable => false;

    public virtual GameBoyBankedData? PrepareBankedData(
        byte[] bytes, bool placeFlags, IZ80FamilyRamAllocator? allocator) => null;

    /// <summary>
    /// The tenant of the object patterns: the library that compiles the program's object art places it in the window
    /// the Game Boy gives it and answers what the ROM and the palettes need. Null when the extension owns none.
    /// </summary>
    public virtual IGameBoyObjectPatterns? CreateObjectPatterns(GameBoyObjectPatternSetup setup) => null;

    /// <summary>
    /// Requires that the objects every frame of the program shows fit the Game Boy's 40 objects and 10 per line, once
    /// <paramref name="objectPatterns"/> holds the frames of the art; the extension that compiles the art answers.
    /// </summary>
    public virtual void RequireSpritesFit(IGameBoyObjectPatterns objectPatterns) { }

    /// <summary>
    /// The sections the extension adds to the build report of the program whose object patterns are
    /// <paramref name="objectPatterns"/>, which the report lists without reading them; none by default.
    /// </summary>
    public virtual IEnumerable<BuildReportSection> ReportSections(IGameBoyObjectPatterns objectPatterns) => [];

    /// <summary>
    /// The background the boot loads, as the library that sets it up builds it from the program's static setup, its
    /// tiles placed beside the object patterns of the same build. Null when the extension sets none up, which leaves the
    /// background blank (<see cref="GameBoyBackgroundImage.Blank"/>).
    /// </summary>
    public virtual GameBoyBackgroundImage? CreateBackgroundImage(GameBoyBackgroundSetup setup) => null;

    /// <summary>Checks the completed image before ROM layout.</summary>
    public virtual void ValidateVideo() { }

    /// <summary>
    /// Writes the ROM tables the extension's library named from resource declarations (<see cref="GameBoyImportedRomTables"/>)
    /// from what the Game Boy imported for them, in each run of the setup.
    /// </summary>
    public virtual void FillImportedRomTables(GameBoyImportedRomTables tables) { }

    public virtual GameBoyVideoWork? PrepareVideo(GameBoyVideoSetup setup) => null;

    public virtual void PrepareCellWrites(GameBoyCellWriteSetup setup) { }

    /// <summary>
    /// The sprites' RAM, before every other family's, so the pass table's alignment pads from the pool's start, and before the
    /// core takes the storage the libraries leave.
    /// </summary>
    public virtual void PrepareSprites(GameBoySpriteSetup setup) { }

    public virtual void AttachLoweringContext(GameBoyLoweringContext context) { }

    public virtual bool TryEmitCellWriteRoutines(GameBoyLoweringContext context) => false;

    /// <summary>Register work after the packed transfer choice, before storage planning, once per layout attempt.</summary>
    public virtual void PrepareFrame(GameBoyFramePlan frame) { }

    /// <summary>One extension may choose the second map after frame preparation.</summary>
    public virtual GameBoySecondMap? SecondMap => null;

    /// <summary>
    /// One extension may take over publication for a pending transfer. After the picture begins, publish and transfer
    /// if work waits, then jump to the supplied label. A null label means the LCD is off, so transfer without waiting.
    /// </summary>
    public virtual Action<GameBoyLoweringContext, string?>? PendingTransfer => null;

    /// <summary>Diagnostics for this layout's transfer capacity, once the extensions have prepared their work.</summary>
    public virtual IEnumerable<Diagnostic> FrameWarnings(GameBoyFramePlan frame) => [];

    public virtual void EmitStartupBeforeProgram(GameBoyLoweringContext context) { }

    /// <summary>
    /// The first routines of the fixed bank, right after the boot's jump to the program, each in a group the extension
    /// measures (<see cref="IGameBoyHardwarePrimitives.MeasureFixedBankRoutines"/>).
    /// </summary>
    public virtual void EmitLeadingFixedRoutines(GameBoyLoweringContext context) { }

    /// <summary>
    /// Emits the extension's service routines where the fixed bank keeps them: after the read-only data helpers, before
    /// the tilemap write and scroll routines. Each group measures itself.
    /// </summary>
    public virtual void EmitServiceRoutines(GameBoyLoweringContext context) { }

    /// <summary>
    /// The extension has vertical-blank jobs after tile uploads, the last of ADR 0017's order, which every frame
    /// wait runs, a frame wait that the held display skips included.
    /// </summary>
    public virtual bool HasTrailingVBlankJobs(GameBoyLoweringContext context) => false;

    /// <summary>
    /// The calls of the extension's jobs after tile uploads (<see cref="HasTrailingVBlankJobs"/>), each admitting
    /// itself from its own read of LY.
    /// </summary>
    public virtual void EmitTrailingVBlankJobs(GameBoyLoweringContext context) { }

    public virtual bool TryEmitDisplayHoldRelease(string shownLabel, string heldLabel, GameBoyLoweringContext context) => false;
}

internal sealed class GameBoyHardwarePrimitives(
    GbBuilder builder,
    GameBoyRomLayout romLayout,
    bool usesBankedProgram,
    bool usesMbc1,
    Action emitDiscardCellWriteQueue,
    Action emitQueueCellAtHlCall,
    Action emitCellWriteQueueCellRoutine,
    GameBoyMapPublication mapPublication) : IGameBoyHardwarePrimitives
{
    public bool UsesBankedProgram => usesBankedProgram;

    public bool UsesMbc1 => usesMbc1;

    public bool UsesBankedStreams => romLayout.UsesBankedStreams;

    public ushort ActualVisibleBankAddress => GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank;

    public string PayloadLabel => GameBoyRomBuilder.PayloadLabel;

    public string BankedMapColumnCopyLabel => GameBoyRuntimeCompiler.BankedMapColumnCopyLabel;

    public string MapDataLabel => GameBoyReadOnlyDataPlan.MapDataLabel;

    public string MapFlagDataLabel => GameBoyReadOnlyDataPlan.MapFlagDataLabel;

    public string ProgramBankReadOnlyDataByteReaderLabel => GameBoyRuntimeCompiler.ProgramBankReadOnlyDataByteReaderLabel;

    public string MapRowPointerLowLabel => GameBoyReadOnlyDataPlan.MapRowPointerLowLabel;

    public string MapRowPointerHighLabel => GameBoyReadOnlyDataPlan.MapRowPointerHighLabel;

    public int PackedCommitWindowLastLine => GameBoyRomBuilder.PackedCommitWindowLastLine;

    public int FirstVBlankLine => GameBoyVBlankBudget.FirstVBlankLine;

    public int LastVBlankLine => GameBoyVBlankBudget.LastVBlankLine;

    public int ScanlineTCycles => GameBoyVBlankBudget.ScanlineTCycles;

    public void LoadHighRamA(byte offset) => builder.LoadHighRamA(offset);

    public void StoreHighRamA(byte offset) => builder.StoreHighRamA(offset);

    public void EmitWaitForVBlankWhileShown(string labelPrefix) =>
        GameBoyRomBuilder.EmitWaitForVBlankWhileShown(builder, labelPrefix);

    public void EmitWaitVBlank(string labelPrefix, bool frameBoundary) =>
        GameBoyRomBuilder.EmitWaitVBlank(builder, labelPrefix, frameBoundary);

    public void EmitEnterVBlank(int lastAdmittedLine, bool lcdMayBeOff, Action? publish) =>
        GameBoyRomBuilder.EmitEnterVBlank(builder, lastAdmittedLine, lcdMayBeOff, publish);

    public void EmitSelectRomBankFromA() =>
        GameBoyRomBuilder.EmitSelectRomBankFromA(builder);

    public void EmitRestoreProgramBank()
    {
        if (!usesBankedProgram)
        {
            return;
        }

        builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        GameBoyRomBuilder.EmitSelectRomBankFromA(builder);
    }

    public void EmitCopyLoop(string labelPrefix) =>
        GameBoyRomBuilder.EmitCopyLoop(builder, builder.CreateLabel(labelPrefix));

    public void EmitCopyTileFromDe() =>
        GameBoyTileUploads.EmitCopyUnrolledTile(builder, alignedSource: false);

    public void EmitStartupTilemapCopy(string copyLabel)
    {
        var tileMap = romLayout.ReadOnlyDataPlan.StartupTransfers.Single(transfer =>
            transfer.SourceLabel == GameBoyReadOnlyDataPlan.TileMapLabel);
        GameBoyRomBuilder.EmitStartupCopy(builder, romLayout, tileMap, copyLabel);
    }

    public void EmitBootScroll(bool publishesScroll, int x, int y) =>
        GameBoyRomBuilder.EmitBootScroll(builder, publishesScroll, x, y);

    public void EmitPublishScrollShadow() =>
        GameBoyRomBuilder.EmitPublishScrollShadow(builder);

    public void EmitClearOam(bool retainsSprites) =>
        GameBoyRomBuilder.EmitClearOam(builder, retainsSprites);

    public void EmitRequireVBlankRoom(int edgeTCycleBound, string noRoom) =>
        GameBoyVBlankBudget.EmitRequireVBlankRoom(builder, edgeTCycleBound, noRoom);

    public int LatestSafeEdgeStartLine(int edgeTCycleBound) =>
        GameBoyVBlankBudget.LatestSafeEdgeStartLine(edgeTCycleBound);

    public void EmitWritesWithRoomToA(int setupTCycles, int writeTCycles, int capacity) =>
        GameBoyVBlankBudget.EmitWritesWithRoomToA(builder, setupTCycles, writeTCycles, capacity);

    public void MeasureFixedBankRoutines(string group, Action emit) =>
        builder.MeasureFixedBankRoutines(group, emit);

    public void EmitDiscardCellWriteQueue() => emitDiscardCellWriteQueue();

    public void EmitQueueCellAtHlCall() => emitQueueCellAtHlCall();

    public void EmitCellWriteQueueCellRoutine() => emitCellWriteQueueCellRoutine();

    public ushort SecondTileMap => GameBoySdkOperationLowerer.WindowMap;

    public void EmitSecondMapShownToFlags(string shown) => mapPublication.EmitSecondMapShownToFlags(shown);

    public void EmitPublishFirstMap() => mapPublication.EmitPublishFirstMap();

    public void EmitPublishSecondMap(Action emitLineToA, Action emitWindowOffToFlags, string done) =>
        mapPublication.EmitPublishSecondMap(emitLineToA, emitWindowOffToFlags, done);

    public void EmitFirstMapLcdcFromA() => mapPublication.EmitFirstMapLcdcFromA();
}
