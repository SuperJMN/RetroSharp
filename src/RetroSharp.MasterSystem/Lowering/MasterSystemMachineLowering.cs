namespace RetroSharp.MasterSystem.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

/// <summary>
/// Hardware primitives exposed by the Master System / Game Gear target to library-owned machine extensions
/// without referencing any library assembly. Every emitter delegates to the target's canonical routine.
/// </summary>
public interface IMasterSystemHardwarePrimitives
{
    MasterSystemProfile Profile { get; }

    bool UsesBankedRom { get; }

    /// <summary>RAM address set to 1 by the VDP frame interrupt handler and cleared by callers before waiting.</summary>
    ushort FramePendingAddress { get; }

    /// <summary>Bytes per 4bpp hardware tile pattern (32).</summary>
    int TileBytes { get; }

    /// <summary>Bytes per Sega mapper ROM bank (16 KiB).</summary>
    int BankSize { get; }

    /// <summary>Columns in the VDP background name table (32).</summary>
    int NameTableColumns { get; }

    /// <summary>Rows in the VDP background name table (28).</summary>
    int NameTableRows { get; }

    /// <summary>Bytes per VDP name-table row (64).</summary>
    int NameTableRowBytes { get; }

    /// <summary>Base VRAM address of the background name table ($3800).</summary>
    ushort NameTableVramAddress { get; }

    /// <summary>Base VRAM address of the sprite pattern table ($2000).</summary>
    ushort SpritePatternsVramAddress { get; }

    /// <summary>VDP control-port command word for writing CRAM from entry 0 ($C000).</summary>
    ushort CramWriteCommand { get; }

    /// <summary>Bytes of one CRAM color (1 on the Master System, 2 on the Game Gear).</summary>
    int CramBytesPerColor { get; }

    /// <summary>Bits of each red, green and blue component of a CRAM color, red lowest (2 on the Master System, 4 on the Game Gear).</summary>
    int ColorComponentBits { get; }

    /// <summary>The CRAM entry of the sprite palette's first color (16).</summary>
    int SpriteCramEntry { get; }

    /// <summary>Initial VDP vertical scroll offset for the profile's display window (0 on SMS, 24 on GG).</summary>
    byte WindowScrollY { get; }

    /// <summary>Label of the compiled static boot name table in ROM.</summary>
    string NameTableLabel { get; }

    /// <summary>Whether the compiled static boot name table lives in a switchable data bank.</summary>
    bool IsNameTableBanked { get; }

    /// <summary>First drawn row and row count of the compiled static boot name table, or null when empty.</summary>
    (int FirstRow, int RowCount)? DrawnNameTableRange { get; }

    /// <summary>Returns the VDP control-port command word for writing VRAM starting at <paramref name="vramAddress"/>.</summary>
    ushort VramWriteCommand(ushort vramAddress);

    /// <summary>Whether read-only data labelled <paramref name="label"/> was placed in a switchable data bank.</summary>
    bool IsDataBanked(string label);

    /// <summary>Maps the bank of <paramref name="label"/> into Sega mapper slot 2 when it is banked.</summary>
    void EmitSelectDataBank(string label);

    /// <summary>Maps the bank byte stored at <paramref name="bankAddress"/> into Sega mapper slot 2.</summary>
    void EmitSelectStoredSlot2Bank(ushort bankAddress);

    /// <summary>Emits <paramref name="blob"/> at the current fixed-region address unless it lives in a data bank.</summary>
    void EmitRomDataBlobIfFixed(Z80FamilyRomDataBlob blob);

    /// <summary>Writes a VDP register via the control port; caller must ensure interrupts are disabled.</summary>
    void EmitRegisterWriteWithInterruptsOff(int register, byte value);

    /// <summary>Writes register A into VDP register <paramref name="register"/> with interrupts disabled. Clobbers A.</summary>
    void EmitRegisterWriteFromAWithInterruptsOff(int register);

