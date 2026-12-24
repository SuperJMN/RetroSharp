namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Rt = RetroSharp.NES.Lowering.NesLoweringMemory.Runtime;

/// <summary>
/// Portable2D's NES collision queries (<c>Scene.Aabb*</c>, <c>Camera.Aabb*</c>, <c>Scene.TileKindAt</c>, and
/// <c>Scene.TouchTiles</c>) over <see cref="SdkAabbQueryPlan"/> and <see cref="SdkAabbBoxCoordinates"/>, with one
/// unified camera column step shared by byte-offset and signed-pixel entries.
/// </summary>
internal sealed partial class Portable2DNesCollision
{
    private const string PackedCollisionAtScratchSubroutineLabel = "nes_packed_collision_at_scratch";
    private const string PackedCollisionFlagsSubroutineLabel = "nes_packed_collision_flags";
    private const string BoxColumnSubroutineLabel = "nes_camera_box_column";
    private const string CameraWordColumnSubroutineLabel = "nes_camera_word_column";
    private const string SharedCameraAabbSubroutinePrefix = "nes_sdk_shared_camera_aabb";

    private readonly SdkCollisionProgram collisionProgram;
    private readonly NesFlagQuerySetup setup;

    // The flags of each scene the queries read: each activated scene's, or the one map's.
    private readonly IReadOnlyList<SdkCollisionWorld> flagMaps;
    private readonly Portable2DNesCamera? camera;
    private readonly Portable2DNesTileChanges tileChanges;
    private readonly INesRomDataAllocator? romData;
    private readonly Portable2DNesRam ram;
    private readonly SdkAabbQueryTarget queryTarget;
    private readonly Dictionary<SharedCameraAabbShape, SharedCameraAabbBody> referencedSharedCameraAabbSubroutines = [];
    private IReadOnlyDictionary<SharedCameraAabbShape, string>? sharedCameraAabbSubroutines;
    private bool emittingSharedCameraAabbBody;
    private bool sharedBodyWordScreenX;
    private bool packedCollisionAtScratchSubroutineReferenced;
    private bool packedCollisionFlagsSubroutineReferenced;
    private bool boxColumnSubroutineReferenced;
    private bool cameraWordColumnSubroutineReferenced;

    internal Portable2DNesCollision(
        NesFlagQuerySetup setup,
        SdkCollisionProgram collisionProgram,
        SdkCameraStreamingFeatures streaming,
        IReadOnlyList<SdkCollisionWorld> flagMaps,
        Portable2DNesCamera? camera,
        Portable2DNesTileChanges tileChanges,
        INesRomDataAllocator? romData,
        Portable2DNesRam ram,
        INesRamAllocator ramAllocator)
    {
        this.collisionProgram = collisionProgram;
        this.setup = setup;
        this.flagMaps = flagMaps;
        this.camera = camera;
        this.tileChanges = tileChanges ?? throw new ArgumentNullException(nameof(tileChanges));
        this.romData = romData;
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        this.ramAllocator = ramAllocator;
        queryTarget = new SdkAabbQueryTarget("nes", setup.ScreenWidth, Portable2DNesSpritePatterns.Of(setup.ObjectPatterns).LogicalWidth, WorldTileLimit: 256)
        {
            RepeatsVertically = setup.RepeatsVertically,
            HorizontalRepeat = SdkAabbQueryPlan.HorizontalRepeatOf(streaming.MixesHorizontalRepeat, streaming.RepeatsAnySceneHorizontally),
            CameraRowCycle = setup.RowCycle,
            StartsWithoutWorld = setup.StartsWithoutActive,
        };
        if (ReadsThroughTileChangeScratch)
        {
            ram.ReserveTileChangeScratch(ramAllocator);
        }
    }

    private readonly INesRamAllocator ramAllocator;

    private Portable2DNesRam.WorldPackBlock Wp => ram.WorldPack.State.Required();

    /// <summary>The cell coordinates a query converts a column into, reserved by the first query that needs them.</summary>
    internal Portable2DNesRam.CellQueryBlock CellQuery => ram.WorldPack.ReserveQuery(ramAllocator);

    private Portable2DNesRam.TileChangeScratchBlock Col => ram.TileChangeScratch.Required();

    /// <summary>The operands of the shared camera box queries, reserved by the first that needs them unless the draws did.</summary>
    private Portable2DNesRam.DrawOperandsBlock Shared => ram.ReserveDrawOperands(ramAllocator);

    private Portable2DNesRam.TileChangeSplitBlock Tcs => ram.TileChangeSplit.Required();

    private Portable2DNesRam.CameraState CameraRam => ram.CameraRam;

    private Portable2DNesRam.TileChangesBlock Tc => ram.TileChanges.Required();

    private Portable2DNesRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    private Portable2DNesWorldActivationEmitter WorldActivation => new(ram);

    internal bool UsePackedCollision => setup.UsePackedCollision;

    private SdkAabbColumnWrap CameraColumnWrap => SdkAabbQueryPlan.ColumnWrapOf(queryTarget.HorizontalRepeat);

    private static string WorldMapFlagRowPointerLowLabel => NesWorldMapDataEmitter.WorldMapFlagRowPointerLowLabel;

    private static string WorldMapFlagRowPointerHighLabel => NesWorldMapDataEmitter.WorldMapFlagRowPointerHighLabel;

    private static string WorldMapFlagRowLabel(int row) => NesWorldMapDataEmitter.WorldMapFlagRowLabel(row);

    private NesCameraConfig? OptionalCameraConfig =>
        camera is { ControlsScroll: true } active ? active.ConfiguredCamera() : null;

    // A box with a changed cell under it is answered by the changes (EmitBoxGuard); otherwise by the read of
    // the box's rows (EmitWorldBoxQuery).
    internal void EmitWorldAabb(SdkWorldAabbCall operation, NesLoweringContext context)
    {
        var plan = AabbQueryPlan(operation);
        if (plan.AlwaysMisses)
        {
            EmitAabbNoHit(context.Builder, plan.Query);
            return;
        }

        tileChanges.AttachLoweringContext(context);
        tileChanges.EmitSetTileWorldBoxGuard(
            operation.WorldX,
            operation.WorldXOffset,
            operation.WorldY,
            operation.WorldYOffset,
            plan.Probes,
            plan.Query.Flags,
            plan.Query.HitTop,
            () => EmitWorldBoxQuery(context, plan, operation.WorldX, operation.WorldXOffset, operation.WorldY, operation.WorldYOffset));
    }

