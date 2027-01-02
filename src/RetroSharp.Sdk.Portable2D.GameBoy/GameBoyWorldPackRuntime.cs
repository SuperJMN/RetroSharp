namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed record GameBoyWorldPackPlaneRuntimeDescriptor(
    uint Offset,
    byte StoredBytes,
    byte DecodedElements,
    byte IdBytes,
    ushort IdCount,
    WorldPackCodec Codec);

// One world's columns in the packed world, from its origin column, as wide and as tall as itself: a program that
// activates worlds packs them side by side (GameBoyCompositeWorld), any other packs one world.
internal readonly record struct GameBoyPackedWorldColumns(int OriginX, int Width, int Height, bool RepeatsHorizontally);

// One world's part of a compiled plane (collision flags or the camera's tiles): its cells column by column, its own
// height apart, from Offset.
internal sealed record GameBoyPlaneRegion(GameBoyPackedWorldColumns Columns, int Offset);

internal sealed record GameBoyWorldPackRuntimePlan(
    WorldPack Pack,
    byte[] SerializedBytes,
    byte[]? ColumnTiles,
    IReadOnlyList<GameBoyPlaneRegion> ColumnRegions,
    byte[]? CollisionFlags,
    IReadOnlyList<GameBoyPlaneRegion> CollisionRegions,
    GameBoyWorldPackRuntimeLayout? ReservedLayout,
    byte[] HeaderBytes,
    byte[] CollisionProfileBytes,
    byte[] RuntimeDirectoryBytes,
    WorldPackRuntimeGeometry Geometry,
    int RowPadding = 0,
    Portable2DGameBoyRam? Ram = null)
{
    /// <summary>Whether the program updates audio, which the packed camera's waits tick (<see cref="Portable2DGameBoyAudio.WaitAudioTickLabel"/>).</summary>
    internal bool ServicesAudio { get; init; }

    internal Portable2DGameBoyRam RequireRam() =>
        Ram ?? throw new InternalCompilerError("GameBoyWorldPackRuntimePlan was asked to emit code without reserved RAM blocks.");

    internal GameBoyWorldPackRuntimeLayout Layout =>
        ReservedLayout ?? throw new InternalCompilerError("GameBoyWorldPackRuntimePlan was asked where its staging lies without reserved RAM blocks.");

    internal IReadOnlyList<ushort> EdgeSlotStarts =>
        Layout.EdgeSlots.Select(slot => slot.Start).ToArray();

    internal void EmitStartupValidation(IZ80FamilyCodeBuilder builder)
    {
        var validated = builder.CreateLabel("worldpack_startup_validated");
        var invalid = builder.CreateLabel("worldpack_startup_invalid");
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.LoadAFromB();
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpAbsolute(0xCA, validated);
        builder.Label(invalid);
        builder.JumpRelative(0x18, invalid);
        builder.Label(validated);
    }

    internal string CollisionLookupLabel(bool compiled) =>
        compiled
            ? GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel
            : GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel;

    internal string CompiledCollisionAddressLabel => GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionAddressLabel;

    internal void EmitRuntime(
        GameBoyLoweringContext context,
        GameBoyPayloadLocation placement,
        bool enableStagedCamera,
        bool rowsWrapAtActiveWorld,
        GameBoySceneShownOnce? shownOnce,
        bool blanksRowsPastScene,
        int? constantColumnRows,
        bool readsCollisionRows)
    {
        GameBoyWorldPackRuntimeEmitter.Emit(
            context.Builder,
            context.Hardware,
            this,
            placement,
            enableStagedCamera,
            ServicesAudio,
            rowsWrapAtActiveWorld,
            shownOnce,
            blanksRowsPastScene,
            constantColumnRows,
            readsCollisionRows);
    }


    public static GameBoyWorldPackRuntimePlan Create(
        byte[] serializedBytes,
        bool singleWorldRepeatsHorizontally,
        bool enablePackedCameraCache = false,
        bool enableCompiledCollisionPlane = false,
        int rowPadding = 0,
        bool bands = false,
        IReadOnlyList<GameBoyPackedWorldColumns>? worlds = null,
        Portable2DGameBoyRam? ram = null,
        IZ80FamilyRamAllocator? ramAllocator = null)
    {
        ArgumentNullException.ThrowIfNull(serializedBytes);
        var pack = WorldPackSerializer.Deserialize(serializedBytes);
        var descriptor = pack.Descriptor;
        if (descriptor.TargetCellStride != 1)
        {
            throw new InternalCompilerError(
                $"Game Boy WorldPack v1 requires targetCellStride 1; received {descriptor.TargetCellStride}.");
        }

        if (descriptor.PackLength > 32u * 16u * 1024u)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy WorldPack length {descriptor.PackLength} exceeds the current 32-bank MBC1 address envelope.");
        }

        var visualSlotCount = descriptor.VisualIdBytes == 1
            ? enablePackedCameraCache ? Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount : 2
            : 2;
        worlds ??= [new GameBoyPackedWorldColumns(0, descriptor.HardwareWidth, descriptor.HardwareHeight, singleWorldRepeatsHorizontally)];
        var (collisionFlags, collisionRegions) = enableCompiledCollisionPlane
            ? CreatePlane(worlds, (x, y) => (byte)pack.CollisionAt(x, y))
            : (null, []);
        var (columnTiles, columnRegions) = SupportsColumnPlane(descriptor, bands)
            ? CreatePlane(worlds, (x, y) => pack.TargetCellAt(x, y)[0])
            : (null, []);
        var supportsCollisionMemoTable = SupportsCollisionMemoTable(descriptor);
        var enableCollisionMemo = enablePackedCameraCache && supportsCollisionMemoTable && collisionFlags is null;
        var edgeSlotCount = bands ? GameBoyPackedCameraRuntime.BandSlot + 1 : GameBoyPackedCameraRuntime.SlotCount;
        var stagingBytes = GameBoyWorldPackRuntimeLayout.RequiredStagingBytes(
            descriptor.VisualIdBytes,
            descriptor.CollisionIdBytes,
            visualSlotCount,
            edgeSlotCount);
        GameBoyWorldPackRuntimeLayout? layout = null;
        if (ram is not null && ramAllocator is not null)
        {
            ram.ReserveWorldPack(ramAllocator, stagingBytes, enableCollisionMemo);
            layout = GameBoyWorldPackRuntimeLayout.Create(
                descriptor.VisualIdBytes,
                descriptor.CollisionIdBytes,
                ram.WorldPackStaging!.Value.Start,
                visualSlotCount,
                ram.CollisionMemo,
                edgeSlotCount);
        }

        var geometry = WorldPackRuntimeGeometry.Create(pack);
        return new GameBoyWorldPackRuntimePlan(
            pack,
            serializedBytes.ToArray(),
            columnTiles,
            columnRegions,
            collisionFlags,
            collisionRegions,
            layout,
            geometry.Header(serializedBytes),
            geometry.CollisionProfiles(serializedBytes),
            CreateRuntimeDirectory(pack),
            geometry,
            rowPadding,
            ram);
    }

    /// <summary>The 16-byte entry per chunk that the runtime reads to find the chunk's planes.</summary>
    internal static byte[] CreateRuntimeDirectory(WorldPack pack)
    {
        var geometry = WorldPackRuntimeGeometry.Create(pack);
        var runtimeDirectory = new List<byte>(checked(pack.Chunks.Count * 16));
        foreach (var (chunk, planes) in pack.Chunks.Zip(geometry.Chunks))
        {
            AddRuntimePlane(runtimeDirectory, CreatePlane(planes.Visual));
            AddRuntimePlane(runtimeDirectory, CreatePlane(planes.Collision));
            runtimeDirectory.Add(chunk.Directory.ValidWidth);
            runtimeDirectory.Add(chunk.Directory.ValidHeight);
            runtimeDirectory.Add(0); // Reserved: keep entries at 16 bytes for shift-only addressing.
            runtimeDirectory.Add(0);
        }

        return runtimeDirectory.ToArray();
    }

    // The cells of each world, column by column at that world's own height, so a plane takes no byte for the cells
    // that pad the worlds side by side; none when they are more than one bank's worth of cells.
    private static (byte[]? Bytes, IReadOnlyList<GameBoyPlaneRegion> Regions) CreatePlane(
        IReadOnlyList<GameBoyPackedWorldColumns> worlds,
        Func<int, int, byte> cellAt)
    {
        if (!PlaneHolds(worlds.Select(world => new Size2D(world.Width, world.Height))))
        {
            return (null, []);
        }

        var result = new byte[worlds.Sum(world => world.Width * world.Height)];
        var regions = new List<GameBoyPlaneRegion>(worlds.Count);
        var offset = 0;
        foreach (var world in worlds.OrderBy(world => world.OriginX))
        {
            regions.Add(new GameBoyPlaneRegion(world, offset));
            for (var x = 0; x < world.Width; x++)
            {
                for (var y = 0; y < world.Height; y++)
                {
                    result[offset++] = cellAt(world.OriginX + x, y);
                }
            }
        }

        return (result, regions);
    }

    /// <summary>Whether a plane, a byte a cell in one bank, holds the program's worlds.</summary>
    internal static bool PlaneHolds(IEnumerable<Size2D> worlds) => worlds.Sum(world => (long)world.Width * world.Height) <= 16 * 1024;

    // Tall worlds use the packed camera too. Give them the same bounded visual plane as wide worlds, avoiding
    // repeated chunk decoding on a scrolling tick, and so worlds with bands, which bring a column each into view.
    private static bool SupportsColumnPlane(WorldPackDescriptor descriptor, bool bands) =>
        (bands || (SdkWorldSetShape.ExceedsByteMap(descriptor.HardwareWidth, descriptor.HardwareHeight) && descriptor.HardwareHeight >= 19))
        && descriptor.HardwareHeight <= byte.MaxValue;

    private static bool SupportsCollisionMemoTable(WorldPackDescriptor descriptor)
    {
        // The reduced lookup below is deliberately tied to complete-stage geometry.
        // Every other v1 shape retains the general word-safe coordinate lowering.
        var lastChunkWidth = WorldPackRuntimeGeometry.LastChunkWidthOf(descriptor);
        return WorldPackRuntimeGeometry.HasTwoByTwoMetatilesWithByteCollisionIds(descriptor)
               && descriptor.ChunkColumns == 20
               && descriptor.HardwareHeight <= 64
               && descriptor.ChunkColumns * descriptor.ChunkRows <= byte.MaxValue
               && lastChunkWidth == 4;
    }

    private static void AddRuntimePlane(List<byte> target, GameBoyWorldPackPlaneRuntimeDescriptor plane)
    {
        target.Add((byte)plane.Offset);
        target.Add((byte)(plane.Offset >> 8));
        target.Add((byte)(plane.Offset >> 16));
        target.Add(plane.StoredBytes);
        target.Add(plane.DecodedElements);
        target.Add((byte)plane.Codec);
    }

    private static GameBoyWorldPackPlaneRuntimeDescriptor CreatePlane(WorldPackRuntimePlane plane)
    {
        if (plane.Offset > 0x07FFFF)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy WorldPack plane offset {plane.Offset} exceeds the current 19-bit MBC1 reader envelope.");
        }

        if (plane.StoredBytes > 128 || plane.DecodedBytes > 128 || plane.DecodedBytes % plane.IdBytes != 0)
        {
            throw new InternalCompilerError(
                $"Game Boy WorldPack plane requires stored/decoded lengths within one 8x8 ID slot; stored={plane.StoredBytes}, decoded={plane.DecodedBytes}, idBytes={plane.IdBytes}.");
        }

        return new GameBoyWorldPackPlaneRuntimeDescriptor(
            plane.Offset,
            checked((byte)plane.StoredBytes),
            checked((byte)plane.DecodedElements),
            checked((byte)plane.IdBytes),
            checked((ushort)plane.IdCount),
            plane.Codec);
    }
}

