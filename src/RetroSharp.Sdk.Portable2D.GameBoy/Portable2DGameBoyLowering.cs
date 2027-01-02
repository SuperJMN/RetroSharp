namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>Portable2D's Game Boy machine-lowering extension wired beside <c>Portable2DPlugin</c>.</summary>
public sealed partial class Portable2DGameBoyExtension : GameBoyMachineExtension, IPortable2DPreparation
{
    /// <summary>The library's frontend for this console, whose plan of a map's layers it draws.</summary>
    public static Portable2DFrontend Frontend { get; } = new(new GameBoyLayers());

    internal static int PictureBytes(int entries) => RasterBytes(entries);

    private Portable2DPlans plans = null!;

    void IPortable2DPreparation.Prepare(Portable2DPlans value) => plans = value;

    private static readonly IReadOnlyDictionary<string, int> InlineBytes =
        SdkCameraOperations.InlineBytes(setPositionBytes: 1500, applyBytes: 80);

    private static readonly IReadOnlyList<GameBoyAbiConstantGroup> AbiGroups =
    [
        new("packed camera", typeof(GameBoyPackedCameraRuntime), [typeof(byte), typeof(ushort), typeof(int)]),
        new("WorldPack", typeof(GameBoyWorldPackRuntimeLayout), [typeof(int)]),
    ];

    private static readonly IReadOnlyList<string> WorldPackFixedSymbolLabels =
    [
        GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackCollisionDecodeLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel,
        GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionAddressLabel,
    ];

    private Portable2DGameBoyRam ram = new();
    // The static setup the build's object patterns ran last (#4978), which every later hook of the same build reads.
    private Portable2DGameBoyBackgroundSetup? currentBackground;
    // The program's operations, which the extension collects when the build's object patterns run (#5009), and the
    // reader of the pass the run-time compiler emits, which the core's loops and expanded calls feed.
    private Sdk2DProgram? currentOperations;
    private Sdk2DCallReader? currentCalls;
    private Portable2DGameBoyCamera? currentCamera;
    private Portable2DGameBoyTileChanges? currentTileChanges;
    private Portable2DGameBoyCollision? currentCollision;
    private Portable2DGameBoyTilemapWrites? currentTilemapWrites;
    private Portable2DGameBoyScenePage? currentPage;
    private Portable2DGameBoyPicture? currentPicture;
    private Portable2DGameBoySprites? currentSprites;
    private Portable2DGameBoySpriteEffects? currentSpriteEffects;
    private Portable2DGameBoyAudio? currentAudio;

    public override string Id => Portable2DZ80FamilyLowering.ExtensionId;

    public override void ValidateVideo()
    {
        const int cursorRows = 256;
        if (Image.StreamsRows && Image.CameraWorldHeight > cursorRows)
        {
            throw Diagnostics.Error(plans.Setup.Camera.StreamsRowsAt, DiagnosticCodes.TargetCapacityExceeded,
                $"Target 'gb' scrolls a scene vertically up to {cursorRows} rows tall; this scene is {Image.CameraWorldHeight} rows tall. "
                + $"Split it into scenes of up to {cursorRows} rows, or keep the camera's vertical position at 0.")
                .WithNotes(plans.Setup.SceneNotes(size => size.Height > cursorRows));
        }
    }

    // A row of eight bytes per frame in animation order. The first byte packs the transfer
    // slot (0..31) and length (1..6). A row never crosses a bank boundary.
    public override void FillImportedRomTables(GameBoyImportedRomTables tables)
    {
        foreach (var table in tables.Tables)
        {
            if (tables.AnimationTilesOf(table.Resource) is { Count: > 0 } animations)
            {
                var rows = new List<byte>();
                for (var slot = 0; slot < animations.Count; slot++)
                {
                    var animation = animations[slot];
                    foreach (var frame in animation.FrameSourceTileIds)
                    {
                        rows.Add(checked((byte)(slot * 8 + frame.Length)));
                        rows.Add(animation.StableTileIds[0]);
                        rows.AddRange(frame);
                        rows.AddRange(new byte[6 - frame.Length]);
                    }
                }
                tables.Fill(table, [.. rows]);
            }
        }
    }

    public override IReadOnlyDictionary<string, int> InlineIntrinsicBytes => InlineBytes;

    public override IReadOnlyList<GameBoyAbiConstantGroup> AbiConstantGroups => AbiGroups;

    public override IReadOnlyList<string> FixedSymbolLabels => WorldPackFixedSymbolLabels;


    private bool drawsSprites;
    public override bool UsesSpriteTable => drawsSprites;