    // A camera box reads its screen X signed where it is a word (#4132): the box starts at the camera's left edge plus it.
    internal void EmitCameraAabb(SdkCameraAabbCall operation, NesLoweringContext context, Portable2DNesCamera activeCamera)
    {
        var kind = operation.HitTop ? SharedCameraAabbKind.HitTop : SharedCameraAabbKind.Tiles;
        var plan = AabbQueryPlan(operation);
        if (plan.AlwaysMisses)
        {
            EmitAabbNoHit(context.Builder, plan.Query);
            return;
        }

        var config = activeCamera.ConfiguredCamera();
        var probe = new CameraAabbProbe(
            kind,
            operation.ScreenX,
            operation.WorldY,
            operation.WorldYOffset,
            plan.Probes,
            (int)plan.Query.Flags,
            config,
            plan.ActiveWorld,
            plan.Query,
            plan.Coordinates,
            plan.WorldTiles);

        tileChanges.AttachLoweringContext(context);
        tileChanges.EmitSetTileCameraBoxGuard(
            operation.ScreenX,
            operation.WorldY,
            operation.WorldYOffset,
            probe.Plan,
            plan.Coordinates,
            operation.Flags,
            operation.HitTop,
            () =>
            {
                if (!TryEmitSharedCameraAabbCall(context, probe))
                {
                    EmitCameraAabbBody(context, activeCamera, probe);
                }
            });
    }

    internal void EmitCallScrollWordColumn(NesLoweringContext context, int probeOffset = 0)
    {
        cameraWordColumnSubroutineReferenced = true;
        context.Builder.LoadAImmediate(probeOffset);
        context.Builder.CallSubroutine(CameraWordColumnSubroutineLabel);
    }

    internal void EmitFlagQueryRoutines(NesLoweringContext context, Portable2DNesCamera? activeCamera)
    {
        var builder = context.Builder;
        builder.MeasureResidentRoutines("world box query routines", () => EmitReferencedSharedCameraAabbSubroutines(context, activeCamera));
        builder.MeasureResidentRoutines("tile kind read routines", () => EmitTileTouchRoutines(context));
        builder.MeasureResidentRoutines("world box query routines", () =>
        {
            if (boxColumnSubroutineReferenced || cameraWordColumnSubroutineReferenced)
            {
                var cam = activeCamera
                    ?? throw new InternalCompilerError("NES camera column subroutine requires an active camera lowering.");
                EmitCameraColumnSubroutine(context, cam, cam.ConfiguredCamera());
            }

            if (packedCollisionAtScratchSubroutineReferenced)
            {
                EmitPackedCollisionAtScratchSubroutine(context);
            }

            if (packedCollisionFlagsSubroutineReferenced)
            {
                EmitPackedCollisionFlagsSubroutine(context);
            }
        });
    }

    // The world-space probe walk shared by the tiles and hit-top queries: rows, columns, the constant-world-Y
    // shortcut and the out-of-world row skip. Only the action on a hit differs.
    private void EmitCameraAabbBody(NesLoweringContext context, Portable2DNesCamera activeCamera, CameraAabbProbe probe)
    {
        var builder = context.Builder;
        var hitTop = probe.Kind == SharedCameraAabbKind.HitTop;
        var name = hitTop ? "camera_aabb_hit_top" : "camera_aabb_tiles";
        var foundLabel = builder.CreateLabel(name + "_found");
        var endLabel = builder.CreateLabel(name + "_end");
        var missLabel = builder.CreateLabel(name + "_miss");
        EmitNoActiveWorldJump(builder, probe.ActiveWorld, missLabel);
        int? constantWorldY = probe.Coordinates.Rows == SdkAabbRows.World && TrySdkConst(probe.WorldY, out var worldY) ? worldY : null;
        foreach (var yOffset in probe.Plan.RowOffsets)
        {
            var hitTopOffset = probe.WorldYOffset + yOffset;
            var nextRowLabel = builder.CreateLabel(name + "_next_row");
            if (constantWorldY is null)
            {
                EmitCameraWorldRowOrSkip(context, probe, hitTopOffset, nextRowLabel);
                builder.StoreAZeroPage(Rt.TransferHigh);
            }

            foreach (var xOffset in probe.Plan.ColumnOffsets)
            {
                var nextProbeLabel = builder.CreateLabel(name + "_next");
                if (constantWorldY is { } worldYPixel)
                {
                    EmitCameraTileFlagsAtRow(context, activeCamera, probe.ScreenX, xOffset, probe.Coordinates.ColumnWrap, probe.WorldTiles.TileAt(worldYPixel + hitTopOffset, probe.ActiveWorld.Height), probe.Config);
                }
                else
                {
                    EmitCameraTileFlagsAtStoredRow(context, activeCamera, probe.ScreenX, xOffset, probe.Coordinates.ColumnWrap, probe.Config);
                }

                EmitAabbHit(builder, probe.Flags, nextProbeLabel, hitTop, foundLabel, endLabel, () => EmitWorldPixelTileTop(context, probe.WorldY, hitTopOffset));
            }

            builder.Label(nextRowLabel);
        }

        EmitAabbWalkTail(builder, probe.Query, hitTop, foundLabel, endLabel, missLabel);
    }

    // After a probe's flags are in A: skip to the next probe when none of the wanted flags are set, otherwise jump to
    // the found tail (tiles) or load the hit tile's top and leave (hit-top).
    private static void EmitAabbHit(INesCodeBuilder builder, int flags, string nextProbeLabel, bool hitTop, string foundLabel, string endLabel, Action emitTileTop)
    {
        builder.AndImmediate(flags);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, nextProbeLabel); // BEQ nextProbeLabel
        if (hitTop)
        {
            emitTileTop();
            builder.JumpAbsolute(endLabel);
        }
        else
        {
            builder.JumpAbsolute(foundLabel);
        }

