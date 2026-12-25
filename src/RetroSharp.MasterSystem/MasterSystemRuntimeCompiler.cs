namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// What the run-time compiler reads beside the program: the machine, the static setup's result as plain
/// data, the sprite patterns, and where the run-time lowering's warnings go.
/// </summary>
internal sealed record MasterSystemRuntimeSetup(
    MasterSystemProfile Profile,
    MasterSystemBackgroundImage Background,
    IMasterSystemObjectPatterns ObjectPatterns,
    Action<Diagnostic> Warn);

/// <summary>
/// The Master System side of the Z80-family language core: the target lowering port. It lowers the
/// video lifecycle, the physical wait, input and video transfers; every other target
/// call fails with a capability diagnostic.
/// </summary>
internal sealed class MasterSystemRuntimeCompiler : IZ80FamilyTargetLowering
{
    private readonly SmsBuilder builder;
    private readonly Z80FamilyLanguageProgram program;
    private readonly SdkResourceDeclarationRegistry resourceDeclarations;
    private readonly bool waitsForFrames;
    private readonly MasterSystemDataPlacement data;
    private readonly BankReadWork bankReadWork;
    private readonly MachineExtensionSet<MasterSystemMachineExtension> machineExtensions;
    private readonly MasterSystemHardwarePrimitives hardwarePrimitives;
    private readonly MasterSystemLoweringContext? extensionContext;