internal static class GameBoyWorldPackRuntimeEmitter
{
    internal const string WorldPackValidateLabel = "worldpack_validate";
    internal const string WorldPackVisualDecodeLabel = "worldpack_decode_visual";
    internal const string WorldPackVisualLookupLabel = "worldpack_visual_lookup";
    internal const string WorldPackVisualEdgeLookupLabel = "worldpack_visual_edge_lookup";
    internal const string WorldPackVisualEdgeContinueLabel = "worldpack_visual_edge_continue";
    internal const string WorldPackVisualEdgeExpansionLabel = "worldpack_visual_edge_expansion";
    internal const string WorldPackCollisionDecodeLabel = "worldpack_decode_collision";
    internal const string WorldPackCollisionLookupLabel = "worldpack_collision_lookup";
    internal const string WorldPackCompiledCollisionLookupLabel = "worldpack_compiled_collision_lookup";
    internal const string WorldPackCompiledCollisionAddressLabel = "worldpack_compiled_collision_address";
    internal const string WorldPackPrepareEdgeLabel = "worldpack_prepare_edge";
    internal const string WorldPackPrepareBandEdgeLabel = "worldpack_prepare_band_edge";
    internal const string WorldPackLoadVisualPlaneLabel = "worldpack_load_visual_plane";
    internal const string WorldPackLoadCollisionPlaneLabel = "worldpack_load_collision_plane";
    internal const string WorldPackReadBankedByteLabel = "worldpack_read_banked_byte";
    internal const string WorldPackColumnPlaneCopyBlockLabel = "worldpack_column_plane_copy_block";
    internal const string WorldPackRowPlaneCopyBlockLabel = "worldpack_row_plane_copy_block";
    internal const string WorldPackRowPlaneCopyActiveWorldLabel = "worldpack_row_plane_copy_active_world";