    // Collect routines read flags even when inlining left no call (#3871).
    private bool ReadsMapData => Operations.CollisionProgram.NeedsWorldData
        || Operations.TileChangeProgram.NeedsWorldData
        || Background.CollectsTiles;

    private bool ReadsMapFlags => Operations.CollisionProgram.ReadsWorldFlags || Operations.TileChangeProgram.ReadsWorldFlags;

    /// <summary>
    /// The program's operations, which the extension collected once for the build's attempt: every later hook of the
    /// build, and a test of what the library collects, reads them here.
    /// </summary>
    public Sdk2DProgram Operations =>
        currentOperations
        ?? throw new InternalCompilerError("Portable2D's operations were asked for before the Game Boy's object patterns ran, which collect them.");

    private Sdk2DCallReader Calls =>
        currentCalls
        ?? throw new InternalCompilerError("Portable2D's Game Boy lowering was asked to read a call before a lowering context was attached.");

    public override GameBoyDisplayHoldAddresses? DisplayHoldAddresses =>
        ram.WorldActivation is { } activation
            ? new(activation.SavedLcdc, activation.HoldsDisplay)
            : null;

    public override IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits
    {
        get
        {
            if (currentTileChanges is not { } tileChanges)
            {
                return [];
            }

            var limits = new List<(CapacityLimit Limit, int Used)>();
            if (tileChanges.CollectibleStateBytes is { } collectibleBytes)
            {
                limits.Add((WorldCollectibles.Reserve, collectibleBytes));
            }

            if (tileChanges.SetsTiles)
            {
                limits.Add((TileChangesLimit(), tileChanges.SetTileCount));
            }

            return limits;
        }
    }

    public override IReadOnlyList<string> CapacityNotes
    {
        get
        {
            if (currentTileChanges is not { } tileChanges)
            {
                return [];
            }

            var notes = new List<string>();
            if (tileChanges.CollectsTiles)
            {
                notes.Add(WorldCollectibles.Reserve.Note);
            }

            if (tileChanges.SetsTiles)
            {
                notes.Add(TileChangesLimit().Note);
            }

            if (tileChanges.CollectStreamsRows && ram.CollectibleRows is { } rows)
            {
                notes.Add(
                    $"collectible rows: the camera streams rows over a scene whose tiles change, which takes {rows.Length} bytes " +
                    $"of RAM from ${rows.Start:X4}: a queue of redraws whose writes carry the camera's top row, in place of Scene.Collect's, " +
                    "and two lists of the collected and changed tiles each queued row redraws; the build checks how many of them " +
                    "a streamed row and a streamed column redraw.");
            }

            return notes;
        }
    }

    public override void AllocateRam(IZ80FamilyRamAllocator ramAllocator)
    {
        ram = new Portable2DGameBoyRam();
        currentCamera = null;
        currentTileChanges = null;
        currentCollision = null;
        currentTilemapWrites = null;
        currentPage = null;
        currentPicture = null;
        currentSprites = null;
        currentSpriteEffects = null;
        currentAudio = null;
    }

    private Portable2DGameBoyImage Image { get; set; } = null!;
    private GameBoyWorldPackRuntimePlan? packedRuntime;

    public override GameBoyBankedData PrepareBankedData(
        byte[] bytes, bool placeFlags, IZ80FamilyRamAllocator? allocator)
    {
        var sizing = allocator is null;
        var flags = sizing ? ReadsMapFlags : placeFlags;
        var plan = GameBoyWorldPackRuntimePlan.Create(
            bytes,
            singleWorldRepeatsHorizontally: Image.RepeatsHorizontally,
            enablePackedCameraCache: !sizing && Image.StreamsMap,
            enableCompiledCollisionPlane: flags,
            rowPadding: sizing ? 0 : Image.Columns.RowPadding,
            bands: Background.Bands is not null,
            worlds: Image.Scenes?.Maps.Select(map => new GameBoyPackedWorldColumns(
                map.OriginTileX, map.Width, map.Height, map.RepeatsHorizontally)).ToArray(),
            ram: sizing ? null : ram,
            ramAllocator: allocator) with { ServicesAudio = Background.UpdatesAudio };
        if (!sizing)
        {
            packedRuntime = plan;
        }

        return new GameBoyBankedData(plan.RuntimeDirectoryBytes,
            Image.StreamsMap ? plan.ColumnTiles : null, flags ? plan.CollisionFlags : null,
            plan.EmitStartupValidation);
    }

