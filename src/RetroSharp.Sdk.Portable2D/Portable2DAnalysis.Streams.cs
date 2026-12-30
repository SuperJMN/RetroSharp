namespace RetroSharp.Sdk.Portable2D;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// The operations a program holds, body by body, for what a target plans from the program whole: the walk visits each
// statement once, in program order, and the operations it reads go to the stream of the code that runs them, the main
// block or a function emitted as a shared subroutine. No target emits from these streams: it reads each call it emits
// (Sdk2DCallReader).
public static partial class Portable2DAnalysis
{
    private sealed class StreamCollector : Traversal
    {
        private readonly SharedBodyPlan sharedBodies;
        private readonly Sdk2DFrameRegionSummary? frameRegions;
        private readonly List<SpriteStreamItem> mainItems = [];
        private readonly Dictionary<string, IReadOnlyList<SpriteStreamItem>> subroutineStreams = [];
        private readonly List<SdkCameraStreamItem> mainCameraItems = [];
        private readonly Dictionary<string, IReadOnlyList<SdkCameraStreamItem>> subroutineCameraStreams = new(StringComparer.Ordinal);
        private readonly List<SdkCollisionStreamItem> mainCollisionItems = [];
        private readonly Dictionary<string, IReadOnlyList<SdkCollisionStreamItem>> subroutineCollisionStreams = new(StringComparer.Ordinal);
        private readonly List<SdkTileChangeStreamItem> mainTileChangeItems = [];
        private readonly List<ResolvedTargetIntrinsicCall> poses = [];
        private readonly Dictionary<string, IReadOnlyList<SdkTileChangeStreamItem>> subroutineTileChangeStreams = new(StringComparer.Ordinal);
        // The `for` loops around the statement being collected, which band its draws (DrawLoops); a loop that
        // does not wait for a frame then rejects, once walked, any draw of its body that its own band does not
        // serve (RejectDrawsWithoutBandOfTheirPass).
        private readonly DrawLoops loops;
        // Loops that run once, which add no pass for a band to tell apart, and loops that never run.
        private readonly HashSet<int> onePassLoops = [];
        private readonly HashSet<int> loopsThatNeverRun = [];
        // The draws no band of their pass serves, in the order the walk found them: a program that holds one does
        // not build (RequireBands).
        private readonly List<CompilerDiagnosticException> drawsWithoutBand = [];
        private List<SpriteStreamItem> currentItems;
        private List<SdkCameraStreamItem> currentCameraItems;
        private List<SdkCollisionStreamItem> currentCollisionItems;
        private List<SdkTileChangeStreamItem> currentTileChangeItems;
        private string? activeSharedBody;

        public StreamCollector(
            ProgramFunctions functions,
            Target2DCapabilities capabilities,
            Sdk2DCollectionOptions options,
            SharedBodyPlan sharedBodies,
            Sdk2DFrameRegionSummary? frameRegions,
            bool followsEmission)
            : base(functions, capabilities, options, followsEmission)
        {
            this.sharedBodies = sharedBodies;
            this.frameRegions = frameRegions;
            loops = new DrawLoops(functions.Effects);
            currentItems = mainItems;
            currentCameraItems = mainCameraItems;
            currentCollisionItems = mainCollisionItems;
            currentTileChangeItems = mainTileChangeItems;
        }

        // Flat operation list for the legacy inline-expanded path. Only valid when
        // no function is subroutined (every item is an Op).
        public IReadOnlyList<SpriteDraw> Operations => FlattenOps(mainItems);

        public SdkCameraProgram CameraProgram => new(mainCameraItems, subroutineCameraStreams);

        public SdkCollisionProgram CollisionProgram => new(mainCollisionItems, subroutineCollisionStreams);

        public SdkTileChangeProgram TileChangeProgram => new(mainTileChangeItems, subroutineTileChangeStreams);

        public Sdk2DProgram Program => new(mainItems, subroutineStreams, CameraProgram, CollisionProgram, TileChangeProgram) { Poses = poses };

        // Refuses the program when a draw of it has no band of its pass.
        public void RequireBands()
        {
            if (drawsWithoutBand.Count > 0)
            {
                throw drawsWithoutBand[0];
            }
        }

        private static IReadOnlyList<SpriteDraw> FlattenOps(IReadOnlyList<SpriteStreamItem> items)
        {
            var ops = new List<SpriteDraw>(items.Count);
            foreach (var item in items)
            {
                if (item is not SpriteStreamItem.Op op)
                {
                    throw new InternalCompilerError("Cannot flatten an SDK stream that contains subroutine calls.");
                }

                ops.Add(op.Operation);
            }

            return ops;
        }