    /// <summary>Turns the VDP display off (keeping the frame interrupt enabled); caller must ensure interrupts are disabled.</summary>
    void EmitDisplayOffWithInterruptsOff();

    /// <summary>Turns the VDP display on (keeping the frame interrupt enabled); caller must ensure interrupts are disabled.</summary>
    void EmitDisplayOnWithInterruptsOff();

    /// <summary>Waits until the frame interrupt sets <see cref="FramePendingAddress"/> and returns with interrupts disabled at the start of VBlank.</summary>
    void EmitAwaitFrameInterrupt();

    /// <summary>Maps the ROM bank in register A into Sega mapper slot 2 ($8000-$BFFF).</summary>
    void EmitSelectSlot2BankFromA();

    /// <summary>The address where Sega mapper slot 2 shows the bank mapped into it ($8000).</summary>
    ushort Slot2WindowAddress { get; }

    /// <summary>Restores the current program-flow ROM bank into Sega mapper slot 2.</summary>
    void EmitRestoreFlowBank();

    /// <summary>Reads the VDP status register ($BF) into A, acknowledging pending status flags and resetting the control latch.</summary>
    void EmitReadVdpStatusToA();

    /// <summary>Writes the 16-bit VDP control/address command word in HL to the VDP control port ($BF) with interrupts disabled; preserves HL and BC.</summary>
    void EmitVdpControlWordFromHl();

    /// <summary>Writes the 16-bit VDP control/address command word in DE to the VDP control port ($BF) with interrupts disabled; preserves DE and BC. Clobbers A.</summary>
    void EmitVdpControlWordFromDe();

    /// <summary>Loads the VDP control port ($BF) into C for <see cref="EmitVdpControlWordFromDeViaC"/>.</summary>
    void EmitLoadVdpControlPortToC();

    /// <summary>Writes the 16-bit VDP control/address command word in DE through port C (loaded by <see cref="EmitLoadVdpControlPortToC"/>); preserves A and DE.</summary>
    void EmitVdpControlWordFromDeViaC();

    /// <summary>
    /// Writes the B bytes (4..252) from HL, name table cells of four bytes each: a VDP write command and an entry, at 82
    /// T-states a cell. Advances HL past them. Clobbers BC; preserves A and DE.
    /// </summary>
    void EmitVdpCellsFromHlB(string loopLabel);

    /// <summary>Writes register A to the VDP control port ($BF) as one byte of a command word.</summary>
    void EmitVdpControlByteFromA();

    /// <summary>Loads the VDP data port ($BE) into C for <see cref="EmitVdpDataTileFromHlViaC"/>.</summary>
    void EmitLoadVdpDataPortToC();

    /// <summary>
    /// Writes one tile pattern (<see cref="TileBytes"/> bytes) from HL through port C (loaded by
    /// <see cref="EmitLoadVdpDataPortToC"/>) with unrolled <c>OUTI</c>, advancing HL past it; preserves C, D and E.
    /// </summary>
    void EmitVdpDataTileFromHlViaC();

    /// <summary>Writes register A to the VDP data port ($BE).</summary>
    void EmitVdpDataByteFromA();

    /// <summary>Writes register A to the PSG ($7F).</summary>
    void EmitPsgByteFromA();

    /// <summary>Loads the PSG port ($7F) into C, for <c>OUT (C)</c>, <c>OUTI</c> or <c>OTIR</c>.</summary>
    void EmitLoadPsgPortToC();

    /// <summary>With A = background tile index, writes the tile byte and its VDP attribute byte to the VDP data port ($BE). Clobbers A.</summary>
    void EmitVdpTileEntryFromA();

    /// <summary>
    /// Streams BC bytes from HL to the VDP data port ($BE) using paged <c>OTIR</c> loops with interrupts disabled,
    /// leaving HL pointing past the last copied byte. Clobbers A, BC, and DE.
    /// </summary>
    void EmitVdpDataCopyFromHlBc(string labelPrefix);

