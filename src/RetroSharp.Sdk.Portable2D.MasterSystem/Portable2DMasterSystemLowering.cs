namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>Portable2D's Master System / Game Gear machine-lowering extension wired beside <c>Portable2DPlugin</c>.</summary>
public sealed class Portable2DMasterSystemExtension : MasterSystemMachineExtension, IPortable2DPreparation
{
    /// <summary>The policy of the Master System's and the Game Gear's programs: what their background shows of a map's layers.</summary>
    public static Portable2DFrontend Frontend { get; } = new(new MasterSystemLayers());

    private Portable2DPlans plans = null!;

    void IPortable2DPreparation.Prepare(Portable2DPlans value) => plans = value;

    private static readonly IReadOnlyDictionary<string, int> InlineBytes =
        SdkCameraOperations.InlineBytes(setPositionBytes: 40);

    private Portable2DMasterSystemRam ram = new();
    private MasterSystemVideoSetup video = null!;
    private SdkFrameBoundaryPlan frame = null!;
    private bool drawsSprites;

    // The program's operations, which the extension collects when the attempt's object patterns run (#5021), and the
    // reader of the pass the run-time compiler emits, which the core's loops and expanded calls feed.
    private Sdk2DProgram? currentOperations;
    private Sdk2DCallReader? currentCalls;
    private Portable2DMasterSystemCamera? currentCamera;
    private Portable2DMasterSystemScenePage? currentPage;
    private Portable2DMasterSystemTileChanges? currentTileChanges;
    private Portable2DMasterSystemCollision? currentCollision;
    private Portable2DMasterSystemTilemapWrites? currentTilemapWrites;
    private Portable2DMasterSystemHudSprites? currentHudSprites;
    private Portable2DMasterSystemSprites? currentSprites;
    private Portable2DMasterSystemSpriteEffects? currentSpriteEffects;
    private Portable2DMasterSystemBackgroundSetup? currentBackground;
    private Portable2DMasterSystemAudio? currentAudio;

    public override string Id => Portable2DZ80FamilyLowering.ExtensionId;

    public override IReadOnlyDictionary<string, int> InlineIntrinsicBytes => InlineBytes;

    public override IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits => currentTileChanges?.CapacityLimits ?? [];

    public override IReadOnlyList<string> CapacityNotes =>
        [.. currentTileChanges?.CapacityNotes ?? [], .. currentCamera?.CapacityNotes ?? []];

    public override byte[]? FillImportedRomTable(ImportedRomTable table) => Background.TileUploads(table);

    public override ushort? TransferHoldAddress => ram.WorldActivation?.PendingWorld;

    public override bool UsesSpriteTable => drawsSprites;

    public override bool UsesScrollShadow => Camera.IsUsed;

    public override int ScrollSplits => Camera.ScrollSplits;

    public override bool SharesTileUploadBudget => Camera.IsUsed;

    public override bool BlanksLeftColumn => Camera.BlanksLeftColumn;

    /// <summary>
    /// The program's operations, which the extension collected once for the build's attempt: every later hook of the
    /// build reads them here.
    /// </summary>
    public Sdk2DProgram Operations =>
        currentOperations
        ?? throw new InternalCompilerError("Portable2D's operations were asked for before the Master System's object patterns ran, which collect them.");

    private Sdk2DCallReader Calls =>
        currentCalls
        ?? throw new InternalCompilerError("Portable2D's Master System lowering was asked to read a call before a lowering context was attached.");

    public override void AllocateRam(IZ80FamilyRamAllocator ramAllocator)
    {
        ram = new Portable2DMasterSystemRam();
        currentCamera = null;
        currentPage = null;
        currentTileChanges = null;
        currentCollision = null;
        currentTilemapWrites = null;
        currentHudSprites = null;
        currentSprites = null;
        currentSpriteEffects = null;
        currentAudio = null;
    }

    public override IMasterSystemObjectPatterns? CreateObjectPatterns(MasterSystemObjectPatternSetup setup)
    {
        // Once for each attempt of the build, whose shared bodies the walk follows.
        currentOperations = Portable2DAnalysis.CollectProgram(
            setup.MainBlock,
            setup.Functions,
            setup.Profile.Capabilities,
            setup.SharedBodies,
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            plans.Program.FrameRegions,
            plans.Setup);
        return new Portable2DMasterSystemSpritePatterns(setup, currentOperations, plans);
    }

