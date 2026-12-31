namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Whole-program hardware sprite placement computed once before code emission for every target (#4563): maps each
/// reachable logical sprite draw site (<see cref="Sdk2DCallSite"/>) to its <see cref="SpriteDrawPlan"/>, sharing
/// hardware sprites across mutually exclusive <c>if/else</c> arms.
/// <para>
/// Multi-pass counted loops (<c>for</c> loops that do not wait for a frame on every pass, ADR 0014) inspect every
/// mutually exclusive arm of their body before allocating bands, so shared bands take the largest arm's piece count
/// regardless of arm order (#4544). Targets whose draws take sprite table entries at run time keyed by each pass's
/// first reserved sprite (<see cref="namesPassesByFirstSprite"/>; Game Boy, Master System, Game Gear, #4516) keep
/// one stride for all passes starting at the same hardware sprite.
/// </para>
/// </summary>
public sealed class SpritePlacementPlan
{
    /// <summary>An empty placement plan for programs or lowerers that draw no sprites.</summary>
    public static SpritePlacementPlan Empty { get; } = new(
        maxEnd: 0,
        draws: new Dictionary<Sdk2DCallSite, SpriteDrawPlan>());

    internal SpritePlacementPlan(
        int maxEnd,
        IReadOnlyDictionary<Sdk2DCallSite, SpriteDrawPlan> draws)
    {
        MaxEnd = maxEnd;
        Draws = draws;
    }

    /// <summary>The peak hardware sprite reservation end across the whole program (at least <see cref="SpriteDrawTarget.Reserved"/>'s count).</summary>
    public int MaxEnd { get; }

    /// <summary>The hardware sprite placement for every reachable logical sprite draw site.</summary>
    public IReadOnlyDictionary<Sdk2DCallSite, SpriteDrawPlan> Draws { get; }

    /// <summary>The planned slot assignment for the logical sprite draw emitted at <paramref name="site"/>.</summary>
    public SpriteDrawPlan ForDraw(Sdk2DCallSite site) =>
        Draws.TryGetValue(site, out var plan)
            ? plan
            : throw new InternalCompilerError($"Hardware sprite placement plan has no entry for the emitted {SpriteDrawPlan.Call} site.");

    /// <summary>
    /// Computes the hardware sprite placement plan for <paramref name="mainBlock"/> in one traversal of the program.
    /// Rejects out-of-range constant frame indices and programs whose final placement exceeds <see cref="SpriteDrawTarget.HardwareSprites"/>.
    /// </summary>
    public static SpritePlacementPlan Create(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DCollectionOptions options,
        SpriteDrawTarget target,
        Func<string, SpriteDrawArt> spriteAsset,
        Sdk2DFrameRegionSummary frameRegions,
        bool namesPassesByFirstSprite = false) =>
        Portable2DAnalysis.PlanSprites(
            mainBlock,
            functions,
            capabilities,
            sharedBodies,
            options,
            target,
            spriteAsset,
            namesPassesByFirstSprite,
            frameRegions);

    /// <summary>
    /// The hardware sprites the program's draws take together with the art <paramref name="spriteAsset"/> gives, more
    /// than the target has or not: what a target asks before it settles the form of its characters
    /// (<see cref="SpriteFormPlan"/>), where <see cref="Create"/> would refuse the program.
    /// </summary>
    public static int SpritesTaken(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DCollectionOptions options,
        SpriteDrawTarget target,
        Func<string, SpriteDrawArt> spriteAsset,
        Sdk2DFrameRegionSummary frameRegions) =>
        Portable2DAnalysis.PlanSprites(mainBlock, functions, capabilities, sharedBodies, options, target, spriteAsset, false, frameRegions, checksTable: false).MaxEnd;
}