    public override GameBoyVideoWork PrepareVideo(GameBoyVideoSetup setup)
    {
        var background = Image;
        var multiMap = Image.MultiMap;
        var framePlan = setup.Frame;
        var worldPackPlan = setup.HasBankedData
            ? packedRuntime ?? throw new InternalCompilerError("Game Boy packed video data was not prepared.")
            : null;
        currentCamera = new Portable2DGameBoyCamera(new GameBoyCameraSetupContext(
                multiMap,
                usesPackedWorldRuntime: worldPackPlan is not null,
                packedEdgeSlotStarts: worldPackPlan?.EdgeSlotStarts ?? [],
                background.RepeatsVertically,
                background.ShowsMapOnce,
                background.HoldsDisplay,
                background.HoldsBootDisplay,
                framePlan.PublishesScroll,
                framePlan.WaitsForFrames,
                framePlan.PublicationCycles,
                framePlan.VideoSafeCyclesAfterPublication,
                background.WindowRows,
                background.PlayfieldRows,
                background.Columns.Height,
                background.Columns.RowPadding,
                background.Columns.Map.Count > 0 ? background.Columns.Map.Keys.Max() + 1 : 0,
                background.FlagMapSize?.Width,
                background.FlagMapSize?.Height,
                Image.CameraWorldHeight,
                setup.MapData,
                setup.BankedTileMap,
                setup.Ram), Operations, ram, Background, currentFrame);
        var camera = currentCamera;

        var mapFlagColumnCount = background.Columns.Flags.Count > 0
            ? background.Columns.Flags.Keys.Max() + 1
            : 0;
        var compiledFlagPlanePlacement = setup.FlagPlane;
        currentTileChanges = new Portable2DGameBoyTileChanges(
            new GameBoyTileChangeSetup(background.Maps, setup.Ram), Operations.TileChangeProgram, ram, currentCamera, Background);
        currentCamera.AttachTileChanges(currentTileChanges);

        currentCollision = new Portable2DGameBoyCollision(new GameBoyFlagQuerySetup(
                setup.Patterns,
                GameBoyTarget.Capabilities.ScreenPixels.Width,
                background.RepeatsVertically,
                background.Scenes is { StartupId: 0 },
                usesPackedMap: worldPackPlan is not null,
                hasMultiMap: background.Activations is not null,
                mapFlagColumnCount,
                setup.FlagData,
                compiledFlagPlanePlacement,
                worldPackPlan?.CollisionLookupLabel(compiledFlagPlanePlacement is not null),
                worldPackPlan?.CompiledCollisionAddressLabel,
                setup.Ram), Operations.CollisionProgram, ram, currentCamera, currentTileChanges, Background);
        currentTileChanges.AttachCollision(currentCollision);
        var walksBoxes = currentCollision.WalksWorldBoxes;
        return new GameBoyVideoWork(
            camera.BootScrollX, camera.BootScrollY, camera.StagesUnpackedColumns, camera.HasFixedRoutines,
            camera.EmitCameraSetup, camera.EmitCameraRoutines, camera.EmitCameraRestartRoutine,
            (context, placement) => worldPackPlan!.EmitRuntime(
                context, placement, framePlan.StreamsPackedMap,
                camera.CameraWalksActiveWorld, camera.ShownOnceScene,
                camera.BlanksRowsPastScene, camera.HasCameraSetup ? camera.ConstantColumnRows : null, walksBoxes));
    }

    public override void PrepareCellWrites(GameBoyCellWriteSetup setup)
    {
        currentPage = new Portable2DGameBoyScenePage(setup, ram, Background, currentFrame.Boundary);
        currentPicture = new Portable2DGameBoyPicture(currentPage, currentCamera!, RasterEntries);
        currentTilemapWrites = new Portable2DGameBoyTilemapWrites(setup, ram, currentPage, Background);
        if (Background.UsesAudio)
        {
            ram.ReserveAudio(setup.Ram);
        }
    }

    public override IGameBoyObjectPatterns? CreateObjectPatterns(GameBoyObjectPatternSetup setup)
    {
        // Once for each attempt of the build, whose shared bodies the walk follows; a second run of the setup in the
        // same attempt collects the same operations again.
        currentOperations = Portable2DAnalysis.CollectProgram(
            setup.MainBlock,
            setup.Functions,
            GameBoyTarget.Capabilities,
            setup.SharedBodies,
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            plans.Program.FrameRegions,
            plans.Setup);
        drawsSprites = SdkFrameBoundaryProgram.DrawsSpritesIn(currentOperations.EachOnce());
        return new Portable2DGameBoySpritePatterns(setup, currentOperations, plans);
    }

