namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed record NesSdkLowererExtensionHooks(
    Action EmitResidentRoutines,
    Action EmitFlagQueryRoutines,
    Func<bool> EmitCellFlush,
    Action EmitFrameWaitPreparation,
    Action EmitBeforeCellQueueWrite,
    Func<Action, bool> TryEmitCellWriteRoutines,
    Action EmitVBlankWork,
    Action EmitAfterVBlank,
    Action EmitPaletteRoutines)
{
    internal static readonly NesSdkLowererExtensionHooks None = new(
        static () => { },
        static () => { },
        static () => false,
        static () => { },
        static () => { },
        static _ => false,
        static () => { },
        static () => { },
        static () => { });
}

// Production and focused tests cross this same small operation seam. Feature
// partials own NES emission; the syntax compiler supplies only target operand
// and storage primitives that raw compatibility paths also require.
internal sealed partial class NesSdkOperationLowerer
{

    private readonly List<string> sharedSubroutineLabels = [];
    private readonly PrgBuilder builder;
    private readonly NesVideoProgram program;
    private readonly NesSdkLoweringContext context;
    private readonly NesPhysicalFrameScheduler frameScheduler;
    private readonly NesScrollSchedule? scrollSchedule;
    private readonly bool useFourScreenNametables;
    private readonly bool usePackedColumns;
    private readonly bool hasExtensionVBlank;
    private readonly bool playsDpcmSamples;
    private readonly byte? firstNameTableShownFlag;
    private readonly NesSdkLowererExtensionHooks extensionHooks;
    private INesScrollEmitter scrollEmitter = NoScrollEmitter.Instance;

    internal void SetScrollEmitter(INesScrollEmitter lowering) =>
        scrollEmitter = lowering ?? throw new ArgumentNullException(nameof(lowering));

    internal void RecordSharedSubroutineLabel(string label) => sharedSubroutineLabels.Add(label);

    private RuntimeIndexedFieldCursor? activeRuntimeIndexedFieldCursor;


    public NesSdkOperationLowerer(
        PrgBuilder builder,
        NesVideoProgram program,
        NesSdkLoweringContext context,
        bool useFourScreenNametables,
        bool usePackedColumns,
        bool useSequentialOamPublication)
        : this(
            builder,
            program,
            context,
            NesPhysicalFrameScheduler.Create(
                builder,
                program,
                useFourScreenNametables,
                usePackedColumns,
                useSequentialOamPublication),
            program.ScrollSchedule)
    {
    }

    internal NesSdkOperationLowerer(
        PrgBuilder builder,
        NesVideoProgram program,
        NesSdkLoweringContext context,
        NesPhysicalFrameScheduler frameScheduler,
        NesScrollSchedule? scrollSchedule,
        bool hasExtensionVBlank = false,
        NesSdkLowererExtensionHooks? extensionHooks = null,
        byte? firstNameTableShownFlag = null,
        bool playsDpcmSamples = false)
    {
        ArgumentNullException.ThrowIfNull(frameScheduler);
        this.builder = builder;
        this.program = program;
        this.context = context;
        this.frameScheduler = frameScheduler;
        this.scrollSchedule = scrollSchedule;
        useFourScreenNametables = frameScheduler.UseFourScreenNametables;
        usePackedColumns = frameScheduler.UsesPackedColumns;
        this.hasExtensionVBlank = hasExtensionVBlank;
        this.firstNameTableShownFlag = firstNameTableShownFlag;
        this.playsDpcmSamples = playsDpcmSamples;
        this.extensionHooks = extensionHooks ?? NesSdkLowererExtensionHooks.None;
    }

    internal byte PpuControlBase => PpuControlBaseFor(program, usePackedColumns, frameScheduler.UsesFrameSignal, hasExtensionVBlank);

    internal static byte PpuControlBaseFor(NesVideoProgram program, bool usePackedColumns, bool usesFrameSignal, bool hasExtensionVBlank = false) =>
        usePackedColumns || usesFrameSignal || program.ScrollSchedule is not null || hasExtensionVBlank ? (byte)0x88 : (byte)0x08;

    internal void EmitVideoSafeTransfer(NesVideoSafeTransfer transfer)
    {
        switch (transfer)
        {
            case NesVideoSafeTransfer.RenderingHoldRelease:
                EmitRenderingHoldRelease();
                break;
            case NesVideoSafeTransfer.PublishVBlankScroll:
                EmitWriteVBlankScroll(scrollSchedule, frameWrite: true);
                break;
            case NesVideoSafeTransfer.ExtensionWork:
                extensionHooks.EmitVBlankWork();
                break;
            case NesVideoSafeTransfer.TilemapDrain:
                EmitTilemapDrainCall();
                break;
            case NesVideoSafeTransfer.PaletteWrites:
                EmitPaletteWriteJobCall();
                break;
            default:
                throw new InternalCompilerError($"Unsupported NES video-safe transfer {transfer.GetType().Name}.");
        }
    }

