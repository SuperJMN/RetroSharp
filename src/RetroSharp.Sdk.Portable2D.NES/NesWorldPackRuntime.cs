namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed record NesWorldPackPlaneRuntimeDescriptor(
    uint Offset,
    ushort StoredBytes,
    ushort DecodedBytes,
    byte IdBytes,
    ushort IdCount);

internal sealed record NesWorldPackAttributePlan(
    int Columns,
    int Rows,
    byte[] Bytes,
    int ColumnOffset,
    byte[] ColumnBytes)
{
    /// <summary>
    /// The world's attribute bytes: a grid of its own 4x4-tile blocks, and the column table a static camera band
    /// commits, whose rows follow the nametable attribute blocks of a band that holds world row 0 at nametable row
    /// <paramref name="bandStartRow"/>; Columns entries a row.
    /// </summary>
    public static NesWorldPackAttributePlan Create(WorldPack pack, int bandStartRow = 0)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentOutOfRangeException.ThrowIfNegative(bandStartRow);
        if (pack.Descriptor.TargetCellStride != 2)
        {
            throw new InternalCompilerError(
                $"NES WorldPack attributes require targetCellStride 2; received {pack.Descriptor.TargetCellStride}.");
        }

        var columns = (pack.Descriptor.HardwareWidth + 3) / 4;
        var rows = (pack.Descriptor.HardwareHeight + 3) / 4;
        var bytes = new byte[checked(columns * rows)];
        for (var blockY = 0; blockY < rows; blockY++)
        {
            for (var blockX = 0; blockX < columns; blockX++)
            {
                var value = 0;
                for (var quadrantY = 0; quadrantY < 2; quadrantY++)
                {
                    for (var quadrantX = 0; quadrantX < 2; quadrantX++)
                    {
                        var slot = NesAttributePaletteVote.MostCommonSlot(
                            blockX * 4 + quadrantX * 2,
                            blockY * 4 + quadrantY * 2,
                            (x, y) => PaletteCellAt(pack, x, y));
                        value |= slot << ((quadrantY * 2 + quadrantX) * 2);
                    }
                }

                bytes[blockY * columns + blockX] = checked((byte)value);
            }
        }

        // The column table holds one byte per attribute block a column of the band crosses, top to bottom: the
        // band puts world row 0 at nametable row bandStartRow, and each nametable restarts its grouping every
        // 30 rows, so its eighth block has only two rows and its lower quadrants take slot 0 rather than palette
        // provenance from the next nametable (#1615).
        var blocks = Enumerable.Range(bandStartRow, pack.Descriptor.HardwareHeight)
            .Select(row =>
            {
                var nameTableTop = row / 30 * 30;
                return (NameTableTop: nameTableTop, BlockTop: nameTableTop + (row - nameTableTop) / 4 * 4);
            })
            .Distinct()
            .ToArray();
        var columnBytes = new byte[checked(columns * blocks.Length)];
        for (var physicalRow = 0; physicalRow < blocks.Length; physicalRow++)
        {
            var (nameTableTop, blockTop) = blocks[physicalRow];
            for (var blockX = 0; blockX < columns; blockX++)
            {
                var value = 0;
                for (var quadrantY = 0; quadrantY < 2; quadrantY++)
                {
                    var quadrantTop = blockTop + quadrantY * 2;
                    for (var quadrantX = 0; quadrantX < 2; quadrantX++)
                    {
                        var slot = quadrantTop >= nameTableTop + 30
                            ? 0
                            : NesAttributePaletteVote.MostCommonSlot(
                                blockX * 4 + quadrantX * 2,
                                quadrantTop - bandStartRow,
                                (x, y) => PaletteCellAt(pack, x, y));
                        value |= slot << ((quadrantY * 2 + quadrantX) * 2);
                    }
                }

                columnBytes[physicalRow * columns + blockX] = checked((byte)value);
            }
        }

        var columnOffset = (bytes.Length + byte.MaxValue) / 256 * 256;
        return new NesWorldPackAttributePlan(columns, rows, bytes, columnOffset, columnBytes);
    }

    private static NesPaletteCell PaletteCellAt(WorldPack pack, int x, int y)
    {
        if (x < 0 || x >= pack.Descriptor.HardwareWidth || y < 0 || y >= pack.Descriptor.HardwareHeight)
        {
            return new NesPaletteCell(0, false);
        }

        // The second byte of a NES expansion holds its attribute metadata.
        var metadata = pack.TargetCellAt(x, y)[1];
        return new NesPaletteCell(metadata & 0x03, (metadata & 0x04) != 0);
    }
}