    /// <summary>
    /// Writes B bytes (1..255) from HL to CRAM starting at entry 0 via <c>OTIR</c> with interrupts and display disabled.
    /// Clobbers A, B, C, and advances HL.
    /// </summary>
    void EmitCramWriteFromHlB();

    /// <summary>
    /// Clears <paramref name="rows"/> rows of the VDP background name table, from <paramref name="firstRow"/>, to zero with the
    /// display off.
    /// </summary>
    void EmitClearNameTable(int rows, int firstRow = 0);

    /// <summary>
    /// Ends the hardware sprite attribute table at entry 0 ($D0) with interrupts disabled, and when
    /// <paramref name="retainsSprites"/> is set, hides the shadow's raw <c>sprite_entry_set</c> entries past the reserved ones.
    /// </summary>
    void EmitClearSpriteTable(bool retainsSprites);

    /// <summary>The routine each frame wait calls in VBlank to publish the shadow sprite table.</summary>
    string SpriteFrameEndLabel { get; }

    /// <summary>Uploads the whole 64-entry shadow sprite table to the VDP, in VBlank.</summary>
    void EmitFullSpriteTableUpload();

    /// <summary>
    /// Uploads the shadow sprite table's entries up to the count at <paramref name="countAddress"/>, ending the list
    /// after them unless the table is full, in VBlank.
    /// </summary>
    void EmitSpriteTableUpload(ushort countAddress);

    /// <summary>With A = background tile index, computes its VDP name-table attribute byte in A.</summary>
    void EmitTileAttributeToA();

    /// <summary>Computes HL = HL mod <paramref name="cells"/> (or word at <paramref name="size"/>), floored from 0 when <paramref name="signed"/>. Keeps BC and leaves the modulus in DE.</summary>
    void EmitHlModulo(int cells, ushort? size, bool signed = false);

    /// <summary>Charge one transfer slot for each nonzero RAM byte before admitting optional transfers.</summary>
    void EmitOpenVBlankBudget(IReadOnlyList<ushort> flags);

    /// <summary>Emit a VDP transfer with frame interrupts masked, then enable interrupts.</summary>
    void EmitProtectedTransfer(Action emit);

    /// <summary>Claims one job from the vertical blank budget or returns when none remain. Clobbers A and HL.</summary>
    void EmitAdmitVBlankJobOrReturn();

    /// <summary>With the display off, frees every job of the vertical blank budget for the work that follows. Clobbers A.</summary>
    void EmitFreeVBlankJobs();

    /// <summary>Hardware Y value written to shadow SAT entries to hide an unused sprite slot.</summary>
    byte HiddenSpriteY { get; }

    /// <summary>Drops all pending writes in the hardware cell-write queue.</summary>
    void EmitDiscardCellWriteQueue();

    /// <summary>Calls the hardware cell-write queue enqueue routine for the cell address in HL and tile in C.</summary>
    void EmitQueueCellAtHlCall();

    /// <summary>Emits the hardware cell-write queue plain-cell routine (<c>HL = y</c>, <c>DE = x</c>, <c>C = tile</c>).</summary>
    void EmitCellWriteQueueCellRoutine();
}

/// <summary>
/// Boot display policy returned by <see cref="MasterSystemMachineExtension.TryEmitBootDisplayHold"/> when
/// no extension claimed startup activation.
/// </summary>
public enum MasterSystemBootDisplayHold
{
    /// <summary>No hold: boot waits for the next VBlank and turns the display on.</summary>
    None,

    /// <summary>Boot keeps the display off until an explicit release or show (does not read VDP status before EI).</summary>
    HoldUntilRelease,

    /// <summary>Boot keeps the display off until the first frame wait (clears pending VDP status before EI).</summary>
    DeferUntilFrameWait,
}

/// <summary>Services handed to libraries before ROM bank packing.</summary>
public sealed record MasterSystemRomDataContext(IZ80FamilyRomDataAllocator RomData)
{
    public int TileBytes => MasterSystemVram.TileBytes;