        builder.Label(nextProbeLabel);
    }

    private static void EmitAabbWalkTail(INesCodeBuilder builder, SdkAabbQuery query, bool hitTop, string foundLabel, string endLabel, string missLabel)
    {
        builder.Label(missLabel);
        EmitAabbNoHit(builder, query);
        if (!hitTop)
        {
            builder.JumpAbsolute(endLabel);
            builder.Label(foundLabel);
            builder.LoadAImmediate(1);
        }

        builder.Label(endLabel);
    }

    // A box jumps to its no-hit tail while no world is active, before the program's first activation commits
    // (SdkAabbActiveWorld.MayBeNone).
    private void EmitNoActiveWorldJump(INesCodeBuilder builder, SdkAabbActiveWorld world, string missLabel)
    {
        if (!world.MayBeNone)
        {
            return;
        }

        builder.LoadAAbsolute(Activation.ActiveWorld);
        builder.CompareImmediate(NesMapActivationRam.NoMap);
        builder.JumpIf(0xF0, missLabel); // BEQ
    }

    // A = the flags of the tile at a camera column and a constant world row, 0 when the row's pixel
    // has no tile (SdkAabbWorldTiles.TileAt).
    private void EmitCameraTileFlagsAtRow(
        NesLoweringContext context,
        Portable2DNesCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        int? row,
        NesCameraConfig config)
    {
        if (row is not { } tileRow)
        {
            context.Builder.LoadAImmediate(0);
            return;
        }

        EmitOutsideTheScenes(context, activeCamera, config, screenPixelX, columnWrap, outside =>
        {
            EmitCameraPixelToSourceColumn(context, activeCamera, screenPixelX, screenPixelXOffset, columnWrap, config, outside);
            EmitMapFlagsAtSourceColumnInA(context, tileRow);
        });
    }

    private void EmitCameraTileFlagsAtStoredRow(
        NesLoweringContext context,
        Portable2DNesCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        NesCameraConfig config)
    {
        EmitOutsideTheScenes(context, activeCamera, config, screenPixelX, columnWrap, outside =>
        {
            EmitCameraPixelToSourceColumn(context, activeCamera, screenPixelX, screenPixelXOffset, columnWrap, config, outside);
            context.Builder.StoreAZeroPage(Rt.TransferLow);
            EmitMapFlagsAtCameraScratchColumnAndRow(context, config);
        });
    }

    // Emits a camera box's tile flags, A, which are 0 at outside: the column of a pixel outside a bounded scene.
    private void EmitOutsideTheScenes(
        NesLoweringContext context,
        Portable2DNesCamera activeCamera,
        NesCameraConfig config,
        SdkWordExpression screenPixelX,
        SdkAabbColumnWrap columnWrap,
        Action<string?> emitFlags)
    {
        if (!activeCamera.CameraBoxesLeaveTheScenesFor(config)
            && !(IsWordScreenX(context, screenPixelX) && WordBoxesLeaveTheScenes(config, columnWrap)))
        {
            emitFlags(null);
            return;
        }

        var builder = context.Builder;
        var outsideLabel = builder.CreateLabel("camera_tile_flags_outside_scene");
        var endLabel = builder.CreateLabel("camera_tile_flags_scene_end");
        emitFlags(outsideLabel);
        builder.JumpAbsolute(endLabel);
        builder.Label(outsideLabel);
        builder.LoadAImmediate(0);
        builder.Label(endLabel);
    }

    private void EmitMapFlagsAtSourceColumnInA(NesLoweringContext context, int row)
    {
        var builder = context.Builder;
        if (setup.UsePackedCollision)
        {
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            EmitClearPackedWorldXHighForByteWidth(builder);
            builder.LoadAImmediate(row & 0xFF);
            builder.StoreAAbsolute(CellQuery.HardwareYLow);
            builder.LoadAImmediate((row >> 8) & 0xFF);
            builder.StoreAAbsolute(CellQuery.HardwareYHigh);
            EmitPackedWorldCollisionLookup(builder);
            return;
        }

        if (OptionalCameraConfig is { Plan.WideColumnCursor: true } && !context.Video.HasCompiledWorlds)
        {
            var label = WorldMapFlagRowLabel(row);
            builder.TransferAToY();
            builder.LoadAImmediateLabelLowByte(label);
            builder.StoreAZeroPage(Rt.IndexScratch);
            builder.LoadAImmediateLabelHighByte(label);
            builder.ClearCarry();
            builder.AddAbsolute(CellQuery.HardwareXHigh);
            builder.StoreAZeroPage(Rt.ExpressionScratch);
            builder.LoadAIndirectY(Rt.IndexScratch);
            return;
        }

        builder.TransferAToX();
        if (!WorldActivation.TryEmitReadActiveSceneTable(
                Portable2DNesWorldActivationEmitter.ActiveSceneTableKind.FlagRow,
                row,
                context))
        {
            builder.LdaAbsoluteX(WorldMapFlagRowLabel(row));
        }
    }

    private void EmitMapFlagsAtCameraScratchColumnAndRow(NesLoweringContext context, NesCameraConfig config)
    {
        if (!setup.UsePackedCollision && config.Plan.WideColumnCursor)
        {
            context.Builder.LoadAAbsolute(CellQuery.HardwareXHigh);
            context.Builder.PushA();
            EmitMapFlagsAtScratchColumnAndRow(context, wideColumn: true);
            return;
        }

        EmitMapFlagsAtScratchColumnAndRow(context);
    }

    // A = the flags at the scratch column and row; the column is a word (wideColumn) whose high byte is on the stack,
    // pulled here: the packed lookup takes it as its X high, a flag row pointer is advanced by it.
    internal void EmitMapFlagsAtScratchColumnAndRow(NesLoweringContext context, bool wideColumn = false)
    {
        var builder = context.Builder;
        if (setup.UsePackedCollision)
        {
            if (wideColumn)
            {
                builder.PullA();
                builder.StoreAAbsolute(CellQuery.HardwareXHigh);
            }

            packedCollisionAtScratchSubroutineReferenced = true;
            builder.CallSubroutine(PackedCollisionAtScratchSubroutineLabel);
            return;
        }

        builder.LoadXZeroPage(Rt.TransferHigh);
        if (!WorldActivation.TryEmitReadActiveSceneTable(
                Portable2DNesWorldActivationEmitter.ActiveSceneTableKind.FlagRowPointerLow,
                0,
                context))
        {
            builder.LdaAbsoluteX(WorldMapFlagRowPointerLowLabel);
        }

        builder.StoreAZeroPage(Rt.IndexScratch);
        if (!WorldActivation.TryEmitReadActiveSceneTable(
                Portable2DNesWorldActivationEmitter.ActiveSceneTableKind.FlagRowPointerHigh,
                0,
                context))
        {
            builder.LdaAbsoluteX(WorldMapFlagRowPointerHighLabel);
        }

        if (wideColumn)
        {
            builder.ClearCarry();
            builder.StoreAZeroPage(Rt.ExpressionScratch);
            builder.PullA();
            builder.AddZeroPage(Rt.ExpressionScratch);
        }

        builder.StoreAZeroPage(Rt.ExpressionScratch);
        builder.LoadYZeroPage(Rt.TransferLow);
        if (!WorldActivation.TryEmitReadActiveScenePointer(context))
        {
            builder.LoadAIndirectY(Rt.IndexScratch);
        }
    }

    private void EmitPackedCollisionAtScratchSubroutine(NesLoweringContext context)
    {
        var builder = context.Builder;
        builder.Label(PackedCollisionAtScratchSubroutineLabel);
        builder.LoadAZeroPage(Rt.TransferLow);
        builder.StoreAAbsolute(CellQuery.HardwareXLow);
        EmitClearPackedWorldXHighForByteWidth(builder);
        builder.LoadAZeroPage(Rt.TransferHigh);
        builder.StoreAAbsolute(CellQuery.HardwareYLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(CellQuery.HardwareYHigh);
        EmitPackedWorldCollisionLookup(builder);
        builder.Return();
    }

    private void EmitClearPackedWorldXHighForByteWidth(INesCodeBuilder builder)
    {
        if (OptionalCameraConfig is not { MapWidth: <= byte.MaxValue })
        {
            return;
        }

        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(CellQuery.HardwareXHigh);
    }

    private void EmitPackedWorldCollisionLookup(INesCodeBuilder builder)
    {
        packedCollisionFlagsSubroutineReferenced = true;
        builder.CallSubroutine(PackedCollisionFlagsSubroutineLabel);
    }

    private void EmitPackedCollisionFlagsSubroutine(NesLoweringContext context)
    {
        var builder = context.Builder;
        var success = builder.CreateLabel("nes_packed_collision_success");
        var done = builder.CreateLabel("nes_packed_collision_done");
        builder.Label(PackedCollisionFlagsSubroutineLabel);
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.BranchRelative(0xF0, success);
        builder.LoadAImmediate(0);
        builder.JumpAbsolute(done);
        builder.Label(success);
        builder.LoadAAbsolute(Wp.ResultCollision);
        builder.Label(done);
        builder.Return();
    }

    // A = the scene column of a camera pixel, or a jump to outsideLabel. A byte screen X takes the inline byte shortcut;
    // a word screen X takes the inline byte shortcut while high == 0 and +offset does not carry, else calls
    // nes_camera_word_column, which shares the single camera column step with nes_camera_box_column.
    private void EmitCameraPixelToSourceColumn(
        NesLoweringContext context,
        Portable2DNesCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        NesCameraConfig config,
        string? outsideLabel)
    {
        if (!IsWordScreenX(context, screenPixelX))
        {
            EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideLabel);
            return;
        }

        if (screenPixelX.ConstantValue is { } constant)
        {
            if (constant >= 0 && constant + screenPixelXOffset <= byte.MaxValue)
            {
                EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideLabel);
            }
            else
            {
                EmitCallCameraWordColumn(context, screenPixelX, screenPixelXOffset, columnWrap, config, outsideLabel);
            }

            return;
        }

        var builder = context.Builder;
        var wordLabel = builder.CreateLabel("camera_pixel_word");
        var endLabel = builder.CreateLabel("camera_pixel_column_known");
        EmitCameraAabbScreenXHighToA(context, screenPixelX);
        builder.JumpIf(0xD0, wordLabel); // BNE: below 0 or past 255
        EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideLabel, wordLabel);
        builder.JumpAbsolute(endLabel);
        builder.Label(wordLabel);
        EmitCallCameraWordColumn(context, screenPixelX, screenPixelXOffset, columnWrap, config, outsideLabel);
        builder.Label(endLabel);
    }

    private bool IsWordScreenX(NesLoweringContext context, SdkWordExpression screenX) =>
        emittingSharedCameraAabbBody ? sharedBodyWordScreenX : screenX.IsWord(context.Expressions.IsWordStorage);

    private void EmitCallCameraWordColumn(
        NesLoweringContext context,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        NesCameraConfig config,
        string? outsideLabel)
    {
        var builder = context.Builder;
        if (screenPixelX.ConstantValue is { } constant)
        {
            builder.LoadAImmediate(constant & 0xFF);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            builder.LoadAImmediate((constant >> 8) & 0xFF);
            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
        }
        else
        {
            EmitCameraAabbScreenXHighToA(context, screenPixelX);
            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
            EmitCameraAabbScreenXToA(context, screenPixelX.LowByte);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
        }

        EmitCallScrollWordColumn(context, screenPixelXOffset);
        if (WordBoxesLeaveTheScenes(config, columnWrap))
        {
            builder.JumpIf(0xB0, RequiredOutside(outsideLabel)); // BCS: outside the scenes
        }
    }

    // Whether a box at a word screen X can find its column outside every scene, so it needs an exit for it: wherever a
    // scene may show once, except where the packed scenes' lookup checks the word column itself (a wide column cursor).
    private bool WordBoxesLeaveTheScenes(NesCameraConfig config, SdkAabbColumnWrap columnWrap) =>
        columnWrap != SdkAabbColumnWrap.CountedRound && !(setup.UsePackedCollision && config.Plan.WideColumnCursor);

    /// <summary>
    /// The single NES camera column step, serving both <c>nes_camera_word_column</c> (signed pixel in
    /// <c>HardwareXLow/High</c> and probe offset in A) and the measured byte shortcut <c>nes_camera_box_column</c> (unsigned byte tile
    /// offset in A), both sharing one <c>camera_column_wrap</c> governed by <see cref="SdkAabbColumnWrap"/> (#4820).
    /// </summary>
    private void EmitCameraColumnSubroutine(NesLoweringContext context, Portable2DNesCamera activeCamera, NesCameraConfig config)
    {
        var builder = context.Builder;
        var columnWrap = CameraColumnWrap;
        var leaves = cameraWordColumnSubroutineReferenced
            ? WordBoxesLeaveTheScenes(config, columnWrap)
            : activeCamera.CameraBoxesLeaveTheScenesFor(config);
        var wrap = builder.CreateLabel("camera_column_wrap");
        var done = builder.CreateLabel("camera_column_end");
        var once = builder.CreateLabel("camera_column_once");

        if (cameraWordColumnSubroutineReferenced)
        {
            builder.Label(CameraWordColumnSubroutineLabel);
            // Add the probe offset and fine scroll while keeping the original sign in memory.
            builder.ClearCarry();
            builder.AddAbsolute(CellQuery.HardwareXLow);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            builder.LoadAAbsolute(CellQuery.HardwareXHigh);
            builder.AddImmediate(0);
            builder.TransferAToX();
            builder.LoadAZeroPage(CameraRam.X);
            builder.AndImmediate(0x07);
            builder.ClearCarry();
            builder.AddAbsolute(CellQuery.HardwareXLow);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            builder.TransferXToA();
            builder.AddImmediate(0);
            // A nonnegative pixel stays nonnegative, with carry clear even past $7fff.
            // Only a negative pixel needs its new sign checked before the first rotation.
            var shiftHigh = builder.CreateLabel("camera_pixel_shift");
            builder.BitAbsolute(CellQuery.HardwareXHigh);
            builder.BranchRelative(0x10, shiftHigh); // BPL
            for (var shift = 0; shift < 3; shift++)
            {
                builder.CompareImmediate(0x80); // carry = the sign
                if (shift == 0) builder.Label(shiftHigh);
                builder.RotateRightA();
                builder.RotateRightAbsolute(CellQuery.HardwareXLow);
            }

            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
            builder.LoadAAbsolute(CellQuery.HardwareXLow);
            builder.ClearCarry();
            EmitAddCameraTileColumnLow(builder, activeCamera);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            EmitCameraTileColumnHighToA(builder, activeCamera, config); // preserves carry
            builder.AddAbsolute(CellQuery.HardwareXHigh);
            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
            if (boxColumnSubroutineReferenced)
            {
                builder.JumpAbsolute(wrap);
            }
        }

        if (boxColumnSubroutineReferenced)
        {
            builder.Label(BoxColumnSubroutineLabel);
            builder.ClearCarry();
            EmitAddCameraTileColumnLow(builder, activeCamera);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            EmitCameraTileColumnHighToA(builder, activeCamera, config); // preserves carry
            builder.AddImmediate(0);
            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
        }

        builder.Label(wrap);
        var boundsWidth = cameraWordColumnSubroutineReferenced ? activeCamera.WidestSceneForQueries : config.MapWidth;
        if (columnWrap == SdkAabbColumnWrap.Bounded)
        {
            if (leaves)
            {
                EmitShownOnceBoxColumnBoundsCheck(builder, activeCamera, boundsWidth);
            }
            else
            {
                builder.LoadAAbsolute(CellQuery.HardwareXLow);
            }

            builder.Return();
            return;
        }

        if (columnWrap == SdkAabbColumnWrap.PerActiveScene)
        {
            activeCamera.EmitJumpIfActiveSceneShowsOnceForQueries(leaves ? once : done);
        }

        EmitCountBoxColumnRound(
            builder,
            activeCamera,
            config.MapWidth,
            done,
            belowZero: cameraWordColumnSubroutineReferenced,
            loop: cameraWordColumnSubroutineReferenced || activeCamera.WrapsAtActiveWorldWidthForQueries);
        builder.Label(done);
        builder.LoadAAbsolute(CellQuery.HardwareXLow);
        if (leaves || cameraWordColumnSubroutineReferenced)
        {
            builder.ClearCarry();
        }

        builder.Return();
        if (columnWrap == SdkAabbColumnWrap.PerActiveScene && leaves)
        {
            builder.Label(once);
            EmitShownOnceBoxColumnBoundsCheck(builder, activeCamera, boundsWidth);
            builder.Return();
        }
    }

    // A = the high byte of the camera's tile column as a signed word. Keeps the carry.
    private static void EmitCameraTileColumnHighToA(INesCodeBuilder builder, Portable2DNesCamera activeCamera, NesCameraConfig config)
    {
        if (activeCamera.ImageStartsLeftForQueries)
        {
            activeCamera.EmitStartColumnSignToA();
        }
        else if (activeCamera.KeepsColumnWordForQueries)
        {
            builder.LoadAAbsolute(activeCamera.CameraRam.TileColumnHigh);
        }
        else if (activeCamera.CameraColumnBoundsFor(config) is { First: < 0, Last: var last })
        {
            var known = builder.CreateLabel("camera_column_sign_known");
            builder.PushStatus();
            builder.LoadAZeroPage(activeCamera.CameraRam.TileColumn);
            builder.CompareImmediate(last + 1);
            builder.LoadAImmediate(0);
            builder.BranchRelative(0x90, known); // BCC: at or right of column 0
            builder.LoadAImmediate(0xFF);
            builder.Label(known);
            builder.PullStatus();
        }
        else
        {
            builder.LoadAImmediate(0);
        }
    }

    private void EmitCameraBytePixelToSourceColumn(
        NesLoweringContext context,
        Portable2DNesCamera activeCamera,
        SdkByteExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        NesCameraConfig config,
        string? outsideLabel,
        string? carriedLabel = null)
    {
        var builder = context.Builder;
        int? constantPixel = TrySdkConst(screenPixelX, out var constantScreenX) ? constantScreenX + screenPixelXOffset : null;
        if (constantPixel is null)
        {
            EmitCameraAabbScreenXToA(context, screenPixelX);
            if (screenPixelXOffset != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(screenPixelXOffset);
                if (carriedLabel is not null)
                {
                    builder.JumpIf(0xB0, carriedLabel); // BCS: past 255
                }
            }

            builder.StoreAZeroPage(Rt.TransferLow);
        }

        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        if (constantPixel is null)
        {
            builder.ClearCarry();
            builder.AddZeroPage(Rt.TransferLow);
        }
        else if (constantPixel != 0)
        {
            builder.ClearCarry();
            builder.AddImmediate(constantPixel.Value);
        }

        if (SdkCameraBoxColumn.PixelFitsAByte(constantPixel))
        {
            builder.ShiftRightA();
        }
        else
        {
            builder.RotateRightA();
        }

        builder.ShiftRightA();
        builder.ShiftRightA();
        EmitAddCameraTileColumn(builder, activeCamera, columnWrap, config, outsideLabel);
    }

    private void EmitAddCameraTileColumn(
        INesCodeBuilder builder,
        Portable2DNesCamera activeCamera,
        SdkAabbColumnWrap columnWrap,
        NesCameraConfig config,
        string? outsideLabel)
    {
        var mapWidth = config.MapWidth;
        if (!SdkCameraBoxColumn.FitsAByte(activeCamera.CameraColumnBoundsFor(config)))
        {
            boxColumnSubroutineReferenced = true;
            builder.CallSubroutine(BoxColumnSubroutineLabel);
            if (activeCamera.CameraBoxesLeaveTheScenesFor(config))
            {
                builder.JumpIf(0xB0, RequiredOutside(outsideLabel)); // BCS: outside every scene
            }

            return;
        }

        var endLabel = builder.CreateLabel("camera_pixel_column_end");
        builder.ClearCarry();
        EmitAddCameraTileColumnLow(builder, activeCamera);
        if (columnWrap == SdkAabbColumnWrap.Bounded)
        {
            activeCamera.EmitWidthOperandForQueries(activeCamera.WidestSceneForQueries, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.JumpIf(0xB0, RequiredOutside(outsideLabel)); // BCS: outside the scene
            return;
        }

        string? shownOnceLabel = null;
        if (columnWrap == SdkAabbColumnWrap.PerActiveScene)
        {
            if (setup.UsePackedCollision)
            {
                activeCamera.EmitJumpIfActiveSceneShowsOnceForQueries(endLabel);
            }
            else
            {
                shownOnceLabel = builder.CreateLabel("camera_pixel_column_shown_once");
                activeCamera.EmitJumpIfActiveSceneShowsOnceForQueries(shownOnceLabel);
            }
        }

        var wrapLabel = builder.CreateLabel("camera_pixel_column_wrap");
        builder.Label(wrapLabel);
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, endLabel); // BCC endLabel
        builder.SetCarry();
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.JumpAbsolute(wrapLabel);
        if (shownOnceLabel is not null)
        {
            builder.Label(shownOnceLabel);
            activeCamera.EmitWidthOperandForQueries(activeCamera.WidestSceneForQueries, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.JumpIf(0xB0, RequiredOutside(outsideLabel)); // BCS: outside the scene
        }

        builder.Label(endLabel);
    }

    private static void EmitAddCameraTileColumnLow(INesCodeBuilder builder, Portable2DNesCamera activeCamera)
    {
        if (activeCamera.ImageStartsLeftForQueries)
        {
            activeCamera.EmitStartColumnOperand(builder.AddImmediate, builder.AddAbsolute);
        }
        else
        {
            builder.AddZeroPage(activeCamera.CameraRam.TileColumn);
        }
    }

    private static string RequiredOutside(string? outsideLabel) =>
        outsideLabel ?? throw new InternalCompilerError("A camera box over a scene the screen shows once needs the label of a pixel outside it.");

    private void EmitCountBoxColumnRound(INesCodeBuilder builder, Portable2DNesCamera activeCamera, int mapWidth, string done, bool belowZero, bool loop)
    {
        var subtract = builder.CreateLabel("camera_box_column_subtract");
        var compare = builder.CreateLabel("camera_box_column_compare");
        if (belowZero)
        {
            var up = builder.CreateLabel("camera_box_column_up");
            builder.Label(up);
            builder.LoadAAbsolute(CellQuery.HardwareXHigh);
            builder.BranchRelative(0x10, compare); // BPL: not below 0
            builder.LoadAAbsolute(CellQuery.HardwareXLow);
            builder.ClearCarry();
            activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.AddImmediate, builder.AddAbsolute);
            builder.StoreAAbsolute(CellQuery.HardwareXLow);
            builder.LoadAAbsolute(CellQuery.HardwareXHigh);
            activeCamera.EmitWidthOperandForQueries(mapWidth, high: true, builder.AddImmediate, builder.AddAbsolute);
            builder.StoreAAbsolute(CellQuery.HardwareXHigh);
            builder.JumpAbsolute(up);
        }

        builder.Label(compare);
        builder.LoadAAbsolute(CellQuery.HardwareXHigh);
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: true, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, done); // BCC done: high < modulo high
        builder.BranchRelative(0xD0, subtract); // BNE subtract: high > modulo high
        builder.LoadAAbsolute(CellQuery.HardwareXLow);
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, done); // BCC done: low < modulo low

        builder.Label(subtract);
        builder.LoadAAbsolute(CellQuery.HardwareXLow);
        builder.SetCarry();
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.StoreAAbsolute(CellQuery.HardwareXLow);
        builder.LoadAAbsolute(CellQuery.HardwareXHigh);
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: true, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.StoreAAbsolute(CellQuery.HardwareXHigh);
        if (loop)
        {
            builder.JumpAbsolute(compare);
        }
    }

    private void EmitShownOnceBoxColumnBoundsCheck(INesCodeBuilder builder, Portable2DNesCamera activeCamera, int mapWidth)
    {
        var outsideLabel = builder.CreateLabel("camera_box_column_outside");
        builder.LoadAAbsolute(CellQuery.HardwareXHigh);
        if (setup.UsePackedCollision)
        {
            builder.BranchRelative(0xD0, outsideLabel); // BNE outside
            builder.LoadAAbsolute(CellQuery.HardwareXLow);
            builder.ClearCarry();
            builder.Return();
            builder.Label(outsideLabel);
            builder.SetCarry();
            return;
        }

        var inBounds = builder.CreateLabel("camera_box_column_in_bounds");
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: true, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, inBounds); // BCC: high < width high
        builder.BranchRelative(0xD0, outsideLabel); // BNE: high > width high (includes negative $FF)
        builder.LoadAAbsolute(CellQuery.HardwareXLow);
        activeCamera.EmitWidthOperandForQueries(mapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0xB0, outsideLabel); // BCS: low >= width low
        builder.Label(inBounds);
        builder.LoadAAbsolute(CellQuery.HardwareXLow);
        builder.ClearCarry();
        builder.Return();
        builder.Label(outsideLabel);
        builder.SetCarry();
    }

    private void EmitWorldTileOrSkip(NesLoweringContext context, SdkWordExpression pixel, int offset, SdkAabbWorldTiles tiles, int worldTiles, string outside)
    {
        if (tiles is not { Limit: 256, LimitPixel: { } limitPixel })
        {
            throw new InternalCompilerError(
                $"The NES finds a scene tile from a pixel's high byte under a limit of 256 tiles, not {tiles.Limit?.ToString() ?? "none"}.");
        }

        var builder = context.Builder;
        EmitSdkWordExpressionWithOffsetToAx(context, pixel, offset);
        builder.CompareXImmediate(limitPixel >> 8);
        builder.JumpIf(0xB0, outside); // BCS outside
        builder.TransferXToA();
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAZeroPage(Rt.ExpressionScratch);
        builder.LoadAZeroPage(Rt.IndexScratch);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.OrZeroPage(Rt.ExpressionScratch);
        if (tiles.EndsBeforeLimit(worldTiles))
        {
            builder.CompareImmediate(worldTiles);
            builder.JumpIf(0xB0, outside); // BCS outside
        }
    }

    private void EmitCameraWorldRowOrSkip(NesLoweringContext context, CameraAabbProbe probe, int offset, string skipLabel)
    {
        if (probe.ActiveWorld.RepeatingRows is { } repeating && probe.Coordinates.Rows == SdkAabbRows.Camera)
        {
            EmitRepeatingWorldPixelToSourceRow(context, probe.WorldY, offset, repeating);
            return;
        }

        EmitWorldTileOrSkip(context, probe.WorldY, offset, probe.WorldTiles, probe.ActiveWorld.Height, skipLabel);
    }

    private void EmitRepeatingWorldPixelToSourceRow(NesLoweringContext context, SdkWordExpression worldY, int offset, SdkAabbRepeatingRows rows)
    {
        var builder = context.Builder;
        var low = Rt.IndexScratch;
        var high = Rt.ExpressionScratch;
        var cameraTop = Rt.TransferHigh;
        EmitSdkWordExpressionWithOffsetToAx(context, worldY, offset);
        builder.StoreAZeroPage(low);
        builder.StoreXZeroPage(high);
        builder.LoadAZeroPage(CameraRam.Y);
        builder.AndImmediate(0xF8);
        builder.StoreAZeroPage(cameraTop);
        builder.LoadAZeroPage(low);
        builder.SetCarry();
        builder.SubtractZeroPage(cameraTop);
        builder.StoreAZeroPage(low);
        builder.LoadAAbsolute(CameraRam.YHigh); // keeps the borrow
        builder.StoreAZeroPage(cameraTop);
        builder.LoadAZeroPage(high);
        builder.SubtractZeroPage(cameraTop);
        builder.StoreAZeroPage(high);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.LoadAZeroPage(high);
            builder.CompareImmediate(0x80); // carry = sign
            builder.RotateRightZeroPage(high);
            builder.RotateRightZeroPage(low);
        }

        builder.LoadAZeroPage(low);
        builder.ClearCarry();
        builder.AddZeroPage(CameraRam.TileRow);
        if (rows.WrapsByMask)
        {
            builder.AndImmediate(rows.Height - 1);
            return;
        }

        var bias = rows.Bias;
        builder.StoreAZeroPage(low);
        builder.LoadAZeroPage(high);
        builder.AddImmediate(0);
        builder.StoreAZeroPage(high);
        builder.LoadAZeroPage(low);
        builder.ClearCarry();
        builder.AddImmediate(bias & 0xFF);
        builder.StoreAZeroPage(low);
        builder.LoadAZeroPage(high);
        builder.AddImmediate(bias >> 8);
        builder.StoreAZeroPage(high);
        foreach (var step in rows.DivisionSteps)
        {
            builder.LoadAZeroPage(low);
            builder.SetCarry();
            builder.SubtractImmediate(step & 0xFF);
            builder.TransferAToX();
            builder.LoadAZeroPage(high);
            builder.SubtractImmediate(step >> 8);
            builder.Emit(0x90, 0x04); // BCC +4: the value was below the step
            builder.StoreAZeroPage(high);
            builder.StoreXZeroPage(low);
        }

        builder.LoadAZeroPage(low);
    }

    private void EmitWorldPixelTileTop(NesLoweringContext context, SdkWordExpression expression, int offset)
    {
        EmitSdkWordExpressionWithOffsetToAx(context, expression, offset);
        context.Builder.AndImmediate(0xF8);
    }

    private void EmitSdkWordExpressionWithOffsetToAx(NesLoweringContext context, SdkWordExpression expression, int offset) =>
        Portable2DNesTileChanges.EmitWordExpressionWithOffsetToAx(
            context,
            highByte => EmitCameraAabbWorldYToA(context, expression, highByte),
            offset);

    private enum SharedCameraAabbKind
    {
        Tiles,
        HitTop,
    }

    private readonly record struct CameraAabbProbe(
        SharedCameraAabbKind Kind,
        SdkWordExpression ScreenX,
        SdkWordExpression WorldY,
        int WorldYOffset,
        SdkAabbProbePlan Plan,
        int Flags,
        NesCameraConfig Config,
        SdkAabbActiveWorld ActiveWorld,
        SdkAabbQuery Query,
        SdkAabbBoxCoordinates Coordinates,
        SdkAabbWorldTiles WorldTiles);

    private readonly record struct SharedCameraAabbShape(
        SharedCameraAabbKind Kind,
        int WorldYOffset,
        int Width,
        int Height,
        int Flags,
        SharedScreenXShape ScreenX);

    private readonly record struct SharedScreenXShape(SharedByteOperandShape Low, bool Word, int? Constant);

    private static SharedScreenXShape SharedScreenXShapeOf(SdkWordExpression screenX) =>
        screenX.MayBeWord
            ? new(SharedByteOperandShape.From(screenX.LowByte), true, screenX.ConstantValue)
            : new(SharedByteOperandShape.From(screenX.LowByte), false, null);

    private readonly record struct SharedCameraAabbEnvironment(int MapWidth, int MapHeight);

    private sealed record SharedCameraAabbBody(
        string Label,
        SharedCameraAabbEnvironment Environment,
        CameraAabbProbe Probe,
        bool WordScreenX);

    private IReadOnlyDictionary<SharedCameraAabbShape, string> SharedCameraAabbSubroutines =>
        sharedCameraAabbSubroutines ??= CreateSharedCameraAabbSubroutines();

    private IReadOnlyDictionary<SharedCameraAabbShape, string> CreateSharedCameraAabbSubroutines()
    {
        if (!setup.ShareRepeatedOperations)
        {
            return new Dictionary<SharedCameraAabbShape, string>();
        }

        var shapes = collisionProgram.EachOnce()
            .OfType<SdkCameraAabbCall>()
            .Select(TrySharedCameraAabbShape)
            .Where(shape => shape is not null)
            .Select(shape => shape!.Value)
            .ToArray();
        var repeated = shapes
            .GroupBy(shape => shape)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        var result = new Dictionary<SharedCameraAabbShape, string>();
        foreach (var shape in shapes)
        {
            if (repeated.Contains(shape) && !result.ContainsKey(shape))
            {
                result.Add(shape, $"{SharedCameraAabbSubroutinePrefix}_{result.Count}");
            }
        }

        return result;
    }

    private SharedCameraAabbShape? TrySharedCameraAabbShape(SdkCameraAabbCall operation)
    {
        if (operation.WorldId != SdkAabbQuery.DefaultWorldId || TrySdkConst(operation.WorldY, out _))
        {
            return null;
        }

        var plan = SdkAabbProbePlan.Create(operation.Width, operation.Height, Portable2DNesSpritePatterns.Of(setup.ObjectPatterns).LogicalWidth);
        if (SdkAabbQueryPlan.AlwaysMiss(plan, operation.Flags, flagMaps))
        {
            return null;
        }

        if (plan.ProbeCount < 2)
        {
            return null;
        }

        return new SharedCameraAabbShape(
            operation.HitTop ? SharedCameraAabbKind.HitTop : SharedCameraAabbKind.Tiles,
            0, // A runtime ordinate arrives with its offset already applied.
            plan.Width,
            plan.Height,
            (int)operation.Flags,
            SharedScreenXShapeOf(operation.ScreenX));
    }

    private bool TryEmitSharedCameraAabbCall(NesLoweringContext context, CameraAabbProbe probe)
    {
        if (TrySdkConst(probe.WorldY, out _))
        {
            return false;
        }

        var shape = new SharedCameraAabbShape(
            probe.Kind,
            probe.WorldYOffset,
            probe.Plan.Width,
            probe.Plan.Height,
            probe.Flags,
            SharedScreenXShapeOf(probe.ScreenX));
        if (!SharedCameraAabbSubroutines.TryGetValue(shape, out var subroutine))
        {
            return false;
        }

        var environment = new SharedCameraAabbEnvironment(probe.Config.MapWidth, probe.ActiveWorld.Height);
        if (referencedSharedCameraAabbSubroutines.TryGetValue(shape, out var body))
        {
            if (body.Environment != environment)
            {
                return false;
            }
        }
        else
        {
            referencedSharedCameraAabbSubroutines.Add(shape, new SharedCameraAabbBody(subroutine, environment, probe, shape.ScreenX.Word));
        }

        EmitSharedCameraAabbOperands(context, probe, shape.ScreenX.Word);
        context.Builder.CallSubroutine(subroutine);
        return true;
    }

    private void EmitSharedCameraAabbOperands(NesLoweringContext context, CameraAabbProbe probe, bool wordScreenX)
    {
        var builder = context.Builder;
        if (probe.ScreenX is not SdkWordExpression.Constant)
        {
            if (wordScreenX)
            {
                if (IsWordScreenX(context, probe.ScreenX))
                {
                    context.Expressions.EmitWordExpressionToA(probe.ScreenX, highByte: true);
                }
                else
                {
                    builder.LoadAImmediate(0);
                }

                builder.StoreAAbsolute(Shared.ScreenXHigh);
            }

            context.Expressions.EmitExpressionToA(probe.ScreenX.LowByte);
            builder.StoreAAbsolute(Shared.ScreenX);
        }

        context.Expressions.EmitWordExpressionToA(probe.WorldY, highByte: false);
        builder.StoreAAbsolute(Shared.RowYLow);
        context.Expressions.EmitWordExpressionToA(probe.WorldY, highByte: true);
        builder.StoreAAbsolute(Shared.RowYHigh);
    }

    private void EmitCameraAabbScreenXToA(NesLoweringContext context, SdkByteExpression screenPixelX)
    {
        if (emittingSharedCameraAabbBody)
        {
            context.Builder.LoadAAbsolute(Shared.ScreenX);
            return;
        }

        context.Expressions.EmitExpressionToA(screenPixelX);
    }

    private void EmitCameraAabbScreenXHighToA(NesLoweringContext context, SdkWordExpression screenPixelX)
    {
        if (emittingSharedCameraAabbBody && screenPixelX is not SdkWordExpression.Constant)
        {
            context.Builder.LoadAAbsolute(Shared.ScreenXHigh);
            return;
        }

        context.Expressions.EmitWordExpressionToA(screenPixelX, highByte: true);
    }

    private void EmitCameraAabbWorldYToA(NesLoweringContext context, SdkWordExpression expression, bool highByte)
    {
        if (emittingSharedCameraAabbBody)
        {
            context.Builder.LoadAAbsolute(highByte ? Shared.RowYHigh : Shared.RowYLow);
            return;
        }

        context.Expressions.EmitWordExpressionToA(expression, highByte);
    }

    private void EmitReferencedSharedCameraAabbSubroutines(NesLoweringContext context, Portable2DNesCamera? activeCamera)
    {
        if (referencedSharedCameraAabbSubroutines.Count == 0)
        {
            return;
        }

        var cam = activeCamera
            ?? throw new InternalCompilerError("NES shared camera AABB subroutines require an active camera lowering.");
        var builder = context.Builder;
        foreach (var body in referencedSharedCameraAabbSubroutines.Values.OrderBy(body => body.Label, StringComparer.Ordinal))
        {
            builder.Label(body.Label);
            context.Video.RecordSharedSubroutineLabel(body.Label);
            emittingSharedCameraAabbBody = true;
            sharedBodyWordScreenX = body.WordScreenX;
            try
            {
                EmitCameraAabbBody(context, cam, body.Probe);
            }
            finally
            {
                emittingSharedCameraAabbBody = false;
            }

            builder.Return();
        }
    }

    private SdkAabbQueryPlan AabbQueryPlan(SdkCollisionOperation operation) =>
        SdkAabbQueryPlan.Create(operation, queryTarget, flagMaps);

    // A hit answers a byte in A; a world hit top answers a word in A and X.
    private static void EmitAabbNoHit(INesCodeBuilder builder, SdkAabbQuery query)
    {
        builder.LoadAImmediate(query.NoHit & 0xFF);
        if (query.Answer != SdkAabbAnswer.WorldTop)
        {
            return;
        }

        if (query.NoHit >> 8 == (query.NoHit & 0xFF))
        {
            builder.TransferAToX();
        }
        else
        {
            builder.LoadXImmediate(query.NoHit >> 8);
        }
    }

    private static bool TrySdkConst(SdkByteExpression expression, out int value)
    {
        if (expression is SdkByteExpression.Constant constant)
        {
            value = constant.Value;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TrySdkConst(SdkWordExpression expression, out int value)
    {
        if (expression is SdkWordExpression.Constant constant)
        {
            value = constant.Value;
            return true;
        }

        value = 0;
        return false;
    }
}