internal sealed record NesWorldPackRuntimePlan(
    WorldPack Pack,
    byte[] SerializedBytes,
    NesWorldPackRuntimeLayout Offsets,
    byte[] HeaderBytes,
    byte[] CollisionProfileBytes,
    byte[] TargetExpansionBytes,
    NesWorldPackAttributePlan Attributes,
    byte[] DirectoryBytes,
    IReadOnlyList<NesWorldPackPlaneRuntimeDescriptor> Planes,
    bool UsesFastLookup,
    NesTiledAnimationPlan? Animations,
    WorldPackRuntimeGeometry Geometry,
    Portable2DNesRam.WorldPackRam Ram) : INesPackedRuntimePlan
{
    /// <summary>
    /// The staging slots in the staging block of the attempt that emits this plan; a scene's plan whose slots outgrow
    /// the block the staged world's plan sized fails the build.
    /// </summary>
    internal NesWorldPackRuntimeLayout Layout
    {
        get
        {
            var staging = Ram.Staging.Required();
            if (Offsets.TotalBytes > staging.Length)
            {
                throw new InternalCompilerError(
                    $"A packed scene stages {Offsets.TotalBytes} bytes, past the {staging.Length} bytes the staged world's staging holds.");
            }

            return Offsets.At(staging.Start);
        }
    }

    /// <summary>The WorldPack reader's state of the attempt that emits this plan.</summary>
    internal Portable2DNesRam.WorldPackBlock State => Ram.State.Required();

    private Portable2DNesFrames.ColumnsTable? AnimatedColumns { get; } = Portable2DNesFrames.ColumnsTable.Create(Pack, Animations);

    public bool EmitsColumnAnimationTables => AnimatedColumns is not null;

    public bool SupportsDirectRawVisualRead => NesWorldPackRuntimeEmitter.SupportsDirectRawVisualRead(this);

    public byte[] ColumnAttributeBytes => Attributes.ColumnBytes;

    public byte[] ColumnPlaneCopies => NesWorldPackRuntimeEmitter.ColumnPlaneCopies(this);

    public string ValidateLabel => NesWorldPackRuntimeEmitter.WorldPackValidateLabel;

    public string InitializeLabel => NesWorldPackRuntimeEmitter.WorldPackInitializeLabel;

    internal Func<NesCellRowsEntries?>? CollisionRows { get; init; }

    public bool ReadsRowsInPlace(bool placed) => new NesWorldPackCollisionLookupEmitter(Ram).ReadsRowsInPlace(this, placed);

    public byte[] BuildColumnAnimationTables(ushort baseAddress) =>
        Portable2DNesFrames.ColumnsTable.TablesOf(AnimatedColumns, baseAddress);

    string? INesPackedRuntimePlan.SlowLookupSizeWarning() => SlowLookupSizeWarning();

    public int PinnedLookupDataLength(bool usePackedColumns, bool includeAttributes) =>
        NesWorldPackRuntimeEmitter.PinnedLookupDataLength(this, usePackedColumns, includeAttributes);

    public int DefinePinnedLookupLabels(INesCodeBuilder builder, int startAddress, bool usePackedColumns, bool includeAttributes)
    {
        // A program whose packed scenes switch their own tables reads the active scene's banks from RAM, which an
        // activation fills.
        if (Ram.Tables is { } tables)
        {
            builder.DefineExternalLabel(NesWorldPackRuntimeEmitter.R6BankTableLabel, tables.ActivePackBanks);
        }

        return NesWorldPackRuntimeEmitter.DefinePinnedLookupLabels(builder, this, startAddress, usePackedColumns, includeAttributes);
    }

    public void EmitPinnedLookupData(INesCodeBuilder pinnedBuilder, bool usePackedColumns, bool includeAttributes) =>
        new NesWorldPackRuntimeEmitter(Ram).EmitPinnedLookupData(pinnedBuilder, this, usePackedColumns, includeDirectRawAddresses: true, includeAttributes: includeAttributes);

    public (int End, int? ColumnAnimationStart) DefinePinnedColumnTableLabels(
        INesCodeBuilder builder,
        int startAddress,
        bool emitsColumnAnimationTables,
        int columnAnimationReserveBytes,
        bool usesSeparateTables) =>
        new NesWorldPackRuntimeEmitter(Ram).DefinePinnedColumnTableLabels(
            builder,
            this,
            startAddress,
            emitsColumnAnimationTables,
            columnAnimationReserveBytes,
            usesSeparateTables);

    public void EmitPinnedColumnTables(
        INesCodeBuilder pinnedBuilder,
        bool emitsColumnAnimationTables,
        int? columnAnimationStart,
        bool usesSeparateTables) =>
        NesWorldPackRuntimeEmitter.EmitPinnedColumnTables(
            pinnedBuilder,
            this,
            emitsColumnAnimationTables,
            columnAnimationStart,
            usesSeparateTables);

    public void EmitRuntime(
        NesLoweringContext context,
        NesR6PagedPlacement? placement,
        INesScrollEmitter? camera,
        bool optimizeBankedRawAccess,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool emitsColumnAnimationTables) =>
        new NesWorldPackRuntimeEmitter(Ram).Emit(
            context.Builder,
            context.Hardware,
            this,
            placement,
            camera as Portable2DNesCamera,
            optimizeBankedRawAccess,
            usesSeparateTables,
            hasStraddlingVisualPlanes,
            emitsColumnAnimationTables,
            CollisionRows?.Invoke());

    /// <summary>
    /// <paramref name="bandStartRow"/> is the nametable row the world's row 0 lands at, which the column
    /// attributes follow.
    /// </summary>
    public static NesWorldPackRuntimePlan Create(
        byte[] serializedBytes,
        NesTiledAnimationPlan? animations = null,
        int bandStartRow = 0,
        Portable2DNesRam.WorldPackRam? ram = null)
    {
        ArgumentNullException.ThrowIfNull(serializedBytes);
        var pack = WorldPackSerializer.Deserialize(serializedBytes);
        var descriptor = pack.Descriptor;
        if (descriptor.TargetCellStride != 2)
        {
            throw new InternalCompilerError(
                $"NES WorldPack v1 requires targetCellStride 2; received {descriptor.TargetCellStride}.");
        }

        var geometry = WorldPackRuntimeGeometry.Create(pack);
        var targetExpansionBytes = geometry.TargetExpansions(serializedBytes);
        for (var byteOffset = 1; byteOffset < targetExpansionBytes.Length; byteOffset += 2)
        {
            var reserved = targetExpansionBytes[byteOffset] & 0xF8;
            if (reserved != 0)
            {
                throw new InternalCompilerError(
                    $"NES WorldPack expansion metadata byte {byteOffset / 2} contains reserved bits ${reserved:X2}.");
            }
        }

        var planes = geometry.Planes.Select((plane, index) => CreatePlane(plane, index)).ToList();

        var usesFastLookup = SupportsFastLookup(descriptor, planes);
        var layout = NesWorldPackRuntimeLayout.Create(descriptor.VisualIdBytes, descriptor.CollisionIdBytes);

        return new NesWorldPackRuntimePlan(
            pack,
            serializedBytes.ToArray(),
            layout,
            geometry.Header(serializedBytes),
            geometry.CollisionProfiles(serializedBytes),
            targetExpansionBytes,
            NesWorldPackAttributePlan.Create(pack, bandStartRow),
            geometry.Directory(serializedBytes),
            planes,
            usesFastLookup,
            animations,
            geometry,
            ram ?? new Portable2DNesRam.WorldPackRam());
    }

    private static bool SupportsFastLookup(
        WorldPackDescriptor descriptor,
        IReadOnlyList<NesWorldPackPlaneRuntimeDescriptor> planes) =>
        SupportsFastCoordinateLayout(descriptor, planes.Count / 2);

    internal static bool SupportsFastCoordinateLayout(WorldPackDescriptor descriptor, int chunkCount) =>
        SupportsFastCoordinateRepresentation(descriptor, chunkCount)
        && FastCoordinateSizeLimitations(descriptor, chunkCount).Count == 0;

    internal string? SlowLookupSizeWarning()
    {
        var descriptor = Pack.Descriptor;
        var chunkCount = Pack.Chunks.Count;
        if (UsesFastLookup || !SupportsFastCoordinateRepresentation(descriptor, chunkCount))
        {
            return null;
        }

        var limitations = FastCoordinateSizeLimitations(descriptor, chunkCount);
        return limitations.Count == 0
            ? null
            : $"NES WorldPack uses generic coordinate lookup because {string.Join(" and ", limitations)}. " +
              "Scrolling may miss gameplay ticks; check frame cadence for this map.";
    }

    private static bool SupportsFastCoordinateRepresentation(WorldPackDescriptor descriptor, int chunkCount) =>
        WorldPackRuntimeGeometry.HasTwoByTwoMetatilesWithByteCollisionIds(descriptor)
        && descriptor.VisualIdBytes == 1
        && descriptor.CollisionProfileCount * 4 <= 256
        && descriptor.HardwareWidth % descriptor.MetatileWidth == 0
        && chunkCount > 0
        && WorldPackRuntimeGeometry.LastChunkWidthOf(descriptor) is >= 1 and <= 8;

    private static IReadOnlyList<string> FastCoordinateSizeLimitations(
        WorldPackDescriptor descriptor,
        int chunkCount)
    {
        var limitations = new List<string>();
        if (descriptor.HardwareWidth > 320)
        {
            limitations.Add($"hardware width {descriptor.HardwareWidth} exceeds 320 cells");
        }

        if (descriptor.HardwareHeight > byte.MaxValue)
        {
            limitations.Add($"hardware height {descriptor.HardwareHeight} exceeds 255 cells");
        }

        if (chunkCount > byte.MaxValue)
        {
            limitations.Add($"{chunkCount} chunks exceed 255");
        }

        return limitations;
    }


    // The NES reads each cell of a plane where the pack stores it, so it takes raw planes only.
    private static NesWorldPackPlaneRuntimeDescriptor CreatePlane(WorldPackRuntimePlane plane, int index)
    {
        if (plane.Codec != WorldPackCodec.Raw)
        {
            throw new InternalCompilerError(
                $"NES WorldPack reads raw planes only, but the {plane.Kind.ToString().ToLowerInvariant()} plane of chunk {index / 2} uses {plane.Codec}. " +
                "Pack the scene with raw planes, as the Tiled scene importer does.");
        }

        if (plane.StoredBytes == 0 || plane.DecodedBytes == 0 || plane.DecodedBytes > 64 * plane.IdBytes)
        {
            throw new InternalCompilerError(
                $"NES WorldPack plane requires stored/decoded lengths within one 8x8 ID slot; stored={plane.StoredBytes}, decoded={plane.DecodedBytes}, idBytes={plane.IdBytes}.");
        }

        return new NesWorldPackPlaneRuntimeDescriptor(
            plane.Offset,
            plane.StoredBytes,
            plane.DecodedBytes,
            checked((byte)plane.IdBytes),
            checked((ushort)plane.IdCount));
    }
}