    public void EmitWaitFrame()
    {
        extensionHooks.EmitFrameWaitPreparation();
        frameScheduler.EmitFrameBoundary(this);
        extensionHooks.EmitAfterVBlank();
    }

    internal void EmitSdkByteExpressionToA(SdkByteExpression expression)
    {
        switch (KnownArgument.Read(expression))
        {
            case SdkByteExpression.Constant constant:
                builder.LoadAImmediate(constant.Value);
                break;
            case SdkByteExpression.Variable variable:
                EmitSdkStorageLocationToA(variable.Location);
                break;
            default:
                throw new InternalCompilerError($"The SDK byte expression '{expression.GetType().Name}' has no lowering.");
        }
    }

    internal void EmitSdkWordExpressionToA(SdkWordExpression expression, bool highByte)
    {
        switch (KnownArgument.Read(expression))
        {
            case SdkWordExpression.Constant constant:
                builder.LoadAImmediate(highByte ? (constant.Value >> 8) & 0xFF : constant.Value & 0xFF);
                break;
            case SdkWordExpression.Variable { ByteExtension: SdkWordByteExtension.Zero } when highByte:
                builder.LoadAImmediate(0);
                break;
            case SdkWordExpression.Variable { ByteExtension: SdkWordByteExtension.Sign } variable when highByte:
                var nonnegativeLabel = builder.CreateLabel("sdk_i8_nonnegative");
                var endLabel = builder.CreateLabel("sdk_i8_high_end");
                EmitSdkWordStorageLocationToA(variable.Location, highByte: false);
                builder.CompareImmediate(128);
                builder.BranchRelative(0x90, nonnegativeLabel);
                builder.LoadAImmediate(255);
                builder.JumpAbsolute(endLabel);
                builder.Label(nonnegativeLabel);
                builder.LoadAImmediate(0);
                builder.Label(endLabel);
                break;
            case SdkWordExpression.Variable variable:
                EmitSdkWordStorageLocationToA(variable.Location, highByte);
                break;
            default:
                throw new InternalCompilerError($"The SDK word expression '{expression.GetType().Name}' has no lowering.");
        }
    }

    private void EmitSdkWordStorageLocationToA(SdkStorageLocation location, bool highByte)
    {
        if (!highByte)
        {
            EmitSdkStorageLocationToA(location);
            return;
        }

        var type = VariableStorageType(location);
        if (!IsWordBackedType(type))
        {
            builder.LoadAImmediate(0);
            return;
        }

        if (location.RuntimeAccess is { } runtime)
        {
            EmitRuntimeMemberIndexToX(runtime.BaseName, runtime.Index);
            builder.LoadAIndexedX(HighAddress(VariableAddress(location)));
            return;
        }

        builder.LoadA(HighAddress(VariableAddress(location)));
    }

    internal void HoldIndexInX(string baseName, SdkByteExpression index) =>
        activeRuntimeIndexedFieldCursor = new RuntimeIndexedFieldCursor(baseName, index);

    internal void ReleaseIndexInX() => activeRuntimeIndexedFieldCursor = null;

    private void EmitSdkStorageLocationToA(SdkStorageLocation location)
    {
        if (location.RuntimeAccess is { } runtime)
        {
            if (activeRuntimeIndexedFieldCursor is not { } cursor
                || cursor.BaseName != runtime.BaseName
                || cursor.Index != runtime.Index)
            {
                EmitRuntimeMemberIndexToX(runtime.BaseName, runtime.Index);
            }

            builder.LoadAIndexedX(VariableAddress(location));
        }
        else
        {
            builder.LoadA(VariableAddress(location));
        }
    }

    // Scroll and nametable work requested by the video extension.
    internal void EmitScrollInitialization()
    {
        scrollEmitter.EmitScrollInitialization();
        if (program.SetsVBlankScroll && !frameScheduler.ExtensionWritesScroll)
        {
            builder.LoadAImmediate(PpuControlBase);
            builder.StoreAAbsolute(NesRuntimeMemoryLayout.VBlankScroll.Control);
        }
    }