    public MasterSystemRuntimeCompiler(
        SmsBuilder builder,
        Z80FamilyLanguageProgram program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        MasterSystemRuntimeSetup setup,
        bool savesProgress,
        MasterSystemDataPlacement data,
        CellWriteUsage cellWrites,
        BlockSyntax main,
        Z80FamilyProgramCapacity? programCapacity = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null,
        Z80FamilyRamAllocator? ramAllocator = null,
        Z80FamilyRomDataAllocator? romDataAllocator = null,
        BankReadWork? bankReadWork = null)
    {
        var (profile, background, _, warn) = setup;
        this.machineExtensions = machineExtensions ?? MachineExtensionSet<MasterSystemMachineExtension>.Empty;
        this.bankReadWork = bankReadWork ?? BankReadWork.Empty;
        this.builder = builder;
        this.program = program;
        this.resourceDeclarations = resourceDeclarations;
        this.data = data;
        WritesSpriteEntries = TargetIntrinsicResolver.Calls(program.Functions, program.TargetIntrinsics, TargetIntrinsicOperation.SetSpriteEntry);
        var coreStorage = CoreStorage(profile).WithCapacity(programCapacity);
        // Every library reserves its RAM before the core places the program's storage after it.
        var ram = ramAllocator ?? Z80FamilyRamAllocator.ForLayout(coreStorage);
        CellWriteQueuePrimitives = new MasterSystemCellWriteQueuePrimitives(builder, profile.DisplayName);
        CellWriteQueue = new Z80FamilyCellWriteQueue(
            CellWriteQueuePrimitives,
            cellWrites.IsUsed,
            cellWrites.WritesCells);
        var codeBuilderAdapter = new Z80FamilyCodeBuilderAdapter(builder);
        hardwarePrimitives = new MasterSystemHardwarePrimitives(
            builder,
            profile,
            background,
            data,
            WritesSpriteEntries,
            background.ReservedSpriteCount,
            CellWriteQueue.EmitDiscard,
            CellWriteQueue.EmitQueueCall,
            CellWriteQueue.EmitCellRoutine);
        var setsVBlankScroll = TargetIntrinsicResolver.Calls(program.Functions, program.TargetIntrinsics, TargetIntrinsicOperation.SetScroll);
        var writesPalette = TargetIntrinsicResolver.UsesPalette(program.Functions, program.TargetIntrinsics);
        waitsForFrames = TargetIntrinsicResolver.Calls(program.Functions, program.TargetIntrinsics, TargetIntrinsicOperation.WaitVBlank);
        var uploadsTiles = TargetIntrinsicResolver.Calls(program.Functions, program.TargetIntrinsics, TargetIntrinsicOperation.UploadTiles);
        var extensions = this.machineExtensions.Extensions;
        foreach (var extension in extensions)
        {
            extension.PrepareVideo(new MasterSystemVideoSetup(
                codeBuilderAdapter, hardwarePrimitives, waitsForFrames, setsVBlankScroll,
                WritesSpriteEntries, writesPalette, uploadsTiles, ram.ForLibrary(extension.Id)));
        }

        HasSpritePublisher = extensions.Any(extension => extension.UsesSpriteTable);
        BlanksLeftColumn = extensions.Any(extension => extension.BlanksLeftColumn);
        var transferHold = this.machineExtensions.SelectSingleOrDefault(extension => extension.TransferHoldAddress, "the tile upload hold");
        var hardwareRam = ram.ForLibrary(MasterSystemPaletteWrites.Library);
        TileUploads = new MasterSystemTileUploads(builder, data, transferHold,
            extensions.Any(extension => extension.SharesTileUploadBudget), uploadsTiles, hardwareRam);
        PaletteWrites = new MasterSystemPaletteWrites(builder, profile, writesPalette, waitsForFrames, hardwareRam);
        VBlankScroll = new MasterSystemVBlankScroll(builder, profile, waitsForFrames, setsVBlankScroll,
            extensions.Any(extension => extension.UsesScrollShadow), EmitExtensionFrameScrollOverride);
        foreach (var extension in extensions)
        {
            extension.PrepareCellWrites(new MasterSystemCellWriteSetup(
                CellWriteQueue.Layout, CellWriteQueue.IsUsed, cellWrites.WritesCells, warn, ram.ForLibrary(extension.Id)));
        }

        Core = new Z80FamilyLanguageCompiler(builder, program, ram.ApplyTo(coreStorage), this, "Master System");
        BatteryRam = new Z80FamilyBatteryRam(builder, Core, program, resourceDeclarations, MasterSystemBatteryRam.Hardware(profile), savesProgress);
        Input = new MasterSystemInput(builder, profile);
        pluginCalls = new PluginCallLowering(main, program.Functions, program.TargetIntrinsics, resourceDeclarations,
            new SdkPluginIntegerResultTargetPort(value => builder.LoadAImmediate(value), value => builder.LoadHl(value)),
            new SdkPluginTargetEmitter(bytes => builder.Emit(bytes.ToArray())));
        if (!this.machineExtensions.IsEmpty)
        {
            extensionContext = new MasterSystemLoweringContext(
                codeBuilderAdapter,
                new Z80FamilyExpressionEmitterAdapter(Core),
                romDataAllocator ?? new Z80FamilyRomDataAllocator(),
                hardwarePrimitives,
                program.Functions,
                program.TargetIntrinsics,
                resourceDeclarations,
                program.Declarations,
                new MasterSystemVideoTransfers(
                    PaletteWrites.EmitLoadPaletteShadow, PaletteWrites.EmitFrameWork, VBlankScroll.EmitFrameWork,
                    TileUploads.EmitDiscard, TileUploads.EmitFrameWork, () => EmitWaitForBlank(uploadPalette: false)));
            foreach (var extension in this.machineExtensions.Extensions)
            {
                extension.AttachLoweringContext(extensionContext);
            }

            OnBeforeCellQueueWrite = () =>
            {
                foreach (var extension in this.machineExtensions.Extensions)
                {
                    extension.EmitBeforeCellQueueWrite(extensionContext);
                }
            };
            TryEmitCellWriteRoutines = () =>
            {
                foreach (var extension in this.machineExtensions.Extensions)
                {
                    if (extension.TryEmitCellWriteRoutines(extensionContext))
                    {
                        return true;
                    }
                }

                return false;
            };
        }
    }

    /// <summary>The pad's read, pad_read.</summary>
    internal MasterSystemInput Input { get; }

    /// <summary>The cartridge RAM's hardware work, whose routines lie in slots 0 and 1 (MasterSystemBatteryRam).</summary>
    internal Z80FamilyBatteryRam BatteryRam { get; }

    /// <summary>Whether the program writes shadow SAT entries directly through <c>sprite_entry_set</c> (#4823).</summary>
    internal bool WritesSpriteEntries { get; }

