using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

namespace RetroSharp.GameBoy;

internal sealed partial class GameBoyRuntimeCompiler
{
    private readonly GbBuilder builder;
    private readonly GameBoyVideoProgram program;
    private readonly GameBoyRomLayout romLayout;
    private readonly Z80FamilyLanguageCompiler core;
    private readonly GameBoySdkOperationLowerer sdkOperationLowerer;
    private readonly PluginCallLowering pluginCalls;
    private readonly MachineExtensionSet<GameBoyMachineExtension> machineExtensions;
    private readonly GameBoyLoweringContext? extensionContext;

    public GameBoyRuntimeCompiler(
        GbBuilder builder,
        GameBoyVideoProgram program)
        : this(builder, program, GameBoyRomLayout.RomOnly, null, GameBoyFramePlan.Create(program, false))
    {
    }

    internal GameBoyRuntimeCompiler(
        GbBuilder builder,
        GameBoyVideoProgram program,
        GameBoyRomLayout romLayout,
        GameBoyBankedData? payloadPlan,
        GameBoyFramePlan framePlan,
        IReadOnlyList<GameBoyRuntimeUserVariable>? storagePlan = null,
        bool isStoragePlanning = false,
        Z80FamilyProgramCapacity? programCapacity = null,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null,
        Z80FamilyRamAllocator? ramAllocator = null,
        Z80FamilyRomDataAllocator? romDataAllocator = null)
    {
        ArgumentNullException.ThrowIfNull(framePlan);
        this.builder = builder;
        this.program = program;
        this.romLayout = romLayout;
        this.machineExtensions = machineExtensions ?? MachineExtensionSet<GameBoyMachineExtension>.Empty;
        FrameBoundary = framePlan;
        var coreProgram = new Z80FamilyLanguageProgram(
            program.Functions,
            program.Enums,
            program.Structs,
            program.GeneratedRomTables,
            program.TargetIntrinsics,
            program.SharedBodyPlan,
            program.Declarations,
            program.StorageGroupTypes);
        var coreStorage = GameBoyRuntimeMemoryLayout.CoreStorage.WithCapacity(programCapacity);
        var effectiveRam = ramAllocator ?? Z80FamilyRamAllocator.ForLayout(coreStorage);

        GameBoyBankedLocation? Placement(string label) =>
            romLayout.TryReadOnlyDataPlacement(label, out var item) ? new GameBoyBankedLocation(item.Bank, item.Address) : null;

        var raster = new GameBoyRaster(builder, framePlan.RasterEntries, GameBoyRaster.ShownLcdc(program));
        raster.Reserve(effectiveRam.ForLibrary("gameboy"));
        var background = program.BackgroundImage;
        Video = this.machineExtensions.SelectSingleOrDefault(extension => extension.PrepareVideo(new GameBoyVideoSetup(
            program.ObjectPatterns, framePlan,
            Placement(GameBoyReadOnlyDataPlan.MapDataLabel), Placement(GameBoyReadOnlyDataPlan.MapFlagDataLabel),
            romLayout.FlagPlacement is { } plane ? new GameBoyBankedLocation(plane.Bank, plane.Address) : null,
            Placement(GameBoyReadOnlyDataPlan.TileMapLabel) is not null, payloadPlan is not null, effectiveRam.ForLibrary(extension.Id))),
            "Game Boy video work") ?? GameBoyVideoWork.Empty;

        foreach (var extension in this.machineExtensions.Extensions)
        {
            extension.PrepareCellWrites(new GameBoyCellWriteSetup(
                GameBoySdkOperationLowerer.CellWriteQueueLayout,
                framePlan.WritesCells,
                framePlan.WaitsForFrames,
                program.CellWrites.WritesCells,
                background.Activations?.Maps.Count ?? 1,
                background.Activations is not null,
                effectiveRam.ForLibrary(extension.Id)));
        }

        var tileUploads = program.UploadsTiles
            ? new GameBoyTileUploads(builder, program.UsesSplitVideoTileRegions)
            : null;
        coreStorage = effectiveRam.ApplyTo(coreStorage);
        core = new Z80FamilyLanguageCompiler(
            builder,
            coreProgram,
            coreStorage,
            this,
            "Game Boy",
            storagePlan?.Select(variable => new Z80FamilyUserVariable(variable.Name, variable.Type, variable.Address, variable.Size)).ToArray());
        batteryRam = new Z80FamilyBatteryRam(builder, core, coreProgram, program.ResourceDeclarations, GameBoyBatteryRam.Hardware, Z80FamilyBatteryRam.IsCalledBy(coreProgram));

        sdkOperationLowerer = new GameBoySdkOperationLowerer(builder, program, framePlan, raster)
        {
            TileUploads = tileUploads,
        };
        if (!this.machineExtensions.IsEmpty)
        {
            var usesMbc1 = romLayout.ProgramTailBankCount > 0
                || romLayout.UsesBankedReadOnlyData
                || romLayout.UsesBankedStreams
                || romLayout.UsesBankedPayload;
            extensionContext = new GameBoyLoweringContext(
                new Z80FamilyCodeBuilderAdapter(builder),
                new Z80FamilyExpressionEmitterAdapter(core),
                romDataAllocator ?? new Z80FamilyRomDataAllocator(),
                new GameBoyHardwarePrimitives(
                    builder,
                    this.romLayout,
                    romLayout.ProgramTailBankCount > 0,
                    usesMbc1,
                    () => sdkOperationLowerer.CellWriteQueue.EmitDiscard(),
                    () => sdkOperationLowerer.CellWriteQueue.EmitQueueCall(),
                    () => sdkOperationLowerer.CellWriteQueue.EmitCellRoutine(),
                    raster),
                program.Functions,
                program.TargetIntrinsics,
                program.ResourceDeclarations,
                program.Declarations,
                BuildVideoServices(isStoragePlanning));
            foreach (var extension in this.machineExtensions.Extensions)
            {
                extension.AttachLoweringContext(extensionContext);
            }

            sdkOperationLowerer.OnVBlankWork = EmitExtensionVBlankWork;
            sdkOperationLowerer.TryEmitDisplayHoldRelease = TryEmitExtensionDisplayHoldRelease;
            sdkOperationLowerer.ExtensionContext = extensionContext;
            sdkOperationLowerer.HasTrailingVBlankJobs = HasExtensionTrailingVBlankJobs;
            sdkOperationLowerer.OnTrailingVBlankJobs = EmitExtensionTrailingVBlankJobs;
            sdkOperationLowerer.OnFrameWaitPreparation = EmitExtensionFrameWaitPreparation;
            sdkOperationLowerer.OnBeforeCellQueueWrite = EmitExtensionBeforeCellQueueWrite;
            sdkOperationLowerer.TryEmitCellWriteRoutines = TryEmitExtensionCellWriteRoutines;
        }
        var resultPort = new SdkPluginIntegerResultTargetPort(
            value => builder.LoadAImmediate(value),
            value => builder.LoadHl(value));
        pluginCalls = new PluginCallLowering(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations,
            resultPort, isStoragePlanning ? null : new SdkPluginTargetEmitter(bytes => builder.Emit(bytes.ToArray())));
    }