    /// <summary>
    /// The CPU cycles the rendering hold adds to a vertical blank's fixed work: its test on every frame, and on the
    /// frame that shows the screen written with rendering off its clear and the write that turns rendering on.
    /// </summary>
    internal const long RenderingHoldReleaseCycles = 3 + 2 + 2 + 3 + 2 + 4;

    /// <summary>
    /// At the top of the frame boundary's vertical blank, before its writes, in a program whose frame boundary publishes
    /// a held screen: rendering on again, when the frame wait that wrote the name tables left it off for this frame's
    /// picture (<see cref="INesHardwarePrimitives.EmitHoldRenderingOff"/>).
    /// </summary>
    private void EmitRenderingHoldRelease()
    {
        if (!frameScheduler.ReleasesRendering)
        {
            return;
        }

        var shown = builder.CreateLabel("nes_rendering_hold_released");
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.RenderingHold.Held);
        builder.BranchRelative(0xF0, shown); // BEQ
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.RenderingHold.Held);
        NesScrollSchedule.EmitRenderingOnMaskToA(builder, scrollSchedule);
        builder.StoreAAbsolute(0x2001);
        if (scrollSchedule is { HidesTop: true, PageMayCoverRows: true })
        {
            // Rendering is now on for this frame's scroll write, even when the previous picture had no split interrupt.
            builder.StoreAAbsolute(NesRuntimeMemoryLayout.ScrollSplit.Rendered);
        }

        builder.Label(shown);
    }

    // Publishes the vblank_scroll_set shadow without overwriting it while the first name table shows from its corner, a
    // held screen's (#4818), as the extension's flag says (NesMachineExtension.FirstNameTableShownFlag).
    private void EmitWriteVBlankScroll(NesScrollSchedule? schedule, bool frameWrite = false)
    {
        if (frameScheduler.ReleasesRendering)
        {
            var shown = firstNameTableShownFlag
                ?? throw new InternalCompilerError("The NES frame publishes a page, but no extension gave the first name table's shown flag.");
            var restore = builder.CreateLabel("nes_vblank_scroll_restore");
            var done = builder.CreateLabel("nes_vblank_scroll_done");
            builder.LoadAZeroPage(shown);
            builder.BranchRelative(0xF0, restore); // BEQ: showing background, write shadow scroll
            NesFixedRuntimeEmitter.EmitCornerScroll(builder, PpuControlBase);
            schedule?.EmitArm(builder, keepsScroll: false, frameWrite);
            builder.JumpAbsolute(done);
            builder.Label(restore);
            NesFixedRuntimeEmitter.EmitWriteShownScroll(builder, schedule, frameWrite);
            builder.Label(done);
            return;
        }

        NesFixedRuntimeEmitter.EmitWriteShownScroll(builder, schedule, frameWrite);
    }

    internal void EmitInitialScroll() => scrollEmitter.EmitInitialScroll();


    private readonly record struct RuntimeIndexedFieldCursor(string BaseName, SdkByteExpression Index);

    private void EmitExpressionToA(ExpressionSyntax expression) => context.EmitExpressionToA(expression);

    private string VariableStorageType(SdkStorageLocation location) => context.VariableStorageType(location);

    private ushort VariableAddress(SdkStorageLocation location) => context.VariableAddress(location);

    private void EmitRuntimeMemberIndexToX(string baseName, SdkByteExpression index) =>
        context.EmitRuntimeMemberIndexToX(baseName, index);

    private static ushort HighAddress(ushort lowAddress) => checked((ushort)(lowAddress + 1));

    private static bool IsWordBackedType(string type) => type is "i16" or "u16";

    internal bool IsWordStorage(SdkStorageLocation location) => IsWordBackedType(VariableStorageType(location));

    internal IReadOnlyList<string> SharedSubroutineLabels => sharedSubroutineLabels;

    internal void EmitReferencedSubroutines()
    {
        extensionHooks.EmitResidentRoutines();

        // Cell-redraw and tile-change routines precede flag queries so they reference the packed world's collision lookup (#1504).
        extensionHooks.EmitFlagQueryRoutines();
        EmitTilemapWriteRoutines();
        builder.MeasureResidentRoutines("palette write routines", EmitPaletteWriteRoutines);
        extensionHooks.EmitPaletteRoutines();
        builder.MeasureResidentRoutines("scroll and packed-column routines", () => scrollEmitter.EmitColumnLeadAndRequestSubroutines());
        builder.MeasureResidentRoutines("scroll and packed-column routines", () => scrollEmitter.EmitColumnAndScrollRoutines());
    }
}