    public int BankSize => MasterSystemRomBuilder.BankSize;
}

/// <summary>Resolved hardware calls and storage for the extension's video work, per build attempt.</summary>
public sealed record MasterSystemVideoSetup(
    IZ80FamilyCodeBuilder Builder,
    IMasterSystemHardwarePrimitives Hardware,
    bool WaitsForFrames,
    bool SetsScroll,
    bool WritesSpriteEntries,
    bool UsesPalette,
    bool UploadsTiles,
    IZ80FamilyRamAllocator Ram);

/// <summary>The hardware queue and the last RAM reservations before placing user storage.</summary>
public sealed record MasterSystemCellWriteSetup(
    Z80FamilyCellWriteQueueLayout QueueLayout,
    bool IsUsed,
    bool WritesCells,
    Action<Diagnostic> ReportWarning,
    IZ80FamilyRamAllocator Ram);

/// <summary>
/// Video operations for a library. Load the CRAM shadow from HL or publish palette and scroll under DI.
/// A scroll wait takes a fresh interrupt, writes scroll, releases the display and enables interrupts.
/// In a program with <see cref="MasterSystemMachineExtension.ScrollSplits"/>, <paramref name="EmitStartScrollSplits"/> takes
/// A = register 8 from the next frame's first line, and <paramref name="EmitScrollSplit"/> A = the register from scanline C
/// on, downwards and two lines apart at least; the scroll upload shows them. With the display off,
/// <paramref name="EmitShowScrollSplits"/> shows them at once, as <paramref name="EmitShowUnsplitScroll"/> does one value
/// for the whole screen in the vertical blank too, and the staged ones stay.
/// </summary>
public sealed record MasterSystemVideoTransfers(
    Action EmitLoadPaletteShadow,
    Action EmitPaletteUpload,
    Action EmitScrollUpload,
    Action EmitDiscardTileUploads,
    Action EmitTileUploads,
    Action EmitScrollWait,
    Action EmitStartScrollSplits,
    Action EmitScrollSplit,
    Action EmitShowScrollSplits,
    Action<byte> EmitShowUnsplitScroll);

/// <summary>Target machine services handed to a <see cref="MasterSystemMachineExtension"/> during compilation.</summary>
public sealed class MasterSystemLoweringContext
{
    internal MasterSystemLoweringContext(
        IZ80FamilyCodeBuilder builder,
        IZ80FamilyExpressionEmitter expressions,
        IZ80FamilyRomDataAllocator romData,
        IMasterSystemHardwarePrimitives hardware,
        ProgramFunctions functions,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyList<DeclarationSymbol> declarations,
        MasterSystemVideoTransfers video)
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

    public IMasterSystemHardwarePrimitives Hardware { get; }

    public ProgramFunctions Functions { get; }

    public TargetIntrinsicCatalog Intrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    public IReadOnlyList<DeclarationSymbol> Declarations { get; }

    public MasterSystemVideoTransfers Video { get; }
}

/// <summary>
/// Library-neutral Master System / Game Gear machine-lowering extension. Implementations live in library-owned
/// per-target assemblies and plug into compilation through <see cref="MachineExtensionSet{TExtension}"/>.
/// </summary>
public abstract class MasterSystemMachineExtension : Z80FamilyMachineExtension<MasterSystemLoweringContext, MasterSystemRomDataContext>
{
    /// <summary>The bytes for an imported ROM table of this library, after static setup, or null if unfilled.</summary>
    public virtual byte[]? FillImportedRomTable(ImportedRomTable table) => null;

    /// <summary>Creates the tenant of the sprite patterns for one build of the video, or null when this extension compiles no sprite art.</summary>
    public virtual IMasterSystemObjectPatterns? CreateObjectPatterns(MasterSystemObjectPatternSetup setup) => null;

