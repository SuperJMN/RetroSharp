namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Platformer2D;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Sdk;
using static RetroSharp.Sdk.CompilerModel.TargetIntrinsicOperation;

/// <summary>
/// The ledger of ADR 0016 (D8, R1) and ADR 0019. Each entry point, including the resource
/// declarations a plugin registers, belongs to one family. A family's lowering is shared by
/// CPU family or specific to the machine where ADR 0016 D5 requires it.
/// </summary>
internal static class SdkOperationFamilyLedger
{
    public static IReadOnlyList<SdkOperationFamily> Families { get; } =
    [
        Migrated("Scene.SetTile", [typeof(WorldTileChanges), typeof(WorldTileChangePlan), typeof(WorldRedrawTarget), typeof(WorldRedrawRing), typeof(WorldRedrawStaleness)],
            [
                Roots(typeof(Portable2DGameBoyTileChanges), "EmitSetWorldTile", "EmitReadWorldTileChange", "EmitReadChangeList", "EmitSetTileFlagsGuard"),
                Roots(typeof(Portable2DMasterSystemTileChanges), "EmitSetTile", "EmitReadTileChange", "EmitReadChangeList"),
                Roots(typeof(Portable2DNesTileChanges), "EmitSetWorldTile", "EmitReadWorldTileChange", "EmitReadChangeList", "EmitClearTileChanges", "EmitSetTileRoutines"),
            ],
            emitters: [typeof(Z80FamilyTileChanges)],
            ports: [typeof(IZ80FamilyTileChangePrimitives)],
            spans:
            [
                new(
                    typeof(WorldTileChanges),
                    WorldTileChanges.StateBytes,
                    [("Count", 1), ("Entries", WorldTileChanges.Capacity * WorldTileChanges.EntryBytes)],
                    [typeof(Portable2DGameBoyRam.TileChangesBlock), typeof(Portable2DMasterSystemRam.TileChangesBlock), typeof(Portable2DNesRam.TileChangesBlock)]),
            ],
            Hooks(Portable2DPlugin.WorldSetTileOperationId, Portable2DPlugin.WorldTileChangeOperationId,
                Portable2DPlugin.ChangeCountOperationId, Portable2DPlugin.ChangeCellOperationId, Portable2DPlugin.ChangeFlagsOperationId, Portable2DPlugin.ChangeRowOperationId)),
        // Scene.Collect and the redraw runtime Scene.SetTile shares: the queue's enqueue and drain, and the edge lists
        // the camera fills and commits, which the camera's code reaches through the roots below.
        Migrated(
            "Scene.Collect",
            [
                typeof(WorldCollectibles),
                typeof(WorldCollectiblePlan),
                typeof(WorldRedrawTarget),
                typeof(WorldRedrawRing),
                typeof(WorldRedrawStaleness),
            ],
            [
                Roots(
                    typeof(Portable2DGameBoyTileChanges),
                    "EmitCollectWorldTiles",
                    "EmitCollectibleRoutines",
                    "EmitClearCollectibleState",
                    "EmitCollectibleDrainCall",
                    "EmitCollectibleEdgeList",
                    "EmitCollectibleEdgeFree",
                    "EmitCollectiblePatchSlots",
                    "EmitCollectibleRowList",
                    "EmitCollectiblePackedRowList",
                    "EmitCollectibleRowFree"),
                Roots(
                    typeof(Portable2DMasterSystemTileChanges),
                    "EmitCollect",
                    "EmitRoutines",
                    "EmitClear",
                    "EmitFrameWork",
                    "EmitDrainAfterCamera",
                    "EmitDrainWhole"),
                Roots(
                    typeof(Portable2DNesTileChanges),
                    "EmitCollectWorldTiles",
                    "EmitCollectibleRoutines",
                    "EmitCollectibleInitialization",
                    "EmitClearCollectibleState",
                    "EmitCollectibleEdgeList",
                    "EmitCollectibleDrain",
                    "EmitCollectibleStaticDrain"),
            ],
            emitters:
            [
                typeof(Z80FamilyCollectibles),
                typeof(Z80FamilyRedrawQueue),
                typeof(Z80FamilyColumnLists),
                typeof(Z80FamilyRowLists),
                typeof(Z80FamilyEdgeLists),
            ],
            ports:
            [
                typeof(IZ80FamilyRedrawQueuePrimitives),
                typeof(IZ80FamilyColumnListPrimitives),
                typeof(IZ80FamilyPackedColumnListPrimitives),
                typeof(IZ80FamilyRowListPrimitives),
                typeof(IZ80FamilyTileChangePrimitives),
            ],
            spans:
            [
                new(
                    typeof(WorldCollectibles),
                    WorldCollectibles.MaxStateBytes,
                    [("Bits", WorldCollectibles.MaxStateBytes)],
                    [
                        typeof(Portable2DGameBoyRam.CollectiblesBlock),
                        typeof(Portable2DMasterSystemRam.CollectiblesBlock),
                        typeof(Portable2DNesRam.CollectiblesBlock),
                    ]),
            ],
            Hooks(Portable2DPlugin.WorldCollectOperationId)),
        Migrated("Sprites", [typeof(SpriteDrawPlan), typeof(SpriteOrientations), typeof(SpriteHidePlan), typeof(SpriteDrawTarget), typeof(SpritePlacementPlan), typeof(SpriteTilePlan), typeof(SpriteResidencyPlan), typeof(BuildReportSprites), typeof(SpriteScanlineBudget), typeof(SdkSpriteBudget)],
            [
                Roots(typeof(Portable2DGameBoySprites), "EmitDraw", "EmitWidth", "EmitAnimationFrame", "EmitAnimationAdvance"),
                Roots(typeof(Portable2DMasterSystemSprites), "EmitDraw", "EmitWidth", "EmitAnimationFrame", "EmitAnimationAdvance"),
                Roots(typeof(Sdk.Portable2D.MegaDrive.Portable2DMegaDriveLowering), "Draw", "TryEmitValueCall"),
                Roots(typeof(Portable2DNesSprites), "EmitDraw", "EmitWidth", "EmitAnimationFrame", "EmitAnimationAdvance"),
            ],
            emitters: [typeof(Z80FamilySpritePieces), typeof(Z80FamilySpriteAnimation)],
            ports: [typeof(IZ80FamilySpritePiecePrimitives)],
            spans: [],
            Hooks(
                Portable2DPlugin.SpriteEffectPaletteOperationId,
                Portable2DPlugin.SpriteEffectAskedOperationId,
                Portable2DPlugin.SpriteEffectShowLevelOperationId,
                Portable2DPlugin.SpriteEffectEntryOperationId,
                Portable2DPlugin.SpriteEffectBaseEntryOperationId,
                Portable2DPlugin.SpriteEffectEntriesOperationId,
                Portable2DPlugin.SpriteDrawOperationId,
                Portable2DPlugin.SpriteDrawWorldOperationId,
                Portable2DPlugin.SpriteDrawTransformedOperationId,
                Portable2DPlugin.SpriteWidthOperationId,
                Portable2DPlugin.AnimationFrameOperationId,
                Portable2DPlugin.AnimationAdvanceOperationId)),
        // The query's plan and unified box coordinate contract are layer 1 (SdkAabbQueryPlan, SdkAabbBoxCoordinates,
        // #1648, #4820); emission lives in Portable2D's per-target lowering extensions (Portable2DGameBoyCollision,
        // Portable2DMasterSystemCollision, Portable2DNesCollision, Portable2DZ80FamilyTileTouch).
        PerMachine("World collision queries", [typeof(SdkAabbQueryPlan), typeof(SdkAabbProbePlan)],
            Hooks(
                Portable2DPlugin.WorldRunOperationId,
                Portable2DPlugin.WorldAabbTilesOperationId,
                Portable2DPlugin.WorldAabbHitTopOperationId,
                Portable2DPlugin.WorldTileKindScanOperationId,
                Portable2DPlugin.WorldTileFlagsAtOperationId,
                Portable2DPlugin.CameraAabbTilesOperationId,
                Portable2DPlugin.CameraAabbHitTopOperationId,
                Platformer2DPlugin.GroundProbeOperationId)),
        // What the frame boundary does and in which order is layer 1 (SdkFrameBoundaryPlan, D2.7, #1649); its
        // windows, budgets and placement are each machine's physical frame plan (D5).
        PerMachine("Frame boundary", [typeof(SdkFrameBoundaryPlan)],
            Intrinsics(WaitVBlank)),
        // The camera's step toward the target the program sets (#1650, #1790, #4842): lowered by Portable2D's per-target
        // machine extensions (Portable2DZ80FamilyCameraStep on Z80 family, Portable2DNesCameraEmitter on NES).
        PerMachine("Camera step", [typeof(SdkCameraStepPlan)],
            Hooks(Portable2DPlugin.CameraSetPositionOperationId)),
        // The camera's set-up, position queries, and vertical scroll limits (#1850, #4842): lowered by Portable2D's
        // per-target machine extensions over SdkCameraInit and Portable2DZ80FamilyCameraFollowLimit.
        PerMachine("Camera set-up and queries", [typeof(SdkCameraInit), typeof(SdkCameraInitRules)],
            Hooks(
                Portable2DPlugin.CameraInitOperationId,
                Portable2DPlugin.CameraXOperationId,
                Portable2DPlugin.CameraYOperationId,
                Portable2DPlugin.CameraVerticalScrollMaxOperationId,
                Portable2DPlugin.CameraFollowVerticalLimitOperationId)),
        // The commit of the edges the camera's step brought into view and the streaming calls: each machine's camera
        // strategy (D5: the NES lead in the name-table ring, the Game Boy and Master System commits, the scroll
        // registers, the packed camera runtimes) over the shared stream plan.
        PerMachine("Camera commit and streaming", [typeof(SdkCameraStreamPlan)],
            Hooks(Portable2DPlugin.CameraApplyOperationId)),
        // Input is Portable2D source (input.rcs, #3347): its state, edges and hold counts are library static fields.
        // What a machine does is read its pad into the portable bit order, the hardware work pad_read (D5).
        PerMachine("Pad read", [], Intrinsics(ReadPad)),
        PerMachine("Static setup", [typeof(SdkStaticSetupPlan)],
            Resources(
                Portable2DPlugin.RawPaletteResourceId,
                Portable2DPlugin.AnimationClipResourceId,
                Portable2DPlugin.SpriteAssetResourceId,
                Portable2DPlugin.FontAssetResourceId,
                Portable2DPlugin.IconAssetResourceId,
                Portable2DPlugin.BackgroundPaletteResourceId,
                Portable2DPlugin.SpritePaletteResourceId,
                Portable2DPlugin.TilemapFillResourceId,
                Portable2DPlugin.WorldColumnResourceId,
                Portable2DPlugin.WorldFlagsResourceId,
                Portable2DPlugin.WorldRepeatVerticallyResourceId,
                Portable2DPlugin.WorldRepeatHorizontallyResourceId,
                Portable2DPlugin.WorldStripResourceId)),

        // Tilemap.Set: drawn at setup with constant arguments, and a runtime Tilemap.Set waits for the next frame
        // boundary (D2.6 states that rule once, in layer 1; #1806); a run-time Text.Print keeps its cells for the
        // frame boundary to queue (#3233). A library's cell writes, its read of their room and its flush of them, the
        // target's hardware work vblank_cell_write, vblank_cell_room and vblank_cell_flush, go through the same queue
        // (#3346, #3329).
        Migrated("Tilemap writes", [typeof(SdkRuntimeTilemapSets)],
            [
                Roots(typeof(Portable2DGameBoyTilemapWrites), "EmitResourceDeclarationCall", "EmitTextSinkCall", "EmitFrameCellFeed", "EmitBeforeCellQueueWrite", "EmitRoutines", "EmitErasePage", "EmitDropPagePrints", "EmitDiscard"),
                Roots(typeof(Sdk.Portable2D.MegaDrive.Portable2DMegaDriveLowering), "TryEmitResourceDeclarationCall", "TryEmitTextSinkCall", "PrepareWindow", "FinishBlank"),
                Roots(typeof(MegaDrive.Vdp), "QueueCell", "DrainCells"),
                Roots(typeof(GameBoySdkOperationLowerer), "EmitTilemapWriteRoutines", "EmitTilemapDrainCall"),
                Roots(typeof(Portable2DMasterSystemTilemapWrites), "EmitResourceDeclarationCall", "EmitTextSinkCall", "EmitBootCellInitialization", "EmitFrameCellFeed", "EmitBeforeCellQueueWrite", "EmitRoutines", "EmitKeepScenePrints", "EmitDropPagePrints", "EmitDiscard", "EmitPrintPageAgain", "EmitForgetColumnCall", "EmitForgetRowCall", "EmitPatchRowPrintsCall", "EmitStageHudRowCall"),
                Roots(typeof(MasterSystemRuntimeCompiler), "EmitCellWriteRoutines", "EmitCellWriteDrainCall"),
                Roots(typeof(Portable2DNesTilemapWrites), "EmitResourceDeclarationCall", "EmitTextSinkCall", "EmitFrameCellFeed", "EmitBeforeCellQueueWrite", "TryEmitRoutines", "EmitDiscard", "EmitBootState"),
                Roots(typeof(NesRuntimeCompiler), "EmitCellWrite"),
                Roots(typeof(NesSdkOperationLowerer), "EmitTilemapWriteRoutines", "EmitTilemapDrainCall", "EmitCellRoomToA"),
            ],
            emitters: [typeof(Z80FamilyCellWriteQueue), typeof(Z80FamilyTilemapSetEmitter), typeof(Z80FamilyTextCells)],
            ports: [typeof(IZ80FamilyCellWriteQueuePrimitives)],
            spans: [],
            Resources(
                Portable2DPlugin.TilemapSetResourceId,
                Portable2DPlugin.TextPrintResourceId,
                Portable2DPlugin.HudPrintResourceId,
                Portable2DPlugin.TextBeginResourceId,
                Portable2DPlugin.TextCellsResourceId,
                Portable2DPlugin.TextNumberResourceId,
                Portable2DPlugin.TextDigitResourceId,
                Portable2DPlugin.TextIconResourceId),
            Intrinsics(QueueCellWrite, ReadCellWriteRoom, FlushCellWrites)),

        PerMachine("Audio", [],
            Resources(Portable2DPlugin.MusicAssetResourceId, Portable2DPlugin.SfxAssetResourceId),
            Hooks(
                Portable2DPlugin.AudioInitOperationId,
                Portable2DPlugin.AudioUpdateOperationId,
                Portable2DPlugin.MusicPlayOperationId,
                Portable2DPlugin.MusicStopOperationId,
                Portable2DPlugin.SfxPlayOperationId,
                Portable2DPlugin.SfxStopOperationId)),
        PerMachine("Scene activation", [],
            Resources(Portable2DPlugin.WorldAssetResourceId, Portable2DPlugin.WorldMapResourceId),
            Hooks(
                Portable2DPlugin.WorldBeginActivateOperationId,
                Portable2DPlugin.WorldAdvanceActivationOperationId,
                Portable2DPlugin.WorldIsActiveOperationId,
                Portable2DPlugin.WorldIsActivatingOperationId,
                Portable2DPlugin.SceneColorOperationId,
                Portable2DPlugin.ScreenLevelOperationId,
                Portable2DPlugin.WorldPreparedOperationId,
                Portable2DPlugin.WorldCommitOperationId,
                Portable2DPlugin.WorldShowOperationId,
                Portable2DPlugin.WorldPlaceOperationId,
                Portable2DPlugin.WorldHoldOperationId,
                Portable2DPlugin.WorldDisplayFramesOperationId)),
        // The page that covers the scene (#3705), over which Scene.Cover is the library's source (scene.rcs) and its
        // analyzer's document (Portable2DCover): the Game Boy's second tile map first; #3746 and #3747 gave the other
        // machines theirs.
        PerMachine("Background page", [typeof(SdkFrameBoundaryPlan)], Hooks(Portable2DPlugin.ScenePageOperationId)),
        // The cartridge's battery-backed RAM, the target's hardware work battery_ram_out, battery_ram_in, battery_ram_read,
        // battery_ram_write and battery_ram_bytes (#3085, #4599), over which Save is the library's source (save.rcs): the Game Boy first, then the
        // Master System and Game Gear (#3742) and the NES (#3743); what every machine decides the same way is BatteryRamWork's.
        PerMachine("Battery RAM", [], Intrinsics(WriteBatteryRam, ReadBatteryRam, ReadBatteryRamByte, WriteBatteryRamByte, ReadBatteryRamBytes)),
        // One entry of the shadow sprite table, the target's hardware work sprite_entry_set (#3346, #4823).
        PerMachine("Sprite table entries", [], Intrinsics(SetSpriteEntry)),

        // Hardware background scroll published at the next frame boundary, the target's hardware work vblank_scroll_set (#3346, #4818).
        PerMachine("VBlank tile uploads", [], Intrinsics(UploadTiles, HoldTileUploads)),
        PerMachine("VBlank scroll", [], Intrinsics(SetScroll)),

        // One byte of the machine's palette memory shown from the next frame boundary, the target's hardware work
        // vblank_palette_write (#3346, #4825).
        PerMachine("Palette writes", [], Intrinsics(WritePalette)),

        // One byte of a named read-only ROM data table at a 16-bit offset, the target's hardware work bank_read (#3346, #4821).
        PerMachine("Banked data read", [], Intrinsics(ReadBankByte)),
    ];

