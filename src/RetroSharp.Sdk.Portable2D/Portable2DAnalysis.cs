namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// Target-neutral reading of the portable SDK 2D calls: what one call does (DrawOf, which a target asks
// at each call it emits through Sdk2DCallReader), and what a program holds, which a target plans from before it emits.
//
// Each entry point here runs the one traversal (Portable2DAnalysis.Traversal.cs) over the program; the frame-region
// summary (FrameRegions.cs) computes displayed-frame draw regions, loop wait facts and per-asset concurrency once for
// the streams (Streams.cs), hardware sprite placement (SpritePlacement.cs), sprite residency (SpriteResidency.cs) and
// frame budgets. The operand readers are in OperandReaders.cs.
public static partial class Portable2DAnalysis
{
    // The draws of the main block with every user function inlined, in program order, from every arm of the
    // program: what a program may run, which selects its runtime routines once the frontend removed the arms its
    // constant conditions decide (LanguageFrontend.RemoveConstantBranches), and which checks every arm before.
    // This flat all-arms listing does not settle loop bands or run frame-region analysis; loop banding and RS1603
    // checks run in CollectProgram over the single prepared Sdk2DFrameRegionSummary.
    public static IReadOnlyList<SpriteDraw> Collect(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options) =>
        CollectAll(mainBlock, functions, capabilities, options).Operations;

    /// <summary>
    /// Collects the portable <see cref="SpriteDraw"/> list, <see cref="SdkCameraProgram"/>,
    /// <see cref="SdkCollisionProgram"/>, and <see cref="SdkTileChangeProgram"/> in a single walk of <paramref name="mainBlock"/>.
    /// </summary>
    public static (IReadOnlyList<SpriteDraw> Operations, SdkCameraProgram Camera, SdkCollisionProgram Collision, SdkTileChangeProgram TileChanges) CollectAll(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options)
    {
        var collector = new StreamCollector(functions, capabilities, options, SharedBodyPlan.None, frameRegions: null, followsEmission: false);
        collector.WalkBlock(mainBlock);
        return (collector.Operations, collector.CameraProgram, collector.CollisionProgram, collector.TileChangeProgram);
    }

    // Collects candidate shared-body subroutine streams for SdkSharedBodies.SpriteDrawers without settling bands or
    // requiring frame-region loop facts (any candidate body that draws a sprite is immediately rejected from sharing).
    internal static IReadOnlyDictionary<string, IReadOnlyList<SpriteStreamItem>> CollectSubroutineStreams(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DCollectionOptions options)
    {
        var collector = new StreamCollector(
            functions,
            capabilities,
            options with { SkipUnreachableStatements = true },
            sharedBodies,
            frameRegions: null,
            followsEmission: true);
        collector.WalkBlock(mainBlock);
        return collector.Program.Subroutines;
    }

    // Collects a program split into a main stream plus a stream for each body the program shares, by the body's
    // name: only the arm a constant condition selects, also once an inlined call's arguments are in place, so a
    // target plans no sprite, shape or camera step for an arm it never emits, and a shared body with its storage
    // in place and its value parameters in their slots. Uses SkipUnreachableStatements: true so loop traversal
    // matches the single frame-region summary built in TargetFrontendPreparation.
    public static Sdk2DProgram CollectProgram(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DCollectionOptions options,
        Sdk2DFrameRegionSummary frameRegions,
        SdkStaticSetupPlan setup,
        SdkCameraStreamingFeatures? camera = null)
    {
        var collector = new StreamCollector(
            functions,
            capabilities,
            options with { SkipUnreachableStatements = true, WithoutScene = !setup.ShowsScene },
            sharedBodies,
            frameRegions,
            followsEmission: true);
        collector.WalkBlock(mainBlock);
        collector.RequireBands();
        Portable2DChecks.ValidateProgram(capabilities, collector.Program, camera);
        return collector.Program;
    }

    // The budgets the frames of the program can reach, evaluated over the unified frame-region summary. A sprite draw
    // costs what drawSpriteBudget says, or nothing without it.
    internal static IReadOnlyList<Sdk2DFrameBudget> CollectFrameBudgets(
        Func<SpriteDraw, Sdk2DFrameBudget>? drawSpriteBudget,
        Sdk2DCollectionOptions options,
        Sdk2DFrameRegionSummary frameRegions) =>
        frameRegions.EvaluateFrameBudgets(
            drawSpriteBudget,
            spriteId => options.ResourceDeclarations.TryResolveHandle(spriteId, out var handle) ? handle.Name : spriteId);

    /// <summary>
    /// The most hardware sprites the draws of a frame the program can reach put on one line, each draw costing what
    /// <paramref name="drawSpriteBudget"/> says: what a target asks before it settles the form of its characters
    /// (<see cref="SpriteFormPlan"/>), where <see cref="ValidateFrameBudgets"/> would refuse the program.
    /// </summary>
    public static int SpritesOnALine(Func<SpriteDraw, Sdk2DFrameBudget> drawSpriteBudget, Sdk2DCollectionOptions options, Sdk2DFrameRegionSummary frameRegions) =>
        CollectFrameBudgets(drawSpriteBudget, options, frameRegions).SelectMany(budget => budget.HardwareSpritesByScanline.Values).DefaultIfEmpty().Max();

    /// <summary>
    /// Checks every budget the frames of the program can reach against the target's capabilities, less the sprites
    /// reserved before the draws: what a target's machine extension runs once its sprite frames are placed.
    /// </summary>
    public static void ValidateFrameBudgets(
        Target2DCapabilities capabilities,
        Func<SpriteDraw, Sdk2DFrameBudget> drawSpriteBudget,
        Sdk2DCollectionOptions options,
        Sdk2DFrameRegionSummary frameRegions,
        Sdk2DReservedSprites? reserved = null)
    {
        foreach (var budget in CollectFrameBudgets(drawSpriteBudget, options, frameRegions))
        {
            Portable2DChecks.ValidateFrameBudget(capabilities, budget, reserved);
        }
    }
}