        // A draw records the loops around it, and the band of the one that encloses it.
        protected override void VisitDraw(SpriteDraw operation) =>
            currentItems.Add(new SpriteStreamItem.Op(loops.Place(operation)));

        protected override void CameraOperation(SdkCameraOperation operation) =>
            currentCameraItems.Add(new SdkCameraStreamItem.Op(operation));

        protected override void CollisionOperation(SdkCollisionOperation operation) =>
            currentCollisionItems.Add(new SdkCollisionStreamItem.Op(operation));

        protected override void TileChangeOperation(SdkTileChangeOperation operation) =>
            currentTileChangeItems.Add(new SdkTileChangeStreamItem.Op(operation));

        protected override void AnimationPose(ResolvedTargetIntrinsicCall pose) => poses.Add(pose);

        protected override void LoopBody(StatementSyntax loop, BlockSyntax body) => _ = Block(body);

        protected override void ForBody(ForSyntax loop)
        {
            var (id, band, onePass) = loops.Enter(loop);
            var loopSite = activeSharedBody is null ? Sites.Loop(loop) : default;
            if (onePass)
            {
                onePassLoops.Add(id);
            }

            if (ConstantByteLoop(loop, Functions.Effects) is { Iterations: 0 })
            {
                loopsThatNeverRun.Add(id);
            }

            var bodyStart = currentItems.Count;
            try
            {
                _ = Block(loop.Body);
            }
            finally
            {
                loops.Leave();
            }

            if (frameRegions is not null)
            {
                if (activeSharedBody is { } sharedFunction)
                {
                    // Final shared bodies never draw sprites (SdkSharedBodies.DrawsSprites), so their loops carry no
                    // sprite bands or RS1603 checks; guard that invariant explicitly.
                    for (var index = bodyStart; index < currentItems.Count; index++)
                    {
                        if (currentItems[index] is SpriteStreamItem.Op { Operation: SpriteDraw draw })
                        {
                            throw new InternalCompilerError(
                                $"Shared body '{sharedFunction}' drew sprite '{draw.SpriteId}' inside a loop; shared bodies must never draw sprites.");
                        }
                    }
                }
                else
                {
                    // The loop's facts come from the one frame-region summary: when an element owns some draws, the others
                    // own the band of their pass, so a target that claims bands per pass sees every pass claim one; a loop
                    // that waits for a frame on every pass draws each pass in a frame of its own, so its draws keep the
                    // single reservation of their sites.
                    var facts = frameRegions.RequireLoopFacts(loopSite);
                    for (var index = bodyStart; band is not null && index < currentItems.Count; index++)
                    {
                        if (currentItems[index] is SpriteStreamItem.Op { Operation: SpriteDraw { Band: { } own } draw }
                            && own.Loop == band.Loop)
                        {
                            currentItems[index] = new SpriteStreamItem.Op(draw with { Band = facts.Settle(own) });
                        }
                    }

                    // Passes that share a frame but not a band would each overwrite the sprites of the one
                    // before, so only the last would show: such a draw stops the build instead (#1316). A
                    // loop that waits for a frame on every pass leaves its draws to the band of the loop
                    // inside it, so a frame loop around a counted loop bands by the inner loop; a loop of
                    // one pass has nothing to overwrite.
                    if (!facts.WaitsEveryPass && !onePass && !loopsThatNeverRun.Contains(id))
                    {
                        RejectDrawsWithoutBandOfTheirPass(bodyStart, id, band is not null);
                    }
                }
            }

            if (loop.Increment.HasValue)
            {
                Expression(loop.Increment.Value);
            }
        }

        // Every draw in the body of loop `id` must write the band of the loop's pass: a draw in a
        // loop that cannot band it, or in a loop nested in it, keeps one reservation for all passes.
        // The first such draw of the loop is noted for RequireBands.
        private void RejectDrawsWithoutBandOfTheirPass(int bodyStart, int id, bool counted)
        {
            foreach (var item in currentItems.Skip(bodyStart))
            {
                if (item is SpriteStreamItem.Op { Operation: SpriteDraw draw }
                    && draw.Band?.Loop != id
                    && !(draw.Loops ?? []).Any(loopsThatNeverRun.Contains))
                {
                    var bandingLoop = (draw.Loops ?? []).LastOrDefault(enclosing => !onePassLoops.Contains(enclosing), -1);
                    drawsWithoutBand.Add(OnlyLastPassShows(draw, nested: counted || bandingLoop != id));
                    return;
                }
            }
        }