    // How an entry point is spelled, here and in SdkSemanticsBrakeArchitectureTests.EntryPoints.
    public static IEnumerable<string> Intrinsics(params TargetIntrinsicOperation[] operations) =>
        operations.Select(operation => $"TargetIntrinsicOperation.{operation}");

    public static IEnumerable<string> Resources(params string[] ids) => ids.Select(id => $"resource {id}");

    public static IEnumerable<string> Hooks(params string[] operationIds) => operationIds.Select(id => $"lowering hook {id}");

    public static IEnumerable<string> Calls(params string[] names) => names.Select(name => $"call {name}");

    // The target methods that handle a family on one target: the brake walks the code they reach (R2, R3).
    private static IEnumerable<SdkFamilyRoot> Roots(Type type, params string[] methods) => methods.Select(method => new SdkFamilyRoot(type, method));

    private static SdkOperationFamily Migrated(
        string name,
        Type[] plans,
        IEnumerable<SdkFamilyRoot>[] roots,
        Type[] emitters,
        Type[] ports,
        SdkPlanSpan[] spans,
        params IEnumerable<string>[] entries) =>
        new(name, SdkFamilyStatus.Migrated, plans, entries.SelectMany(entry => entry).ToArray())
        {
            Roots = roots.SelectMany(root => root).ToArray(),
            Emitters = emitters,
            Ports = ports,
            Spans = spans,
        };

