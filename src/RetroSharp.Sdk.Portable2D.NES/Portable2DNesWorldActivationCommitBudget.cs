namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;

/// <summary>
/// Models and validates the worst-case NTSC VBlank cycle cost of a Portable2D NES scene-activation commit NMI.
/// </summary>
public static class Portable2DNesWorldActivationCommitBudget
{
    // Upper bounds for the emitted final NMI shape. The wrapper includes interrupt entry/return,
    // register preservation and a 64-cycle reserve over the currently emitted path so the model
    // stays above NesTestCpu observations as branch layout evolves.
    private const long NmiWrapperCycles = 117;
    // The request's load and its tests past the prepared commit's (#4956).
    private const long RequestDispatchCycles = 15;
    // 32-byte palette upload ($3F00..$3F1F: 16 B background + 16 B sprite palettes, #4570), and a cycle for each of up
    // to 31 indexed reads past a page boundary: the upload buffer is Portable2D's world_activation_upload block, which
    // lands wherever the program's other blocks leave room, with six cycles of headroom.
    private const long PaletteUploadCycles = 508 + 31 + 6;
    private const long RejectedWorldDescriptorCycles = 9;
    // The camera, packed-camera, tile-animation and pack-check state the commit zeroes, about 200
    // cycles of stores; the box queries' cell caches are cleared by the program when it maps the
    // committed world (#1729), not here.
    private const long CommittedRuntimeResetCycles = 243;
    private const long PublicationTailCycles = 46;
    // Before rendering turns on: the frame signal's consumption and the sprite DMA that publishes the emptied OAM
    // shadow (#1491), with the LDA #/STA $4014 that start it.
    private const long OamPublicationBaseCycles = 6 + 6;
    // A program that packs its worlds also points the packed camera's window at the committed world's first column.
    private const long PackedWindowStartCycles = 30;

    public static long Calculate(
        int sceneCount,
        bool packsWorlds,
        long oamDmaCycles,
        long scrollScheduleCycles)
    {
        if (sceneCount < 1)
        {
            throw new InternalCompilerError("NES scene activation commit budget requires at least one scene.");
        }

        var lastDescriptorCost = (sceneCount - 1L) * RejectedWorldDescriptorCycles;
        return NmiWrapperCycles
               + RequestDispatchCycles
               + PaletteUploadCycles
               + lastDescriptorCost
               + CommittedRuntimeResetCycles
               + (packsWorlds ? PackedWindowStartCycles : 0)
               + OamPublicationBaseCycles
               + oamDmaCycles
               + scrollScheduleCycles
               + PublicationTailCycles;
    }

    internal static void RequireFits(NesProgramValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.MapCount < 1)
        {
            return;
        }

        var cycles = Calculate(
            context.MapCount,
            context.RequiresR6,
            context.OamDmaCycles,
            context.ScrollScheduleCycles);
        if (cycles <= context.NtscVBlankCycles)
        {
            return;
        }

        throw Diagnostics.Error(
            SourceSpan.Program,
            DiagnosticCodes.TargetCapacityExceeded,
            $"NES scene activation commit requires up to {cycles} CPU cycles, but the " +
            $"{context.NtscVBlankCycles}-cycle NTSC VBlank window is the maximum. " +
            "Reduce the number of scenes.");
    }
}
