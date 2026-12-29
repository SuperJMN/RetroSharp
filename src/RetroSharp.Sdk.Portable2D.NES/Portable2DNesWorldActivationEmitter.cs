namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Portable2D's NES scene-activation emitter, running over the library-neutral <see cref="NesMachineExtension"/> seam
/// and <see cref="INesHardwarePrimitives"/>, over the world-activation and display-hold blocks of Portable2D's RAM.
/// </summary>
internal sealed class Portable2DNesWorldActivationEmitter(Portable2DNesRam ram)
{
    private Portable2DNesRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    private Portable2DNesRam.CameraState CameraRam => ram.CameraRam;

    private Portable2DNesRam.WorldActivationUploadBlock Upload => ram.WorldActivationUpload.Required();

    private Portable2DNesRam.DisplayHoldBlock DisplayHold => ram.DisplayHold.Required();

    private const byte UploadRequest = 1;
    private const byte CommitRequest = 2;
    private const byte BlankRequest = 3;
    // The NMI may publish only once Advance has returned its result to the scene loop.
    private const byte PreparedRequest = 4;

    // HoldsDisplay from the boot that leaves rendering off for a follow's first settle until a frame wait or the
    // follow claims it (#2370).
    private const byte BootHold = 2;

    /// <summary>The nametable chunks a held activation uploads in one call (#1509, #3429).</summary>
    internal const int HeldUploadChunksPerCall = 32;

    public const string ReadIndexedHelperLabel = "nes_world_activation_read_indexed_helper";
    public const string ReadPointerHelperLabel = "nes_world_activation_read_pointer_helper";

    private const string PrepareChunkHelperLabel = "nes_world_activation_prepare_chunk_helper";
    private const string WriteChunkHelperLabel = "nes_world_activation_write_chunk_helper";
    private const string PrepareCommitHelperLabel = "nes_world_activation_prepare_commit_helper";
    private const string LoadPackedSceneTablesHelperLabel = "nes_world_activation_load_packed_tables";
    private const string DescriptorPrgBankTableLabel = "nes_world_activation_prg_banks";
    private const string NameTableAddrLowTableLabel = "nes_world_activation_nt_lo";
    private const string NameTableAddrHighTableLabel = "nes_world_activation_nt_hi";
    private const string PaletteAddrLowTableLabel = "nes_world_activation_pal_lo";
    private const string PaletteAddrHighTableLabel = "nes_world_activation_pal_hi";
    private const string ChrPageBaseTableLabel = "nes_world_activation_chr_base";
    private const string ChrPage3TableLabel = "nes_world_activation_chr_p3";
    private const string SpriteChrPageTableLabel = "nes_world_activation_sprite_chr";
    private const string PackedTablesBankTableLabel = "nes_world_activation_tables_bank";
    private const string ColumnAttrAddrLowTableLabel = "nes_world_activation_col_attr_lo";
    private const string ColumnAttrAddrHighTableLabel = "nes_world_activation_col_attr_hi";
    private const string ColumnCopiesAddrLowTableLabel = "nes_world_activation_col_copies_lo";
    private const string ColumnCopiesAddrHighTableLabel = "nes_world_activation_col_copies_hi";
    private const string ColumnAnimAddrLowTableLabel = "nes_world_activation_col_anim_lo";
    private const string ColumnAnimAddrHighTableLabel = "nes_world_activation_col_anim_hi";
    private const string ActiveWidthLowTableLabel = "nes_world_activation_width_lo";
    private const string ActiveWidthHighTableLabel = "nes_world_activation_width_hi";
    private const string ActiveShowsOnceTableLabel = "nes_world_activation_shows_once";
    private const string SmallestXLowTableLabel = "nes_world_activation_smallest_x_lo";
    private const string SmallestXHighTableLabel = "nes_world_activation_smallest_x_hi";
    private const string StartColumnTableLabel = "nes_world_activation_start_col";
    private const string StartRowTableLabel = "nes_world_activation_start_row";
    private const string TopYLowTableLabel = "nes_world_activation_top_y_lo";
    private const string TopYHighTableLabel = "nes_world_activation_top_y_hi";

    private static string PackBankSegTableLabel(int segment) => $"nes_world_activation_pack_bank_{segment}";

    internal static string NameTableLabel(int world) => $"nes_world_activation_{world}_nametables";

    private static string PaletteLabel(int world) => $"nes_world_activation_{world}_palette";

    private static string WorldMapRowLabel(int world, int row) => $"nes_world_activation_{world}_row_{row}";

    private static string WorldMapFlagRowLabel(int world, int row) => $"nes_world_activation_{world}_flags_{row}";

    private static string WorldMapFlagPointerLowLabel(int world) => $"nes_world_activation_{world}_flags_ptr_lo";

    private static string WorldMapFlagPointerHighLabel(int world) => $"nes_world_activation_{world}_flags_ptr_hi";

    private static string ColumnAttributeRowLabel(int world, int row) => $"nes_world_activation_{world}_col_attr_{row}";

    private static string PackedTablesLabel(int world) => $"nes_world_activation_{world}_packed_tables";

    private static string PackedColumnAttrLabel(int world) => $"nes_world_activation_{world}_packed_col_attr";

    private static string PackedColumnCopiesLabel(int world) => $"nes_world_activation_{world}_packed_col_copies";

    private static string PackedColumnAnimLabel(int world) => $"nes_world_activation_{world}_packed_col_anim";