    public override MasterSystemBackgroundImage? CreateBackgroundImage(MasterSystemBackgroundSetup setup)
    {
        currentBackground = Portable2DMasterSystemBackgroundSetup.Run(setup);
        return currentBackground.Image;
    }

    /// <summary>The static setup the library ran for the build's background, with what only the library reads of its maps.</summary>
    private Portable2DMasterSystemBackgroundSetup Background =>
        currentBackground
        ?? throw new InternalCompilerError("Portable2D's Master System lowering was asked for before its static setup ran: the run-time compiler takes the extensions of the program it compiles.");

    public override void PrepareVideo(MasterSystemVideoSetup setup)
    {
        video = setup;

        // Reserve the aligned sprite pass table first. The overlay alone also publishes the table every frame.
        var patterns = Background.Video.ObjectPatterns;
        drawsSprites = Background.Image.ReservedSpriteCount != 0 || SdkFrameBoundaryProgram.DrawsSpritesIn(Operations.EachOnce());
        ram.ReserveSprites(
            setup.Ram,
            drawsSprites,
            patterns.PagedAssets.Sum(asset => asset.Plan.InstanceCount),
            Portable2DMasterSystemSpriteEffects.ShowsIn(patterns.EffectPalette, patterns.Effects.Entries));

        currentPage = new Portable2DMasterSystemScenePage(setup, ram, Background);
        currentCamera = new Portable2DMasterSystemCamera(setup, Operations, Background, ram, currentPage);
        currentPage.ReserveRam(setup.Ram);
        currentCamera.ActivationEmitter.Reserve();

        // Query scratch comes before the aligned changes and staged column.
        currentCollision = new Portable2DMasterSystemCollision(setup.Ram, Operations.CollisionProgram, Background, currentCamera, ram);
        currentTileChanges = new Portable2DMasterSystemTileChanges(setup.Ram, Operations.TileChangeProgram, Background, currentCamera, currentCollision, ram);
        currentCollision.AttachTileChanges(currentTileChanges);
        currentCamera.AttachTileChanges(currentTileChanges);
        currentHudSprites = new Portable2DMasterSystemHudSprites(Background, ram, setup.Ram, currentPage);
    }

    public override void CollectRomData(MasterSystemRomDataContext context)
    {
        Portable2DMasterSystemPagedSprites.CollectRomData(context, Background.Video.ObjectPatterns);
        Portable2DMasterSystemCamera.CollectRomData(context, Background);
        Portable2DMasterSystemWorldActivationEmitter.CollectRomData(context, Background.Video);
        Portable2DMasterSystemCollision.CollectRomData(context, Operations.CollisionProgram, Background);
        if (Background.PlaysAudio)
        {
            foreach (var blob in Portable2DMasterSystemAudio.Blobs(Background.Audio, context.BankSize))
            {
                context.RomData.Add(blob);
            }
        }
    }

    public override void RequireSpritesFit(IMasterSystemObjectPatterns objectPatterns) =>
        Portable2DMasterSystemSpritePatterns.Of(objectPatterns).RequireFrameBudgets();

    public override IEnumerable<BuildReportSection> ReportSections(IMasterSystemObjectPatterns objectPatterns) =>
    [
        .. BuildReportSections.Of(Portable2DMasterSystemHudSprites.Report(Background), Portable2DMasterSystemSpritePatterns.Of(objectPatterns).Report()),
        .. Portable2DMasterSystemSpritePatterns.Of(objectPatterns).CharacterReport(),
        .. MasterSystemSpritePaletteScene.Section(Background.Video.SpritePaletteScenes) is { } section ? [section] : Array.Empty<BuildReportSection>(),
        .. Portable2DMasterSystemSpritePatterns.Of(objectPatterns).StaticSetup.LayerSections,
    ];

    public override void EmitVideoRoutines(MasterSystemLoweringContext context)
    {
        currentHudSprites?.EmitRoutine(context);
        if (Camera.IsUsed)
        {
            Camera.EmitRoutinesAndData(context);
        }
        else
        {
            Camera.EmitStartAndSceneRowRoutines(context);
        }
    }

