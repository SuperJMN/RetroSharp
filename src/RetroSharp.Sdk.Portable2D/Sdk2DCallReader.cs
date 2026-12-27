namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What the SDK 2D calls a target emits are read with, by the library's extension of the target (the Game Boy and the Master System) or by
/// the target itself: <see cref="ReadDraw"/> gives the operation of a call from the call being emitted, where an expanded helper's arguments are already in place, by the reading the frontend's
/// walk of the program does (<see cref="Portable2DAnalysis"/>). Nothing is taken by position, so a call a target
/// never emits is never read, and one it emits where another walk would not look is read all the same.
/// <para>
/// A sprite draw also takes the band of the <c>for</c> loops it is emitted in, which the emitter tells as it enters
/// and leaves each loop and each helper it expands where the call stands. A body the program shares never draws
/// (<see cref="SdkSharedBodies"/>) and is emitted after the main block, outside every loop.
/// </para>
/// <para>
/// An operation carries the site of its call (<see cref="SpriteDraw.Site"/>),
/// by which a target reads what whole-program plans (<see cref="SpritePlacementPlan"/>, <see cref="SdkCameraInit"/>)
/// decide for that call; the helpers the emitter tells it of name it. There is one reader for each
/// pass the program is emitted in.
/// </para>
/// </summary>
public sealed class Sdk2DCallReader(
    ProgramFunctions functions,
    Sdk2DFrameRegionSummary frameRegions,
    Sdk2DCollectionOptions options)
{
    private readonly Portable2DAnalysis.DrawLoops loops = new(functions.Effects);
    private readonly Dictionary<int, Portable2DAnalysis.LoopDrawFacts> loopFacts = [];
    private readonly Stack<object> enclosing = [];
    private readonly Sdk2DCallSites sites = new();

    public SdkTileChangeOperation ReadTileChange(FunctionCall call)
    {
        var resolved = TargetIntrinsicResolver.ResolveCall(functions[call.Name], call, options.TargetIntrinsics!, resourceDeclarations: options.ResourceDeclarations);
        SdkCallReader.RequireArity(call, resolved.Descriptor.Arity);
        return Portable2DAnalysis.ReadTileChangeOperation(resolved, call, Site(call));
    }

    public SdkCollisionOperation ReadCollision(FunctionCall call)
    {
        var intrinsics = options.TargetIntrinsics!;
        var resolved = TargetIntrinsicResolver.ResolveCall(functions[call.Name], call, intrinsics, resourceDeclarations: options.ResourceDeclarations);
        return Portable2DAnalysis.ReadCollisionOperation(resolved, call, functions, intrinsics, options.ResourceDeclarations, Site(call));
    }

    /// <summary>The operation of <paramref name="call"/>, an SDK 2D call that produces one.</summary>
    public SpriteDraw ReadDraw(FunctionCall call)
    {
        var draw = Portable2DAnalysis.DrawOf(call, sites.Of(call), functions, options)
            ?? throw new InternalCompilerError($"SDK call '{call.Name}' is not a sprite draw.");

        var placed = loops.Place(draw with { Site = sites.ForDraw(call.Span) });
        if (placed.Band is not { } band)
        {
            return placed;
        }

        if (!loopFacts.TryGetValue(band.Loop, out var facts))
        {
            throw new InternalCompilerError($"Frame-region summary has no loop facts for sprite draw '{draw.SpriteId}' at {placed.Site}.");
        }

        return placed with { Band = facts.Settle(band) };
    }

    /// <summary>The emitter starts the body of <paramref name="loop"/>, whose draws take its band.</summary>
    public void EnterLoop(ForSyntax loop)
    {
        var (id, _, _) = loops.Enter(loop);
        if (frameRegions.TryGetLoopFacts(sites.Loop(loop), out var facts))
        {
            loopFacts[id] = facts;
        }
    }

    public void LeaveLoop() => loops.Leave();

    /// <summary>The site of <paramref name="call"/>, a call of the statement the emitter is emitting.</summary>
    public Sdk2DCallSite Site(FunctionCall call) => sites.Of(call);

    /// <summary>The emitter expands <paramref name="function"/> where <paramref name="call"/> stands: an array element's method owns the band of its draws.</summary>
    public void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
    {
        enclosing.Push(loops.Save());
        loops.EnterExpandedCall(call, function);
        sites.EnterExpandedCall(call);
    }

    public void LeaveExpandedCall()
    {
        sites.Leave();
        loops.Restore(enclosing.Pop());
    }
}