    /// <summary>
    /// The background the boot loads, as the library that sets it up builds it from the program's static setup, beside
    /// the object patterns of the same build. Null when the extension sets none up, which leaves the background blank
    /// (<see cref="MasterSystemBackgroundImage.Blank"/>).
    /// </summary>
    public virtual MasterSystemBackgroundImage? CreateBackgroundImage(MasterSystemBackgroundSetup setup) => null;

    /// <summary>Reserves the extension's video RAM before hardware transfers and the CRAM shadow.</summary>
    public virtual void PrepareVideo(MasterSystemVideoSetup setup) { }

    /// <summary>While this RAM byte is nonzero, the VDP pattern queue must wait.</summary>
    public virtual ushort? TransferHoldAddress => null;

    /// <summary>Whether tile uploads must claim one of the blank's remaining transfer slots.</summary>
    public virtual bool SharesTileUploadBudget => false;

    /// <summary>Whether the library also writes the shadow of registers 8 and 9.</summary>
    public virtual bool UsesScrollShadow => false;

    /// <summary>
    /// The most lines of the screen at which the library changes register 8 in a frame, with the split calls of
    /// <see cref="MasterSystemVideoTransfers"/>; 0 in a program that scrolls the screen whole, which takes no line interrupt.
    /// </summary>
    public virtual int ScrollSplits => 0;

    /// <summary>Whether the VDP hides the first eight pixels of each line.</summary>
    public virtual bool BlanksLeftColumn => false;

    /// <summary>Whether the extension supplies the routine that publishes the shadow SAT.</summary>
    public virtual bool UsesSpriteTable => false;

    /// <summary>Emits boot state initialization with the display off.</summary>
    public virtual void EmitBootStateInitialization(MasterSystemLoweringContext context) { }

    /// <summary>Emits the boot's last work in the fixed region, once the display is set up, before the program flow starts.</summary>
    public virtual void EmitBootEnd(MasterSystemLoweringContext context) { }

    /// <summary>Additional queued writes to flush with interrupts off at vblank_cell_flush.</summary>
    public virtual void EmitBeforeCellFlush(MasterSystemLoweringContext context) { }

    /// <summary>VBlank work between the hardware cell queue and SAT publication.</summary>
    public virtual void EmitBeforeSpriteUpload(MasterSystemLoweringContext context) { }

    /// <summary>VBlank transfers after SAT publication, before the hardware tile upload queue.</summary>
    public virtual void EmitBeforeTileUploads(MasterSystemLoweringContext context) { }

    /// <summary>
    /// Optionally emits startup activation (taking ownership of initial display enable). Returning <c>true</c>
    /// suppresses the default boot display-on sequence.
    /// </summary>
    public virtual bool TryEmitStartupActivation(MasterSystemLoweringContext context) => false;

    /// <summary>
    /// Optionally claims boot display hold with the display already off; returning a non-none policy suppresses
    /// the default VBlank-aligned display-on sequence.
    /// </summary>
    public virtual MasterSystemBootDisplayHold TryEmitBootDisplayHold(MasterSystemLoweringContext context) =>
        MasterSystemBootDisplayHold.None;

    /// <summary>
    /// With interrupts off at the start of VBlank, before the target writes the program's scroll to the scroll registers:
    /// an extension that shows another scroll writes it and jumps to <paramref name="written"/>, past that write.
    /// </summary>
    public virtual void EmitFrameScrollOverride(MasterSystemLoweringContext context, string written) { }

    /// <summary>Runs with interrupts off at the start of VBlank, after the scroll, to release any hold of the display.</summary>
    public virtual void EmitDisplayHoldRelease(MasterSystemLoweringContext context) { }

    /// <summary>Checks that the frames fit after the overlay has reserved its hardware sprites.</summary>
    public virtual void RequireSpritesFit(IMasterSystemObjectPatterns objectPatterns) { }

    /// <summary>The sections the extension adds to the build report, including any overlay.</summary>
    public virtual IEnumerable<BuildReportSection> ReportSections(IMasterSystemObjectPatterns objectPatterns) => [];