    public override void PrepareCellWrites(MasterSystemCellWriteSetup setup)
    {
        currentTilemapWrites = new Portable2DMasterSystemTilemapWrites(setup, Background, ram, RequirePage(), Camera.HasBands ? Camera.EmitJumpIfRowStays : null);
        Camera.AttachTilemapWrites(currentTilemapWrites);
        TileChanges.AttachTilemapWrites(currentTilemapWrites);
        if (Background.PlaysAudio)
        {
            ram.ReserveAudio(setup.Ram);
        }

        // All the queues, overlays and transfers of this attempt are known.
        frame = SdkFrameBoundaryPlan.Create(
            new SdkFrameBoundaryProgram
            {
                WaitsForFrames = video.WaitsForFrames,
                DrawsSprites = drawsSprites,
                SetsVBlankScroll = video.SetsScroll,
                UsesCamera = Camera.IsUsed,
                WritesTilemapAtRunTime = setup.IsUsed,
                DrainsTileChanges = TileChanges.UsesQueue,
                AnimatesTiles = video.UploadsTiles,
                WritesSpriteEntries = video.WritesSpriteEntries,
                WritesPalette = video.UsesPalette,
            },
            new SdkFrameBoundaryTarget { UsesPackedCameraRuntime = false });
    }

    public override void AttachLoweringContext(MasterSystemLoweringContext context)
    {
        TileChanges.AttachLoweringContext(context);
        currentTilemapWrites?.AttachLoweringContext(context, frame);
        currentCalls = new Sdk2DCallReader(
            context.Functions,
            Background.Video.ObjectPatterns.FrameRegions,
            new Sdk2DCollectionOptions(context.Intrinsics, context.ResourceDeclarations));
        currentSpriteEffects = new Portable2DMasterSystemSpriteEffects(context, ram, Background.Video.ObjectPatterns);
        currentSprites = new Portable2DMasterSystemSprites(context, ram, currentSpriteEffects, currentCalls, frame, Camera, Background.Video);
        currentAudio = Background.PlaysAudio ? new Portable2DMasterSystemAudio(context, Background.Audio, ram.Audio.Required()) : null;
    }

    public override bool TryEmitResourceDeclarationCall(FunctionCall call, MasterSystemLoweringContext context)
    {
        if (currentTilemapWrites is not { } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitResourceDeclarationCall(call, Calls.Site(call), context);
        return true;
    }

    public override void EnterForBody(ForSyntax loop) => Calls.EnterLoop(loop);

    public override void LeaveForBody() => Calls.LeaveLoop();

    public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function) => Calls.EnterExpandedCall(call, function);

    public override void LeaveExpandedCall() => Calls.LeaveExpandedCall();