    // A diagonal column is prepared a few frames before it becomes visible, so the camera can cross
    // up to DiagonalColumnRowSlack rows in either direction meanwhile. The span is anchored that
    // many rows above the preparation-time top row and widened by twice that, so both endpoints
    // stay resident whichever way the camera drifts.
    internal const int DiagonalColumnRowSlack = 1;

    // A diagonal row is prefetched several frames before its crossing, anchored on the camera column
    // of its preparation frame. The camera can drift either way meanwhile, so the span is anchored
    // that many columns to the left and widened by twice that, mirroring the column's row slack.
    internal const int DiagonalRowColumnSlack = 1;
    internal const int RowPayloadTiles = 21 + (2 * DiagonalRowColumnSlack);
    internal static int MaximumColumnPayloadTiles => ValidateColumnPayloadTiles();

    private static int ValidateColumnPayloadTiles()
    {
        var required = 19 + (2 * DiagonalColumnRowSlack);
        if (required > Portable2DGameBoyRam.CollectiblesBlock.MaximumColumnPayloadTiles)
        {
            throw new InternalCompilerError(
                $"Game Boy packed column payload ({required} tiles) exceeds the {Portable2DGameBoyRam.CollectiblesBlock.MaximumColumnPayloadTiles} reserved in Collectibles.EdgeListEntries.");
        }

        return required;
    }