    /// <summary>Additional fixed video routines after the hardware cell queue.</summary>
    public virtual void EmitVideoRoutines(MasterSystemLoweringContext context) { }

    /// <summary>
    /// Prepares runtime cell-write lowering over the hardware cell-write queue, reserving the RAM it keeps from
    /// <see cref="MasterSystemCellWriteSetup.Ram"/>, before the program's storage is placed. It is the last hook that
    /// reserves RAM, so an extension reserves there what it reserves after every other block.
    /// </summary>
    public virtual void PrepareCellWrites(MasterSystemCellWriteSetup setup) { }

    /// <summary>Hands the extension the target's lowering services once they exist, after every preparation hook ran.</summary>
    public virtual void AttachLoweringContext(MasterSystemLoweringContext context) { }

    /// <summary>
    /// Emits the boot-time initialization of the extension's buffered background cells and sprite table, after the
    /// hardware's own and before the boot hides the raw <c>sprite_entry_set</c> entries.
    /// </summary>
    public virtual void EmitBootCellInitialization(MasterSystemLoweringContext context) { }

    /// <summary>
    /// Emits the routines that lead the fixed region's routines, such as the frame end
    /// at <see cref="IMasterSystemHardwarePrimitives.SpriteFrameEndLabel"/> that publishes them.
    /// </summary>
    public virtual void EmitLeadingFixedRoutines(MasterSystemLoweringContext context) { }

    /// <summary>Emits cell-write routines right after the hardware cell-write queue routines, returning true when emitted.</summary>
    public virtual bool TryEmitCellWriteRoutines(MasterSystemLoweringContext context) => false;
}

