using System.Globalization;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler : IStatementPort<NesRuntimeCompiler.WordComparand, int>, ICallExpansion
{
    private readonly PrgBuilder builder;
    private readonly NesVideoProgram program;
    private readonly Dictionary<string, int> variables = [];
    private readonly Dictionary<string, string> variableTypes = [];
    private readonly Dictionary<string, StorageOrigin> variableOrigins = [];
    private readonly LocalScopes scopes;
    private readonly LocalDeclarations declarations;
    // The language's constants and operand types over this target's storage and casts.
    private readonly OperandTypes operands;
    private readonly LocalStorageAccess storageAccess;
    private readonly ConditionJumps<WordComparand> conditionJumps;
    private readonly Expressions<WordComparand> expressions;
    private readonly Statements<WordComparand, int> statementEmitter;
    private readonly List<NesExpandedCall> activePlacementUnitCalls = [];
    private readonly UserFunctionCallStack userFunctionCallStack;
    private readonly RuntimeArithmeticRecorder arithmeticRecorder;
    private readonly CompilerStorageRecorder storageRecorder;
    private readonly TransientCaptures transientCaptures;
    private readonly bool usePackedColumns;
    private readonly NesSdkOperationLowerer sdkOperationLowerer;
    private readonly PluginCallLowering pluginCalls;
    private readonly NesUserFunctionCallRecorder callRecorder;
    private readonly NesPhysicalFrameScheduler frameScheduler;
    private readonly NesMachineExtension[] nmiExtensions;
    internal bool HasExtensionVBlank => nmiExtensions.Length != 0;
    private readonly ScopedLocalStorage localStorage;
    private readonly bool usesVolatilePrgRam;
    private readonly bool canPromoteUserStorageToPrgRam;
    private readonly MachineExtensionSet<NesMachineExtension> machineExtensions;
    private readonly NesRomDataAllocator? romDataAllocator;
    private readonly IReadOnlyDictionary<string, NesR6PagedPlacement>? multiBankReadPlacements;
    private readonly bool isMmc3;
    private readonly INesScrollEmitter scrollEmitter;
    private readonly NesLoweringContext? extensionContext;
    private readonly NesCodeBuilderAdapter codeBuilder;
    private readonly NesExpressionEmitterAdapter expressionEmitter;
    private int transientStackByteBias;

    public NesRuntimeCompiler(
        PrgBuilder builder,
        NesVideoProgram program,
        bool useFourScreenNametables = false,
        bool usePackedColumns = false,
        bool useSequentialOamPublication = false,
        bool shareRepeatedSdkOperations = true)
        : this(
            builder,
            program,
            NesPhysicalFrameScheduler.Create(
                builder,
                program,
                useFourScreenNametables,
                usePackedColumns,
                useSequentialOamPublication),
            shareRepeatedSdkOperations)
    {
    }

    internal NesRuntimeCompiler(
        PrgBuilder builder,
        NesVideoProgram program,
        NesPhysicalFrameScheduler frameScheduler,
        bool shareRepeatedSdkOperations = true,
        RuntimeRamRange? userLocalsOverride = null,
        RuntimeRamRange? userStorageOverride = null,
        bool usesVolatilePrgRam = false,
        bool canPromoteUserStorageToPrgRam = false,
        bool usesSeparateTables = false,
        bool hasStraddlingVisualPlanes = false,
        bool emitsColumnAnimationTables = false,
        IReadOnlyList<IReadOnlyList<int>>? payloadSegmentBanks = null,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null,
        NesRomDataAllocator? romDataAllocator = null,
        bool isMmc3 = false,
        IReadOnlyDictionary<string, NesR6PagedPlacement>? multiBankReadPlacements = null,
        ushort? paletteWriteState = null,
        INesPackedRuntimePlan? packedPlan = null,
        bool packedPlaced = false)
    {
        ArgumentNullException.ThrowIfNull(frameScheduler);
        this.builder = builder;
        this.program = program;
        this.frameScheduler = frameScheduler;
        this.usesVolatilePrgRam = usesVolatilePrgRam;
        this.canPromoteUserStorageToPrgRam = canPromoteUserStorageToPrgRam;
        this.machineExtensions = machineExtensions ?? MachineExtensionSet<NesMachineExtension>.Empty;
        this.romDataAllocator = romDataAllocator;
        this.multiBankReadPlacements = multiBankReadPlacements;
        this.isMmc3 = isMmc3;
        UserLocalsRange = userLocalsOverride ?? NesRuntimeMemoryLayout.UserLocals;
        UserStorageRange = userStorageOverride ?? NesRuntimeMemoryLayout.UserStorage;
        localStorage = new ScopedLocalStorage(UserLocalsRange, UserStorageRange);
        scopes = new LocalScopes(localStorage, variableTypes, program.Declarations, program.StorageGroupTypes);
        declarations = new LocalDeclarations(this, scopes);
        operands = new OperandTypes(OperandLeafType, declarations.RequireByteBackedCast, program.Enums.Values);
        storageAccess = new LocalStorageAccess(this, scopes, declarations, operands);
        transientCaptures = new TransientCaptures(this);
        conditionJumps = new ConditionJumps<WordComparand>(this, storageAccess);
        expressions = new Expressions<WordComparand>(this, storageAccess, declarations, transientCaptures, conditionJumps);
        statementEmitter = new Statements<WordComparand, int>(this, scopes, declarations, transientCaptures, conditionJumps);
        var spell = LanguageFrontend.FunctionSpelling(program.Functions.Values, program.Structs.Values, program.Declarations);
        userFunctionCallStack = new UserFunctionCallStack(builder, spell);
        arithmeticRecorder = new RuntimeArithmeticRecorder(userFunctionCallStack, IsAuthored, spell);
        storageRecorder = new CompilerStorageRecorder(userFunctionCallStack, IsAuthored, spell);
        usePackedColumns = frameScheduler.UsesPackedColumns;
        callRecorder = new NesUserFunctionCallRecorder(builder);
        nmiExtensions = this.machineExtensions.Extensions.Where(extension => extension.HasNmiVBlankWork).ToArray();
        var firstNameTableShown = this.machineExtensions.SelectSingleOrDefault(extension => extension.FirstNameTableShownFlag, "NES first name table's shown flag");
        ScrollSplit = program.ScrollSplit is { } split
            ? split with
            {
                CoveredRowsFlag = this.machineExtensions.SelectSingleOrDefault(extension => extension.SplitRowsCoveredFlag, "NES split rows' covered flag"),
                FirstNameTableShownFlag = firstNameTableShown,
            }
            : null;
        sdkOperationLowerer = new NesSdkOperationLowerer(
            builder,
            program,
            new NesSdkLoweringContext(
                EmitExpressionToA,
                operands.TryConstant,
                VariableStorageType,
                VariableAddress,
                EmitRuntimeMemberIndexToX),
            frameScheduler,
            ScrollSplit,
            hasExtensionVBlank: HasExtensionVBlank,
            extensionHooks: new NesSdkLowererExtensionHooks(
                EmitExtensionResidentRoutines,
                EmitExtensionFlagQueryRoutines,
                EmitExtensionCellFlush,
                () => ForEachExtension((extension, context) => extension.EmitFrameWaitPreparation(context)),
                EmitExtensionBeforeCellQueueWrite,
                TryEmitExtensionCellWriteRoutines,
                () => ForEachExtension((extension, context) => extension.EmitVBlankWork(context)),
                () => ForEachExtension((extension, context) => extension.EmitAfterVBlank(context)),
                () => ForEachExtension((extension, context) => extension.EmitPaletteRoutines(context))),
            firstNameTableShownFlag: firstNameTableShown,
            playsDpcmSamples: romDataAllocator?.Blobs.Any(blob => blob.Placement is NesRomDataPlacementKind.DpcmSample) ?? false);
        var setup = new NesVideoSetup(program.ObjectPatterns,
            frameScheduler.UseFourScreenNametables, usePackedColumns, usesSeparateTables,
            hasStraddlingVisualPlanes, emitsColumnAnimationTables, packedPlaced,
            sdkOperationLowerer.PpuControlBase,
            message => NesLinkConstraints.Failure(NesLinkConstraint.Mapper0R6Banking, message),
            shareRepeatedSdkOperations, packedPlan);
        scrollEmitter = this.machineExtensions.SelectSingleOrDefault(
                extension => extension.CreateScrollEmitter(setup), "NES scroll emitter")
            ?? NoScrollEmitter.Instance;
        sdkOperationLowerer.SetScrollEmitter(scrollEmitter);
        sdkOperationLowerer.PaletteWriteState = paletteWriteState;
        frameScheduler.EmitBootHoldRelease = EmitExtensionBootHoldRelease;
        var resultPort = new SdkPluginIntegerResultTargetPort(
            value => builder.LoadAImmediate(value),
            value =>
            {
                builder.LoadAImmediate(value & 0xff);
                builder.LoadXImmediate(value >> 8);
            });
        pluginCalls = new PluginCallLowering(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations,
            resultPort, new SdkPluginTargetEmitter(bytes => builder.Emit(bytes.ToArray())));
        DeclareSharedBodyParameterSlots();
        frameScheduler.OamHold = this.machineExtensions.SelectSingleOrDefault(extension => extension.OamHold, "NES OAM hold");

        var cellWriteSetup = CreateCellWriteSetup();
        foreach (var extension in this.machineExtensions.Extensions)
        {
            extension.PrepareCellWrites(cellWriteSetup);
        }

        foreach (var extension in this.machineExtensions.Extensions)
        {
            extension.PrepareLookups(setup);
        }
        codeBuilder = new NesCodeBuilderAdapter(builder);
        expressionEmitter = new NesExpressionEmitterAdapter(
            EmitExpressionToA,
            operands.TryConstant,
            VariableStorageType,
            VariableAddress,
            EmitRuntimeMemberIndexToX,
            sdkOperationLowerer.HoldIndexInX,
            sdkOperationLowerer.ReleaseIndexInX,
            sdkOperationLowerer.EmitSdkByteExpressionToA,
            sdkOperationLowerer.EmitSdkWordExpressionToA,
            sdkOperationLowerer.IsWordStorage,
            PushTemporaryA,
            PopTemporaryA,
            (expression, low) => EmitWordExpressionToStorage(expression, low, operands.WordTypeOf(expression)),
            () => statementEmitter.IsSetupPosition,
            storageRecorder);
        if (!this.machineExtensions.IsEmpty)
        {
            extensionContext = new NesLoweringContext(
                codeBuilder,
                expressionEmitter,
                romDataAllocator ?? new NesRomDataAllocator(),
                new NesHardwarePrimitives(builder, isMmc3, ScrollSplit, frameScheduler, sdkOperationLowerer.PpuControlBase),
                program.Functions,
                program.TargetIntrinsics,
                program.ResourceDeclarations,
                program.Declarations,
                CreateVideoServices(
                    usesSeparateTables,
                    hasStraddlingVisualPlanes,
                    emitsColumnAnimationTables,
                    payloadSegmentBanks ?? [],
                    shareRepeatedSdkOperations));
            scrollEmitter.AttachLoweringContext(extensionContext);
        }
    }

    private NesVideoServices CreateVideoServices(
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool emitsColumnAnimationTables,
        IReadOnlyList<IReadOnlyList<int>> payloadSegmentBanks,
        bool shareRepeatedSdkOperations)
    {
        return new NesVideoServices(
            program.BackgroundImage,
            nameTableUploadByteCount: program.BackgroundImage.NameTableUploadBytes,
            splitChunks: program.SplitChunks,
            usesSeparateTables: usesSeparateTables,
            hasStraddlingVisualPlanes: hasStraddlingVisualPlanes,
            emitsColumnAnimationTables: emitsColumnAnimationTables,
            payloadSegmentBanks: payloadSegmentBanks,
            hasScrollSplit: program.ScrollSplit is not null,
            emitActivatedColors: sdkOperationLowerer.EmitActivatedColors,
            activatedColors: sdkOperationLowerer.ActivatedColors,
            emitActivatedColorsShown: sdkOperationLowerer.EmitActivatedColorsShown,
            emitRestoreScrollAfterPpuWrites: sdkOperationLowerer.EmitRestoreScrollAfterVideoWrites,
            isWordStorage: location => VariableStorageType(location) is "i16" or "u16",
            recordSharedSubroutineLabel: sdkOperationLowerer.RecordSharedSubroutineLabel,
            sprites: new NesSpriteDrawBridge(
                program.ObjectPatterns,
                program.BackgroundImage.SpritePalettes,
                program.BackgroundImage.PlayfieldRows,
                shareRepeatedSdkOperations,
                program.BackgroundImage.PaletteRam));
    }

    /// <summary>The runtime's boot state that is not zero: boot has zeroed the RAM (<see cref="NesFixedRuntimeEmitter.EmitBoot"/>).</summary>
    public void EmitInitialization()
    {
        sdkOperationLowerer.EmitScrollInitialization();
        EmitExtensionBootStateInitialization();
        EmitExtensionLateBootStateInitialization();

        frameScheduler.EmitOamShadowClear();
        sdkOperationLowerer.EmitInitialScroll();
        if (extensionContext is not null)
        {
            foreach (var extension in machineExtensions.Extensions)
            {
                extension.EmitStartupBeforeRender(extensionContext);
            }
        }
    }

    private NesCellWriteSetup CreateCellWriteSetup() =>
        new(
            Math.Max(1, program.BackgroundImage.MapCount),
            frameScheduler.UsesFrameSignal,
            program.BackgroundImage.MapCount != 0,
            program.SetsVBlankScroll,
            program.ScrollSplit is not null,
            program.SplitRuns);

    private void ForEachExtension(Action<NesMachineExtension, NesLoweringContext> emit)
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            emit(extension, extensionContext);
        }
    }

    private void EmitExtensionBeforeCellQueueWrite()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitBeforeCellQueueWrite(extensionContext);
        }
    }

    private bool TryEmitExtensionCellWriteRoutines(Action emitQueueRoutines)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitCellWriteRoutines(extensionContext, emitQueueRoutines))
            {
                return true;
            }
        }

        return false;
    }

    internal void EmitExtensionBootStateInitialization()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitBootStateInitialization(extensionContext);
        }
    }

    internal void EmitExtensionLateBootStateInitialization()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitLateBootStateInitialization(extensionContext);
        }
    }

    /// <summary>
    /// Emits the subroutines the program's code referenced, then the extensions' resident data. The fixed bank holds
    /// them past the emitted code.
    /// </summary>
    internal void EmitReferencedSubroutines()
    {
        sdkOperationLowerer.EmitReferencedSubroutines();
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitResidentData(extensionContext);
        }
    }

    internal void EmitExtensionBootHoldRelease()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitBootHoldRelease(extensionContext);
        }
    }

    internal void EmitExtensionResidentRoutines()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitResidentRoutines(extensionContext);
        }
    }

    internal void EmitExtensionFlagQueryRoutines()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitFlagQueryRoutines(extensionContext);
        }
    }

    private bool EmitExtensionCellFlush()
    {
        var wrote = false;
        ForEachExtension((extension, context) => wrote |= extension.EmitCellFlush(context));
        return wrote;
    }

    internal INesScrollEmitter ScrollEmitter => scrollEmitter;

    /// <summary>The RAM of the map activation, or null in a program that activates no map.</summary>
    internal void EmitPackedRuntime(
        INesPackedRuntimePlan runtimePlan,
        NesR6PagedPlacement? placement,
        INesScrollEmitter? scroll,
        bool optimizeBankedRawAccess,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool emitsColumnAnimationTables)
    {
        var context = extensionContext
            ?? throw new InternalCompilerError("NES packed runtime emission requires a registered machine extension.");
        runtimePlan.EmitRuntime(
            context,
            placement,
            scroll,
            optimizeBankedRawAccess,
            usesSeparateTables,
            hasStraddlingVisualPlanes,
            emitsColumnAnimationTables);
    }

    internal void EmitExtensionNmiVBlankWork()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in nmiExtensions)
        {
            extension.EmitNmiVBlankWork(extensionContext);
        }
    }

    internal void EmitExtensionFixedRoutines()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitFixedRoutines(extensionContext);
        }
    }

    internal void EmitExtensionFixedData()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitFixedData(extensionContext);
        }
    }

    public void Emit(BlockSyntax block)
    {
        statementEmitter.EmitBlockWithReturnTarget(block, "main_return");
        EmitSharedBodies(bankedInR6: false);
    }

    internal void EmitPlacementUnit(NesMainPlacementUnitPlan unit)
    {
        foreach (var segment in unit.Segments)
        {
            SyncPlacementUnitCalls(segment.EnclosingCalls);
            statementEmitter.EmitBlockWithReturnTarget(segment.Block, "placement_return");
        }
    }

    internal void FinishPlacementUnits() => SyncPlacementUnitCalls([]);

    // Keeps the extensions aligned with the expanded calls NesProgramPhaseAnalyzer unwrapped around the frame loop
    // (such as Game.Run), entering each expanded call once across Init/Frame/Tail units.
    private void SyncPlacementUnitCalls(IReadOnlyList<NesExpandedCall> desired)
    {
        var common = 0;
        while (common < activePlacementUnitCalls.Count
               && common < desired.Count
               && ReferenceEquals(activePlacementUnitCalls[common].Call, desired[common].Call))
        {
            common++;
        }

        while (activePlacementUnitCalls.Count > common)
        {
            LeaveExpandedCall();
            activePlacementUnitCalls.RemoveAt(activePlacementUnitCalls.Count - 1);
        }

        for (var index = common; index < desired.Count; index++)
        {
            EnterExpandedCall(desired[index].Call, desired[index].Function);
            activePlacementUnitCalls.Add(desired[index]);
        }
    }

    internal NesSdkOperationLowerer SdkOperationLowerer => sdkOperationLowerer;

    /// <summary>
    /// Per-user-function call accounting for everything this compiler emitted. <paramref name="hasFrameLoop"/>
    /// comes from the placement plan so a program without a frame loop reports one-shot work instead
    /// of a manufactured hot phase.
    /// </summary>
    internal NesUserFunctionCallAccountingReport CreateCallAccountingReport(bool hasFrameLoop) =>
        NesUserFunctionCallAccounting.Create(callRecorder.Expansions, hasFrameLoop);

    public void EmitTransientCaptureToA(string name)
    {
        var stackOffset = 0x0101 + transientStackByteBias + transientCaptures.CapturesAbove(name);
        builder.TransferStackPointerToX();
        builder.LoadAAbsoluteX(checked((ushort)stackOffset));
    }

    private void PushTemporaryA()
    {
        builder.PushA();
        transientStackByteBias++;
    }

    private void PopTemporaryA()
    {
        transientStackByteBias--;
        builder.PullA();
    }

    private bool IsAuthored(string name) => !program.Functions.TryGetValue(name, out var function) || !function.IsCompilerGenerated;

    // A call no target lowering or function of the program takes.
    private Exception UnsupportedCall(FunctionCall call) =>
        program.TargetIntrinsics.UnsupportedCall(call.Span, call.Name, userFunctionCallStack.InnermostAuthored(IsAuthored, "Main"));
}