    public override void RequireSpritesFit(IGameBoyObjectPatterns objectPatterns) =>
        Portable2DGameBoySpritePatterns.Of(objectPatterns).RequireFrameBudgets();

    public override IEnumerable<BuildReportSection> ReportSections(IGameBoyObjectPatterns objectPatterns)
    {
        var patterns = Portable2DGameBoySpritePatterns.Of(objectPatterns);
        return
        [
            .. BuildReportSections.Of(
                patterns.StaticSetup.Hud.Report("the window, at screen rows", "the window stays still over the background whether or not the camera scrolls it, with no interrupt"),
                patterns.Report()),
            .. patterns.CharacterReport(),
            .. patterns.StaticSetup.LayerSections,
        ];
    }

    public override GameBoyBackgroundImage? CreateBackgroundImage(GameBoyBackgroundSetup setup)
    {
        currentBackground = Portable2DGameBoyBackgroundSetup.Run(setup);
        var image = currentBackground.Image();
        var animates = image.Maps.Any(map => map.Animations.Count != 0);
        var copiesOnly = !animates && image.Activations is not null && !ReadsMapData && !image.StreamsMap;
        var rawColumns = !animates && currentBackground.Bands is null && image.StreamsMap && image.PackedMap is { } packed
            && !SdkWorldSetShape.ExceedsByteMap(packed.HardwareWidth, packed.HardwareHeight);
        Image = image with
        {
            OmitColumns = image.PackedMap is not null && !rawColumns,
            UsePackedData = image.PackedMap is not null && !copiesOnly && !rawColumns,
            UsesOriginOffset = image.Maps.Any(map => map.OriginTileX != 0),
        };
        return Image;
    }

    /// <summary>The static setup the library ran for the build's background, with what only the library reads of its maps.</summary>
    internal Portable2DGameBoyBackgroundSetup Background =>
        currentBackground
        ?? throw new InternalCompilerError("Portable2D's Game Boy lowering was asked for before its static setup ran: the run-time compiler takes the extensions of the program it compiles.");

    public override void PrepareSprites(GameBoySpriteSetup setup)
    {
        var patterns = Portable2DGameBoySpritePatterns.Of(setup.ObjectPatterns);
        ram.ReserveSprites(setup.Ram, UsesSpriteTable, patterns.PagedSlotCount, patterns.EffectPalette.Free is not null);
    }

    public override void AttachLoweringContext(GameBoyLoweringContext context)
    {
        currentCamera?.AttachLoweringContext(context);
        currentTilemapWrites?.AttachLoweringContext(context);
        currentTileChanges?.AttachLoweringContext(context);
        currentCalls = new Sdk2DCallReader(
            context.Functions,
            Portable2DGameBoySpritePatterns.Of(context.Video.Sprites.Patterns).FrameRegions,
            new Sdk2DCollectionOptions(context.Intrinsics, context.ResourceDeclarations));
        currentSpriteEffects = new Portable2DGameBoySpriteEffects(context, ram);
        currentSprites = new Portable2DGameBoySprites(context, ram, currentSpriteEffects, currentCalls, currentFrame.Boundary.DrawsLogicalSprites);
        currentAudio = Background.UsesAudio ? new Portable2DGameBoyAudio(context, Background.Audio, Background.AudioOperations, ram) : null;
        if (!context.Video.Sprites.IsStoragePlanning)
        {
            // Plans the hardware sprites of every draw before the pass emits, so its diagnostics come first (#4563).
            _ = Portable2DGameBoySpritePatterns.Of(context.Video.Sprites.Patterns).Placement;
        }
    }

    public override void EnterForBody(ForSyntax loop) => Calls.EnterLoop(loop);

    public override void LeaveForBody() => Calls.LeaveLoop();