    public void Emit(BlockSyntax block)
    {
        EmitMain(block);
        EmitSubroutines();
    }

    public void EmitMain(BlockSyntax block)
    {
        Video.EmitSetup();
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitStartupBeforeMain(context));
        core.EmitMain(block);
    }

    internal GameBoyVideoWork Video { get; }

    internal void EmitBankedRuntime(GameBoyRomLayout layout) =>
        Video.EmitBankedRuntime(extensionContext!, GameBoyPayloadLocation.FromLayout(layout));

    internal void EmitExtensionStartupDisplayOff() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitStartupDisplayOff(context));

    internal void EmitExtensionStartupBeforeProgram()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitStartupBeforeProgram(extensionContext);
        }
    }

    /// <summary>The extensions' service routines (<see cref="GameBoyMachineExtension.EmitServiceRoutines"/>).</summary>
    internal void EmitExtensionServiceRoutines() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitServiceRoutines(context));

    /// <summary>The extensions' fixed routines that lead the fixed bank's routines (<see cref="GameBoyMachineExtension.EmitLeadingFixedRoutines"/>).</summary>
    internal void EmitExtensionLeadingFixedRoutines()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitLeadingFixedRoutines(extensionContext);
        }
    }

    internal bool HasExtensionFixedRoutines =>
        Z80FamilyMachineExtensionDispatch.HasFixedRoutines(machineExtensions, extensionContext);

    internal void EmitExtensionFixedRoutinesAndData() =>
        Z80FamilyMachineExtensionDispatch.EmitFixedRoutinesAndData(
            machineExtensions,
            extensionContext,
            emit => builder.MeasureFixedBankRoutinesIfUnmeasured("machine extension routines", emit));

    private void EmitExtensionVBlankWork() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitVBlankWork(context));

    private bool HasExtensionTrailingVBlankJobs() =>
        extensionContext is not null
        && machineExtensions.Extensions.Any(extension => extension.HasTrailingVBlankJobs(extensionContext));

    private void EmitExtensionTrailingVBlankJobs()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitTrailingVBlankJobs(extensionContext);
        }
    }

    private void EmitExtensionFrameWaitPreparation()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitFrameWaitPreparation(extensionContext);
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

    private bool TryEmitExtensionCellWriteRoutines()
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitCellWriteRoutines(extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryEmitExtensionDisplayHoldRelease(string shownLabel, string heldLabel)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitDisplayHoldRelease(shownLabel, heldLabel, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private GameBoyVideoServices BuildVideoServices(bool isStoragePlanning)
    {
        var transfers = romLayout.ReadOnlyDataPlan.ActivationTransfers
            .Select(transfer => new GameBoyMapTransfer(transfer.MapId, transfer.SourceLabel, transfer.Length, transfer.Destination))
            .ToArray();

        return new GameBoyVideoServices(
            program.BackgroundImage.HoldsDisplay,
            program.BackgroundImage.HoldsBootDisplay,
            program.BackgroundImage,
            transfers,
            FrameBoundary.RetainsSprites,
            () => sdkOperationLowerer.TileUploads?.EmitClear(),
            () => GameBoyPaletteWrites.EmitActivated(builder, FrameBoundary),
            () => sdkOperationLowerer.EmitFrameWaitPublication(),
            (wait, held) => sdkOperationLowerer.EmitUnlessDisplayHeld(wait, held),
            () => sdkOperationLowerer.EmitVBlankJobs(),
            new GameBoySpriteDrawBridge(
                isStoragePlanning,
                program.ObjectPatterns,
                program.BackgroundImage.PlayfieldRows),
            () => GameBoyPaletteWrites.EmitJobCall(builder));
    }

    /// <summary>
    /// Whether the shared bodies live in switchable banks, so that each call of one goes through the banking model's
    /// helper in bank 0 (<see cref="Z80FamilyWindowedBankingModel.EmitSubroutineCallHelper"/>).
    /// </summary>
    public bool CallsSharedBodiesAcrossBanks => romLayout.ProgramTailBankCount > 0 && program.SharedBodyPlan.Bodies.Count != 0;

    internal GameBoySdkOperationLowerer SdkOperationLowerer => sdkOperationLowerer;

    internal int UserLocalBytes => core.UserLocalBytes;

    internal int UserFastLocalBytes => core.UserFastLocalBytes;

    internal int UserStorageBytes => core.UserStorageBytes;

    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins => core.StorageOrigins;

    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences => core.ArithmeticSequences;

    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage => core.CompilerStorage;

    internal IReadOnlyList<GameBoyRuntimeUserVariable> UserVariables => core.UserVariables
        .Select(variable => new GameBoyRuntimeUserVariable(variable.Name, variable.Type, variable.Address, variable.Size))
        .ToArray();

    public bool UsesReadOnlyDataHelpers =>
        UsesProgramBankReadOnlyDataHelper ||
        UsesBankedMapColumnCopyHelper ||
        GameBoyBankRead.NeedsReadByteHelper(program.BankReadWork, romLayout) ||
        romLayout.ReadOnlyDataPlacements.Keys.Any(IsRuntimeReadOnlyDataLabel);

    private bool UsesProgramBankReadOnlyDataHelper =>
        romLayout.ProgramTailBankCount > 0 &&
        (romLayout.ReadOnlyDataPlacements.ContainsKey(GameBoyReadOnlyDataPlan.MapDataLabel) ||
         romLayout.ReadOnlyDataPlacements.ContainsKey(GameBoyReadOnlyDataPlan.MapFlagDataLabel));

    private bool UsesBankedMapColumnCopyHelper =>
        romLayout.ReadOnlyDataPlacements.ContainsKey(GameBoyReadOnlyDataPlan.MapDataLabel) &&
        program.BackgroundImage.StreamsColumns;

    /// <summary>The program's frame boundary (ADR 0016 D2.7).</summary>
    private GameBoyFramePlan FrameBoundary { get; }

    public void EmitProgramBankInitialization(bool usesMbc1Foundation)
    {
        if (!usesMbc1Foundation)
        {
            return;
        }

        builder.LoadAImmediate(1);
        if (romLayout.ProgramTailBankCount > 0)
        {
            builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        }

        EmitSelectRomBankFromA();
    }

    public void EmitReadOnlyDataHelpers()
    {
        if (!UsesReadOnlyDataHelpers)
        {
            return;
        }

        if (UsesProgramBankReadOnlyDataHelper)
        {
            // Private ABI: input A=data bank and HL=$4000-$7FFF; output A/B=data. No
            // flag or C/DE/HL changes, matching the former inline read's observable shape.
            builder.Label(ProgramBankReadOnlyDataByteReaderLabel);
            EmitSelectRomBankFromA();
            builder.LoadAFromHl();
            builder.LoadBFromA();
            builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
            EmitSelectRomBankFromA();
            builder.LoadAFromB();
            builder.Emit(0xC9); // RET
        }

        if (UsesBankedMapColumnCopyHelper)
        {
            EmitBankedMapColumnCopyHelper();
        }

        GameBoyBankRead.EmitRoutines(builder, program.BankReadWork, romLayout);

        foreach (var placement in romLayout.ReadOnlyDataPlacements.Values)
        {
            if (!IsRuntimeReadOnlyDataLabel(placement.Label))
            {
                continue;
            }

            builder.Label(ReadOnlyDataByteReaderLabel(placement.Label));
            builder.LoadEFromA();
            builder.LoadDImmediate(0);
            builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
            builder.LoadCFromA();
            builder.Emit(0xC5); // PUSH BC
            builder.LoadAImmediate(placement.Bank);
            EmitSelectRomBankFromA();
            builder.LoadHl(placement.Address);
            builder.AddHlDe();
            builder.LoadAFromHl();
            builder.LoadDFromA();
            builder.Emit(0xC1); // POP BC
            builder.LoadAFromC();
            EmitSelectRomBankFromA();
            builder.LoadAFromD();

            builder.Emit(0xC9); // RET
        }
    }

    private void EmitBankedMapColumnCopyHelper()
    {
        var loopLabel = builder.CreateLabel("banked_map_column_loop");
        var targetNoCarryLabel = builder.CreateLabel("banked_map_column_target_no_carry");
        var targetNoWrapLabel = builder.CreateLabel("banked_map_column_target_no_wrap");

        // Private ABI: DE=first source tile, HL=first VRAM tile, C=tile count.
        // The helper runs in bank 0, selects map_data once for the whole column,
        // and restores the caller-visible bank before returning. In a program whose
        // camera stages its columns, HL is the first tile of the column's slot, whose
        // tiles lie one after the other.
        builder.Label(BankedMapColumnCopyLabel);
        builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        core.PushTemporaryAf();
        builder.LoadAImmediate(romLayout.ReadOnlyDataPlacements[GameBoyReadOnlyDataPlan.MapDataLabel].Bank);
        EmitSelectRomBankFromA();

        var staged = Video.StagesUnpackedColumns;
        builder.Label(loopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        if (staged)
        {
            builder.StoreAToHlIncrement(); // LD (HL+),A
        }
        else
        {
            builder.StoreHlA();
        }

        builder.LoadAFromE();
        builder.AddAImmediate((program.BackgroundImage.Columns.Map.Keys.Max() + 1) & 0xFF);
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.Emit(0xCE, (byte)((program.BackgroundImage.Columns.Map.Keys.Max() + 1) >> 8)); // ADC A,high(stride)
        builder.LoadDFromA();

        if (!staged)
        {
            builder.LoadAFromL();
            builder.AddAImmediate(32);
            builder.LoadLFromA();
            builder.JumpAbsolute(0xD2, targetNoCarryLabel); // JP NC,targetNoCarryLabel
            builder.Emit(0x24); // INC H
            builder.LoadAFromH();
            builder.CompareImmediate(0x9C);
            builder.JumpAbsolute(0xC2, targetNoWrapLabel); // JP NZ,targetNoWrapLabel
            builder.LoadHImmediate(0x98);
            builder.Label(targetNoWrapLabel);
            builder.Label(targetNoCarryLabel);
        }

        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, loopLabel); // JR NZ,loopLabel
        core.PopTemporaryAf();
        EmitSelectRomBankFromA();
        builder.Emit(0xC9); // RET
    }

    public void EmitSubroutines() => core.EmitSubroutines();

    private void EmitSelectRomBankFromA() => GameBoyRomBuilder.EmitSelectRomBankFromA(builder);


}