/// <summary>
/// The WorldPack staging's slots: from 0 as a plan lays them out, or placed at its staging block's start once a build
/// attempt reserved it.
/// </summary>
internal sealed record NesWorldPackRuntimeLayout(
    IReadOnlyList<RuntimeRamRange> VisualSlots,
    IReadOnlyList<RuntimeRamRange> CollisionSlots,
    IReadOnlyList<RuntimeRamRange> EdgeSlots,
    int TotalBytes)
{
    /// <summary>The staging a pack with one-byte visual and collision ids takes.</summary>
    internal const int CurrentStagingBytes = 408;

    /// <summary>
    /// The most the staging takes: every pack but one whose visual and collision ids are both two bytes, as the bytes
    /// <c>$0400-$0667</c> it had held them.
    /// </summary>
    internal const int MaximumStagingBytes = 616;

    private const string StagingName = "WorldPack staging";
    private const int ChunkCells = 64;
    private const int EdgeBytes =
        NesPackedCameraRuntime.AttributeStagingOffset + NesPackedCameraRuntime.MaximumAttributeBytes;

    public static NesWorldPackRuntimeLayout Create(int visualIdBytes, int collisionIdBytes)
    {
        WorldPackStagingLayoutAllocator.ValidateIdBytes(visualIdBytes, nameof(visualIdBytes));
        WorldPackStagingLayoutAllocator.ValidateIdBytes(collisionIdBytes, nameof(collisionIdBytes));

        var cursor = 0;
        var visualSlots = WorldPackStagingLayoutAllocator.CreatePair(Slot, visualIdBytes * ChunkCells, ref cursor);
        var collisionSlots = WorldPackStagingLayoutAllocator.CreatePair(Slot, collisionIdBytes * ChunkCells, ref cursor);
        var edgeSlots = WorldPackStagingLayoutAllocator.CreatePair(Slot, EdgeBytes, ref cursor);
        if (cursor > MaximumStagingBytes)
        {
            throw CapacityExceededException.Bytes(
                "NES",
                StagingName,
                cursor,
                MaximumStagingBytes,
                $"The NES scenes' tables use more than 256 distinct metatiles and more than 256 distinct collision patterns ({visualIdBytes}-byte and {collisionIdBytes}-byte ids): keep one of the two to 256.");
        }

        return new NesWorldPackRuntimeLayout(visualSlots, collisionSlots, edgeSlots, cursor);
    }

    /// <summary>The slots at <paramref name="start"/>.</summary>
    internal NesWorldPackRuntimeLayout At(ushort start) =>
        new(Moved(VisualSlots, start), Moved(CollisionSlots, start), Moved(EdgeSlots, start), TotalBytes);

    private static RuntimeRamRange[] Moved(IReadOnlyList<RuntimeRamRange> slots, ushort start) =>
        [.. slots.Select(slot => slot with { Start = checked((ushort)(slot.Start + start)) })];

    private static RuntimeRamRange Slot(int index, ushort start, int length) => new(StagingName + " slot", start, length);
}