    private readonly PluginCallLowering pluginCalls;

    internal bool HasSpritePublisher { get; }

    internal bool BlanksLeftColumn { get; }

    internal bool HasEmittedFixedExtensionBlob(string label) => hardwarePrimitives.HasEmittedFixedBlob(label);

    /// <summary>The vblank_scroll_set hardware work, whose scroll the frame waits write.</summary>
    internal MasterSystemVBlankScroll VBlankScroll { get; }

    internal MasterSystemTileUploads TileUploads { get; }

    /// <summary>The runtime multiply, divide and shift loops emitted so far, by the function that holds each.</summary>
    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences => Core.ArithmeticSequences;

    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage => Core.CompilerStorage;

    /// <summary>Where the program's variables live, for runtime oracles.</summary>
    internal IReadOnlyList<MasterSystemRuntimeUserVariable> UserVariables => Core.UserVariables
        .Select(variable => new MasterSystemRuntimeUserVariable(variable.Name, variable.Type, variable.Address, variable.Size))
        .ToArray();

    /// <summary>The hardware deferred cell-write queue (<c>vblank_cell_write</c>, <c>vblank_cell_room</c>, <c>vblank_cell_flush</c>).</summary>
    internal Z80FamilyCellWriteQueue CellWriteQueue { get; }

    private Action? OnBeforeCellQueueWrite { get; }

    private Func<bool>? TryEmitCellWriteRoutines { get; }

    /// <summary>The shadow of CRAM that vblank_palette_write (#4825) writes and vblank_palette_read (#4952) reads, and their routines.</summary>
    internal MasterSystemPaletteWrites PaletteWrites { get; }

    /// <summary>The Master System's hardware primitives for <see cref="CellWriteQueue"/>.</summary>
    internal MasterSystemCellWriteQueuePrimitives CellWriteQueuePrimitives { get; }

    // The reserve's error names the machine the build is for: Master System or Game Gear.
    internal static Z80FamilyStorageLayout CoreStorage(MasterSystemProfile profile) =>
        Z80FamilyStorageLayout.FromMap(Layout.Map, Layout.Runtime.WordScratchLow, profile.DisplayName);

    public Z80FamilyLanguageCompiler Core { get; }

    public IReadOnlyList<int>? ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.TryResolve(function, out var resource, resourceDeclarations)
            ? resource.Declaration.RuntimeOperands : null;