    internal static ushort VisualCacheValidAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) =>
        GameBoyWorldPackVisualLookupEmitter.VisualCacheValidAddress(packed, slot);

    internal static ushort VisualCacheChunkLowAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) =>
        GameBoyWorldPackVisualLookupEmitter.VisualCacheChunkLowAddress(packed, slot);

    internal static ushort VisualCacheChunkHighAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) =>
        GameBoyWorldPackVisualLookupEmitter.VisualCacheChunkHighAddress(packed, slot);

    internal static ushort VisualCacheAgeAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) =>
        GameBoyWorldPackVisualLookupEmitter.VisualCacheAgeAddress(packed, slot);

    public static void Emit(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        bool enableStagedCamera,
        bool enablePackedAudioService,
        bool rowsWrapAtActiveWorld = false,
        GameBoySceneShownOnce? shownOnce = null,
        bool blanksRowsPastScene = false,
        int? constantColumnRows = null,
        bool readsCollisionRows = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(layout);

        var ram = plan.RequireRam();
        var descriptor = plan.Pack.Descriptor;
        var runtimeDirectory = builder.CreateLabel("worldpack_runtime_directory");
        var visualDecoders = GameBoyWorldPackDecoderEmitter.CreateDecoderLabels(builder, "visual");
        var collisionDecoders = GameBoyWorldPackDecoderEmitter.CreateDecoderLabels(builder, "collision");
        var collisionProfileBytes = EmitMetadataValidation(
            builder,
            hardware,
            plan,
            layout,
            enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitLoadPlaneRoutines(
            builder,
            hardware,
            ram,
            layout,
            runtimeDirectory,
            enableStagedCamera);
        if (layout.UsesBankedPayload)
        {
            EmitReadBankedByteRoutine(builder, hardware, enableStagedCamera);
        }

        GameBoyWorldPackVisualLookupEmitter.EmitVisualRuntime(
            builder,
            hardware,
            plan,
            layout,
            visualDecoders,
            enableStagedCamera);
        GameBoyWorldPackCollisionLookupEmitter.EmitCollisionRuntime(
            builder,
            hardware,
            plan,
            layout,
            collisionProfileBytes,
            collisionDecoders,
            enableStagedCamera,
            readsCollisionRows);
        if (enableStagedCamera)
        {
            var packed = ram.PackedCamera.Required();
            GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlankRoutine(builder, hardware, packed);
            if (enablePackedAudioService)
            {
                GameBoyPackedCameraRuntimeEmitter.EmitObserveFrameWrapRoutine(builder, hardware, packed);
            }
        }

        if (enableStagedCamera || layout.FlagPlane is not null)
        {
            GameBoyPackedCameraRuntimeEmitter.EmitWaitIfInVBlankRoutine(
                builder,
                hardware,
                enablePackedAudioService: enableStagedCamera && enablePackedAudioService);
        }

        if (enableStagedCamera)
        {
            GameBoyWorldPackVisualLookupEmitter.EmitPlaneCopyRoutines(
                builder,
                hardware,
                plan,
                layout,
                rowsWrapAtActiveWorld);
            GameBoyWorldPackVisualLookupEmitter.EmitEdgePreparationRuntime(
                builder,
                hardware,
                plan,
                layout,
                enablePackedAudioService,
                rowsWrapAtActiveWorld,
                shownOnce,
                blanksRowsPastScene,
                constantColumnRows);
        }

        if (layout.PackBase is null)
        {
            // A banked pack keeps its directory beside it, in switchable ROM.
            builder.BeginOwner(BuildReportOwners.Runtime);
            builder.Label(runtimeDirectory);
            builder.Emit(plan.RuntimeDirectoryBytes);
        }
    }

    private static string EmitMetadataValidation(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        bool enableStagedCamera)
    {
        var ram = plan.RequireRam();
        var validation = ram.WorldPackValidation.Required();
        var malformed = builder.CreateLabel("worldpack_validate_malformed");
        var success = builder.CreateLabel("worldpack_validate_success");
        var cachedMalformed = builder.CreateLabel("worldpack_validate_cached_malformed");
        var validate = builder.CreateLabel("worldpack_validate_uncached");
        var expectedProfiles = builder.CreateLabel("worldpack_expected_profiles");
        var banked = layout.PackBase is not null;
        builder.Label(WorldPackValidateLabel);
        builder.LoadA(validation.ValidationState);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, cachedMalformed);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);
        builder.Label(cachedMalformed);
        builder.CompareImmediate(2);
        builder.JumpAbsolute(0xC2, validate);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);
        builder.Label(validate);
        if (banked)
        {
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.PushAf();
        }

        EmitValidateExactHeader(builder, hardware, plan, layout, malformed, enableStagedCamera);
        EmitValidateWholePackFingerprint(builder, hardware, plan, layout, malformed, enableStagedCamera);

        builder.JumpAbsolute(success);
        builder.Label(malformed);
        if (banked)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        builder.LoadAImmediate(2);
        builder.StoreA(validation.ValidationState);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);

        builder.Label(success);
        if (banked)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        builder.LoadAImmediate(1);
        builder.StoreA(validation.ValidationState);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);

        builder.Label(expectedProfiles);
        builder.Emit(plan.CollisionProfileBytes);
        return expectedProfiles;
    }

    // Bank-0 leaf reader for banked world-pack routines: entry A = ROM bank, HL = address in $4000-$7FFF.
    // Returns A = byte at (A:HL), restores ActualVisibleBank, and preserves HL, DE and C. Clobbers B.
    private static void EmitReadBankedByteRoutine(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware, bool enableStagedCamera)
    {
        builder.Label(WorldPackReadBankedByteLabel);
        builder.LoadBFromA();
        builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
        builder.PushAf();
        builder.LoadAFromB();
        hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        builder.LoadAFromHl();
        builder.LoadBFromA();
        builder.PopAf();
        hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        builder.LoadAFromB();
        builder.Emit(0xC9);
    }

    private static void EmitValidateExactHeader(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string malformed,
        bool enableStagedCamera)
    {
        var source = GameBoyWorldPackDecoderEmitter.ResolveSource(layout, 0);
        if (source.InlineLabel)
        {
            builder.LoadHl(hardware.PayloadLabel);
        }
        else
        {
            builder.LoadAImmediate(source.Bank);
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
            builder.LoadHl(source.Address);
        }

        foreach (var expected in plan.HeaderBytes)
        {
            builder.LoadAFromHlIncrement(); // LD A,(HL+)
            builder.CompareImmediate(expected);
            builder.JumpAbsolute(0xC2, malformed);
        }
    }

    private static void EmitValidateWholePackFingerprint(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string malformed,
        bool enableStagedCamera)
    {
        // Four position-sensitive rolling lanes keep the full-pack preflight below one DMG frame.
        // Exact header comparison and semantic decoder checks enforce the malformed-data contract.
        var expected = ComputeFingerprint(plan.SerializedBytes);
        builder.Emit(0x06, 0x3D); // LD B,0x3D
        builder.Emit(0x0E, 0xA7); // LD C,0xA7
        builder.LoadDImmediate(0x5B);
        builder.Emit(0x1E, 0xC1); // LD E,0xC1

        var wp = plan.RequireRam().WorldPackState.Required();
        if (layout.PackBase is { } placement)
        {
            builder.LoadAImmediate(placement.Bank);
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
            builder.LoadHl(placement.Address);
            EmitAccumulateFingerprintRange(builder, hardware, wp, plan.SerializedBytes.Length, placement.Address, enableStagedCamera);
        }
        else
        {
            builder.LoadHl(hardware.PayloadLabel);
            EmitAccumulateFingerprintRange(builder, hardware, wp, plan.SerializedBytes.Length, bankedBase: null, enableStagedCamera);
        }

        builder.LoadAFromB();
        builder.CompareImmediate(expected[0]);
        builder.JumpAbsolute(0xC2, malformed);
        builder.LoadAFromC();
        builder.CompareImmediate(expected[1]);
        builder.JumpAbsolute(0xC2, malformed);
        builder.LoadAFromD();
        builder.CompareImmediate(expected[2]);
        builder.JumpAbsolute(0xC2, malformed);
        builder.LoadAFromE();
        builder.CompareImmediate(expected[3]);
        builder.JumpAbsolute(0xC2, malformed);
    }

    private static byte[] ComputeFingerprint(ReadOnlySpan<byte> bytes)
    {
        byte[] lanes = [0x3D, 0xA7, 0x5B, 0xC1];
        for (var index = 0; index < bytes.Length; index++)
        {
            var lane = index & 3;
            var sum = unchecked((byte)(lanes[lane] + bytes[index]));
            lanes[lane] = (index >> 2 & 3) == lane
                ? (byte)((sum << 1) | (sum >> 7))
                : sum;
        }

        return lanes;
    }

    // One loop of 64-byte blocks covers the whole pack, so the validation code keeps one size whatever the
    // size of the worlds (#2284). Every block starts a multiple of 64 bytes into the pack, at phase 0. A banked
    // pack starts a multiple of 64 bytes into its bank, so no block straddles two banks: past each block that
    // ends a bank, the loop maps the next one.
    private static void EmitAccumulateFingerprintRange(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware, Portable2DGameBoyRam.WorldPackStateBlock wp, int length, ushort? bankedBase, bool enableStagedCamera)
    {
        const int bytesPerBlock = 64;
        if (bankedBase % bytesPerBlock is not (null or 0))
        {
            throw new InternalCompilerError(
                $"Game Boy WorldPack fingerprint requires a banked pack aligned to {bytesPerBlock} bytes; received ${bankedBase:X4}.");
        }

        var blocks = length / bytesPerBlock;
        if (blocks > 0)
        {
            // The block count as rounds of 256 blocks (ScratchReadByte) and the blocks left over
            // (ScratchPacketCount), where 0 stands for a whole round of 256.
            var loop = builder.CreateLabel("worldpack_fingerprint_loop");
            var sameBank = builder.CreateLabel("worldpack_fingerprint_same_bank");
            var done = builder.CreateLabel("worldpack_fingerprint_blocks_done");
            builder.LoadAImmediate(blocks & 0xFF);
            builder.StoreA(wp.ScratchPacketCount);
            builder.LoadAImmediate(((blocks - 1) >> 8) & 0xFF);
            builder.StoreA(wp.ScratchReadByte);
            builder.Label(loop);
            for (var index = 0; index < bytesPerBlock; index++)
            {
                EmitAccumulateFingerprintByte(builder, index & 15);
            }

            if (bankedBase is not null)
            {
                builder.LoadAFromH();
                builder.CompareImmediate(0x80);
                builder.JumpAbsolute(0xC2, sameBank);
                builder.LoadHImmediate(0x40);
                builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
                builder.Emit(0x3C); // INC A
                hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
                builder.Label(sameBank);
            }

            builder.LoadA(wp.ScratchPacketCount);
            builder.DecrementA();
            builder.StoreA(wp.ScratchPacketCount);
            builder.JumpAbsolute(0xC2, loop);
            builder.LoadA(wp.ScratchReadByte);
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xCA, done);
            builder.DecrementA();
            builder.StoreA(wp.ScratchReadByte);
            builder.JumpAbsolute(loop);
            builder.Label(done);
        }

        for (var index = 0; index < length % bytesPerBlock; index++)
        {
            EmitAccumulateFingerprintByte(builder, index & 15);
        }
    }

    private static void EmitAccumulateFingerprintByte(IZ80FamilyCodeBuilder builder, int phase)
    {
        var lane = phase & 3;
        builder.LoadAFromHlIncrement(); // LD A,(HL+)
        builder.Emit(lane switch
        {
            0 => (byte)0x80, // ADD A,B
            1 => (byte)0x81, // ADD A,C
            2 => (byte)0x82, // ADD A,D
            _ => (byte)0x83, // ADD A,E
        });
        if ((phase >> 2 & 3) == lane)
        {
            builder.Emit(0x07); // RLCA; rotate each lane once per 16 source bytes.
        }
        builder.Emit(lane switch
        {
            0 => (byte)0x47, // LD B,A
            1 => (byte)0x4F, // LD C,A
            2 => (byte)0x57, // LD D,A
            _ => (byte)0x5F, // LD E,A
        });
    }
}