internal sealed class NesWorldPackRuntimeEmitter(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    private Portable2DNesRam.CellQueryBlock Query => worldPack.Query.Required();

    internal const string WorldPackValidateLabel = "worldpack_validate";
    internal const string WorldPackVisualLookupLabel = "worldpack_visual_lookup";
    internal const string WorldPackInitializeLabel = "worldpack_initialize";
    internal const string WorldPackCollisionLookupLabel = "worldpack_collision_lookup";
    internal const string WorldPackCollisionRowsLabel = "worldpack_collision_rows";
    internal const string WorldPackCollisionBoxLabel = "worldpack_collision_box";
    internal const string WorldPackReadByteLabel = "worldpack_read_byte";
    internal const string WorldPackAttributesLabel = "worldpack_attributes";
    internal const string ReadAdvanceLabel = "worldpack_read_advance";
    internal const string TargetExpansionsLabel = "worldpack_target_expansions";
    internal const string VisualPlaneOffset0Label = "worldpack_visual_plane_offset_0";
    internal const string VisualPlaneOffset1Label = "worldpack_visual_plane_offset_1";
    internal const string VisualPlaneOffset2Label = "worldpack_visual_plane_offset_2";
    internal const string VisualPlaneOffset3Label = "worldpack_visual_plane_offset_3";
    internal const string CollisionPlaneOffset0Label = "worldpack_collision_plane_offset_0";
    internal const string CollisionPlaneOffset1Label = "worldpack_collision_plane_offset_1";
    internal const string CollisionPlaneOffset2Label = "worldpack_collision_plane_offset_2";
    internal const string CollisionPlaneOffset3Label = "worldpack_collision_plane_offset_3";
    internal const string CollisionProfilesLabel = "worldpack_collision_profiles";
    internal const string FastVisualPlaneDescriptorsLabel = "worldpack_fast_visual_plane_descriptors";
    internal const string FastCollisionPlaneDescriptorsLabel = "worldpack_fast_collision_plane_descriptors";
    internal const string FastVisualAddressLowLabel = "worldpack_fast_visual_address_low";
    internal const string FastVisualAddressHighLabel = "worldpack_fast_visual_address_high";
    internal const string FastVisualSegmentLabel = "worldpack_fast_visual_segment";
    internal const string FastCollisionAddressLowLabel = "worldpack_fast_collision_address_low";
    internal const string FastCollisionAddressHighLabel = "worldpack_fast_collision_address_high";
    internal const string FastCollisionSegmentLabel = "worldpack_fast_collision_segment";
    internal const string FastLoadPlaneDescriptorLabel = "worldpack_fast_load_plane_descriptor";
    internal const string R6BankTableLabel = "worldpack_r6_bank_table";

    /// <summary>A fast lookup's descriptor of one chunk's plane: its four-byte offset in the pack.</summary>
    internal const int FastPlaneDescriptorBytesPerChunk = 4;

    /// <summary>The copies, in the pinned R7 bank, of the visual planes an 8 KiB bank boundary splits.</summary>
    internal const string ColumnPlaneCopiesLabel = "worldpack_column_plane_copies";

    /// <summary>The tables of the animated cells the column prepare stamps (<see cref="Portable2DNesFrames.ColumnsTable"/>).</summary>
    internal const string ColumnAnimationLabel = "worldpack_column_animation";

    public void Emit(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        Portable2DNesCamera? camera,
        bool optimizeBankedRawAccess = false,
        bool usesSeparateTables = false,
        bool hasStraddlingVisualPlanes = false,
        bool emitsColumnAnimationTables = false,
        NesCellRowsEntries? collisionRows = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);

        builder.MeasureResidentRoutines("world-pack runtime", () =>
        {
            new NesWorldPackDecoderEmitter(worldPack).EmitReadByte(builder, hardware, plan, placement, usesSeparateTables);
            EmitValidation(builder, plan);
            new NesWorldPackDecoderEmitter(worldPack).EmitReadAdvance(builder);
            if (plan.UsesFastLookup)
            {
                new NesWorldPackDecoderEmitter(worldPack).EmitFastPlaneDescriptorReader(builder);
            }

            EmitLookups(builder, hardware, plan, placement, optimizeBankedRawAccess, collisionRows);
            EmitRuntimeInitialization(builder, plan);
        });
        if (camera is not null)
        {
            builder.MeasureResidentRoutines(
                "scroll and packed-column routines",
                () => camera.EmitPackedCameraRuntime(plan, emitsColumnAnimationTables, usesSeparateTables, hasStraddlingVisualPlanes));
        }
        if (placement is null)
        {
            builder.MeasureFixedBankRoutines(
                "world-pack runtime",
                () => EmitPinnedLookupData(
                    builder,
                    plan,
                    camera is not null,
                    includeDirectRawAddresses: false));
        }
    }

    internal static int DefinePinnedLookupLabels(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        int startAddress,
        bool includeColumnAttributes,
        bool includeAttributes = true)
    {
        var address = startAddress;
        builder.DefineExternalLabel(TargetExpansionsLabel, checked((ushort)address));
        address += plan.TargetExpansionBytes.Length;
        if (UsesFastCollisionLookup(plan))
        {
            builder.DefineExternalLabel(FastVisualPlaneDescriptorsLabel, checked((ushort)address));
            address += checked(plan.Pack.Chunks.Count * FastPlaneDescriptorBytesPerChunk);
            builder.DefineExternalLabel(FastCollisionPlaneDescriptorsLabel, checked((ushort)address));
            address += checked(plan.Pack.Chunks.Count * FastPlaneDescriptorBytesPerChunk);
            if (SupportsDirectRawVisualRead(plan))
            {
                builder.DefineExternalLabel(FastVisualAddressLowLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
                builder.DefineExternalLabel(FastVisualAddressHighLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
                builder.DefineExternalLabel(FastVisualSegmentLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
            }
            if (SupportsDirectRawCollisionRead(plan))
            {
                builder.DefineExternalLabel(FastCollisionAddressLowLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
                builder.DefineExternalLabel(FastCollisionAddressHighLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
                builder.DefineExternalLabel(FastCollisionSegmentLabel, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
            }
        }
        else
        {
            foreach (var label in VisualPlaneOffsetLabels.Concat(CollisionPlaneOffsetLabels))
            {
                builder.DefineExternalLabel(label, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
            }
        }
        if (UsesFastCollisionLookup(plan))
        {
            builder.DefineExternalLabel(CollisionProfilesLabel, checked((ushort)address));
            address += plan.CollisionProfileBytes.Length;
        }
        if (includeAttributes)
        {
            builder.DefineExternalLabel(WorldPackAttributesLabel, checked((ushort)address));
            address += AttributeDataLength(plan, includeColumnAttributes);
        }

        return address;
    }

    private static IEnumerable<NesWorldPackPlaneRuntimeDescriptor> VisualPlanes(NesWorldPackRuntimePlan plan) =>
        plan.Planes.Where((_, index) => index % 2 == 0);

    // A plane an 8 KiB bank boundary splits, which an R6 window does not show whole.
    private static bool Straddles(NesWorldPackPlaneRuntimeDescriptor plane) =>
        (plane.Offset & 0x1FFF) + plane.StoredBytes > 8 * 1_024;

    /// <summary>
    /// The copies of the visual planes a bank boundary splits, which the column prepare reads in
    /// the pinned R7 bank instead.
    /// </summary>
    internal static byte[] ColumnPlaneCopies(NesWorldPackRuntimePlan plan) =>
        VisualPlanes(plan)
            .Where(Straddles)
            .SelectMany(plane => plan.SerializedBytes.AsSpan(checked((int)plane.Offset), plane.StoredBytes).ToArray())
            .ToArray();

    // Each visual plane's address in the R6 window and its segment, or, with copiesAddress, the
    // address of its copy for a plane a bank boundary splits. When relativeCopiesSegment is set
    // (multi-scene shared R7, #4572), straddling planes carry their relative offset inside each scene's
    // per-scene ColumnPlaneCopies (high byte < $80, bit 7 clear) and segment = relativeCopiesSegment
    // (slot 8, selecting ActiveTablesBank automatically).
    private static (byte[] Low, byte[] High, byte[] Segment) VisualPlaneAddresses(
        NesWorldPackRuntimePlan plan,
        int? copiesAddress,
        byte? relativeCopiesSegment = null)
    {
        var planes = VisualPlanes(plan).ToArray();
        var copies = copiesAddress is not null || relativeCopiesSegment is not null;
        var low = new byte[planes.Length];
        var high = new byte[planes.Length];
        var segment = new byte[planes.Length];
        var copy = relativeCopiesSegment is not null ? 0 : (copiesAddress ?? 0);
        for (var index = 0; index < planes.Length; index++)
        {
            var plane = planes[index];
            segment[index] = checked((byte)(plane.Offset >> 13));
            if (copies && Straddles(plane))
            {
                low[index] = (byte)copy;
                high[index] = checked((byte)(copy >> 8));
                if (relativeCopiesSegment is { } copiesSegment)
                {
                    segment[index] = copiesSegment;
                }

                copy += plane.StoredBytes;
                continue;
            }

            low[index] = (byte)plane.Offset;
            high[index] = (byte)(0x80 | ((plane.Offset >> 8) & 0x1F));
        }

        return (low, high, segment);
    }

    private static readonly string[] VisualAddressLabels =
    [
        FastVisualAddressLowLabel,
        FastVisualAddressHighLabel,
        FastVisualSegmentLabel,
    ];

    private static readonly string[] VisualPlaneOffsetLabels =
    [
        VisualPlaneOffset0Label,
        VisualPlaneOffset1Label,
        VisualPlaneOffset2Label,
        VisualPlaneOffset3Label,
    ];

    private static readonly string[] CollisionPlaneOffsetLabels =
    [
        CollisionPlaneOffset0Label,
        CollisionPlaneOffset1Label,
        CollisionPlaneOffset2Label,
        CollisionPlaneOffset3Label,
    ];

    internal static bool UsesFastCollisionLookup(NesWorldPackRuntimePlan plan) => plan.UsesFastLookup;

    internal static bool SupportsDirectRawVisualRead(NesWorldPackRuntimePlan plan) =>
        plan.UsesFastLookup
        && plan.Planes
            .Where((_, index) => index % 2 == 0)
            .All(plane => (plane.Offset & 0x1FFF) + plane.DecodedBytes <= 8 * 1_024);

    internal static bool SupportsDirectRawCollisionRead(NesWorldPackRuntimePlan plan) =>
        plan.Planes
            .Where((_, index) => index % 2 == 1)
            .All(plane => (plane.Offset & 0x1FFF) + plane.DecodedBytes <= 8 * 1_024);

    private void EmitRuntimeInitialization(INesCodeBuilder builder, NesWorldPackRuntimePlan plan)
    {
        builder.Label(WorldPackInitializeLabel);
        builder.LoadAImmediate(0);
        EmitClearStaging(builder, plan.Layout);
        builder.StoreAAbsolute(Wp.CollisionCellYTag);
        builder.StoreAAbsolute(Query.HardwareXHigh);
        builder.StoreAAbsolute(Query.HardwareYHigh);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
    }

    private static void EmitClearStaging(INesCodeBuilder builder, NesWorldPackRuntimeLayout layout)
    {
        var start = layout.VisualSlots[0].Start;
        var remaining = layout.TotalBytes;
        while (remaining >= 512)
        {
            var loop = builder.CreateLabel("worldpack_staging_clear_pair");
            builder.LoadXImmediate(0);
            builder.Label(loop);
            builder.StoreAAbsoluteX(start);
            builder.StoreAAbsoluteX(checked((ushort)(start + 256)));
            builder.IncrementX();
            builder.BranchRelative(0xD0, loop); // BNE loop
            start = checked((ushort)(start + 512));
            remaining -= 512;
        }

        while (remaining >= 256)
        {
            var loop = builder.CreateLabel("worldpack_staging_clear_page");
            builder.LoadXImmediate(0);
            builder.Label(loop);
            builder.StoreAAbsoluteX(start);
            builder.IncrementX();
            builder.BranchRelative(0xD0, loop); // BNE loop
            start = checked((ushort)(start + 256));
            remaining -= 256;
        }

        if (remaining == 0)
        {
            return;
        }

        var tailLoop = builder.CreateLabel("worldpack_staging_clear_tail");
        builder.LoadXImmediate(0);
        builder.Label(tailLoop);
        builder.StoreAAbsoluteX(start);
        builder.IncrementX();
        builder.CompareXImmediate(remaining);
        builder.BranchRelative(0xD0, tailLoop); // BNE tailLoop
    }

    internal static int PinnedLookupDataLength(
        NesWorldPackRuntimePlan plan,
        bool includeColumnAttributes,
        bool includeAttributes = true)
    {
        var attributeBytes = includeAttributes ? AttributeDataLength(plan, includeColumnAttributes) : 0;
        if (UsesFastCollisionLookup(plan))
        {
            return checked(
                plan.TargetExpansionBytes.Length
                + plan.Pack.Chunks.Count * 2 * FastPlaneDescriptorBytesPerChunk
                + (SupportsDirectRawVisualRead(plan) ? plan.Pack.Chunks.Count * 3 : 0)
                + (SupportsDirectRawCollisionRead(plan) ? plan.Pack.Chunks.Count * 3 : 0)
                + plan.CollisionProfileBytes.Length
                + attributeBytes);
        }

        return checked(
            plan.TargetExpansionBytes.Length
            + plan.Pack.Chunks.Count * (VisualPlaneOffsetLabels.Length + CollisionPlaneOffsetLabels.Length)
            + attributeBytes);
    }

    internal void EmitPinnedLookupData(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        bool includeColumnAttributes,
        bool includeDirectRawAddresses = true,
        bool includeAttributes = true)
    {
        builder.Label(TargetExpansionsLabel);
        builder.Emit(plan.TargetExpansionBytes);
        var visualPlanes = plan.Planes.Where((_, index) => index % 2 == 0).ToArray();
        var collisionPlanes = plan.Planes.Where((_, index) => index % 2 == 1).ToArray();
        if (UsesFastCollisionLookup(plan))
        {
            builder.Label(FastVisualPlaneDescriptorsLabel);
            builder.Emit(FastPlaneDescriptorBytes(visualPlanes));
            builder.Label(FastCollisionPlaneDescriptorsLabel);
            builder.Emit(FastPlaneDescriptorBytes(collisionPlanes));
            if (includeDirectRawAddresses && SupportsDirectRawVisualRead(plan))
            {
                NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, FastVisualAddressLowLabel, visualPlanes, plane => (byte)plane.Offset);
                NesWorldPackPrgHelpers.EmitPlaneByteTable(
                    builder,
                    FastVisualAddressHighLabel,
                    visualPlanes,
                    plane => (byte)(0x80 | ((plane.Offset >> 8) & 0x1F)));
                NesWorldPackPrgHelpers.EmitPlaneByteTable(
                    builder,
                    FastVisualSegmentLabel,
                    visualPlanes,
                    plane => checked((byte)(plane.Offset >> 13)));
            }
            if (includeDirectRawAddresses && SupportsDirectRawCollisionRead(plan))
            {
                NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, FastCollisionAddressLowLabel, collisionPlanes, plane => (byte)plane.Offset);
                NesWorldPackPrgHelpers.EmitPlaneByteTable(
                    builder,
                    FastCollisionAddressHighLabel,
                    collisionPlanes,
                    plane => (byte)(0x80 | ((plane.Offset >> 8) & 0x1F)));
                NesWorldPackPrgHelpers.EmitPlaneByteTable(
                    builder,
                    FastCollisionSegmentLabel,
                    collisionPlanes,
                    plane => checked((byte)(plane.Offset >> 13)));
            }
        }
        else
        {
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, VisualPlaneOffset0Label, visualPlanes, plane => (byte)plane.Offset);
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, VisualPlaneOffset1Label, visualPlanes, plane => (byte)(plane.Offset >> 8));
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, VisualPlaneOffset2Label, visualPlanes, plane => (byte)(plane.Offset >> 16));
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, VisualPlaneOffset3Label, visualPlanes, plane => (byte)(plane.Offset >> 24));
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, CollisionPlaneOffset0Label, collisionPlanes, plane => (byte)plane.Offset);
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, CollisionPlaneOffset1Label, collisionPlanes, plane => (byte)(plane.Offset >> 8));
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, CollisionPlaneOffset2Label, collisionPlanes, plane => (byte)(plane.Offset >> 16));
            NesWorldPackPrgHelpers.EmitPlaneByteTable(builder, CollisionPlaneOffset3Label, collisionPlanes, plane => (byte)(plane.Offset >> 24));
        }
        if (UsesFastCollisionLookup(plan))
        {
            builder.Label(CollisionProfilesLabel);
            builder.Emit(plan.CollisionProfileBytes);
        }
        if (includeAttributes)
        {
            builder.Label(WorldPackAttributesLabel);
            builder.Emit(plan.Attributes.Bytes);
            if (includeColumnAttributes)
            {
                builder.Emit(new byte[plan.Attributes.ColumnOffset - plan.Attributes.Bytes.Length]);
                builder.Emit(plan.Attributes.ColumnBytes);
            }
        }
    }

    /// <summary>
    /// Defines, from <paramref name="startAddress"/>, the pinned R7 tables only a camera that prepares
    /// columns reads, which close the bank so that a program whose camera streams no column carries
    /// none: each chunk's visual plane address when the gameplay lookup does not already hold it, and
    /// for single-scene builds the copies of the visual planes a bank boundary splits and the column
    /// animation tables. Multi-scene packed builds keep per-scene copies and animation tables in R6
    /// and define <see cref="ColumnAnimationLabel"/> at RAM <see cref="Tables.ActiveColumnAnimationHeader"/> (#4572).
    /// </summary>
    internal (int End, int? ColumnAnimationStart) DefinePinnedColumnTableLabels(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        int startAddress,
        bool emitsColumnAnimationTables,
        int columnAnimationReserveBytes,
        bool usesSeparateTables = false)
    {
        var address = startAddress;
        if (!SupportsDirectRawVisualRead(plan))
        {
            foreach (var label in VisualAddressLabels)
            {
                builder.DefineExternalLabel(label, checked((ushort)address));
                address += plan.Pack.Chunks.Count;
            }
        }

        if (usesSeparateTables)
        {
            if (emitsColumnAnimationTables)
            {
                builder.DefineExternalLabel(ColumnAnimationLabel, Tables.ActiveColumnAnimationHeader);
            }

            return (address, null);
        }

        address += ColumnPlaneCopies(plan).Length;
        int? columnAnimationStart = null;
        if (emitsColumnAnimationTables)
        {
            columnAnimationStart = address;
            builder.DefineExternalLabel(ColumnAnimationLabel, checked((ushort)address));
            address += columnAnimationReserveBytes;
        }

        return (address, columnAnimationStart);
    }

    /// <summary>Emits the tables <see cref="DefinePinnedColumnTableLabels"/> laid out, at the builder's address.</summary>
    internal static void EmitPinnedColumnTables(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        bool emitsColumnAnimationTables,
        int? expectedColumnAnimationStart,
        bool usesSeparateTables = false)
    {
        if (!SupportsDirectRawVisualRead(plan))
        {
            EmitVisualAddressTables(
                builder,
                usesSeparateTables
                    ? VisualPlaneAddresses(plan, copiesAddress: null, relativeCopiesSegment: Portable2DNesRam.WorldPackTablesBlock.CopiesBankSlot)
                    : VisualPlaneAddresses(plan, builder.CurrentAddress + plan.Pack.Chunks.Count * VisualAddressLabels.Length));
        }

        if (usesSeparateTables)
        {
            return;
        }

        builder.Label(ColumnPlaneCopiesLabel);
        builder.Emit(ColumnPlaneCopies(plan));
        if (emitsColumnAnimationTables)
        {
            if (expectedColumnAnimationStart is { } expected && builder.CurrentAddress != expected)
            {
                throw new InternalCompilerError("NES column animation tables drifted from the address their label names.");
            }

            builder.Label(ColumnAnimationLabel);
            builder.Emit(plan.BuildColumnAnimationTables(checked((ushort)builder.CurrentAddress)));
        }
    }

    private static void EmitVisualAddressTables(INesCodeBuilder builder, (byte[] Low, byte[] High, byte[] Segment) addresses)
    {
        builder.Label(FastVisualAddressLowLabel);
        builder.Emit(addresses.Low);
        builder.Label(FastVisualAddressHighLabel);
        builder.Emit(addresses.High);
        builder.Label(FastVisualSegmentLabel);
        builder.Emit(addresses.Segment);
    }

    private static int AttributeDataLength(NesWorldPackRuntimePlan plan, bool includeColumnAttributes)
    {
        return includeColumnAttributes
            ? plan.Attributes.ColumnOffset + plan.Attributes.ColumnBytes.Length
            : plan.Attributes.Bytes.Length;
    }

    private static byte[] FastPlaneDescriptorBytes(IReadOnlyList<NesWorldPackPlaneRuntimeDescriptor> planes)
    {
        return planes
            .SelectMany(plane => new[]
            {
                (byte)plane.Offset,
                (byte)(plane.Offset >> 8),
                (byte)(plane.Offset >> 16),
                (byte)(plane.Offset >> 24),
            })
            .ToArray();
    }

    private void EmitValidation(INesCodeBuilder builder, NesWorldPackRuntimePlan plan)
    {
        var initialize = builder.CreateLabel("worldpack_validate_initialize");
        var loop = builder.CreateLabel("worldpack_validate_loop");
        var read = builder.CreateLabel("worldpack_validate_read");
        var bitLoop = builder.CreateLabel("worldpack_validate_crc_bit");
        var shiftOnly = builder.CreateLabel("worldpack_validate_crc_shift");
        var shifted = builder.CreateLabel("worldpack_validate_crc_shifted");
        var incremented = builder.CreateLabel("worldpack_validate_incremented");
        var complete = builder.CreateLabel("worldpack_validate_complete");
        var success = builder.CreateLabel("worldpack_validate_success");
        var malformed = builder.CreateLabel("worldpack_validate_malformed");
        var expected = NesWorldPackPrgHelpers.ComputeCrc16(plan.SerializedBytes.AsSpan(0, checked((int)plan.Pack.Descriptor.ChunkDataOffset)));

        builder.Label(WorldPackValidateLabel);
        builder.LoadAAbsolute(Wp.ValidationState);
        builder.CompareImmediate(1);
        var checkMalformed = builder.CreateLabel("worldpack_validate_check_malformed");
        builder.BranchRelative(0xD0, checkMalformed);
        builder.JumpAbsolute(success);
        builder.Label(checkMalformed);
        builder.CompareImmediate(2);
        builder.BranchRelative(0xD0, initialize);
        builder.JumpAbsolute(malformed);

        builder.Label(initialize);
        foreach (var address in new[]
                 {
                     Wp.SourceOffset0,
                     Wp.SourceOffset1,
                     Wp.SourceOffset2,
                     Wp.SourceOffset3,
                 })
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(address);
        }
        builder.LoadAImmediate(0xFF);
        builder.StoreAAbsolute(Wp.ValidationCrcLow);
        builder.StoreAAbsolute(Wp.ValidationCrcHigh);

        builder.Label(loop);
        new NesWorldPackPrgHelpers(worldPack).EmitOffsetEqualityCheck(builder, plan.Pack.Descriptor.ChunkDataOffset, complete, read);
        builder.Label(read);
        builder.CallSubroutine(WorldPackReadByteLabel);
        builder.JumpIf(0xB0, malformed);
        builder.StoreAAbsolute(Wp.ValidationByte);
        builder.LoadAAbsolute(Wp.ValidationCrcLow);
        builder.XorAbsolute(Wp.ValidationByte);
        builder.StoreAAbsolute(Wp.ValidationCrcLow);
        builder.LoadXImmediate(8);

        builder.Label(bitLoop);
        builder.LoadAAbsolute(Wp.ValidationCrcLow);
        builder.AndImmediate(1);
        builder.BranchRelative(0xF0, shiftOnly);
        builder.ShiftRightAbsolute(Wp.ValidationCrcHigh);
        builder.RotateRightAbsolute(Wp.ValidationCrcLow);
        builder.LoadAAbsolute(Wp.ValidationCrcLow);
        builder.XorImmediate(0x01);
        builder.StoreAAbsolute(Wp.ValidationCrcLow);
        builder.LoadAAbsolute(Wp.ValidationCrcHigh);
        builder.XorImmediate(0xA0);
        builder.StoreAAbsolute(Wp.ValidationCrcHigh);
        builder.JumpAbsolute(shifted);
        builder.Label(shiftOnly);
        builder.ShiftRightAbsolute(Wp.ValidationCrcHigh);
        builder.RotateRightAbsolute(Wp.ValidationCrcLow);
        builder.Label(shifted);
        builder.DecrementX();
        builder.BranchRelative(0xD0, bitLoop);

        new NesWorldPackPrgHelpers(worldPack).EmitIncrementSourceOffset(builder, incremented);
        builder.Label(incremented);
        builder.JumpAbsolute(loop);

        builder.Label(complete);
        builder.LoadAAbsolute(Wp.ValidationCrcLow);
        builder.CompareImmediate((byte)expected);
        builder.JumpIf(0xD0, malformed);
        builder.LoadAAbsolute(Wp.ValidationCrcHigh);
        builder.CompareImmediate((byte)(expected >> 8));
        builder.JumpIf(0xD0, malformed);

        builder.Label(success);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Wp.ValidationState);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();

        builder.Label(malformed);
        builder.LoadAImmediate(2);
        builder.StoreAAbsolute(Wp.ValidationState);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Malformed);
        builder.Return();
    }

    private void EmitLookups(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        bool optimizeBankedRawAccess,
        NesCellRowsEntries? collisionRows)
    {
        var coordinates = builder.CreateLabel("worldpack_lookup_coordinates");
        var fastCoordinates = builder.CreateLabel("worldpack_fast_lookup_coordinates");

        new NesWorldPackVisualLookupEmitter(worldPack).EmitVisualLookup(
            builder,
            hardware,
            plan,
            placement,
            optimizeBankedRawAccess,
            coordinates,
            fastCoordinates);

        new NesWorldPackCollisionLookupEmitter(worldPack).EmitCollisionLookup(
            builder,
            hardware,
            plan,
            placement,
            optimizeBankedRawAccess,
            coordinates,
            fastCoordinates,
            collisionRows);

        new NesWorldPackCoordinateEmitter(worldPack).EmitCoordinates(
            builder,
            plan,
            coordinates,
            fastCoordinates);
    }
}