    internal static void CollectRomData(NesRomDataContext context, Portable2DNesImage image, bool fixedColors)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsMmc3 || image.Runtime.ActivatedMaps is not { } maps)
        {
            return;
        }

        // Submit each scene's descriptor followed by its per-scene packed tables (when present) in scene index
        // order so the target's best-fit decreasing R6 placer tie-breaks by (scene index, descriptor before tables).
        for (var index = 0; index < image.Scenes.Count; index++)
        {
            var scene = image.Scenes[index];
            context.RomData.Add(BuildDescriptorBlob(scene, context.NameTableByteCount, !maps.PacksWorlds, fixedColors));
            if (context.UsesSeparateTables && context.DataSets is { } packedInputs)
            {
                context.RomData.Add(BuildPackedTablesBlob(
                    scene,
                    packedInputs[index],
                    context.EmitsColumnAnimationTables,
                    context.HasStraddlingVisualPlanes));
            }
        }
    }

    private static NesRomDataBlob BuildDescriptorBlob(
        NesCompiledSceneDescriptor scene,
        int nameTableByteCount,
        bool emitsWorldRows, bool fixedColors)
    {
        if (nameTableByteCount is not (2048 or 4096))
        {
            throw new InternalCompilerError(
                $"NES scene activation supports 2048-byte and 4096-byte nametable surfaces; received {nameTableByteCount} bytes.");
        }

        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var offset = 0;
        labels[NameTableLabel(scene.Index)] = offset;
        offset += nameTableByteCount;
        if (!fixedColors)
        {
            labels[PaletteLabel(scene.Index)] = offset;
            offset += scene.FullPalette.Length;
        }

        int[]? flagRowOffsets = null;
        if (emitsWorldRows)
        {
            var tileRows = scene.WorldMapTileRows
                ?? throw new InternalCompilerError($"NES scene '{scene.Name}' is missing tile rows for resident descriptor emission.");
            var flagRows = scene.WorldMapFlagRows
                ?? throw new InternalCompilerError($"NES scene '{scene.Name}' is missing collision flag rows for resident descriptor emission.");
            flagRowOffsets = new int[flagRows.Length];
            for (var row = 0; row < tileRows.Length; row++)
            {
                labels[WorldMapRowLabel(scene.Index, row)] = offset;
                offset += tileRows[row].Length;
                labels[WorldMapFlagRowLabel(scene.Index, row)] = offset;
                flagRowOffsets[row] = offset;
                offset += flagRows[row].Length;
            }

            labels[WorldMapFlagPointerLowLabel(scene.Index)] = offset;
            offset += flagRows.Length;
            labels[WorldMapFlagPointerHighLabel(scene.Index)] = offset;
            offset += flagRows.Length;

            if (scene.ColumnAttributeRows is { } attributeRows)
            {
                for (var row = 0; row < attributeRows.Length; row++)
                {
                    labels[ColumnAttributeRowLabel(scene.Index, row)] = offset;
                    offset += attributeRows[row].Length;
                }
            }
        }

        var totalLength = offset;
        return new NesRomDataBlob(
            NameTableLabel(scene.Index),
            totalLength,
            labels,
            cpuBase =>
            {
                var buffer = new byte[totalLength];
                var cursor = 0;
                scene.NameTables.AsSpan(0, nameTableByteCount).CopyTo(buffer.AsSpan(cursor));
                cursor += nameTableByteCount;
                if (!fixedColors)
                {
                    scene.FullPalette.CopyTo(buffer.AsSpan(cursor));
                    cursor += scene.FullPalette.Length;
                }
                if (!emitsWorldRows)
                {
                    return buffer;
                }

                var tileRows = scene.WorldMapTileRows!;
                var flagRows = scene.WorldMapFlagRows!;
                for (var row = 0; row < tileRows.Length; row++)
                {
                    tileRows[row].CopyTo(buffer.AsSpan(cursor));
                    cursor += tileRows[row].Length;
                    flagRows[row].CopyTo(buffer.AsSpan(cursor));
                    cursor += flagRows[row].Length;
                }

                for (var row = 0; row < flagRows.Length; row++)
                {
                    var address = checked((ushort)(cpuBase + flagRowOffsets![row]));
                    buffer[cursor++] = (byte)address;
                }

                for (var row = 0; row < flagRows.Length; row++)
                {
                    var address = checked((ushort)(cpuBase + flagRowOffsets![row]));
                    buffer[cursor++] = (byte)(address >> 8);
                }

                if (scene.ColumnAttributeRows is { } attributeRows)
                {
                    for (var row = 0; row < attributeRows.Length; row++)
                    {
                        attributeRows[row].CopyTo(buffer.AsSpan(cursor));
                        cursor += attributeRows[row].Length;
                    }
                }

                return buffer;
            },
            NesRomDataPlacementKind.R6,
            $"world-activation:{scene.Name}");
    }

    private static NesRomDataBlob BuildPackedTablesBlob(
        NesCompiledSceneDescriptor scene,
        INesPackedRuntimePlan runtime,
        bool emitsColumnAnimationTables,
        bool hasStraddlingVisualPlanes)
    {
        var columnBytes = runtime.ColumnAttributeBytes;
        var copies = hasStraddlingVisualPlanes ? runtime.ColumnPlaneCopies : [];
        var animLength = emitsColumnAnimationTables ? runtime.BuildColumnAnimationTables(0).Length : 0;
        var totalLength = checked(columnBytes.Length + copies.Length + animLength);
        var copiesOffset = columnBytes.Length;
        var animOffset = checked(copiesOffset + copies.Length);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [PackedTablesLabel(scene.Index)] = 0,
            [PackedColumnAttrLabel(scene.Index)] = 0,
            [PackedColumnCopiesLabel(scene.Index)] = copiesOffset,
            [PackedColumnAnimLabel(scene.Index)] = animOffset,
        };
        return new NesRomDataBlob(
            PackedTablesLabel(scene.Index),
            totalLength,
            labels,
            cpuBase =>
            {
                var data = new byte[totalLength];
                columnBytes.CopyTo(data, 0);
                copies.CopyTo(data, copiesOffset);
                if (emitsColumnAnimationTables)
                {
                    var animAddr = checked((ushort)(cpuBase + animOffset));
                    runtime.BuildColumnAnimationTables(animAddr).CopyTo(data, animOffset);
                }

                return data;
            },
            NesRomDataPlacementKind.R6,
            $"world-activation-tables:{scene.Name}");
    }

    private static bool HasBankedDescriptors(NesLoweringContext context) =>
        context.Video.HasCompiledWorlds
        && context.Video.Scenes.Count > 0
        && context.RomData.TryGetPlacement(NameTableLabel(context.Video.Scenes[0].Index), out _, out _);

    private static int PrgBankOf(NesLoweringContext context, byte sceneIndex) =>
        context.RomData.TryGetPlacement(NameTableLabel(sceneIndex), out var bank, out _) ? bank : -1;

    private static (int Bank, ushort Address) RequirePlacement(NesLoweringContext context, string label) =>
        context.RomData.TryGetPlacement(label, out var bank, out var address)
            ? (bank, address)
            : throw new InternalCompilerError($"NES scene activation R6 label '{label}' was not placed.");

    internal void EmitBootStateInitialization(NesLoweringContext context)
    {
        var builder = context.Builder;
        var video = context.Video;
        if (video.BootHoldsRendering)
        {
            builder.LoadAImmediate(BootHold); // the boot leaves rendering off, for a frame wait, a follow or an activation to claim
            builder.StoreAAbsolute(DisplayHold.HoldsDisplay);
        }

        if (!video.HasCompiledWorlds)
        {
            return;
        }

        // Boot zeroed the rest: no request and no activation running; the startup world is world 0.
        if (video.UsesSeparateTables || video.KeepsActiveShape)
        {
            builder.LoadXImmediate(0);
            if (video.UsesSeparateTables)
            {
                // Populate scene 0's pack banks and table pointers in RAM before boot's WorldPackValidate runs (#4572).
                builder.CallSubroutine(LoadPackedSceneTablesHelperLabel);
            }

            if (video.KeepsActiveShape)
            {
                EmitStoreActiveShapeFromTables(builder, video);
            }
        }

        builder.LoadAImmediate(NesMapActivationRam.NoMap);
        if (!video.HasStartupWorld)
        {
            builder.StoreAAbsolute(Activation.ActiveWorld);
        }

        builder.StoreAAbsolute(Activation.PendingWorld);
        builder.StoreAAbsolute(Activation.NextNameTableChunk);
    }

    internal void EmitBeginCall(NesLoweringContext context, Portable2DNesCamera? camera, Portable2DNesTileChanges? tileChanges, Portable2DNesTilemapWrites? tilemapWrites, FunctionSyntax function, FunctionCall call)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            throw Diagnostics.Error(
                call.Span,
                DiagnosticCodes.TargetConstructUnsupported,
                "NES Scene.BeginActivate(...) requires a multiple-scene activation plan.");
        }

        var worldSymbol = SdkWorldActivationOperations.SceneSymbol(function, call, context.Intrinsics, context.ResourceDeclarations);
        var scene = ResolveScene(video, worldSymbol);

        var builder = context.Builder;
        // Request is cleared first so BeginActivate safely restarts an activation even if the
        // previous request completed immediately before this instruction sequence runs.
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Activation.Request);
        builder.StoreAAbsolute(Activation.NextNameTableChunk);
        builder.LoadAImmediate(scene.Index);
        builder.StoreAAbsolute(Activation.PendingWorld);
        if (video.HasAnimations)
        {
            builder.LoadAImmediate(1);
            builder.StoreAAbsolute(Activation.Activating);
        }

        // The activation claims a boot's hold no frame wait has released (BootHold to 0, a follow's 1 kept): the boot's
        // picture, which rendering has not shown yet, is never shown, and the commit turns rendering on.
        builder.LoadAAbsolute(DisplayHold.HoldsDisplay);
        builder.AndImmediate(1);
        builder.StoreAAbsolute(DisplayHold.HoldsDisplay);

        // Partial nametable publication is never shown: the first NMI quantum turns rendering off at the top of the
        // vertical blank, wherever this step stands in the picture, and AdvanceActivation waits for it before it
        // writes anything to the PPU. The final NMI quantum restores the authored palette, neutral scroll and
        // rendering as one commit.
        builder.LoadAImmediate(BlankRequest);
        builder.StoreAAbsolute(Activation.Request);

        camera?.ScenePage.EmitClose();
        camera?.EmitDropSceneRows();
        if (tileChanges is { ChangesTiles: true })
        {
            // The world starts again with every collectible back (#1444) and no tile changed (#1502).
            tileChanges.AttachLoweringContext(context);
            tileChanges.EmitClearCollectibleState();
            tileChanges.EmitClearTileChanges();
        }

        // The queued tile-map writes were for the world this one replaces (#1806).
        tilemapWrites?.EmitDiscard(context);
    }

    internal void EmitAdvanceCall(NesLoweringContext context)
    {
        var video = context.Video;
        var nameTableChunkCount = video.NameTableUploadByteCount / 32;
        if (nameTableChunkCount is < 1 or > 128)
        {
            throw new InternalCompilerError(
                $"NES scene activation requires 1..128 nametable chunks; received {nameTableChunkCount}.");
        }

        var builder = context.Builder;
        var transition = builder.CreateLabel("nes_world_activation_advance_transition");
        var queueUpload = builder.CreateLabel("nes_world_activation_advance_upload");
        var incomplete = builder.CreateLabel("nes_world_activation_advance_incomplete");
        var commit = builder.CreateLabel("nes_world_activation_advance_commit");
        var done = builder.CreateLabel("nes_world_activation_advance_done");

        // Request first: the NMI changes NextNameTableChunk only while it owns a request, so once
        // Request reads 0 the chunk read after it is stable. Read the other way round, an NMI that
        // commits between the two reads made this call prepare a second commit, with rendering on.
        builder.LoadAAbsolute(Activation.Request);
        builder.JumpIf(0xD0, incomplete); // BNE: the NMI still owns the current quantum.
        builder.LoadAAbsolute(Activation.NextNameTableChunk);
        builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
        builder.JumpIf(0xD0, transition); // BNE
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(done);

        builder.Label(transition);
        builder.CompareImmediate(checked((byte)nameTableChunkCount));
        builder.JumpIf(0x90, queueUpload); // BCC

        builder.Label(commit);
        builder.CallSubroutine(PrepareCommitHelperLabel);
        builder.LoadAImmediate(PreparedRequest);
        builder.StoreAAbsolute(Activation.Request);
        builder.JumpAbsolute(incomplete);

        builder.Label(queueUpload);
        if (video.HoldsDisplay)
        {
            var nmiUpload = builder.CreateLabel("nes_world_activation_advance_nmi_upload");
            builder.LoadAAbsolute(DisplayHold.HoldsDisplay);
            builder.BranchRelative(0xF0, nmiUpload); // BEQ
            EmitHeldUpload(context, nameTableChunkCount, incomplete, commit);
            builder.Label(nmiUpload);
        }

        builder.CallSubroutine(PrepareChunkHelperLabel);
        builder.LoadAImmediate(UploadRequest);
        builder.StoreAAbsolute(Activation.Request);
        builder.JumpAbsolute(incomplete);

        builder.Label(incomplete);
        builder.LoadAImmediate(0);
        builder.Label(done);
    }

    internal void EmitIsActivatingCall(NesLoweringContext context)
    {
        var builder = context.Builder;
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            builder.LoadAImmediate(0);
            return;
        }

        builder.LoadAAbsolute(Activation.NextNameTableChunk);
        builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
        var idle = builder.CreateLabel("world_idle");
        var queried = builder.CreateLabel("world_queried");
        builder.JumpIf(0xF0, idle);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(queried);
        builder.Label(idle);
        builder.LoadAImmediate(0);
        builder.Label(queried);
    }

    // The scene loop distinguishes a complete upload from a chunk that still needs another frame.
    internal void EmitPreparedCall(NesLoweringContext context)
    {
        var builder = context.Builder;
        if (!context.Video.HasCompiledWorlds)
        {
            builder.LoadAImmediate(0);
            return;
        }

        var waits = builder.CreateLabel("nes_world_activation_prepared");
        var asked = builder.CreateLabel("nes_world_activation_prepared_asked");
        builder.LoadAAbsolute(Activation.Request);
        builder.CompareImmediate(PreparedRequest);
        builder.JumpIf(0xF0, waits); // BEQ
        builder.LoadAImmediate(0);
        builder.JumpAbsolute(asked);
        builder.Label(waits);
        builder.LoadAImmediate(1);
        builder.Label(asked);
    }

    /// <summary>The WorldCommit operation: the prepared commit becomes the next NMI's.</summary>
    internal void EmitCommitCall(NesLoweringContext context)
    {
        if (!context.Video.HasCompiledWorlds)
        {
            return;
        }

        context.Builder.LoadAImmediate(CommitRequest);
        context.Builder.StoreAAbsolute(Activation.Request);
    }

    internal void EmitIsActiveCall(NesLoweringContext context, FunctionSyntax function, FunctionCall call)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            throw Diagnostics.Error(
                call.Span,
                DiagnosticCodes.TargetConstructUnsupported,
                "NES world_is_active(...) requires an explicit scene activation plan.");
        }

        var worldSymbol = SdkWorldActivationOperations.SceneSymbol(function, call, context.Intrinsics, context.ResourceDeclarations);
        var scene = ResolveScene(video, worldSymbol);

        var builder = context.Builder;
        var inactive = builder.CreateLabel("nes_world_is_active_false");
        var done = builder.CreateLabel("nes_world_is_active_done");
        builder.LoadAAbsolute(Activation.ActiveWorld);
        builder.CompareImmediate(scene.Index);
        builder.JumpIf(0xD0, inactive); // BNE
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(done);
        builder.Label(inactive);
        builder.LoadAImmediate(0);
        builder.Label(done);
    }

    internal void EmitHoldCall(NesLoweringContext context)
    {
        var builder = context.Builder;
        var video = context.Video;
        var hw = context.Hardware;
        if (!video.HoldsBootDisplay)
        {
            if (video.HasCompiledWorlds)
            {
                builder.LoadAImmediate(1); // the follow takes the hold over, and rendering is off now
                builder.StoreAAbsolute(DisplayHold.HoldsDisplay);
                return;
            }

            builder.LoadAImmediate(0);
            return;
        }

        hw.EmitAwaitFrameSignal();
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(hw.PpuMaskAddress);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(DisplayHold.HoldsDisplay);
    }

    internal void EmitShowCall(NesLoweringContext context, Portable2DNesCamera? camera)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        hw.EmitAwaitFrameSignal();
        if (camera is { DefersCameraScroll: true })
        {
            hw.EmitWriteShownScroll();
        }

        hw.EmitConsumeFrameSignal();
        hw.EmitRenderingOnMaskToA();
        builder.StoreAAbsolute(hw.PpuMaskAddress);
    }

    internal void EmitDisplayFramesCall(NesLoweringContext context)
    {
        // The NMI keeps coming while rendering is off.
        context.Builder.LoadAImmediate(1);
    }

    internal void EmitBootHoldRelease(NesLoweringContext context)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var held = builder.CreateLabel("nes_boot_hold_kept");
        builder.LoadAAbsolute(DisplayHold.HoldsDisplay);
        builder.CompareImmediate(BootHold);
        builder.JumpIf(0xD0, held); // BNE
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(DisplayHold.HoldsDisplay);
        hw.EmitRenderingOnMaskToA();
        builder.StoreAAbsolute(hw.PpuMaskAddress);
        builder.Label(held);
    }

    internal void EmitRenderUnlessBootHeld(NesLoweringContext context)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var held = builder.CreateLabel("nes_boot_hold_restart");
        builder.LoadAAbsolute(DisplayHold.HoldsDisplay);
        builder.CompareImmediate(BootHold);
        builder.JumpIf(0xF0, held); // BEQ
        hw.EmitRenderingOnMaskToA();
        builder.StoreAAbsolute(hw.PpuMaskAddress);
        builder.Label(held);
    }

    internal void EmitHelpers(NesLoweringContext context, SdkStaticSetupPlan setup)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            return;
        }

        var builder = context.Builder;
        var banked = HasBankedDescriptors(context);
        builder.MeasureResidentRoutines("world activation", () =>
        {
            var invalidChunk = builder.CreateLabel("nes_world_activation_prepare_chunk_invalid");
            builder.Label(PrepareChunkHelperLabel);
            EmitSkipHudChunks(builder, video.SplitChunks);
            EmitCopyNameTableChunk(context, banked, invalidChunk, toPpu: false);
            builder.Return();
            if (video.HoldsDisplay)
            {
                builder.Label(WriteChunkHelperLabel);
                EmitCopyNameTableChunk(context, banked, invalidChunk, toPpu: true);
                builder.Return();
            }

            builder.Label(invalidChunk);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Activation.Request);
            builder.Return();

            var invalidCommit = builder.CreateLabel("nes_world_activation_prepare_commit_invalid");
            builder.Label(PrepareCommitHelperLabel);
            EmitPrepareCommitResources(context, banked, invalidCommit, setup.ScreenEffects);

            // The shadow emptied here is what the commit NMI publishes right before it turns rendering back on, so
            // the frames after it show no sprite of the old world however long the game's first step takes before its
            // frame wait, and that wait publishes no draw made before the request.
            context.Hardware.EmitClearOamShadow();
            builder.Return();
            builder.Label(invalidCommit);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Activation.Request);
            builder.Return();

            if (video.UsesSeparateTables)
            {
                EmitLoadPackedSceneTablesHelper(context);
            }

            if (banked)
            {
                EmitBankedReadHelpers(context);
            }

            EmitDescriptorLookupTables(context, banked, setup.ReadsSceneColors);
        });
    }

    internal void EmitNmiQuantum(NesLoweringContext context, Portable2DNesCamera? camera)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            return;
        }

        var builder = context.Builder;
        var hw = context.Hardware;
        var start = camera?.ActivationCameraStart;
        var publishesCameraScroll = camera is { DefersCameraScroll: true };
        builder.MeasureFixedBankRoutines("world activation", () =>
        {
            var commit = builder.CreateLabel("nes_world_activation_nmi_commit");
            var blank = builder.CreateLabel("nes_world_activation_nmi_blank");
            var done = builder.CreateLabel("nes_world_activation_nmi_done");
            builder.LoadAAbsolute(Activation.Request);
            builder.JumpIf(0xF0, done); // BEQ
            builder.CompareImmediate(PreparedRequest);
            builder.JumpIf(0xF0, done);
            builder.CompareImmediate(CommitRequest);
            builder.JumpIf(0xF0, commit); // BEQ
            builder.CompareImmediate(BlankRequest);
            builder.JumpIf(0xF0, blank); // BEQ
            hw.EmitPpuSetNameTableChunkAddressFromAddress(Activation.NextNameTableChunk);
            hw.EmitPpuUploadChunk32(Upload.UploadBuffer);
            builder.IncrementAbsolute(Activation.NextNameTableChunk);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Activation.Request);
            builder.JumpAbsolute(done);

            // The activation's first quantum: rendering off until the commit.
            builder.Label(blank);
            hw.EmitPpuBlankRendering();
            builder.StoreAAbsolute(Activation.Request);
            builder.JumpAbsolute(done);

            builder.Label(commit);
            hw.EmitPpuUploadPalette32(video.PaletteShadow ?? Upload.UploadBuffer);
            EmitResetCommittedState(builder, video);
            // The camera starts over the committed world: the packed camera streams its columns from the window its image
            // holds, and a camera may start left of a world narrower than the screen (#3602).
            start?.Start();
            builder.LoadAAbsolute(Activation.PendingWorld);
            builder.StoreAAbsolute(Activation.ActiveWorld);
            if (video.HasAnimations)
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Activation.Activating);
            }

            builder.LoadAImmediate(NesMapActivationRam.NoNameTableChunk);
            builder.StoreAAbsolute(Activation.NextNameTableChunk);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Activation.Request);
            // The first picture shows the camera at its start: 0, or left of a world narrower than the screen (#3602), or
            // above one shorter than the playfield (#3637), with the scroll the bottom overscan's inset adds (#3671).
            // Under a split the NMI keeps that scroll and arms the counter for it again (NesScrollSplit.EmitArm).
            builder.LoadAAbsolute(hw.PpuStatusAddress);
            EmitStartScrollXToA(builder, start);
            Show(hw.PpuScrollAddress, NesLoweringMemory.ScrollSplit.ScrollX);
            EmitStartScrollYToA(builder, start);
            Show(hw.PpuScrollAddress, NesLoweringMemory.ScrollSplit.ScrollY);
            EmitStartControlToA(builder, start); // PPUCTRL for the camera's start: the name tables its X and its row pick
            Show(hw.PpuControlAddress, NesLoweringMemory.ScrollSplit.Control);
            if (video.HasScrollSplit)
            {
                hw.EmitArmScrollSplit(keepsScroll: true);
            }

            var held = builder.CreateLabel("nes_world_activation_nmi_held");
            if (video.HoldsDisplay)
            {
                builder.LoadAAbsolute(DisplayHold.HoldsDisplay);
                builder.BranchRelative(0xD0, held); // BNE: a registered follow shows the world
            }

            // The commit spends this vertical blank: it consumes the frame signal, so a frame wait waiting on it waits for
            // the next one, whose window its video work is priced for (NesFramePlan.NmiEntryReserveCycles), as the held
            // world's show does (EmitShowCall).
            hw.EmitConsumeFrameSignal();
            // The OAM, which a 2C02 does not refresh while rendering is off, written again in this vertical blank from
            // the shadow the preparation emptied (#1491): the first picture shows no sprite, neither the old world's nor
            // one the OAM decayed into.
            hw.EmitOamDma();
            hw.EmitRenderingOnMaskToA();
            builder.StoreAAbsolute(hw.PpuMaskAddress);
            builder.Label(held);

            if (publishesCameraScroll)
            {
                // The next frame boundary writes the camera's start again, then the new world's camera (#1566).
                EmitStartControlToA(builder, start);
                builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.Control);
                EmitStartScrollXToA(builder, start);
                builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.X);
                EmitStartScrollYToA(builder, start);
                builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.Y);
            }

            builder.Label(done);

            void Show(ushort register, ushort kept)
            {
                builder.StoreAAbsolute(register);
                if (video.HasScrollSplit)
                {
                    builder.StoreAAbsolute(kept);
                }
            }
        });
    }

    // The requested id remains selected after publication. Before the first request it is NoMap.
    internal void EmitSceneColor(NesLoweringContext context)
    {
        var builder = context.Builder;
        if (!context.Video.HasCompiledWorlds)
        {
            builder.TransferAToX();
            builder.LdaAbsoluteX("scene_colors_boot");
            return;
        }

        builder.TransferAToY();
        builder.LoadXAbsolute(Activation.PendingWorld);
        builder.IncrementX(); // NoMap ($ff) wraps to the boot row just before scene zero.
        builder.LdaAbsoluteX("scene_colors_low");
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LdaAbsoluteX("scene_colors_high");
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
    }

    internal void EmitFixedData(NesLoweringContext context, bool fixedColors)
    {
        if (fixedColors)
        {
            context.Builder.Label("scene_colors_boot");
            context.Builder.Emit(context.Video.Image.PaletteRam);
            // On MMC3 keep the palette visible even when the caller uses the switchable bank.
            if (HasBankedDescriptors(context))
            {
                foreach (var scene in context.Video.Scenes)
                {
                    context.Builder.Label(PaletteLabel(scene.Index));
                    context.Builder.Emit(scene.FullPalette);
                }
            }
        }

        var video = context.Video;
        if (!video.HasCompiledWorlds || HasBankedDescriptors(context))
        {
            return;
        }

        var builder = context.Builder;
        builder.MeasureFixedBankRoutines("world activation", () =>
        {
            var nameTableByteCount = video.NameTableUploadByteCount;
            if (nameTableByteCount is not (2048 or 4096))
            {
                throw new InternalCompilerError(
                    $"NES scene activation supports 2048-byte and 4096-byte nametable surfaces; received {nameTableByteCount} bytes.");
            }

            foreach (var scene in video.Scenes)
            {
                EmitDescriptorData(builder, scene, nameTableByteCount, !video.PacksWorlds);
            }
        });
    }

    internal enum ActiveSceneTableKind
    {
        FlagRow,
        FlagRowPointerLow,
        FlagRowPointerHigh,
    }

    internal bool TryEmitReadActiveSceneTable(
        ActiveSceneTableKind kind,
        int row,
        NesLoweringContext context)
    {
        Func<NesCompiledSceneDescriptor, string> label = kind switch
        {
            ActiveSceneTableKind.FlagRow => scene => WorldMapFlagRowLabel(scene.Index, row),
            ActiveSceneTableKind.FlagRowPointerLow => scene => WorldMapFlagPointerLowLabel(scene.Index),
            ActiveSceneTableKind.FlagRowPointerHigh => scene => WorldMapFlagPointerHighLabel(scene.Index),
            _ => throw new InternalCompilerError($"Unknown active-scene table kind '{kind}'."),
        };

        return EmitReadActiveSceneTableCore(context, label);
    }

    internal bool TryEmitReadActiveSceneTileRow(int row, NesLoweringContext context) =>
        EmitReadActiveSceneTableCore(context, scene => WorldMapRowLabel(scene.Index, row));

    internal bool TryEmitReadActiveSceneColumnAttributeRow(int row, NesLoweringContext context) =>
        EmitReadActiveSceneTableCore(context, scene => ColumnAttributeRowLabel(scene.Index, row));

    private bool EmitReadActiveSceneTableCore(
        NesLoweringContext context,
        Func<NesCompiledSceneDescriptor, string> label)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            return false;
        }

        var builder = context.Builder;
        var done = builder.CreateLabel("nes_world_activation_active_lookup_done");
        foreach (var scene in video.Scenes)
        {
            var next = builder.CreateLabel("nes_world_activation_active_lookup_next");
            builder.LoadAAbsolute(Activation.ActiveWorld);
            builder.CompareImmediate(scene.Index);
            builder.JumpIf(0xD0, next); // BNE
            var prgBank = PrgBankOf(context, scene.Index);
            if (prgBank >= 0)
            {
                builder.LoadAImmediate(checked((byte)prgBank));
                builder.StoreAAbsolute(Upload.LookupBank);
                builder.LoadAImmediateLabelLowByte(label(scene));
                builder.StoreAAbsolute(Upload.LookupAddressLow);
                builder.LoadAImmediateLabelHighByte(label(scene));
                builder.StoreAAbsolute(Upload.LookupAddressHigh);
                builder.CallSubroutine(ReadIndexedHelperLabel);
            }
            else
            {
                builder.LdaAbsoluteX(label(scene));
            }

            builder.JumpAbsolute(done);
            builder.Label(next);
        }

        builder.LoadAImmediate(0);
        builder.Label(done);
        return true;
    }

    internal bool TryEmitReadActiveScenePointer(NesLoweringContext context)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            return false;
        }

        var builder = context.Builder;
        if (HasBankedDescriptors(context))
        {
            // The preceding pointer-table load selected this world's bank. The row pointer
            // remains in $E8/$E9; dereference it before returning to the program R6 bank.
            builder.CallSubroutine(ReadPointerHelperLabel);
        }
        else
        {
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        }

        return true;
    }

    internal bool TryEmitLoadActiveSceneFlagRowPointer(
        ushort sceneIndexAddress,
        ushort highByteCopyAddress,
        NesLoweringContext context)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            return false;
        }

        var builder = context.Builder;
        builder.LoadAAbsolute(sceneIndexAddress);
        foreach (var scene in video.Scenes)
        {
            var next = builder.CreateLabel("nes_cell_rows_pointer_next");
            builder.CompareImmediate(scene.Index);
            builder.BranchRelative(0xD0, next); // BNE
            builder.LdaAbsoluteX(WorldMapFlagPointerLowLabel(scene.Index));
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.LdaAbsoluteX(WorldMapFlagPointerHighLabel(scene.Index));
            builder.StoreAAbsolute(highByteCopyAddress);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.Return();
            builder.Label(next);
        }

        builder.Return();
        return true;
    }

    internal bool TryEmitSelectActiveSceneNameTable(
        byte pointerZeroPage,
        string copyLabel,
        string doneLabel,
        bool clearWhenInactive,
        Action emitClearSlot,
        out bool pushedR6Bank,
        NesLoweringContext context)
    {
        var video = context.Video;
        if (!video.HasCompiledWorlds)
        {
            pushedR6Bank = false;
            return false;
        }

        var builder = context.Builder;
        var hw = context.Hardware;
        pushedR6Bank = HasBankedDescriptors(context);
        if (clearWhenInactive && !video.HasStartupWorld)
        {
            var active = builder.CreateLabel("nes_image_read_active");
            builder.LoadAAbsolute(Activation.ActiveWorld);
            builder.CompareImmediate(NesMapActivationRam.NoMap);
            builder.JumpIf(0xD0, active);
            emitClearSlot();
            builder.JumpAbsolute(doneLabel);
            builder.Label(active);
        }

        builder.LoadXAbsolute(Activation.ActiveWorld);
        builder.CompareXImmediate(checked((byte)video.Scenes.Count));
        builder.JumpIf(0xB0, doneLabel); // BCS: invalid world index
        if (pushedR6Bank)
        {
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LdaAbsoluteX(DescriptorPrgBankTableLabel);
            hw.EmitMmc3SelectR6FromA();
        }

        builder.LdaAbsoluteX(NameTableAddrLowTableLabel);
        builder.StoreAZeroPage(pointerZeroPage);
        builder.LdaAbsoluteX(NameTableAddrHighTableLabel);
        builder.StoreAZeroPage(checked((byte)(pointerZeroPage + 1)));
        builder.JumpAbsolute(copyLabel);
        return true;
    }

    // A program that packs its worlds reads their tiles and collision from the active world's pack, so its
    // descriptors hold no rows.
    private static void EmitDescriptorData(
        INesCodeBuilder builder,
        NesCompiledSceneDescriptor scene,
        int nameTableByteCount,
        bool emitsWorldRows)
    {
        if (nameTableByteCount is not (2048 or 4096))
        {
            throw new InternalCompilerError(
                $"NES scene activation supports 2048-byte and 4096-byte nametable surfaces; received {nameTableByteCount} bytes.");
        }

        builder.Label(NameTableLabel(scene.Index));
        builder.Emit(scene.NameTables.Take(nameTableByteCount).ToArray());
        builder.Label(PaletteLabel(scene.Index));
        builder.Emit(scene.FullPalette);
        if (!emitsWorldRows)
        {
            return;
        }

        var tileRows = scene.WorldMapTileRows
            ?? throw new InternalCompilerError($"NES scene '{scene.Name}' is missing tile rows for resident descriptor emission.");
        var flagRows = scene.WorldMapFlagRows
            ?? throw new InternalCompilerError($"NES scene '{scene.Name}' is missing collision flag rows for resident descriptor emission.");
        for (var row = 0; row < tileRows.Length; row++)
        {
            builder.Label(WorldMapRowLabel(scene.Index, row));
            builder.Emit(tileRows[row]);
            builder.Label(WorldMapFlagRowLabel(scene.Index, row));
            builder.Emit(flagRows[row]);
        }

        builder.Label(WorldMapFlagPointerLowLabel(scene.Index));
        for (var row = 0; row < flagRows.Length; row++)
        {
            builder.EmitLabelLowByte(WorldMapFlagRowLabel(scene.Index, row));
        }

        builder.Label(WorldMapFlagPointerHighLabel(scene.Index));
        for (var row = 0; row < flagRows.Length; row++)
        {
            builder.EmitLabelHighByte(WorldMapFlagRowLabel(scene.Index, row));
        }

        if (scene.ColumnAttributeRows is not { } attributeRows)
        {
            return;
        }

        for (var row = 0; row < attributeRows.Length; row++)
        {
            builder.Label(ColumnAttributeRowLabel(scene.Index, row));
            builder.Emit(attributeRows[row]);
        }
    }

    internal static NesCompiledSceneDescriptor ResolveScene(NesVideoServices video, string handleSymbol) =>
        video.Scenes.FirstOrDefault(scene => string.Equals(scene.Symbol, handleSymbol, StringComparison.Ordinal))
        ?? throw new InternalCompilerError($"Unknown NES SceneAsset resource '{handleSymbol}'.");

    private void EmitHeldUpload(
        NesLoweringContext context,
        int nameTableChunkCount,
        string incomplete,
        string commit)
    {
        var builder = context.Builder;
        var chunk = builder.CreateLabel("nes_world_activation_held_chunk");
        var last = builder.CreateLabel("nes_world_activation_held_last");
        builder.LoadAImmediate(HeldUploadChunksPerCall);
        builder.PushA();
        builder.Label(chunk);
        EmitWriteNextChunk(context);
        builder.LoadAAbsolute(Activation.NextNameTableChunk);
        builder.CompareImmediate(checked((byte)nameTableChunkCount));
        builder.BranchRelative(0xB0, last); // BCS: the image is written
        builder.PullA();
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.PushA();
        builder.BranchRelative(0xD0, chunk); // BNE
        builder.PullA();
        builder.JumpAbsolute(incomplete);
        builder.Label(last);
        builder.PullA();
        builder.JumpAbsolute(commit);
    }

    private void EmitWriteNextChunk(NesLoweringContext context)
    {
        var builder = context.Builder;
        var video = context.Video;
        EmitSkipHudChunks(builder, video.SplitChunks);
        context.Hardware.EmitPpuSetNameTableChunkAddressFromAddress(Activation.NextNameTableChunk);
        builder.CallSubroutine(WriteChunkHelperLabel);
        builder.IncrementAbsolute(Activation.NextNameTableChunk);
    }

    private void EmitSkipHudChunks(
        INesCodeBuilder builder,
        IReadOnlyList<(int First, int Count)> hudChunks)
    {
        foreach (var (first, count) in hudChunks)
        {
            var outside = builder.CreateLabel("nes_world_activation_outside_hud");
            builder.LoadAAbsolute(Activation.NextNameTableChunk);
            builder.CompareImmediate(checked((byte)first));
            builder.BranchRelative(0xD0, outside); // BNE
            builder.LoadAImmediate(checked((byte)(first + count)));
            builder.StoreAAbsolute(Activation.NextNameTableChunk);
            builder.Label(outside);
        }
    }

    private void EmitCopyNameTableChunk(
        NesLoweringContext context,
        bool usesBankedWorldData,
        string invalid,
        bool toPpu)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var video = context.Video;
        if (usesBankedWorldData)
        {
            EmitSelectPendingWorldPrgBank(context, invalid);
        }

        EmitSelectNameTablePointer(builder, video, invalid, alreadyValidated: usesBankedWorldData);
        var copy = builder.CreateLabel("nes_world_activation_prepare_chunk");
        builder.LoadYImmediate(0);
        builder.Label(copy);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        if (toPpu)
        {
            builder.StoreAAbsolute(hw.PpuDataAddress);
        }
        else
        {
            builder.StoreAAbsoluteY(Upload.UploadBuffer);
        }

        builder.IncrementY();
        builder.CompareYImmediate(checked((byte)Portable2DNesRam.WorldActivationUploadBlock.UploadBufferBytes));
        builder.BranchRelative(0xD0, copy); // BNE

        if (usesBankedWorldData)
        {
            hw.EmitMmc3RestoreR6FromStack();
        }
    }

    private void EmitPrepareCommitResources(
        NesLoweringContext context,
        bool usesBankedDescriptors,
        string invalid, bool screenEffects)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var video = context.Video;
        builder.LoadXAbsolute(Activation.PendingWorld);
        builder.CompareXImmediate(checked((byte)video.Scenes.Count));
        builder.JumpIf(0xB0, invalid); // BCS: invalid world index

        if (usesBankedDescriptors)
        {
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LdaAbsoluteX(DescriptorPrgBankTableLabel);
            hw.EmitMmc3SelectR6FromA();
        }

        if (!screenEffects)
        {
            builder.LdaAbsoluteX(PaletteAddrLowTableLabel);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.LdaAbsoluteX(PaletteAddrHighTableLabel);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            var copy = builder.CreateLabel("nes_world_activation_prepare_palette");
            builder.LoadYImmediate(0);
            builder.Label(copy);
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsoluteY(video.PaletteShadow ?? Upload.UploadBuffer);
            builder.IncrementY();
            builder.CompareYImmediate(32);
            builder.BranchRelative(0xD0, copy); // BNE
        }

        if (usesBankedDescriptors)
        {
            hw.EmitMmc3RestoreR6FromStack();
            hw.EmitMmc3SelectBackgroundChrFromTables(ChrPageBaseTableLabel, ChrPage3TableLabel);
        }

        if (video.UsesBankedSpriteChr)
        {
            hw.EmitMmc3SelectSpriteChrFromTable(SpriteChrPageTableLabel);
        }

        if (video.UsesSeparateTables)
        {
            // Keep R7 pinned to Bank 1; load the pending scene's R6 pack banks and table pointers into RAM (#4572).
            builder.CallSubroutine(LoadPackedSceneTablesHelperLabel);
        }

        if (video.KeepsActiveShape)
        {
            EmitStoreActiveShapeFromTables(builder, video);
        }

        if (video.PacksWorlds)
        {
            // The staged cells and lookup caches are the old world's.
            builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackInitializeLabel);
        }
    }

    private static int UniformSegmentCount(IReadOnlyList<IReadOnlyList<int>> worldSegmentBanks)
    {
        if (worldSegmentBanks.Count == 0)
        {
            throw new InternalCompilerError("NES per-scene packed tables require at least one packed world placement.");
        }

        var segmentCount = worldSegmentBanks[0].Count;
        for (var index = 1; index < worldSegmentBanks.Count; index++)
        {
            if (worldSegmentBanks[index].Count != segmentCount)
            {
                throw new InternalCompilerError(
                    $"NES uniform packed scenes must share one segment count; world 0 has {segmentCount} segments, world {index} has {worldSegmentBanks[index].Count}.");
            }
        }

        return segmentCount;
    }

    // Populates the active scene's RAM-resident pack bank table and R6 tables pointers for scene index X. Preserves X.
    private void EmitLoadPackedSceneTablesHelper(NesLoweringContext context)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var video = context.Video;
        var segmentCount = UniformSegmentCount(video.PayloadSegmentBanks);
        builder.Label(LoadPackedSceneTablesHelperLabel);
        for (var segment = 0; segment < segmentCount; segment++)
        {
            builder.LdaAbsoluteX(PackBankSegTableLabel(segment));
            builder.StoreAAbsolute(checked((ushort)(ram.WorldPack.Tables.Required().ActivePackBanks + segment)));
        }

        builder.LdaAbsoluteX(PackedTablesBankTableLabel);
        builder.StoreAAbsolute(ram.WorldPack.Tables.Required().ActiveTablesBank);
        builder.LdaAbsoluteX(ColumnAttrAddrLowTableLabel);
        builder.StoreAAbsolute(ram.WorldPack.Tables.Required().ActiveColumnAttributesLow);
        builder.LdaAbsoluteX(ColumnAttrAddrHighTableLabel);
        builder.StoreAAbsolute(ram.WorldPack.Tables.Required().ActiveColumnAttributesHigh);
        if (video.HasStraddlingVisualPlanes)
        {
            builder.LdaAbsoluteX(ColumnCopiesAddrLowTableLabel);
            builder.StoreAAbsolute(ram.WorldPack.Tables.Required().ActiveColumnPlaneCopiesLow);
            builder.LdaAbsoluteX(ColumnCopiesAddrHighTableLabel);
            builder.StoreAAbsolute(ram.WorldPack.Tables.Required().ActiveColumnPlaneCopiesHigh);
        }

        if (video.EmitsColumnAnimationTables)
        {
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LoadAAbsolute(ram.WorldPack.Tables.Required().ActiveTablesBank);
            hw.EmitMmc3SelectR6FromA();
            builder.LdaAbsoluteX(ColumnAnimAddrLowTableLabel);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.LdaAbsoluteX(ColumnAnimAddrHighTableLabel);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            var copyHeader = builder.CreateLabel("nes_world_activation_copy_col_anim_header");
            builder.LoadYImmediate(0);
            builder.Label(copyHeader);
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsoluteY(ram.WorldPack.Tables.Required().ActiveColumnAnimationHeader);
            builder.IncrementY();
            builder.CompareYImmediate(checked((byte)Portable2DNesFrames.ColumnsTable.HeaderBytes));
            builder.BranchRelative(0xD0, copyHeader); // BNE
            builder.PullA();
            hw.EmitMmc3SelectR6FromA();
        }

        builder.Return();
    }

    private IEnumerable<(string TableLabel, ushort RamAddress, Func<NesCompiledSceneDescriptor, byte> Value)> ActiveShapeFields(
        NesVideoServices video)
    {
        if (video.VariableWidth)
        {
            yield return (ActiveWidthLowTableLabel, Activation.ActiveWidthLow, scene => (byte)(scene.Width & 0xFF));
            yield return (ActiveWidthHighTableLabel, Activation.ActiveWidthHigh, scene => (byte)(scene.Width >> 8));
        }

        if (video.ShowsOnceVaries)
        {
            yield return (ActiveShowsOnceTableLabel, Activation.ActiveShowsOnce, scene => scene.RepeatsHorizontally ? (byte)0x00 : (byte)0x80);
        }

        if (video.SmallestStillRingXVaries)
        {
            yield return (SmallestXLowTableLabel, Activation.SmallestXLow, scene => (byte)(scene.SmallestStillRingX & 0xFF));
            yield return (SmallestXHighTableLabel, Activation.SmallestXHigh, scene => (byte)((scene.SmallestStillRingX >> 8) & 0xFF));
        }

        if (video.StartVaries)
        {
            yield return (StartColumnTableLabel, Activation.StartColumn, scene => (byte)(scene.StartColumn & 0xFF));
        }

        if (video.StartRowVaries)
        {
            yield return (StartRowTableLabel, Activation.StartRow, scene => (byte)(scene.StartScrollRow & 0xFF));
        }

        if (video.TopVaries)
        {
            yield return (TopYLowTableLabel, Activation.TopYLow, scene => (byte)(scene.TopY & 0xFF));
            yield return (TopYHighTableLabel, Activation.TopYHigh, scene => (byte)((scene.TopY >> 8) & 0xFF));
        }
    }

    private void EmitStoreActiveShapeFromTables(INesCodeBuilder builder, NesVideoServices video)
    {
        foreach (var (tableLabel, ramAddress, _) in ActiveShapeFields(video))
        {
            builder.LdaAbsoluteX(tableLabel);
            builder.StoreAAbsolute(ramAddress);
        }
    }

    private void EmitDescriptorLookupTables(NesLoweringContext context, bool usesBankedDescriptors, bool fixedColors)
    {
        var builder = context.Builder;
        var video = context.Video;
        var scenes = video.Scenes;
        if (usesBankedDescriptors)
        {
            builder.Label(DescriptorPrgBankTableLabel);
            builder.Emit(scenes.Select(scene => checked((byte)RequirePlacement(context, NameTableLabel(scene.Index)).Bank)).ToArray());

            builder.Label(ChrPageBaseTableLabel);
            builder.Emit(scenes.Select(scene => checked((byte)scene.ChrPageBase)).ToArray());

            builder.Label(ChrPage3TableLabel);
            builder.Emit(scenes.Select(scene => checked((byte)scene.ChrPage3)).ToArray());
        }

        if (video.UsesBankedSpriteChr)
        {
            builder.Label(SpriteChrPageTableLabel);
            builder.Emit(scenes.Select(scene => checked((byte)scene.SpriteChrPage)).ToArray());
        }

        builder.Label(NameTableAddrLowTableLabel);
        foreach (var scene in scenes)
        {
            builder.EmitLabelLowByte(NameTableLabel(scene.Index));
        }

        builder.Label(NameTableAddrHighTableLabel);
        foreach (var scene in scenes)
        {
            builder.EmitLabelHighByte(NameTableLabel(scene.Index));
        }

        if (fixedColors)
        {
            builder.Label("scene_colors_low");
            builder.EmitLabelLowByte("scene_colors_boot");
        }
        builder.Label(PaletteAddrLowTableLabel);
        foreach (var scene in scenes)
        {
            builder.EmitLabelLowByte(PaletteLabel(scene.Index));
        }

        if (fixedColors)
        {
            builder.Label("scene_colors_high");
            builder.EmitLabelHighByte("scene_colors_boot");
        }
        builder.Label(PaletteAddrHighTableLabel);
        foreach (var scene in scenes)
        {
            builder.EmitLabelHighByte(PaletteLabel(scene.Index));
        }

        foreach (var (tableLabel, _, value) in ActiveShapeFields(video))
        {
            builder.Label(tableLabel);
            builder.Emit(scenes.Select(value).ToArray());
        }

        if (!video.UsesSeparateTables)
        {
            return;
        }

        var segmentCount = UniformSegmentCount(video.PayloadSegmentBanks);
        for (var segment = 0; segment < segmentCount; segment++)
        {
            builder.Label(PackBankSegTableLabel(segment));
            builder.Emit(video.PayloadSegmentBanks.Select(banks => checked((byte)banks[segment])).ToArray());
        }

        var tablesBanks = scenes.Select(scene => checked((byte)RequirePlacement(context, PackedTablesLabel(scene.Index)).Bank)).ToArray();
        var colAttrAddrs = scenes.Select(scene => RequirePlacement(context, PackedColumnAttrLabel(scene.Index)).Address).ToArray();
        var colCopiesAddrs = scenes.Select(scene => RequirePlacement(context, PackedColumnCopiesLabel(scene.Index)).Address).ToArray();
        var colAnimAddrs = scenes.Select(scene => RequirePlacement(context, PackedColumnAnimLabel(scene.Index)).Address).ToArray();

        builder.Label(PackedTablesBankTableLabel);
        builder.Emit(tablesBanks);

        builder.Label(ColumnAttrAddrLowTableLabel);
        builder.Emit(colAttrAddrs.Select(address => (byte)address).ToArray());
        builder.Label(ColumnAttrAddrHighTableLabel);
        builder.Emit(colAttrAddrs.Select(address => (byte)(address >> 8)).ToArray());

        if (video.HasStraddlingVisualPlanes)
        {
            builder.Label(ColumnCopiesAddrLowTableLabel);
            builder.Emit(colCopiesAddrs.Select(address => (byte)address).ToArray());
            builder.Label(ColumnCopiesAddrHighTableLabel);
            builder.Emit(colCopiesAddrs.Select(address => (byte)(address >> 8)).ToArray());
        }

        if (video.EmitsColumnAnimationTables)
        {
            builder.Label(ColumnAnimAddrLowTableLabel);
            builder.Emit(colAnimAddrs.Select(address => (byte)address).ToArray());
            builder.Label(ColumnAnimAddrHighTableLabel);
            builder.Emit(colAnimAddrs.Select(address => (byte)(address >> 8)).ToArray());
        }
    }

    private void EmitSelectPendingWorldPrgBank(NesLoweringContext context, string invalid)
    {
        var builder = context.Builder;
        var hw = context.Hardware;
        var video = context.Video;
        builder.LoadXAbsolute(Activation.PendingWorld);
        builder.CompareXImmediate(checked((byte)video.Scenes.Count));
        builder.JumpIf(0xB0, invalid); // BCS: invalid world index
        builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
        builder.PushA();
        builder.LdaAbsoluteX(DescriptorPrgBankTableLabel);
        hw.EmitMmc3SelectR6FromA();
    }

    private void EmitSelectNameTablePointer(
        INesCodeBuilder builder,
        NesVideoServices video,
        string invalid,
        bool alreadyValidated)
    {
        builder.LoadXAbsolute(Activation.PendingWorld);
        if (!alreadyValidated)
        {
            builder.CompareXImmediate(checked((byte)video.Scenes.Count));
            builder.JumpIf(0xB0, invalid); // BCS: invalid world index
        }

        // High byte of chunk * 32 = chunk >> 3; low byte = (chunk & 7) << 5.
        builder.LoadAAbsolute(Activation.NextNameTableChunk);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAAbsolute(Activation.NextNameTableChunk);
        builder.AndImmediate(0x07);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ClearCarry();
        builder.AddAbsoluteX(NameTableAddrLowTableLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.AddAbsoluteX(NameTableAddrHighTableLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
    }

    private static void EmitStartScrollXToA(INesCodeBuilder builder, NesActivationCameraStart? start)
    {
        if (start?.ScrollXToA is { } emit)
        {
            emit();
        }
        else
        {
            builder.LoadAImmediate(0);
        }
    }

    private static void EmitStartScrollYToA(INesCodeBuilder builder, NesActivationCameraStart? start)
    {
        if (start?.ScrollYToA is { } emit)
        {
            emit();
        }
        else if (start?.ScrollXToA is not null)
        {
            builder.LoadAImmediate(0);
        }
    }

    private static void EmitStartControlToA(INesCodeBuilder builder, NesActivationCameraStart? start)
    {
        if (start is not null)
        {
            start.ControlToA();
        }
        else
        {
            builder.LoadAImmediate(0x88);
        }
    }

    private void EmitResetCommittedState(INesCodeBuilder builder, NesVideoServices video)
    {
        builder.LoadAImmediate(0);
        if (ram.Camera is not null)
        {
            EmitResetCamera(builder);
        }

        builder.StoreAAbsolute(NesLoweringMemory.TransferScratch.PendingCommit);

        if (ram.PackedCamera is { } packed)
        {
            EmitResetPackedCamera(builder, packed, video);
        }

        if (ram.Camera is not null)
        {
            builder.LoadAImmediate(Portable2DNesCamera.CameraPublicationStateReady);
            builder.StoreAAbsolute(CameraRam.ScrollApplied);
        }
    }

    // The packed camera's slots, window and shown scroll, which belong to the world before.
    private static void EmitResetPackedCamera(INesCodeBuilder builder, Portable2DNesRam.PackedCameraBlock packed, NesVideoServices video)
    {
        builder.StoreAAbsolute(packed.FillDirection);
        builder.StoreAAbsolute(packed.NextAxis);
        builder.StoreAAbsolute(packed.PendingAxes);
        builder.StoreAAbsolute(packed.VisibleCameraXLow);
        builder.StoreAAbsolute(packed.VisibleCameraXHigh);
        builder.StoreAAbsolute(packed.VisibleCameraYLow);
        builder.StoreAAbsolute(packed.VisibleCameraYHigh);
        builder.StoreAAbsolute(packed.VisibleCameraTileColumn);
        if (video.NeedsVisibleTileColumnHigh)
        {
            builder.StoreAAbsolute(packed.VisibleCameraTileColumnHigh);
        }

        builder.StoreAAbsolute(packed.VisibleCameraTileRow);
        builder.StoreAAbsolute(checked((ushort)(packed.Slot0 + NesPackedCameraRuntime.StateOffset)));
        builder.StoreAAbsolute(checked((ushort)(packed.Slot1 + NesPackedCameraRuntime.StateOffset)));
        // A column the main thread readied before this frame's wait belongs to the old world.
        builder.StoreAAbsolute(packed.ReadyColumns);

        builder.LoadAImmediate(NesPackedCameraRuntime.NoSlot);
        builder.StoreAAbsolute(packed.SelectedSlot);
    }

    // The camera of the world before, in a program with a camera.
    private void EmitResetCamera(INesCodeBuilder builder)
    {
        builder.StoreAZeroPage(CameraRam.X);
        builder.StoreAZeroPage(CameraRam.Y);
        builder.StoreAZeroPage(CameraRam.TileColumn);
        builder.StoreAZeroPage(CameraRam.TileRow);
        builder.StoreAZeroPage(CameraRam.TargetColumn);
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        builder.StoreAZeroPage(CameraRam.NewX);
        builder.StoreAZeroPage(CameraRam.NewY);
        builder.StoreAAbsolute(CameraRam.XHigh);
        builder.StoreAAbsolute(CameraRam.YHigh);
        builder.StoreAAbsolute(CameraRam.TileColumnHigh);
        builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
        builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
        builder.StoreAAbsolute(CameraRam.PendingColumnTarget);
        builder.StoreAAbsolute(CameraRam.PendingColumnSource);
        builder.StoreAAbsolute(CameraRam.PendingColumnSourceHigh);
        builder.StoreAAbsolute(CameraRam.WalkTarget);
        builder.StoreAAbsolute(CameraRam.WalkTargetHigh);
        builder.StoreAAbsolute(CameraRam.WalkSteps);
        builder.StoreAAbsolute(CameraRam.SetPositionTargetYLow);
        builder.StoreAAbsolute(CameraRam.SetPositionTargetYHigh);
    }

    private void EmitBankedReadHelpers(NesLoweringContext context)
    {
        var builder = context.Builder;
        var hw = context.Hardware;

        // These routines are emitted outside placement units, in fixed $C000-$FFFF PRG.
        // Switching R6 from code executing at $8000-$9FFF would swap out the next opcode.
        builder.Label(ReadIndexedHelperLabel);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.PushA();
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.PushA();
        builder.TransferYToA();
        builder.PushA();
        builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
        builder.PushA();
        hw.EmitMmc3SelectR6FromAddress(Upload.LookupBank);
        builder.LoadAAbsolute(Upload.LookupAddressLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAAbsolute(Upload.LookupAddressHigh);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.TransferXToA();
        builder.TransferAToY();
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Upload.LookupValue);
        hw.EmitMmc3RestoreR6FromStack();
        builder.PullA();
        builder.TransferAToY();
        builder.PullA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.PullA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAAbsolute(Upload.LookupValue);
        builder.Return();

        builder.Label(ReadPointerHelperLabel);
        builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
        builder.PushA();
        hw.EmitMmc3SelectR6FromAddress(Upload.LookupBank);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Upload.LookupValue);
        hw.EmitMmc3RestoreR6FromStack();
        builder.LoadAAbsolute(Upload.LookupValue);
        builder.Return();
    }
}