internal sealed record GameBoyWorldPackRuntimeLayout(
    int VisualIdBytes,
    int CollisionIdBytes,
    IReadOnlyList<RuntimeRamRange> VisualSlots,
    IReadOnlyList<RuntimeRamRange> CollisionSlots,
    IReadOnlyList<RuntimeRamRange> EdgeSlots,
    RuntimeRamRange? CollisionMemoTable,
    int TotalBytes)
{
    private const int ChunkCells = 64;
    // The edge slot must hold the widest payload either axis can request; the diagonal row is now
    // wider than the vertically slacked column.
    private const int EdgeBytes = GameBoyWorldPackRuntimeEmitter.RowPayloadTiles;
    internal const int CollisionMemoEntryBytes = 3;
    internal const int CollisionMemoEntryCount = 64;
    internal const int CollisionMemoBytes = CollisionMemoEntryCount * CollisionMemoEntryBytes;

    internal static int RequiredStagingBytes(int visualIdBytes, int collisionIdBytes, int visualSlotCount = 2, int edgeSlotCount = GameBoyPackedCameraRuntime.SlotCount)
    {
        WorldPackStagingLayoutAllocator.ValidateIdBytes(visualIdBytes, nameof(visualIdBytes));
        WorldPackStagingLayoutAllocator.ValidateIdBytes(collisionIdBytes, nameof(collisionIdBytes));
        if (visualSlotCount < 2 || visualSlotCount > Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(visualSlotCount));
        }

        return (visualSlotCount * visualIdBytes * ChunkCells)
               + (2 * collisionIdBytes * ChunkCells)
               + (edgeSlotCount * EdgeBytes);
    }

    public static GameBoyWorldPackRuntimeLayout Create(
        int visualIdBytes,
        int collisionIdBytes,
        ushort stagingBase,
        int visualSlotCount = 2,
        RuntimeRamRange? collisionMemoTable = null,
        int edgeSlotCount = GameBoyPackedCameraRuntime.SlotCount)
    {
        var totalBytes = RequiredStagingBytes(visualIdBytes, collisionIdBytes, visualSlotCount, edgeSlotCount);

        var cursor = (int)stagingBase;
        var visualSlots = WorldPackStagingLayoutAllocator.CreateSlots(
            (index, start, length) => new RuntimeRamRange($"WorldPack visual slot {index}", start, length),
            visualIdBytes * ChunkCells,
            visualSlotCount,
            ref cursor);
        var collisionSlots = WorldPackStagingLayoutAllocator.CreatePair(
            (index, start, length) => new RuntimeRamRange($"WorldPack collision slot {index}", start, length),
            collisionIdBytes * ChunkCells,
            ref cursor);
        var edgeSlots = WorldPackStagingLayoutAllocator.CreateSlots(
            (index, start, length) => new RuntimeRamRange($"WorldPack edge slot {index}", start, length),
            EdgeBytes,
            edgeSlotCount,
            ref cursor);

        return new GameBoyWorldPackRuntimeLayout(
            visualIdBytes,
            collisionIdBytes,
            visualSlots,
            collisionSlots,
            edgeSlots,
            collisionMemoTable,
            totalBytes);
    }
}