    public bool TryEmitCall(FunctionCall call)
    {
        if (Z80FamilyMachineExtensionDispatch.TryEmitCall(machineExtensions, call, extensionContext))
        {
            return true;
        }

        if (!program.Functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        // Resource declarations are compile-time setup drawn into the boot image. Any runtime handling
        // belongs to the owning library's machine extension.
        if (SdkResourceDeclarationResolver.TryResolve(function, out _, resourceDeclarations))
        {
            if (extensionContext is not null)
            {
                foreach (var extension in machineExtensions.Extensions)
                {
                    if (extension.TryEmitResourceDeclarationCall(call, extensionContext))
                    {
                        return true;
                    }
                }
            }

            return true;
        }

        if (!function.IsExtern)
        {
            return false;
        }

        var intrinsic = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        SdkCallReader.RequireArity(call, intrinsic.Arity);
        if (intrinsic.IsPluginOperation)
        {
            return pluginCalls.TryEmitCall(call, function);
        }

        switch (intrinsic.Operation)
        {
            case TargetIntrinsicOperation.WaitVBlank:
                EmitWaitFrame();
                return true;
            case TargetIntrinsicOperation.QueueCellWrite:
                CellWriteQueue.EmitCellWrite(call, Core);
                return true;
            case TargetIntrinsicOperation.FlushCellWrites:
                EmitFlushCellWrites();
                return true;
            case TargetIntrinsicOperation.WriteBatteryRamByte:
                BatteryRam.EmitWrite(call);
                return true;
            case TargetIntrinsicOperation.WriteBatteryRam:
            case TargetIntrinsicOperation.ReadBatteryRam:
                BatteryRam.EmitCopy(function, call, writes: intrinsic.Operation == TargetIntrinsicOperation.WriteBatteryRam);
                return true;
            case TargetIntrinsicOperation.SetSpriteEntry:
                MasterSystemSpriteEntries.EmitCall(builder, call, Core, WritesSpriteEntries);
                return true;
            case TargetIntrinsicOperation.SetScroll:
                VBlankScroll.EmitSet(call, Core);
                return true;
            case TargetIntrinsicOperation.UploadTiles:
                var (table, offset) = BankReadWork.ResolveCall(function, call, program.TargetIntrinsics, resourceDeclarations, program.GeneratedRomTables);
                Core.LoadWordArgument(offset);
                TileUploads.EmitRequest(table);
                return true;
            case TargetIntrinsicOperation.HoldTileUploads:
                Core.LoadByteArgument(call.Parameters.Single());
                TileUploads.EmitHold();
                return true;
            case TargetIntrinsicOperation.WritePalette:
                PaletteWrites.EmitCall(call, Core);
                return true;
            case TargetIntrinsicOperation.ReadBankByte:
                MasterSystemBankRead.EmitCall(builder, Core, program, resourceDeclarations, bankReadWork, data, function, call);
                return true;
            default:
                throw Unsupported(intrinsic.Operation.ToString());
        }
    }

    public bool TryEmitValueCall(FunctionCall call) =>
        Z80FamilyMachineExtensionDispatch.TryEmitValueCall(machineExtensions, call, extensionContext)
        || TryEmitTargetValueCall(call);

    // Plugin operations return a word; a byte result is a u8 call, which the core widens.
    public bool TryEmitWordValueCall(FunctionCall call) =>
        Z80FamilyMachineExtensionDispatch.TryEmitWordValueCall(machineExtensions, call, extensionContext)
        || TryEmitTargetValueCall(call, word: true);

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

    internal bool TryEmitExtensionStartupActivation() =>
        extensionContext is not null
        && machineExtensions.Extensions.Any(extension => extension.TryEmitStartupActivation(extensionContext));

    internal MasterSystemBootDisplayHold TryEmitExtensionBootDisplayHold()
    {
        if (extensionContext is null)
        {
            return MasterSystemBootDisplayHold.None;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            var hold = extension.TryEmitBootDisplayHold(extensionContext);
            if (hold != MasterSystemBootDisplayHold.None)
            {
                return hold;
            }
        }

        return MasterSystemBootDisplayHold.None;
    }

    internal void EmitExtensionDisplayHoldRelease()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitDisplayHoldRelease(extensionContext);
        }
    }

    internal void EmitExtensionStartupDisplayOff() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitStartupDisplayOff(context));

    internal void EmitExtensionBootEnd() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitBootEnd(context));

    internal void EmitExtensionStartupBeforeMain() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitStartupBeforeMain(context));

    internal void EmitExtensionFixedRoutinesAndData() =>
        Z80FamilyMachineExtensionDispatch.EmitFixedRoutinesAndData(machineExtensions, extensionContext);

    internal void EmitExtensionBootCellInitialization()
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitBootCellInitialization(extensionContext);
        }
    }

    /// <summary>The extensions' fixed routines that lead the fixed region's routines (<see cref="MasterSystemMachineExtension.EmitLeadingFixedRoutines"/>).</summary>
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

    internal void EmitCellWriteRoutines()
    {
        if (CellWriteQueue.IsUsed)
        {
            CellWriteQueue.EmitRoutines(
                waitsForFrames,
                () => OnBeforeCellQueueWrite?.Invoke(),
                TryEmitCellWriteRoutines);
        }
    }

    internal void EmitExtensionVideoRoutines() =>
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitVideoRoutines(context));

    private void EmitExtensionFrameScrollOverride(string written)
    {
        if (extensionContext is null)
        {
            return;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            extension.EmitFrameScrollOverride(extensionContext, written);
        }
    }

    // Target byte-value intrinsics in A: cell write room, pad, and battery RAM.
    private bool TryEmitTargetValueCall(FunctionCall call, bool word = false)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function) || !function.IsExtern)
        {
            return false;
        }

        var intrinsic = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        if (intrinsic.IsPluginOperation)
        {
            return word ? pluginCalls.TryEmitWordValueCall(call, function) : pluginCalls.TryEmitValueCall(call, function);
        }

        switch (intrinsic.Operation)
        {
            case TargetIntrinsicOperation.ReadCellWriteRoom:
                CellWriteQueue.EmitCellRoomToA();
                return true;
            case TargetIntrinsicOperation.ReadPad:
                Input.EmitReadPad();
                return true;
            case TargetIntrinsicOperation.ReadBatteryRamByte:
                SdkCallReader.RequireArity(call, intrinsic.Arity);
                BatteryRam.EmitRead(call);
                return true;
            case TargetIntrinsicOperation.ReadPalette:
                PaletteWrites.EmitRead(call, Core);
                return true;
            case TargetIntrinsicOperation.ReadBankByte:
                MasterSystemBankRead.EmitCall(builder, Core, program, resourceDeclarations, bankReadWork, data, function, call);
                return true;
            default:
                return false;
        }
    }

    // Where the core emits a call, which the libraries' readers of their calls follow.
    public void EnterForBody(ForSyntax loop) =>
        MachineCallLoweringDispatch.EnterForBody(machineExtensions.Extensions, loop);

    public void LeaveForBody() =>
        MachineCallLoweringDispatch.LeaveForBody(machineExtensions.Extensions);

    public void EnterExpandedCall(FunctionCall call, FunctionSyntax function) =>
        MachineCallLoweringDispatch.EnterExpandedCall(machineExtensions.Extensions, call, function);

    public void LeaveExpandedCall() =>
        MachineCallLoweringDispatch.LeaveExpandedCall(machineExtensions.Extensions);

    public void ValidateNarrowing(ExpressionSyntax expression, string destinationType)
    {
        Z80FamilyMachineExtensionDispatch.ValidateNarrowing(machineExtensions, expression, destinationType, extensionContext);
    }

    public bool IsBankedTable(string label) => false;
    public void EmitPlacedTableByteRead(string label) => throw new InvalidOperationException();

    public bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitTextSinkCall(call, emit, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private void EmitWaitFrame()
    {
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitFrameWaitPreparation(context));
        EmitWaitForBlank(uploadPalette: true);
        EmitCellWriteDrainCall();
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitBeforeSpriteUpload(context));
        if (WritesSpriteEntries || HasSpritePublisher)
        {
            builder.JumpAbsolute(0xCD, MasterSystemSpriteEntries.FrameEndLabel); // CALL: publish the SAT in VBlank
        }

        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitBeforeTileUploads(context));
        TileUploads.EmitFrameWork();
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitVBlankWork(context));
    }

    // Clear the pending byte only after preparation. The interrupt reads VDP status, so no interrupt may
    // split a control-port pair while the scroll, colors and display enable are written.
    private void EmitWaitForBlank(bool uploadPalette)
    {
        builder.XorA();
        builder.StoreA(Layout.Interrupts.FramePending);
        MasterSystemRomBuilder.EmitAwaitFrameInterrupt(builder);
        VBlankScroll.EmitFrameWork();
        if (uploadPalette)
        {
            PaletteWrites.EmitFrameWork();
        }

        EmitExtensionDisplayHoldRelease();
        builder.Emit(0xFB); // EI
    }

    private void EmitCellWriteDrainCall()
    {
        if (CellWriteQueue.IsUsed)
        {
            CellWriteQueue.EmitDrainCall();
        }
    }

    // vblank_cell_flush writes the queues with the interrupt held off.
    private void EmitFlushCellWrites()
    {
        builder.Emit(0xF3); // DI
        Z80FamilyMachineExtensionDispatch.Emit(machineExtensions, extensionContext, (extension, context) => extension.EmitBeforeCellFlush(context));
        EmitCellWriteDrainCall();
        builder.Emit(0xFB); // EI
    }

    private static InvalidOperationException Unsupported(string operation) =>
        new($"Target 'sms' does not support intrinsic '{operation}' yet.");
}