    private static SdkOperationFamily PerMachine(string name, Type[] plans, params IEnumerable<string>[] entries) =>
        new(name, SdkFamilyStatus.PerMachine, plans, entries.SelectMany(entry => entry).ToArray());
}

/// <summary>Where an SDK operation family's semantics live (ADR 0016, D8).</summary>
internal enum SdkFamilyStatus
{
    /// <summary>In each machine for good, as ADR 0016, D5, decides, behind the layer-1 plans it names, if any.</summary>
    PerMachine,

    /// <summary>Once in layer 1, carried out by the CPU-family emitters.</summary>
    Migrated,
}

/// <summary>
/// One family, its plans and its entry points. A migrated family also names what R2 to R5
/// check, the target methods that handle it (its roots), its CPU-family emitters and the
/// D3.2 primitives ports they reach the targets through.
/// </summary>
internal sealed record SdkOperationFamily(string Name, SdkFamilyStatus Status, Type[] Plans, string[] Entries)
{
    public SdkFamilyRoot[] Roots { get; init; } = [];

    public Type[] Emitters { get; init; } = [];

    public Type[] Ports { get; init; } = [];

    /// <summary>The spans of runtime memory that the family's plans keep state in, which R6 checks.</summary>
    public SdkPlanSpan[] Spans { get; init; } = [];
}

/// <summary>
/// The span of runtime memory a migrated plan keeps its state in (ADR 0016, D2.4, R6): the layout fields that hold it,
/// first to last, with the bytes each takes, which add up to the plan's <paramref name="StateBytes"/>, and the layout
/// block of each target that places it first, the family emitter's scratch right after it.
/// </summary>
internal sealed record SdkPlanSpan(Type Plan, int StateBytes, (string Field, int Bytes)[] Fields, Type[] Blocks);

/// <summary>A target method, by name, that handles a migrated family: the brake reads every overload.</summary>
internal sealed record SdkFamilyRoot(Type Type, string Method);
