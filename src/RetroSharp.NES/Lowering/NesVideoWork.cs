namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>NES PPU nametable geometry constants shared by frame planning and library lowering.</summary>
public static class NesHardwareGeometry
{
    public const int NameTableRows = 30;
    public const int FourScreenRows = 60;
    public const int RingColumns = 64;
    public const int MaximumColumnPayloadLength = FourScreenRows;

    public static int TopY(int heldRows) => (heldRows - FourScreenRows) * NesTarget.Capabilities.TileSize.Height;
}

/// <summary>One emitted run of a static column band: the nametable row it targets, its payload index, and its row count.</summary>
public readonly record struct NesPackedColumnRun(int Row, int PayloadIndex, int Rows);

/// <summary>Shape of a packed background column commit: fixed nametable row range from its start, its runs and attribute groups.</summary>
public readonly record struct NesPackedColumnCommit(int Start, int Length)
{
    public int AttributeCount => AttributeGroups.Count();

    public IEnumerable<NesPackedColumnRun> TileRuns
    {
        get
        {
            var staged = 0;
            var cursor = Start;
            while (staged < Length)
            {
                var nameTableTop = cursor < NesHardwareGeometry.NameTableRows ? 0 : NesHardwareGeometry.NameTableRows;
                var segment = Math.Min(
                    Length - staged,
                    nameTableTop + NesHardwareGeometry.NameTableRows - cursor);
                yield return new NesPackedColumnRun(cursor, staged, segment);
                staged += segment;
                cursor = (cursor + segment) % NesHardwareGeometry.FourScreenRows;
            }
        }
    }

    public IEnumerable<NesPackedColumnRun> AttributeGroups
    {
        get
        {
            var index = 0;
            var covered = 0;
            var cursor = Start;
            while (covered < Length)
            {
                var nameTableTop = cursor < NesHardwareGeometry.NameTableRows ? 0 : NesHardwareGeometry.NameTableRows;
                var groupEnd = Math.Min(
                    nameTableTop + NesHardwareGeometry.NameTableRows,
                    nameTableTop + (cursor - nameTableTop) / 4 * 4 + 4);
                yield return new NesPackedColumnRun(cursor, index, groupEnd - cursor);
                index++;
                covered += groupEnd - cursor;
                cursor = groupEnd % NesHardwareGeometry.FourScreenRows;
            }
        }
    }
}

/// <summary>Optional VBlank work sharing proved by <see cref="NesFramePlan"/> for a static column band.</summary>
public readonly record struct NesVideoSafeSharing(bool ColumnBesideUpload, bool ColumnBesideDrain, bool TwoColumns);

/// <summary>ABI constant group supplied by a machine extension for <see cref="NesRuntimeAbiProjection"/>.</summary>
public sealed record NesAbiConstantGroup(string GroupName, Type ConstantsType, IReadOnlyList<Type> MemberTypes);

/// <summary>Resident map tables handed to library-owned fixed and pinned-R7 data emission.</summary>
public sealed record NesResidentMapDataInput(
    IReadOnlyList<byte[]>? ColumnAttributeRows,
    bool IncludeLegacyData,
    bool UsesResidentGrid);

/// <summary>
/// Per-build packed runtime plan created by a <see cref="NesMachineExtension"/> and consumed by
/// <see cref="NesRomBuilder"/> and <see cref="NesRomLayoutPlanner"/> for layout, pinned R7 tables,
/// fixed symbols, and runtime emission.
/// </summary>
public interface INesPackedRuntimePlan
{
    bool EmitsColumnAnimationTables { get; }

    bool SupportsDirectRawVisualRead { get; }

    byte[] ColumnAttributeBytes { get; }

    byte[] ColumnPlaneCopies { get; }

    string ValidateLabel { get; }

    string InitializeLabel { get; }

    byte[] BuildColumnAnimationTables(ushort baseAddress);

    string? SlowLookupSizeWarning();

    int PinnedLookupDataLength(bool usePackedColumns, bool includeAttributes);

    int DefinePinnedLookupLabels(INesCodeBuilder builder, int startAddress, bool usePackedColumns, bool includeAttributes);

    void EmitPinnedLookupData(INesCodeBuilder pinnedBuilder, bool usePackedColumns, bool includeAttributes);

    (int End, int? ColumnAnimationStart) DefinePinnedColumnTableLabels(
        INesCodeBuilder builder,
        int startAddress,
        bool emitsColumnAnimationTables,
        int columnAnimationReserveBytes,
        bool usesSeparateTables);

    void EmitPinnedColumnTables(
        INesCodeBuilder pinnedBuilder,
        bool emitsColumnAnimationTables,
        int? columnAnimationStart,
        bool usesSeparateTables);

    void EmitRuntime(
        NesLoweringContext context,
        NesR6PagedPlacement? placement,
        INesScrollEmitter? scroll,
        bool optimizeBankedRawAccess,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool emitsColumnAnimationTables);
}

/// <summary>Physical input to the extension emitting scroll and nametable work.</summary>
public sealed record NesVideoSetup(
    INesObjectPatterns Patterns,
    bool FourScreens,
    bool PackedColumns,
    bool SeparateTables,
    bool Straddles,
    bool HasTransfers,
    bool PackedPlaced,
    byte PpuControl,
    Func<string, Exception> BankingFailure,
    bool ShareOperations,
    INesPackedRuntimePlan? PackedPlan);

public interface INesScrollEmitter
{
    bool ControlsScroll { get; }

    bool PreparesPackedColumns { get; }

    void AttachLoweringContext(NesLoweringContext context);

    void EmitScrollInitialization();

    void EmitInitialScroll();

    void EmitRestoreScroll(bool lastWrite);

    void EmitColumnLeadAndRequestSubroutines();

    void EmitColumnAndScrollRoutines();

    void EmitScrollRestartRoutine();

    void EmitNameTableRows(bool isMmc3);
}

internal sealed class NoScrollEmitter : INesScrollEmitter
{
    public static NoScrollEmitter Instance { get; } = new();

    bool INesScrollEmitter.ControlsScroll => false;

    bool INesScrollEmitter.PreparesPackedColumns => false;

    void INesScrollEmitter.AttachLoweringContext(NesLoweringContext context) { }

    void INesScrollEmitter.EmitScrollInitialization() { }

    void INesScrollEmitter.EmitInitialScroll() { }

    void INesScrollEmitter.EmitRestoreScroll(bool lastWrite) { }

    void INesScrollEmitter.EmitColumnLeadAndRequestSubroutines() { }

    void INesScrollEmitter.EmitColumnAndScrollRoutines() { }

    void INesScrollEmitter.EmitScrollRestartRoutine() { }

    void INesScrollEmitter.EmitNameTableRows(bool isMmc3) { }
}