    public override bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit, MasterSystemLoweringContext context)
    {
        if (currentTilemapWrites is not { } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitTextSinkCall(call, emit);
        return true;
    }

    public override void EmitBootCellInitialization(MasterSystemLoweringContext context)
    {
        currentTilemapWrites?.EmitBootCellInitialization();
        Portable2DMasterSystemSprites.EmitPeriodEnd(context, frame); // the sprites' first period starts, with its mark
    }

    public override void EmitLeadingFixedRoutines(MasterSystemLoweringContext context)
    {
        var sprites = RequireSprites();
        if (sprites.DrawsSprites)
        {
            sprites.EmitRoutines();
        }
    }

    public override void EmitFrameWaitPreparation(MasterSystemLoweringContext context)
    {
        // The feed and sprites are for the page left showing. Stage the rows before waiting for a fresh blank.
        RequirePage().EmitPublishCall();
        currentTilemapWrites?.EmitFrameCellFeed();
        currentHudSprites?.EmitDrawCall(context.Builder);
        if (frame.Does(SdkFrameBoundaryJob.CameraEdges) || Camera.WritesSceneRows)
        {
            Camera.EmitStage();
        }
    }

    public override void EmitBeforeCellFlush(MasterSystemLoweringContext context) => TileChanges.EmitDrainWhole();

    public override void EmitBeforeSpriteUpload(MasterSystemLoweringContext context)
    {
        if (frame.Does(SdkFrameBoundaryJob.TileChangeDrain))
        {
            TileChanges.EmitFrameWork();
        }
    }

    public override void EmitBeforeTileUploads(MasterSystemLoweringContext context)
    {
        if (frame.Does(SdkFrameBoundaryJob.CameraEdges))
        {
            EmitCameraCommit(context);
        }
    }

    public override void EmitVBlankWork(MasterSystemLoweringContext context)
    {
        // A band without a camera publishes its row after the pattern transfer.
        if (!Camera.IsUsed && Camera.WritesSceneRows)
        {
            context.Hardware.EmitProtectedTransfer(Camera.EmitCommit);
        }
    }

    private void EmitCameraApply(MasterSystemLoweringContext context)
    {
        Camera.EmitApply();
        if (!frame.WaitsForFrames)
        {
            // With no explicit waits the application itself publishes the step (#1807).
            Camera.EmitStage();
            context.Video.EmitScrollWait();
            EmitCameraCommit(context);
            context.Video.EmitTileUploads();
        }
    }

    private void EmitCameraCommit(MasterSystemLoweringContext context)
    {
        context.Hardware.EmitProtectedTransfer(() =>
        {
            if (frame.Has(SdkFrameBoundaryJob.TileChangeDrain) || frame.Has(SdkFrameBoundaryJob.TileAnimation))
            {
                // Charge the paged upload and each mandatory edge before redraws and the FIFO (#1514).
                var sprites = RequireSprites();
                IReadOnlyList<ushort> uploaded = sprites.DrawsSprites && sprites.Paged.HasAssets
                    ? [ram.PagedSprites.Required().Uploaded]
                    : [];
                context.Hardware.EmitOpenVBlankBudget([.. uploaded, .. Camera.PendingNameTableEdges, .. Camera.PendingSecondColumn]);
            }

            Camera.EmitCommit();
        });
        TileChanges.EmitDrainAfterCamera();
    }

    public override void EmitBeforeCellQueueWrite(MasterSystemLoweringContext context) =>
        currentTilemapWrites?.EmitBeforeCellQueueWrite();

    public override bool TryEmitCellWriteRoutines(MasterSystemLoweringContext context)
    {
        if (currentTilemapWrites is not { IsUsed: true } tilemapWrites)
        {
            return false;
        }

        tilemapWrites.EmitRoutines(Camera.WritesEdges);
        return true;
    }

    public override void EmitFrameScrollOverride(MasterSystemLoweringContext context, string written) =>
        currentPage?.EmitPageScroll(written, Camera.ScrollSplits == 0 ? null : context.Video.EmitShowUnsplitScroll);

    public override void EmitBootStateInitialization(MasterSystemLoweringContext context)
    {
        Camera.ActivationEmitter.EmitBootStateInitialization(context);
        if (Camera.Resets)
        {
            context.Builder.Call(Portable2DMasterSystemCamera.ResetLabel);
        }
    }

    public override IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(Z80FamilyStoragePublicationContext context)
    {
        var published = new Dictionary<string, SdkPluginLinkedStorage>(
            WorldStatePublication.Published(
                context.Region,
                ram.WorldActivation?.ActiveWorld,
                [.. Background.Maps.Select(map => (map.Id, map.Name, map.Items))],
                ram.TileChanges?.Count,
                Background.SetTileNames,
                ram.Collectibles?.Bits),
            StringComparer.Ordinal);

        // The scene's pixel the screen's top-left pixel shows: the camera's words, or zero in a program whose camera never
        // leaves the scene's origin; and, where the screen's left column is blanked, the pixels the hardware hides there,
        // which an emulator may leave out of the frame it gives.
        SdkPluginLinkedStorage Word(ushort? address) =>
            address is { } at ? SdkPluginLinkedStorage.Scalar("i16", context.Region, at) : SdkPluginLinkedStorage.Constant("i16", 0);
        var place = new List<SdkPluginLinkedField>
        {
            new("x", Word(ram.Camera?.XLow)),
            new("y", Word(ram.Camera?.YLow)),
        };
        if (currentCamera is { BlankedLeftPixels: > 0 and var hidden })
        {
            place.Add(new("hiddenLeft", SdkPluginLinkedStorage.Constant("u8", hidden)));
        }

        published[ScreenPublication.CameraName] = SdkPluginLinkedStorage.Struct(ScreenPublication.CameraName, place);
        if (currentPage is { IsUsed: true } page)
        {
            published[ScreenPublication.PageBandName] = page.Published(context.Region);
        }

        return published;
    }

    // Boot starts the player once the display is set up: no music, no effect, a silent PSG.
    public override void EmitBootEnd(MasterSystemLoweringContext context) =>
        currentAudio?.EmitInit();

    public override bool TryEmitStartupActivation(MasterSystemLoweringContext context) =>
        Camera.ActivationEmitter.TryEmitStartupActivation(context);

    public override MasterSystemBootDisplayHold TryEmitBootDisplayHold(MasterSystemLoweringContext context) =>
        Camera.ActivationEmitter.TryEmitBootDisplayHold(context);

    public override void EmitDisplayHoldRelease(MasterSystemLoweringContext context)
    {
        Camera.ActivationEmitter.EmitDisplayHoldRelease(context);
        currentPage?.EmitShowHeld();
    }

    public override bool HasFixedRoutines(MasterSystemLoweringContext context) =>
        Background.Video.StaticSetupPlan.ReadsSceneColors
        || Camera.ActivationEmitter.IsUsed
        || (currentPage is { IsUsed: true })
        || (currentTileChanges is { UsesQueue: true })
        || (currentCollision is { IsUsed: true } or { WalksCells: true } or { ReadsCells: true })
        || currentAudio is not null;

    public override void EmitFixedRoutinesAndData(MasterSystemLoweringContext context)
    {
        if (Background.Video.StaticSetupPlan.ReadsSceneColors)
        {
            var video = Background.Video;
            var boot = video.CramBytes;
            Portable2DZ80FamilyLowering.EmitPalettes(context.Builder, boot, video.ActivatedWorlds.Select(scene => (int)scene.Id));
            foreach (var scene in video.ActivatedWorlds)
            {
                context.Builder.Label(Portable2DZ80FamilyLowering.PaletteLabel(scene.Id));
                context.Builder.Emit(scene.Colors);
                // A short transfer leaves the shared sprite entries in the tail.
                context.Builder.Emit(boot[scene.Colors.Length..]);
            }
        }
        currentPage?.EmitRoutine(Camera, currentTileChanges);
        if (Camera.ActivationEmitter.IsUsed)
        {
            Camera.ActivationEmitter.EmitRoutinesAndData(context, frame, currentTileChanges, RequirePage());
        }

        if (currentTileChanges is { UsesQueue: true } tileChanges)
        {
            tileChanges.EmitRoutines();
        }

        if (currentCollision is { } collision)
        {
            collision.EmitRoutinesAndData(context, Camera);
        }

        currentAudio?.EmitRoutinesAndData();
    }

    public override void ValidateNarrowing(ExpressionSyntax expression, string destinationType, MasterSystemLoweringContext context) =>
        SdkPluginValueCalls.RequireByteHitTop(expression, context.Functions, context.Intrinsics, Background.PlannedWorld?.Height, destinationType);

    public override bool TryEmitCall(FunctionCall call, MasterSystemLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind) && effectKind == SdkSpriteEffectOperationKind.ShowLevel)
        {
            RequireSpriteEffects().EmitShowLevel(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
            return true;
        }

        if (SdkScenePageOperation.Is(descriptor))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            RequirePage().EmitSet(call, context.Expressions, currentTilemapWrites);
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
                    Camera.ActivationEmitter.EmitBegin(context, call, currentTilemapWrites);
                    return true;
                case SdkWorldActivationOperationKind.AdvanceActivation:
                    Portable2DMasterSystemWorldActivationEmitter.EmitAdvance(context);
                    return true;
                case SdkWorldActivationOperationKind.Show:
                    Camera.ActivationEmitter.EmitShow(context);
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    Portable2DMasterSystemHeldPlaceEmitter.EmitPlaceCall(context, Camera);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkAudioPlayer.TryEmit(function, call, context.Intrinsics, context.ResourceDeclarations, currentAudio))
        {
            return true;
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.Init:
                    Portable2DMasterSystemCameraEmitter.EmitCameraInit(context, Camera, function, call, Calls.Site(call));
                    return true;
                case SdkCameraOperationKind.SetPosition:
                    Portable2DMasterSystemCameraEmitter.EmitSetCameraPosition(context, Camera, call, Calls.Site(call));
                    return true;
                case SdkCameraOperationKind.Apply:
                    EmitCameraApply(context);
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    public override bool TryEmitValueCall(FunctionCall call, MasterSystemLoweringContext context)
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
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (activationKind)
            {
                case SdkWorldActivationOperationKind.AdvanceActivation:
                    Portable2DMasterSystemWorldActivationEmitter.EmitAdvance(context);
                    return true;
                case SdkWorldActivationOperationKind.SceneColor:
                    context.Expressions.EmitByteExpressionToA(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
                    Portable2DZ80FamilyLowering.EmitColor(context.Builder, ram.WorldActivation?.PendingWorld, ram.WorldActivation?.ActiveWorld);
                    return true;
                case SdkWorldActivationOperationKind.IsActivating:
                    Camera.ActivationEmitter.EmitIsActivating(context, call);
                    return true;
                case SdkWorldActivationOperationKind.Hold:
                    Camera.ActivationEmitter.EmitHold(context);
                    return true;
                case SdkWorldActivationOperationKind.DisplayFrames:
                    Portable2DMasterSystemWorldActivationEmitter.EmitDisplayFrames(context);
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    Portable2DMasterSystemHeldPlaceEmitter.EmitPlaceCall(context, Camera);
                    context.Builder.LoadAImmediate(1); // the place writes the name table the camera holds there
                    return true;
                case SdkWorldActivationOperationKind.IsActive:
                    Camera.ActivationEmitter.EmitIsActive(context, call);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind)
            && cameraKind == SdkCameraOperationKind.VerticalScrollMax)
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            Portable2DMasterSystemCameraEmitter.EmitVerticalScrollMax(context, Camera, call.Span);
            return true;
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind)
            && collisionKind is SdkCollisionOperationKind.WorldRun or SdkCollisionOperationKind.WorldAabbTiles or SdkCollisionOperationKind.CameraAabbTiles)
        {
            var operation = Calls.ReadCollision(call);
            RequireCollision().EmitQuery(operation, context);
            return true;
        }

        if (SdkTileChangeOperations.TryClassify(descriptor, out _))
        {
            var operation = Calls.ReadTileChange(call);
            var tileChanges = TileChanges;
            return SdkTileChangeOperations.Emit(operation, tileChanges.EmitCollect, tileChanges.EmitSetTile,
                tileChanges.EmitReadChangeList, tileChanges.EmitReadTileChange);
        }

        return false;
    }

    public override bool TryEmitWordValueCall(FunctionCall call, MasterSystemLoweringContext context)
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
                    Camera.EmitPositionToHl(isX: true);
                    return true;
                case SdkCameraOperationKind.ReadY:
                    Camera.EmitPositionToHl(isX: false);
                    return true;
                case SdkCameraOperationKind.FollowVerticalLimit:
                    Portable2DMasterSystemCameraEmitter.EmitFollowVerticalLimit(context, Camera, call.Span);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind) && effectKind == SdkSpriteEffectOperationKind.Entries)
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            RequireSpriteEffects().EmitEntries();
            return true;
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
        {
            switch (collisionKind)
            {
                case SdkCollisionOperationKind.WorldAabbHitTop:
                case SdkCollisionOperationKind.CameraAabbHitTop:
                    RequireCollision().EmitQuery(Calls.ReadCollision(call), context);
                    return true;
                case SdkCollisionOperationKind.WorldTileKindScan:
                    RequireCollision().EmitKindScan((SdkWorldTileKindScanCall)Calls.ReadCollision(call), context);
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    private Portable2DMasterSystemSprites RequireSprites() =>
        currentSprites
        ?? throw new InternalCompilerError("Portable2DMasterSystemExtension was asked to lower a sprite before AttachLoweringContext ran.");

    private Portable2DMasterSystemSpriteEffects RequireSpriteEffects() =>
        currentSpriteEffects
        ?? throw new InternalCompilerError("Portable2DMasterSystemExtension was asked to lower a sprite effect before AttachLoweringContext ran.");

    private Portable2DMasterSystemScenePage RequirePage() =>
        currentPage
        ?? throw new InternalCompilerError("Portable2DMasterSystemExtension was asked for the page that covers the scene before video preparation.");

    private Portable2DMasterSystemCollision RequireCollision() =>
        currentCollision
        ?? throw new InternalCompilerError("Portable2DMasterSystemExtension was asked to lower a collision call before video preparation.");

    private Portable2DMasterSystemTileChanges TileChanges =>
        currentTileChanges ?? throw new InternalCompilerError("Master System tile changes used before video preparation.");

    private Portable2DMasterSystemCamera Camera =>
        currentCamera ?? throw new InternalCompilerError("Master System camera used before video preparation.");

    private static bool TryResolveExtern(
        FunctionCall call,
        MasterSystemLoweringContext context,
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

/// <summary>Per-compilation registration entry point for Portable2D's Master System / Game Gear lowering assembly.</summary>
public static class Portable2DMasterSystemLowering
{
    public static MachineExtensionSet<MasterSystemMachineExtension> CreateExtensions() =>
        new([new Portable2DMasterSystemExtension()]);

    public static MachineExtensionSet<MasterSystemMachineExtension> ForPlugins(SdkPluginRegistry? plugins) =>
        Portable2DLibrary.IsActiveIn(plugins)
            ? CreateExtensions()
            : MachineExtensionSet<MasterSystemMachineExtension>.Empty;
}