        private CompilerDiagnosticException OnlyLastPassShows(SpriteDraw draw, bool nested)
        {
            var sprite = SpriteName(draw.SpriteId);
            return Diagnostics.Error(draw.Span, Portable2DDiagnosticCodes.SdkDrawPasses, nested
                ? $"Sprite '{sprite}' is drawn inside two `for` loops that run in the same frame, so the inner loop reuses its hardware sprites on every pass of the outer loop and only the last pass would show. "
                  + "The nesting can come through a called function: a loop inside an actor's Draw that pool.Draw calls, or pool.Draw called from a loop. "
                  + "Write the inner loop's draws as separate draw calls, draw them as one larger sprite asset with one call, wait for a frame on each pass of the outer loop, "
                  + "or draw from one loop over every pass, such as `for (u8 p in 0..rows * columns)` with the row and column computed from p, with a constant bound and an `if` inside to skip passes."
                : $"Sprite '{sprite}' is drawn inside a `for` loop that cannot give each pass sprites of its own (a run-time bound, a step other than 1, a counter that is not u8 or that the body writes), so every pass reuses the same hardware sprites and only the last pass would show. "
                  + "Keep a constant bound and skip the passes you do not need with an `if` inside the loop, or wait for a frame on each pass.");
        }

        protected override bool Arms(IfElseSyntax branch)
        {
            var thenTerminates = Block(branch.ThenBlock);
            if (!branch.ElseBlock.HasValue)
            {
                return false;
            }

            var elseTerminates = Block(branch.ElseBlock.Value);
            return thenTerminates && elseTerminates;
        }

        // A call of a shared body runs its arguments, into their slots, then the body.
        protected override void UserFunction(FunctionCall call, FunctionSyntax function)
        {
            if (sharedBodies.Of(function, call) is { } body)
            {
                Arguments(call);
                SubroutineCall(body);
                return;
            }

            var enclosing = loops.Save();
            loops.EnterExpandedCall(call, function);
            try
            {
                base.UserFunction(call, function);
            }
            finally
            {
                loops.Restore(enclosing);
            }
        }

        // A call of a shared body inside an expression runs its arguments, then the body (#3819).
        protected override void UserValueFunction(FunctionCall call, FunctionSyntax function)
        {
            if (sharedBodies.Of(function, call) is { } body)
            {
                Arguments(call);
                SubroutineCall(body);
                return;
            }

            base.UserValueFunction(call, function);
        }

        // Marks a call of a shared body and collects the body once into a stream of its own, as the targets emit it:
        // its storage in place, its value parameters read from their slots.
        private void SubroutineCall(SharedBody body)
        {
            currentItems.Add(new SpriteStreamItem.CallSubroutine(body.Name));
            currentCameraItems.Add(new SdkCameraStreamItem.CallSubroutine(body.Name));
            currentCollisionItems.Add(new SdkCollisionStreamItem.CallSubroutine(body.Name));
            currentTileChangeItems.Add(new SdkTileChangeStreamItem.CallSubroutine(body.Name));
            if (subroutineStreams.ContainsKey(body.Name))
            {
                return;
            }

            var bodyItems = new List<SpriteStreamItem>();
            var bodyCameraItems = new List<SdkCameraStreamItem>();
            var bodyCollisionItems = new List<SdkCollisionStreamItem>();
            var bodyTileChangeItems = new List<SdkTileChangeStreamItem>();
            var previousItems = currentItems;
            var previousCameraItems = currentCameraItems;
            var previousCollisionItems = currentCollisionItems;
            var previousTileChangeItems = currentTileChangeItems;
            var previousLoops = loops.Save();
            var previousSharedBody = activeSharedBody;
            currentItems = bodyItems;
            currentCameraItems = bodyCameraItems;
            currentCollisionItems = bodyCollisionItems;
            currentTileChangeItems = bodyTileChangeItems;
            activeSharedBody = body.Function.Name;
            Sites.EnterSharedBody();
            // The body is emitted once, outside every caller's loop.
            loops.EnterDetachedBody();
            try
            {
                WalkBlock(body.Expand());
            }
            finally
            {
                currentItems = previousItems;
                currentCameraItems = previousCameraItems;
                currentCollisionItems = previousCollisionItems;
                currentTileChangeItems = previousTileChangeItems;
                activeSharedBody = previousSharedBody;
                Sites.LeaveSharedBody();
                loops.Restore(previousLoops);
            }

            subroutineStreams[body.Name] = bodyItems;
            subroutineCameraStreams[body.Name] = bodyCameraItems;
            subroutineCollisionStreams[body.Name] = bodyCollisionItems;
            subroutineTileChangeStreams[body.Name] = bodyTileChangeItems;
        }
    }
}