    public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function) => Calls.EnterExpandedCall(call, function);

    public override void LeaveExpandedCall() => Calls.LeaveExpandedCall();

    public override bool TryEmitResourceDeclarationCall(FunctionCall call, GameBoyLoweringContext context)
    {
        if (currentTilemapWrites is not { } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitResourceDeclarationCall(call, Calls.Site(call), context);
        return true;
    }

    public override bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit, GameBoyLoweringContext context)
    {
        if (currentTilemapWrites is not { } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitTextSinkCall(call, emit);
        return true;
    }

    public override void EmitFrameWaitPreparation(GameBoyLoweringContext context)
    {
        currentTilemapWrites?.EmitFrameCellFeed();
        RequireSprites().EmitPeriodEnd(); // before the vertical blank, which publishes the shadow
        RequireCamera(context).EmitStageCall();
        RequirePicture().EmitCompose(context);
    }

    public override void EmitBeforeCellQueueWrite(GameBoyLoweringContext context) =>
        currentTilemapWrites?.EmitBeforeCellQueueWrite();

    public override bool TryEmitCellWriteRoutines(GameBoyLoweringContext context)
    {
        if (currentTilemapWrites is not { IsUsed: true } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitRoutines();
        return true;
    }

    public override bool HasFixedRoutines(GameBoyLoweringContext context) =>
        Background.StaticSetup.ReadsSceneColors
        || context.Video.MultiMap is not null
        || (currentTileChanges?.ChangesTiles ?? false)
        || (currentCollision?.HasFixedRoutines ?? false)
        || (currentAudio?.HasRoutines ?? false);

    public override void EmitStartupBeforeProgram(GameBoyLoweringContext context)
    {
        currentTileChanges?.AttachLoweringContext(context);
        Portable2DGameBoyWorldActivationEmitter.EmitInitialize(context, ram, RequireCamera(context));
        RequireCamera(context).EmitResetBands();
        currentTileChanges?.EmitStartup(context);
        RequireSprites().EmitPeriodEnd(); // the sprites' first period starts, with its mark
    }

    public override void EmitStartupBeforeMain(GameBoyLoweringContext context)
    {
        if (RequirePicture().IsUsed && !context.Video.HoldsBootDisplay)
        {
            RequirePicture().EmitShow(context);
        }
    }

    public override void EmitLeadingFixedRoutines(GameBoyLoweringContext context)
    {
        var sprites = RequireSprites();
        if (sprites.DrawsSprites)
        {
            context.Hardware.MeasureFixedBankRoutines("sprite routines", sprites.EmitRoutines);
            if (sprites.Paged.HasAssets)
            {
                context.Hardware.MeasureFixedBankRoutines("paged sprite routines", sprites.Paged.EmitRoutines);
            }
        }
    }

    public override void CollectRomData(GameBoyRomDataContext context)
    {
        Portable2DGameBoyPagedSprites.CollectRomData(context);
        Portable2DGameBoyAudio.AddStreams(context, Background.Audio);
    }

    // The audio driver's routines, and the packed camera's wait that ticks the audio, which it calls even in a program
    // that plays none.
    public override void EmitServiceRoutines(GameBoyLoweringContext context)
    {
        if (RequirePicture().IsUsed)
        {
            context.Hardware.MeasureFixedBankRoutines("picture routine", () => RequirePicture().EmitRoutine(context));
        }

        context.Hardware.MeasureFixedBankRoutines("audio helpers", () =>
        {
            currentAudio?.EmitRoutines();
            if (ram.PackedCamera is { } packed)
            {
                Portable2DGameBoyAudio.EmitWaitAudioTick(context, packed, currentAudio);
            }
        });
    }

    // The paged sprite tiles' copy is the last vertical-blank job (ADR 0017).
    public override bool HasTrailingVBlankJobs(GameBoyLoweringContext context) => RequireSprites().Paged.HasAssets;

    public override void EmitTrailingVBlankJobs(GameBoyLoweringContext context)
    {
        var paged = RequireSprites().Paged;
        if (paged.HasAssets)
        {
            paged.EmitJobCall();
        }
    }

    private void EmitCellRedrawDrain(GameBoyLoweringContext context)
    {
        if (currentTileChanges is { } tileChanges)
        {
            tileChanges.AttachLoweringContext(context);
            tileChanges.EmitCollectibleDrainCall();
        }
    }

    public override IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(Z80FamilyStoragePublicationContext context)
    {
        var published = new Dictionary<string, SdkPluginLinkedStorage>(
            WorldStatePublication.Published(
                context.Region,
                context.HasMultiMap ? ram.WorldActivation.Required().ActiveWorld : null,
                [.. Background.Maps.Select(map => (map.RuntimeId, map.Name, map.Collectibles))],
                ram.TileChanges?.Count,
                Background.SetTileNames,
                ram.Collectibles?.Bits),
            StringComparer.Ordinal);

        var cameraFields = new List<SdkPluginLinkedField>
        {
            new("x", ram.Camera is { } cam ? SdkPluginLinkedStorage.Scalar("i16", region: null, cam.XLow) : SdkPluginLinkedStorage.Constant("i16", 0)),
            new("y", ram.Camera is { } camY ? SdkPluginLinkedStorage.Scalar("i16", region: null, camY.YLow) : SdkPluginLinkedStorage.Constant("i16", 0)),
        };
        if (context.HasOriginOffset)
        {
            cameraFields.Add(new("originX", SdkPluginLinkedStorage.Scalar("u16", region: null, ram.WorldActivation.Required().OriginPixelXLow)));
        }

        published[ScreenPublication.CameraName] = SdkPluginLinkedStorage.Struct(ScreenPublication.CameraName, cameraFields);
        if (Background.TilemapSets.ShowsPageBand)
        {
            published[ScreenPublication.PageBandName] = RequirePage().PublishedBand();
        }

        return published;
    }

    public override void EmitFixedRoutinesAndData(GameBoyLoweringContext context)
    {
        if (Background.StaticSetup.ReadsSceneColors)
        {
            var image = context.Video.Image;
            Portable2DZ80FamilyLowering.EmitPalettes(context.Builder, [image.Bgp, image.Obp0, image.Obp1],
                context.Video.MultiMap?.Maps.Select(map => (int)map.RuntimeId) ?? []);
        }
        currentTileChanges?.AttachLoweringContext(context);
        if (context.Video.MultiMap is not null)
        {
            context.Hardware.MeasureFixedBankRoutines(
                "world activation helper",
                () => Portable2DGameBoyWorldActivationEmitter.EmitHelpers(
                    context,
                    ram,
                    RequireCamera(context),
                    RequirePicture(),
                    RequireSprites(),
                    RequireTileChanges(context),
                    Background.StaticSetup.ScreenEffects));
        }

        if (currentTileChanges is { ChangesTiles: true } tileChanges)
        {
            context.Hardware.MeasureFixedBankRoutines(
                "collectible and SetTile routines",
                tileChanges.EmitCollectibleRoutines);
        }

        if (currentCollision is not { } collision)
        {
            return;
        }

        if (collision.UsesCameraWordColumnRoutine)
        {
            context.Hardware.MeasureFixedBankRoutines(
                "camera word column routine",
                () => collision.EmitCameraWordColumnRoutine(context, RequireCamera(context)));
        }

        if (collision.WalksWorldBoxes)
        {
            context.Hardware.MeasureFixedBankRoutines(
                "world box query routine",
                () => collision.EmitWorldBoxRoutine(context));
        }

        if (collision.ReadsOneCellKinds || collision.ReadsKindRows)
        {
            context.Hardware.MeasureFixedBankRoutines(
                "tile touch routines",
                () => collision.EmitTileTouchRoutines(context));
        }
    }

    public override bool TryEmitDisplayHoldRelease(string shownLabel, string heldLabel, GameBoyLoweringContext context)
    {
        Portable2DGameBoyWorldActivationEmitter.EmitReleaseBootHold(context, ram, currentFrame.Boundary.PublishesCameraScroll, RequirePicture(), shownLabel, heldLabel);
        return true;
    }

    public override void ValidateNarrowing(ExpressionSyntax expression, string destinationType, GameBoyLoweringContext context) =>
        SdkPluginValueCalls.RequireByteHitTop(expression, context.Functions, context.Intrinsics, Background.Background.WorldMap?.Height, destinationType);

    public override bool TryEmitCall(FunctionCall call, GameBoyLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkAudioPlayer.TryEmit(function, call, context.Intrinsics, context.ResourceDeclarations, currentAudio))
        {
            return true;
        }

        if (SdkScenePageOperation.Is(descriptor))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            RequirePage().EmitSet(call, context, RequireTilemapWrites());
            return true;
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind) && effectKind == SdkSpriteEffectOperationKind.ShowLevel)
        {
            RequireSpriteEffects().EmitShowLevel(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
            return true;
        }

        if (SdkSpriteOperations.TryEmitCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, RequireSprites))
        {
            return true;
        }

        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (activationKind)
            {
                case SdkWorldActivationOperationKind.BeginActivate:
                    Portable2DGameBoyWorldActivationEmitter.EmitBegin(context, call, currentTilemapWrites);
                    return true;
                case SdkWorldActivationOperationKind.Show:
                    Portable2DGameBoyWorldActivationEmitter.EmitShow(context, ram, currentFrame.Boundary.PublishesCameraScroll, RequirePicture());
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    Portable2DGameBoyHeldPlaceEmitter.EmitPlaceHeldCamera(context, ram, RequireCamera(context));
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            var camera = RequireCamera(context);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.Init:
                    Portable2DGameBoyCameraEmitter.EmitCameraInit(context, ram, camera, RequirePicture(), Calls.Site(call));
                    return true;
                case SdkCameraOperationKind.SetPosition:
                    Portable2DGameBoyCameraEmitter.EmitSetCameraPosition(context, ram, camera, call, Calls.Site(call));
                    return true;
                case SdkCameraOperationKind.Apply:
                    camera.EmitApplyCamera();
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    // The audio calls, which the APU driver lowers.
    public override bool TryEmitValueCall(FunctionCall call, GameBoyLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (effectKind)
            {
                case SdkSpriteEffectOperationKind.Palette:
                    RequireSpriteEffects().EmitHasPalette();
                    return true;
                case SdkSpriteEffectOperationKind.Asked:
                    RequireSpriteEffects().EmitReadAsked();
                    return true;
                case SdkSpriteEffectOperationKind.Entry:
                    RequireSpriteEffects().EmitEntry();
                    return true;
                case SdkSpriteEffectOperationKind.BaseEntry:
                    RequireSpriteEffects().EmitBaseEntry();
                    return true;
                default:
                    return false;
            }
        }

        if (SdkSpriteOperations.TryEmitValueCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, RequireSprites))
        {
            return true;
        }

        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind))
        {
            switch (activationKind)
            {
                case SdkWorldActivationOperationKind.AdvanceActivation:
                    SdkCallReader.RequireArity(call, descriptor.Arity);
                    Portable2DGameBoyWorldActivationEmitter.EmitAdvance(context);
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    // The walk after the jump writes the picture with the LCD off before the follow shows it.
                    Portable2DGameBoyHeldPlaceEmitter.EmitPlaceHeldCamera(context, ram, RequireCamera(context));
                    context.Builder.LoadAImmediate(1);
                    return true;
                case SdkWorldActivationOperationKind.Hold:
                    SdkCallReader.RequireArity(call, descriptor.Arity);
                    Portable2DGameBoyWorldActivationEmitter.EmitHold(context, ram);
                    return true;
                case SdkWorldActivationOperationKind.DisplayFrames:
                    Portable2DGameBoyWorldActivationEmitter.EmitDisplayFrames(context);
                    return true;
                case SdkWorldActivationOperationKind.SceneColor:
                    context.Expressions.EmitByteExpressionToA(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
                    Portable2DZ80FamilyLowering.EmitColor(context.Builder,
                        context.Video.MultiMap is null ? null : ram.WorldActivation?.PendingWorld, ram.WorldActivation?.ActiveWorld);
                    return true;
                case SdkWorldActivationOperationKind.IsActivating:
                    Portable2DGameBoyWorldActivationEmitter.EmitIsActivating(context, ram, call.Span);
                    return true;
                case SdkWorldActivationOperationKind.IsActive:
                    SdkCallReader.RequireArity(call, descriptor.Arity);
                    Portable2DGameBoyWorldActivationEmitter.EmitIsActive(context, ram, call);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind)
            && cameraKind == SdkCameraOperationKind.VerticalScrollMax)
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            Portable2DGameBoyCameraEmitter.EmitVerticalScrollMax(context, ram, RequireCamera(context), call.Span);
            return true;
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
        {
            switch (collisionKind)
            {
                case SdkCollisionOperationKind.WorldRun:
                case SdkCollisionOperationKind.WorldAabbTiles:
                    RequireCollision().EmitWorldAabb((SdkWorldAabbCall)Calls.ReadCollision(call), context);
                    return true;
                case SdkCollisionOperationKind.CameraAabbTiles:
                    RequireCollision().EmitCameraAabb((SdkCameraAabbCall)Calls.ReadCollision(call), context, RequireCamera(context));
                    return true;
                case SdkCollisionOperationKind.WorldTileFlagsAt:
                    RequireCollision().EmitReadWorldTileFlags((SdkWorldTileFlagsCall)Calls.ReadCollision(call), context);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkTileChangeOperations.TryClassify(descriptor, out _))
        {
            var operation = Calls.ReadTileChange(call);
            var tileChanges = RequireTileChanges(context);
            return SdkTileChangeOperations.Emit(operation, tileChanges.EmitCollectWorldTiles, tileChanges.EmitSetWorldTile,
                tileChanges.EmitReadChangeList, tileChanges.EmitReadWorldTileChange);
        }

        return false;
    }

    public override bool TryEmitWordValueCall(FunctionCall call, GameBoyLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkSpriteOperations.TryEmitValueCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, RequireSprites))
        {
            return true;
        }

        if (SdkTileChangeOperations.TryClassify(descriptor, out var read) && read is SdkTileChangeOperationKind.ChangeCell)
            return TryEmitValueCall(call, context);

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.ReadX:
                    Portable2DGameBoyCameraEmitter.EmitCameraPositionToHl(context, ram, isX: true);
                    return true;
                case SdkCameraOperationKind.ReadY:
                    Portable2DGameBoyCameraEmitter.EmitCameraPositionToHl(context, ram, isX: false);
                    return true;
                case SdkCameraOperationKind.FollowVerticalLimit:
                    Portable2DGameBoyCameraEmitter.EmitFollowVerticalLimit(context, ram, RequireCamera(context), call.Span);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
        {
            switch (collisionKind)
            {
                case SdkCollisionOperationKind.WorldAabbHitTop:
                    RequireCollision().EmitWorldAabb((SdkWorldAabbCall)Calls.ReadCollision(call), context);
                    return true;
                case SdkCollisionOperationKind.CameraAabbHitTop:
                    RequireCollision().EmitCameraAabb((SdkCameraAabbCall)Calls.ReadCollision(call), context, RequireCamera(context));
                    return true;
                case SdkCollisionOperationKind.WorldTileKindScan:
                    RequireCollision().EmitScanWorldTileKinds((SdkWorldTileKindScanCall)Calls.ReadCollision(call), context);
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    private CapacityLimit TileChangesLimit()
    {
        var tc = ram.TileChanges.Required();
        var col = ram.Collectibles.Required();
        var edges = ram.CollectibleEdgeLists.Required();
        return WorldTileChanges.Limit(
            tc.Start,
            tc.Length,
            "with its scratch",
            $"beside the {col.Length} bytes of Scene.Collect's queue and scratch from ${col.Start:X4} and the {edges.Length} of its edge lists from ${edges.Start:X4}, which it shares");
    }

    private Portable2DGameBoyTilemapWrites RequireTilemapWrites() =>
        currentTilemapWrites
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked for its tilemap writes before PrepareCellWrites ran.");

    private Portable2DGameBoyScenePage RequirePage() =>
        currentPage
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower the covered page before PrepareCellWrites ran.");

    private Portable2DGameBoyPicture RequirePicture() =>
        currentPicture
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked for its picture before PrepareCellWrites ran.");

    private Portable2DGameBoySprites RequireSprites() =>
        currentSprites
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower a sprite before AttachLoweringContext ran.");

    private Portable2DGameBoySpriteEffects RequireSpriteEffects() =>
        currentSpriteEffects
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower a sprite effect before AttachLoweringContext ran.");

    private Portable2DGameBoyCollision RequireCollision() =>
        currentCollision
        ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower a collision call before AnalyzeFlagQueries ran.");

    private Portable2DGameBoyTileChanges RequireTileChanges(GameBoyLoweringContext context)
    {
        var tileChanges = currentTileChanges
            ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower a tile-change call before PrepareTileChanges ran.");
        tileChanges.AttachLoweringContext(context);
        return tileChanges;
    }

    private Portable2DGameBoyCamera RequireCamera(GameBoyLoweringContext context)
    {
        var camera = currentCamera
            ?? throw new InternalCompilerError("Portable2DGameBoyExtension was asked to lower a camera call before CreateCameraLowering ran.");
        camera.AttachLoweringContext(context);
        currentTileChanges?.AttachLoweringContext(context);
        return camera;
    }

    private static bool TryResolveExtern(
        FunctionCall call,
        GameBoyLoweringContext context,
        out FunctionSyntax function,
        out TargetIntrinsicDescriptor descriptor)
    {
        if (!context.Functions.TryGetValue(call.Name, out function!) || !function.IsExtern)
        {
            descriptor = null!;
            return false;
        }

        descriptor = TargetIntrinsicResolver.Resolve(function, context.Intrinsics);
        return true;
    }
}

/// <summary>Per-compilation registration entry point for Portable2D's Game Boy lowering assembly.</summary>
public static class Portable2DGameBoyLowering
{
    public static MachineExtensionSet<GameBoyMachineExtension> CreateExtensions() =>
        new([new Portable2DGameBoyExtension()]);

    /// <summary>The operations the library's extension among <paramref name="extensions"/> collected for its build.</summary>
    public static Sdk2DProgram OperationsOf(MachineExtensionSet<GameBoyMachineExtension> extensions) =>
        extensions.Extensions.OfType<Portable2DGameBoyExtension>().Single().Operations;

    public static MachineExtensionSet<GameBoyMachineExtension> ForPlugins(SdkPluginRegistry? plugins) =>
        Portable2DLibrary.IsActiveIn(plugins)
            ? CreateExtensions()
            : MachineExtensionSet<GameBoyMachineExtension>.Empty;
}
