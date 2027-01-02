namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

internal abstract record NesVideoSafeTransfer
{
    // The queue of run-time tilemap_set writes (#1806), first in the vertical blank of every gameplay boundary.
    internal sealed record TilemapDrain : NesVideoSafeTransfer;

    // The palette bytes vblank_palette_write changed (#4825), right after the tilemap_set writes.
    internal sealed record PaletteWrites : NesVideoSafeTransfer;

    internal sealed record ExtensionWork : NesVideoSafeTransfer;

    // Rendering on again at the top of the vertical blank, when a frame wait that wrote the name tables with rendering
    // off held it off for this frame's picture (INesHardwarePrimitives.EmitHoldRenderingOff, #3747).
    internal sealed record RenderingHoldRelease : NesVideoSafeTransfer;

    // The shown scroll set by vblank_scroll_set when no other transfer writes the scroll (#4818).
    internal sealed record PublishVBlankScroll : NesVideoSafeTransfer;
}

internal sealed class NesPhysicalFrameScheduler
{
    private const string CpuWorkTarget = "nes";
    private const string CpuWorkUnit = "cpu-cycles";
    private const long SpriteDmaLowerCycles = 513;
    private const long SpriteDmaUpperCycles = 514;
    private const string SpriteDmaCalibration = "NesTestCpu.SpriteDma/v1";
    private const string TargetStructArrayAddressContributor = "target.struct-array-address";
    private static readonly SdkCpuWorkUnknown[] TargetSpecificUnknowns =
    [
        new(
            TargetStructArrayAddressContributor,
            "Target-owned struct-array address details must be composed below owning phase descriptors before charging."),
    ];

    private const ushort OamDmaAddress = 0x4014;
    internal const string FrameSignalNmiHandlerLabel = "nes_frame_signal_nmi_handler";
    internal const string CodeBankedProfileName = "nes-mmc3-tvrom-codebank-v1";
    private readonly PrgBuilder builder;
    private readonly NesFramePlan plan;
    private readonly NesOamPublicationSchedule? oamPublicationSchedule;
    private readonly bool releasesBootHold;
    private readonly bool switchesObjectBanks;
    private NesPackedColumnCommit? packedColumnCommit;
    private long? uploadColumnCycles;

    /// <summary>Extension callback that releases any unclaimed boot display hold at the top of VBlank.</summary>
    internal Action? EmitBootHoldRelease { get; set; }

    internal NesOamHold? OamHold { get; set; }

    internal NesPhysicalFrameScheduler(PrgBuilder builder, NesFramePlan plan)
        : this(builder, plan, releasesBootHold: false, switchesObjectBanks: false)
    {
    }