internal sealed class MasterSystemHardwarePrimitives(
    SmsBuilder builder,
    MasterSystemProfile profile,
    MasterSystemBackgroundImage background,
    MasterSystemDataPlacement data,
    bool writesSpriteEntries,
    int reservedSpriteCount,
    Action emitDiscardCellWriteQueue,
    Action emitQueueCellAtHlCall,
    Action emitCellWriteQueueCellRoutine) : IMasterSystemHardwarePrimitives
{
    private readonly HashSet<string> emittedFixedBlobs = new(StringComparer.Ordinal);

    internal bool HasEmittedFixedBlob(string label) => emittedFixedBlobs.Contains(label);

    public MasterSystemProfile Profile => profile;

    public bool UsesBankedRom => builder.SegaMapper is not null;

    public ushort FramePendingAddress => MasterSystemRuntimeMemoryLayout.Interrupts.FramePending;

    public int TileBytes => MasterSystemVram.TileBytes;

    public int BankSize => MasterSystemRomBuilder.BankSize;

    public int NameTableColumns => MasterSystemVram.NameTableColumns;

    public int NameTableRows => MasterSystemVram.NameTableRows;

    public int NameTableRowBytes => MasterSystemRomBuilder.NameTableRowBytes;

    public ushort NameTableVramAddress => MasterSystemVram.NameTable;

    public ushort SpritePatternsVramAddress => MasterSystemVram.SpritePatterns;

    public ushort CramWriteCommand => 0xC000;

    public int CramBytesPerColor => profile.CramBytesPerColor;

    public int ColorComponentBits => MasterSystemTarget.ColorFieldBits(profile.Capabilities.Color.ColorSpace);

    public int SpriteCramEntry => MasterSystemObjectPatternWindow.CramBase;

    public byte WindowScrollY => MasterSystemRomBuilder.WindowScrollY(profile);

    public string NameTableLabel => MasterSystemRomBuilder.NameTableLabel;

    public bool IsNameTableBanked => MasterSystemRomBuilder.NameTableIsBanked(background, data);

    public (int FirstRow, int RowCount)? DrawnNameTableRange =>
        background.NameTableRows is { } drawn ? (drawn.FirstRow, drawn.Words.Length / NameTableRowBytes) : null;

    public ushort VramWriteCommand(ushort vramAddress) => (ushort)(0x4000 | vramAddress);

    public bool IsDataBanked(string label) => data.BankOf(label) is not null;

    public void EmitSelectDataBank(string label) => data.EmitSelect(builder, label);

    public void EmitSelectStoredSlot2Bank(ushort bankAddress) =>
        MasterSystemDataPlacement.EmitSelectStored(builder, bankAddress);

    public void EmitRomDataBlobIfFixed(Z80FamilyRomDataBlob blob)
    {
        emittedFixedBlobs.Add(blob.Label);
        data.EmitIfFixed(builder, MasterSystemDataBlob.From(blob));
    }

    public void EmitRegisterWriteWithInterruptsOff(int register, byte value) =>
        MasterSystemRomBuilder.EmitRegister(builder, register, value);

    public void EmitRegisterWriteFromAWithInterruptsOff(int register) =>
        MasterSystemRomBuilder.EmitRegisterFromA(builder, register);

    public void EmitDisplayOffWithInterruptsOff() =>
        MasterSystemRomBuilder.EmitRegister(builder, 1, MasterSystemRomBuilder.DisplayOffRegister1);

    public void EmitDisplayOnWithInterruptsOff() =>
        MasterSystemRomBuilder.EmitRegister(builder, 1, MasterSystemRomBuilder.DisplayOnRegister1);

    public void EmitAwaitFrameInterrupt() =>
        MasterSystemRomBuilder.EmitAwaitFrameInterrupt(builder);

    public void EmitSelectSlot2BankFromA() =>
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);

    public ushort Slot2WindowAddress => MasterSystemSegaMapperBanking.WindowAddress;

    public void EmitRestoreFlowBank() =>
        MasterSystemDataPlacement.EmitRestoreFlowBank(builder);

    public void EmitReadVdpStatusToA() =>
        builder.Emit(0xDB, MasterSystemRomBuilder.VdpControl);

    public void EmitVdpControlWordFromHl()
    {
        builder.LoadAFromL();
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpControl);
        builder.LoadAFromH();
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpControl);
    }

    public void EmitVdpControlWordFromDe()
    {
        builder.LoadAFromE();
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpControl);
        builder.LoadAFromD();
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpControl);
    }

    public void EmitLoadVdpControlPortToC() =>
        builder.Emit(0x0E, MasterSystemRomBuilder.VdpControl);

    public void EmitVdpControlWordFromDeViaC()
    {
        builder.Emit(0xED, 0x59); // OUT (C),E
        builder.Emit(0xED, 0x51); // OUT (C),D
    }

    public void EmitVdpCellsFromHlB(string loopLabel)
    {
        EmitLoadVdpDataPortToC();
        builder.Label(loopLabel);
        builder.Emit(0x0C);       // INC C: the control port
        builder.Emit(0xED, 0xA3); // OUTI
        builder.Emit(0xED, 0xA3); // OUTI
        builder.Emit(0x0D);       // DEC C: the data port
        builder.Emit(0xED, 0xA3); // OUTI
        builder.Emit(0xED, 0xA3); // OUTI
        builder.JumpAbsolute(0xC2, loopLabel); // JP NZ: B is not 0
    }

    public void EmitVdpControlByteFromA() =>
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpControl);

    public void EmitLoadVdpDataPortToC() =>
        builder.Emit(0x0E, MasterSystemRomBuilder.VdpData);

    public void EmitVdpDataTileFromHlViaC()
    {
        for (var index = 0; index < TileBytes; index++)
        {
            builder.Emit(0xED, 0xA3); // OUTI
        }
    }

    public void EmitVdpDataByteFromA() =>
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpData);

    public void EmitPsgByteFromA() =>
        builder.Emit(0xD3, MasterSystemRomBuilder.PsgPort);

    public void EmitLoadPsgPortToC() =>
        builder.Emit(0x0E, MasterSystemRomBuilder.PsgPort);

    public void EmitVdpTileEntryFromA()
    {
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpData);
        EmitTileAttributeToA();
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpData);
    }

    public void EmitVdpDataCopyFromHlBc(string labelPrefix)
    {
        var pages = builder.CreateLabel($"{labelPrefix}_pages");
        var tail = builder.CreateLabel($"{labelPrefix}_tail");
        var copied = builder.CreateLabel($"{labelPrefix}_copied");
        builder.Emit(0x50); // LD D,B: whole pages
        builder.Emit(0x59); // LD E,C: tail bytes
        builder.Emit(0x0E, MasterSystemRomBuilder.VdpData); // LD C,$BE
        builder.Label(pages);
        builder.LoadAFromD();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, tail); // JR Z
        builder.Emit(0x06, 0x00); // LD B,0: 256 bytes
        builder.Emit(0xED, 0xB3); // OTIR
        builder.Emit(0x15); // DEC D
        builder.JumpRelative(0x18, pages); // JR
        builder.Label(tail);
        builder.LoadAFromE();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, copied); // JR Z
        builder.LoadBFromA();
        builder.Emit(0xED, 0xB3); // OTIR
        builder.Label(copied);
    }

    public void EmitCramWriteFromHlB()
    {
        MasterSystemRomBuilder.EmitControlWord(builder, 0xC000);
        builder.Emit(0x0E, MasterSystemRomBuilder.VdpData); // LD C,$BE
        builder.Emit(0xED, 0xB3); // OTIR
    }

    public void EmitClearNameTable(int rows, int firstRow = 0) =>
        MasterSystemRomBuilder.EmitNameTableClear(builder, rows, firstRow);

    public void EmitClearSpriteTable(bool retainsSprites)
    {
        if (retainsSprites && writesSpriteEntries)
        {
            MasterSystemSpriteEntries.EmitHideShadowSprites(builder, reservedSpriteCount);
        }

        MasterSystemRomBuilder.EmitControlWord(builder, (ushort)(0x4000 | MasterSystemVram.SpriteAttributeTable));
        builder.LoadAImmediate(MasterSystemSpriteEntries.EndOfList);
        builder.Emit(0xD3, MasterSystemRomBuilder.VdpData);
    }

    public void EmitTileAttributeToA() =>
        MasterSystemCellWriteQueuePrimitives.EmitTileAttributeToA(builder, background.SpritePaletteTiles);

    public void EmitHlModulo(int cells, ushort? size, bool signed = false) =>
        MasterSystemMathHelpers.EmitHlModulo(new Z80FamilyCodeBuilderAdapter(builder), cells, size, signed);

    public void EmitOpenVBlankBudget(IReadOnlyList<ushort> flags) =>
        MasterSystemVBlankBudget.EmitOpen(builder, flags);

    public void EmitProtectedTransfer(Action emit)
    {
        builder.Emit(0xF3); // DI: interrupt status reads would split control-port writes
        emit();
        builder.Emit(0xFB); // EI
    }

    public void EmitAdmitVBlankJobOrReturn() =>
        MasterSystemVBlankBudget.EmitTakeOrReturn(builder);

    public void EmitFreeVBlankJobs() =>
        MasterSystemVBlankBudget.EmitFree(builder);

    public byte HiddenSpriteY => MasterSystemSpriteEntries.HiddenY;

    public string SpriteFrameEndLabel => MasterSystemSpriteEntries.FrameEndLabel;

    public void EmitFullSpriteTableUpload() => MasterSystemSpriteEntries.EmitFullSpriteTableUpload(builder);

    public void EmitSpriteTableUpload(ushort countAddress) => MasterSystemSpriteEntries.EmitSpriteTableUpload(builder, countAddress);

    public void EmitDiscardCellWriteQueue() => emitDiscardCellWriteQueue();

    public void EmitQueueCellAtHlCall() => emitQueueCellAtHlCall();

    public void EmitCellWriteQueueCellRoutine() => emitCellWriteQueueCellRoutine();
}