    private NesPhysicalFrameScheduler(
        PrgBuilder builder,
        NesFramePlan plan,
        bool releasesBootHold,
        bool switchesObjectBanks)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(plan);
        this.builder = builder;
        this.plan = plan;
        this.releasesBootHold = releasesBootHold;
        this.switchesObjectBanks = switchesObjectBanks;
        if (plan.UseSequentialOamPublication && plan.PublishesOam)
        {
            oamPublicationSchedule = NesOamPublicationSchedule.Create(
                NesRuntimeMemoryLayout.Sprite.OamShadow,
                plan.RetainedOamByteCount);
        }
    }

    internal static NesPhysicalFrameScheduler Create(
        PrgBuilder builder,
        NesVideoProgram program,
        NesCartridgeLayout layout,
        bool usesPackedColumns,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null) =>
        new(
            builder,
            NesFramePlan.Create(program, layout, usesPackedColumns, machineExtensions),
            program.BootHoldsRendering,
            program.SwitchesObjectBanks);

    internal static NesPhysicalFrameScheduler Create(
        PrgBuilder builder,
        NesVideoProgram program,
        bool useFourScreenNametables,
        bool usesPackedColumns,
        bool useSequentialOamPublication,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null) =>
        Create(
            builder,
            program,
            useFourScreenNametables || usesPackedColumns ? "nes-mmc3-tvrom-v1" : "nes-mapper-0-current",
            useFourScreenNametables,
            usesPackedColumns,
            useSequentialOamPublication,
            machineExtensions);

    internal static NesPhysicalFrameScheduler Create(
        PrgBuilder builder,
        NesVideoProgram program,
        string cartridgeProfile,
        bool useFourScreenNametables,
        bool usesPackedColumns,
        bool useSequentialOamPublication,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null) =>
        new(
            builder,
            NesFramePlan.Create(
                program,
                cartridgeProfile,
                useFourScreenNametables,
                usesPackedColumns,
                useSequentialOamPublication,
                machineExtensions),
            program.BootHoldsRendering,
            program.SwitchesObjectBanks);

    internal SdkCpuWorkReport CreateCpuWorkReport()
    {
        IReadOnlyList<SdkCpuWorkContributor> contributors = oamPublicationSchedule is null && plan.PublishesOam
            ?
            [
                SdkCpuWorkContributor.Create(
                    SdkCpuWorkContributorIds.SpritePublishTransfer,
                    SdkCpuWorkContributorCategories.TargetRuntime,
                    "one retained sprite publication transfer",
                    count: 1,
                    unitLower: SpriteDmaLowerCycles,
                    unitUpper: SpriteDmaUpperCycles,
                    calibration: SpriteDmaCalibration,
                    detailOf: SdkCpuWorkContributorIds.SpritePublish),
            ]
            : [];
        var report = SdkCpuWorkReportFactory.Create(
            CpuWorkTarget,
            plan.CartridgeProfile,
            CpuWorkUnit,
            plan.Windows.Single(window => window.Id == SdkCpuWorkWindowIds.Frame).Capacity,
            contributors,
            plan.Work.Unknowns,
            TargetSpecificUnknowns);
        if (oamPublicationSchedule is not null)
        {
            report = SdkCpuWorkReport.Create(
                report.Target,
                report.Profile,
                report.Unit,
                report.FrameWindow,
                report.Contributors.Append(SdkCpuWorkContributor.Create(
                    SdkCpuWorkContributorIds.SpritePublish,
                    SdkCpuWorkContributorCategories.TargetRuntime,
                    "one sequential retained OAM publication prefix",
                    count: 1,
                    unitLower: oamPublicationSchedule.CpuCycles,
                    unitUpper: oamPublicationSchedule.CpuCycles,
                    calibration: "NesOamPublicationSchedule/v1")),
                report.Unknowns.Where(unknown => unknown.Id != SdkCpuWorkContributorIds.SpritePublish));
        }

        return plan.ProjectCpuWork(report, packedColumnCommit, UploadColumnCyclesOrThrow());
    }

    internal string SelectedProfile => plan.CartridgeProfile;

    internal bool UsesPackedColumns => plan.UsesPackedColumns;

    internal bool UsesFrameSignal => plan.WaitsForFrames;

    internal bool UseFourScreenNametables => plan.UseFourScreenNametables;

    internal bool ReleasesRendering => plan.Work.ReleasesRendering;

    internal bool PublishesVBlankScroll => plan.PublishesVBlankScroll;

    internal bool PublishesScroll => PublishesVBlankScroll || plan.Work.WritesScroll;

    internal bool ExtensionWritesScroll => plan.Work.WritesScroll;

    internal bool DrainsCells => plan.DrainsCells;

    internal bool UploadsPalette => plan.UploadsPalette;

    // Explicit transfers wait directly. Only vblank_wait runs the automatic queues and extension work.
    internal void EmitFrameBoundary(NesSdkOperationLowerer? frameEmitter = null)
    {
        EmitAwaitVerticalBlank();
        frameEmitter?.EmitVideoSafeTransfer(new NesVideoSafeTransfer.RenderingHoldRelease());
        frameEmitter?.EmitVideoSafeTransfer(new NesVideoSafeTransfer.TilemapDrain());
        frameEmitter?.EmitVideoSafeTransfer(new NesVideoSafeTransfer.PaletteWrites());
        frameEmitter?.EmitVideoSafeTransfer(new NesVideoSafeTransfer.ExtensionWork());
        if (PublishesVBlankScroll && !ExtensionWritesScroll)
        {
            frameEmitter?.EmitVideoSafeTransfer(new NesVideoSafeTransfer.PublishVBlankScroll());
        }

        EmitRetainedOamWork();
    }

    internal void EmitAwaitVerticalBlank(bool releasesBootHold = true)
    {
        if (plan.UsesPackedColumns || UsesFrameSignal)
        {
            EmitAwaitFrameSignal(builder);
        }
        else
        {
            var clearLabel = builder.CreateLabel("vblank_clear");
            var setLabel = builder.CreateLabel("vblank");
            builder.Label(clearLabel);
            builder.Emit(0x2C, 0x02, 0x20);
            builder.BranchRelative(0x30, clearLabel);
            builder.Label(setLabel);
            builder.Emit(0x2C, 0x02, 0x20);
            builder.BranchRelative(0x10, setLabel);
        }

        if (this.releasesBootHold && releasesBootHold)
        {
            EmitBootHoldRelease?.Invoke();
        }
    }

    internal static void EmitAwaitFrameSignal(PrgBuilder builder)
    {
        EmitConsumeFrameSignal(builder);
        var freshFrame = builder.CreateLabel("nes_await_fresh_nmi");
        builder.Label(freshFrame);
        builder.LoadAAbsolute(NesRuntimeMemoryLayout.Interrupts.FramePending);
        builder.BranchRelative(0xF0, freshFrame); // BEQ
    }

    internal static void EmitConsumeFrameSignal(PrgBuilder builder)
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.Interrupts.FramePending);
    }

    internal static void EmitOamDma(PrgBuilder builder)
    {
        builder.LoadAImmediate((NesRuntimeMemoryLayout.Sprite.OamShadow >> 8) & 0xFF);
        builder.StoreAAbsolute(OamDmaAddress);
    }

    internal NesVideoSafeSharing VideoSafeSharing(NesPackedColumnCommit commit) =>
        plan.VideoSafeSharing(commit);

    internal void RequirePackedColumnBandBudget(NesPackedColumnCommit commit, string configurationDescription)
    {
        plan.RequireVideoSafeBudget(commit, configurationDescription);
        if (packedColumnCommit is { } known && known != commit)
        {
            throw new InternalCompilerError($"NES packed column commit was configured inconsistently: {known} versus {commit}.");
        }

        packedColumnCommit = commit;
    }

    internal void RequireRawColumnCommitBudget(long cycles, int rows, int attributeRows, string configurationDescription) =>
        plan.RequireVideoSafeBudget(cycles, rows, attributeRows, configurationDescription);

    internal void ConfigureColumnUploadBudget(long cycles)
    {
        plan.RequireColumnUploadBudget(cycles);
        uploadColumnCycles = cycles;
    }

    private long? UploadColumnCyclesOrThrow() =>
        plan.Work.Column is null ? null
        : uploadColumnCycles ?? throw new InternalCompilerError("The band's column cycle cost was not configured before querying the frame scheduler.");

    internal void EmitOamShadowClear()
    {
        if (plan.UseSequentialOamPublication)
        {
            var clearLabel = builder.CreateLabel("oam_clear");
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(0x2003);
            builder.LoadAImmediate(0xFF);
            builder.LoadXImmediate(0);
            builder.Label(clearLabel);
            builder.StoreAAbsoluteX(NesRuntimeMemoryLayout.Sprite.OamShadow);
            builder.StoreAAbsolute(0x2004);
            builder.IncrementX();
            builder.BranchRelative(0xD0, clearLabel);
            return;
        }

        EmitOamShadowReset();
        EmitOamDma(builder);
    }

    private void EmitUnlessUploadPending(Action emitOamWork)
    {
        ArgumentNullException.ThrowIfNull(emitOamWork);
        if (OamHold is not { } hold)
        {
            emitOamWork();
            return;
        }

        var done = builder.CreateLabel("nes_transfer_holds_oam");
        builder.LoadAAbsolute(hold.Address);
        builder.CompareImmediate(hold.Released);
        builder.JumpIf(0xD0, done); // BNE: the pending transfer owns shadow OAM.
        emitOamWork();
        builder.Label(done);
    }

    internal void EmitFrameSignalNmiHandler(NesScrollSchedule? schedule, Action? emitNmiWork = null)
    {
        builder.Label(FrameSignalNmiHandlerLabel);
        builder.Enter(FrameSignalNmiHandlerLabel); // named by a hardware vector
        builder.PushA();
        if (emitNmiWork is not null)
        {
            builder.TransferXToA();
            builder.PushA();
            builder.TransferYToA();
            builder.PushA();
        }

        if (schedule is not null)
        {
            schedule.EmitRestore(builder);
            schedule.EmitArm(builder, keepsScroll: false, showsStaged: false);
        }

        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.Interrupts.FramePending);
        emitNmiWork?.Invoke();
        if (emitNmiWork is not null)
        {
            builder.PullA();
            builder.TransferAToY();
            builder.PullA();
            builder.TransferAToX();
        }

        builder.PullA();
        builder.Emit(0x40);
    }

    private void EmitRetainedOamWork()
    {
        if (!plan.PublishesOam)
        {
            return;
        }

        EmitUnlessUploadPending(() =>
        {
            EmitOamPublication();
            EmitObjectBankSwitch();
            if (plan.Work.HideAfterPublication > 0)
            {
                EmitReservedSpriteHide();
            }
        });
    }

    private void EmitObjectBankSwitch()
    {
        if (!switchesObjectBanks)
        {
            return;
        }

        builder.LoadAImmediate(NesFixedRuntimeEmitter.Mmc3ChrInversion); // R0 (0) | Mmc3ChrInversion
        builder.StoreAAbsolute(0x8000);
        builder.LoadAAbsolute(NesRuntimeMemoryLayout.Banking.Mmc3R0Shadow);
        builder.StoreAAbsolute(0x8001);
    }

    private void EmitReservedSpriteHide()
    {
        var loop = builder.CreateLabel("oam_hide_reserved");
        builder.LoadAImmediate(0xFF);
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.StoreAAbsoluteX(NesRuntimeMemoryLayout.Sprite.OamShadow);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.CompareXImmediate(plan.Work.HideAfterPublication * 4 % 256);
        builder.BranchRelative(0xD0, loop);
    }

    private void EmitOamPublication()
    {
        if (oamPublicationSchedule is null)
        {
            EmitOamDma(builder);
            return;
        }

        oamPublicationSchedule.Emit(builder);
    }

    internal void EmitOamShadowReset()
    {
        var clearLabel = builder.CreateLabel("oam_shadow_reset");
        builder.LoadAImmediate(0xFF);
        builder.LoadXImmediate(0);
        builder.Label(clearLabel);
        builder.StoreAAbsoluteX(NesRuntimeMemoryLayout.Sprite.OamShadow);
        builder.IncrementX();
        builder.BranchRelative(0xD0, clearLabel);
    }
}
