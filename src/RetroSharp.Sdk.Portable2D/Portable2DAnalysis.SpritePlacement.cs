namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// Whole-program hardware sprite placement computed in one AST traversal of Main (followsEmission: true,
// SkipUnreachableStatements: true), building a compact control-flow tree of draws, branches and multi-pass
// counted loops, and laying out slots over that tree once.
public static partial class Portable2DAnalysis
{
    internal static SpritePlacementPlan PlanSprites(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DCollectionOptions options,
        SpriteDrawTarget target,
        Func<string, (string Name, Func<SpriteTransform, IReadOnlyList<int>> FramePieces)> spriteAsset,
        bool namesPassesByFirstSprite,
        Sdk2DFrameRegionSummary frameRegions)
    {
        var collector = new SpritePlacementCollector(
            functions,
            capabilities,
            sharedBodies,
            frameRegions,
            options with { SkipUnreachableStatements = true },
            spriteAsset);
        var root = collector.Collect(mainBlock);

        var placed = Layout(root, target, namesPassesByFirstSprite);
        ValidateSpriteBudget(target, collector.DrawsInOrder, placed.Draws);
        return new SpritePlacementPlan(placed.MaxEnd, placed.Draws);
    }

    private static void ValidateSpriteBudget(
        SpriteDrawTarget target,
        IReadOnlyList<DrawNode> drawsInOrder,
        IReadOnlyDictionary<Sdk2DCallSite, SpriteDrawPlan> plans)
    {
        foreach (var draw in drawsInOrder)
        {
            var plan = plans[draw.Site];
            if (plan.End > target.HardwareSprites)
            {
                throw SpriteDrawPlan.OverflowError(target, draw.Span, draw.SpriteName, draw.IsBanded, plan);
            }
        }
    }

    private abstract record PlacementNode;

    private sealed record SequenceNode(IReadOnlyList<PlacementNode> Items) : PlacementNode;

    private sealed record BranchNode(PlacementNode Then, PlacementNode Else) : PlacementNode;

    private sealed record BandLoopNode(int? LoopId, int Count, PlacementNode Body) : PlacementNode;

    private sealed record DrawNode(
        Sdk2DCallSite Site,
        SourceSpan Span,
        string SpriteName,
        int Pieces,
        int? BandLoopId,
        int Bands,
        bool IsBanded) : PlacementNode;

    private readonly record struct BandSlot(int First, int Stride);

    private sealed record LayoutResult(
        int MaxEnd,
        IReadOnlyDictionary<Sdk2DCallSite, SpriteDrawPlan> Draws);

    // One AST walk over Main and its expanded user helpers producing the placement tree and validating
    // constant frame bounds.
    private sealed class SpritePlacementCollector(
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        SharedBodyPlan sharedBodies,
        Sdk2DFrameRegionSummary frameRegions,
        Sdk2DCollectionOptions options,
        Func<string, (string Name, Func<SpriteTransform, IReadOnlyList<int>> FramePieces)> spriteAsset)
        : Traversal(functions, capabilities, options, followsEmission: true)
    {
        private readonly DrawLoops loops = new(functions.Effects);
        private readonly Dictionary<int, LoopDrawFacts> loopFacts = [];
        private readonly Stack<List<PlacementNode>> containers = [];
        private readonly List<DrawNode> drawsInOrder = [];

        public IReadOnlyList<DrawNode> DrawsInOrder => drawsInOrder;

        public PlacementNode Collect(BlockSyntax mainBlock)
        {
            var root = new List<PlacementNode>();
            containers.Push(root);
            try
            {
                WalkBlock(mainBlock);
            }
            finally
            {
                containers.Pop();
            }

            return Compact(root);
        }

        private static PlacementNode Compact(List<PlacementNode> items) =>
            items.Count == 1 ? items[0] : new SequenceNode(items);

        protected override void VisitDraw(SpriteDraw draw)
        {

            var placed = loops.Place(draw with { Site = Sites.ForDraw(draw.Span) });
            var settled = placed.Band is { } band ? placed with { Band = loopFacts[band.Loop].Settle(band) } : placed;
            var (spriteName, framePieces) = spriteAsset(settled.SpriteId);
            var pieces = SpriteDrawPlan.ValidateAndMeasurePieces(settled, spriteName, framePieces);
            var bands = settled.Band?.Count ?? 1;
            var node = new DrawNode(
                settled.Site,
                settled.Span,
                spriteName,
                pieces,
                settled.Band is { Count: > 1 } multi ? multi.Loop : null,
                bands,
                settled.Band is not null);
            drawsInOrder.Add(node);
            containers.Peek().Add(node);
        }

        protected override void LoopBody(StatementSyntax loop, BlockSyntax body) =>
            CollectLoop(body, frameRegions.RequireLoopFacts(Sites.Loop(loop, body)));

        private void CollectLoop(BlockSyntax body, LoopDrawFacts facts, int? id = null)
        {
            // A counted band owns the complete slot for its pass. For
            // unbanded draws sharing a frame across passes, match the arms
            // in one slot so a smaller pose also hides its predecessor’s tail.
            if (loops.EnclosingBand() is { Count: > 1 } band && !loopFacts[band.Loop].WaitsEveryPass)
            {
                if (band.Loop == id) CollectBands(body, id, band.Count);
                else _ = Block(body);
            }
            else if (facts.DrawsCrossBackEdge) CollectBands(body, null, 1);
            else _ = Block(body);
        }

        private void CollectBands(BlockSyntax body, int? id, int count)
        {
            var items = new List<PlacementNode>();
            containers.Push(items);
            try
            {
                _ = Block(body);
            }
            finally
            {
                containers.Pop();
            }

            if (items.Count > 0) containers.Peek().Add(new BandLoopNode(id, count, Compact(items)));
        }

        protected override void ForBody(ForSyntax loop)
        {
            var (id, _, _) = loops.Enter(loop);
            var facts = frameRegions.RequireLoopFacts(Sites.Loop(loop));
            loopFacts[id] = facts;
            try
            {
                CollectLoop(loop.Body, facts, id);
            }
            finally
            {
                loops.Leave();
            }

            if (loop.Increment.HasValue)
            {
                Expression(loop.Increment.Value);
            }
        }

        protected override bool Arms(IfElseSyntax branch)
        {
            if (!branch.ElseBlock.HasValue)
            {
                _ = Block(branch.ThenBlock);
                return false;
            }

            var thenItems = new List<PlacementNode>();
            containers.Push(thenItems);
            bool thenTerminates;
            try
            {
                thenTerminates = Block(branch.ThenBlock);
            }
            finally
            {
                containers.Pop();
            }

            var elseItems = new List<PlacementNode>();
            containers.Push(elseItems);
            bool elseTerminates;
            try
            {
                elseTerminates = Block(branch.ElseBlock.Value);
            }
            finally
            {
                containers.Pop();
            }

            if (thenItems.Count > 0 || elseItems.Count > 0)
            {
                containers.Peek().Add(new BranchNode(Compact(thenItems), Compact(elseItems)));
            }

            return thenTerminates && elseTerminates;
        }

        protected override void UserFunction(FunctionCall call, FunctionSyntax function)
        {
            // Shared bodies never draw sprites (SdkSharedBodies.DrawsSprites).
            if (sharedBodies.Of(function, call) is not null)
            {
                Arguments(call);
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

        protected override void UserValueFunction(FunctionCall call, FunctionSyntax function)
        {
            if (sharedBodies.Of(function, call) is not null)
            {
                Arguments(call);
                return;
            }

            base.UserValueFunction(call, function);
        }
    }

    // Lays out hardware sprite slots over the collected placement tree.
    private static LayoutResult Layout(
        PlacementNode root,
        SpriteDrawTarget target,
        bool namesPassesByFirstSprite)
    {
        var layout = new SpritePlacementLayout(target.Reserved.Count, namesPassesByFirstSprite);
        layout.Place(root);
        return layout.Result();
    }

    private sealed class SpritePlacementLayout(
        int initialCursor,
        bool namesPassesByFirstSprite)
    {
        private readonly Dictionary<int, int> passStrides = [];
        private readonly Dictionary<Sdk2DCallSite, SpriteDrawPlan> draws = [];
        private int cursor = initialCursor;
        private int maxEnd = initialCursor;

        public LayoutResult Result() => new(maxEnd, draws);

        public void Place(PlacementNode node)
        {
            switch (node)
            {
                case SequenceNode sequence:
                    foreach (var item in sequence.Items)
                    {
                        Place(item);
                    }

                    break;
                case DrawNode draw:
                    PlaceSingleDraw(draw);
                    break;
                case BandLoopNode { LoopId: null } loop when namesPassesByFirstSprite:
                    // A table allocated at run time already replaces an
                    // entire pass by its first sprite, or skips it if full.
                    Place(loop.Body);
                    break;
                case BandLoopNode loop:
                    PlaceBandLoop(loop);
                    break;
                case BranchNode branch:
                    PlaceBranch(branch);
                    break;
            }
        }

        private void PlaceSingleDraw(DrawNode draw)
        {
            var (first, stride) = draw.Pieces > 0
                ? AllocateRun(cursor, draw.Pieces, draw.Bands)
                : (cursor, 0);
            var plan = new SpriteDrawPlan(first, stride, draw.Bands, draw.Pieces);
            RecordDraw(draw, plan);
            cursor = plan.End;
        }

        private void PlaceBandLoop(BandLoopNode loop)
        {
            // Match mutually exclusive arms by descending size rank so arms share bands regardless of arm or draw
            // order (#4544, #4563), then allocate those bands in first-seen call-site order so targets whose
            // sprite-table priority follows call-site order keep earlier draws in front.
            var demandCache = new Dictionary<PlacementNode, List<int>>(ReferenceEqualityComparer.Instance);
            var demands = BandDemands(loop.Body, loop.LoopId, demandCache);
            var available = Enumerable.Range(0, demands.Count).ToArray();
            var drawSlots = new Dictionary<DrawNode, int>(ReferenceEqualityComparer.Instance);
            var slotOrder = new List<int>(demands.Count);
            var ordered = new bool[demands.Count];
            MatchBandSlots(loop.Body, loop.LoopId, available, demandCache, drawSlots, slotOrder, ordered);

            var slots = new BandSlot[demands.Count];
            var next = cursor;
            foreach (var slotId in slotOrder)
            {
                var (first, stride) = AllocateRun(next, demands[slotId], loop.Count);
                slots[slotId] = new BandSlot(first, stride);
                next = first + (stride * loop.Count);
                maxEnd = Math.Max(maxEnd, next);
            }

            cursor = next;
            RecordBandLoopDraws(loop.Body, loop.LoopId, loop.Count, drawSlots, slots);
        }

        private void PlaceBranch(BranchNode branch)
        {
            var entryCursor = cursor;
            Place(branch.Then);
            var thenEndCursor = cursor;

            cursor = entryCursor;
            Place(branch.Else);
            var elseEndCursor = cursor;

            cursor = Math.Max(thenEndCursor, elseEndCursor);
        }

        // Bottom-up band-slot stride demands for a subtree inside BandLoop(loopId), sorted descending:
        // sequential nodes concatenate and sort descending; mutually exclusive if/else arms take the
        // element-wise maximum by size rank, which yields the minimum total band width regardless of
        // arm order or draw order within an arm (#4544, #4563).
        private static List<int> BandDemands(
            PlacementNode node,
            int? loopId,
            Dictionary<PlacementNode, List<int>> cache)
        {
            if (cache.TryGetValue(node, out var cached))
            {
                return cached;
            }

            List<int> result;
            switch (node)
            {
                case DrawNode draw:
                    result = draw.BandLoopId == loopId && draw.Pieces > 0 ? [draw.Pieces] : [];
                    break;
                case SequenceNode sequence:
                {
                    var total = new List<int>();
                    foreach (var item in sequence.Items)
                    {
                        total.AddRange(BandDemands(item, loopId, cache));
                    }

                    total.Sort((left, right) => right.CompareTo(left));
                    result = total;
                    break;
                }
                case BranchNode branch:
                {
                    var thenDemands = BandDemands(branch.Then, loopId, cache);
                    var elseDemands = BandDemands(branch.Else, loopId, cache);
                    var count = Math.Max(thenDemands.Count, elseDemands.Count);
                    var merged = new List<int>(count);
                    for (var index = 0; index < count; index++)
                    {
                        var thenStride = index < thenDemands.Count ? thenDemands[index] : 0;
                        var elseStride = index < elseDemands.Count ? elseDemands[index] : 0;
                        merged.Add(Math.Max(thenStride, elseStride));
                    }

                    result = merged;
                    break;
                }
                default:
                    result = [];
                    break;
            }

            cache[node] = result;
            return result;
        }

        // Top-down matching of abstract band-slot indices (sorted descending by demand) to each positive-piece draw
        // in the loop body: mutually exclusive arms reuse the same pool, sequential children partition it by
        // descending stride rank (preserving source order on ties), and slotOrder records each slot on its first draw.
        private static void MatchBandSlots(
            PlacementNode node,
            int? loopId,
            IReadOnlyList<int> available,
            Dictionary<PlacementNode, List<int>> demandCache,
            Dictionary<DrawNode, int> drawSlots,
            List<int> slotOrder,
            bool[] ordered)
        {
            switch (node)
            {
                case DrawNode draw when draw.BandLoopId == loopId && draw.Pieces > 0:
                {
                    var slotId = available[0];
                    drawSlots[draw] = slotId;
                    if (!ordered[slotId])
                    {
                        ordered[slotId] = true;
                        slotOrder.Add(slotId);
                    }

                    return;
                }
                case SequenceNode sequence:
                {
                    var itemSlots = new List<int>[sequence.Items.Count];
                    var tagged = new List<(int ItemIndex, int Stride)>();
                    for (var index = 0; index < sequence.Items.Count; index++)
                    {
                        itemSlots[index] = [];
                        foreach (var stride in BandDemands(sequence.Items[index], loopId, demandCache))
                        {
                            tagged.Add((index, stride));
                        }
                    }

                    var slotIndex = 0;
                    foreach (var entry in tagged.OrderByDescending(entry => entry.Stride))
                    {
                        itemSlots[entry.ItemIndex].Add(available[slotIndex++]);
                    }

                    for (var index = 0; index < sequence.Items.Count; index++)
                    {
                        MatchBandSlots(sequence.Items[index], loopId, itemSlots[index], demandCache, drawSlots, slotOrder, ordered);
                    }

                    return;
                }
                case BranchNode branch:
                    MatchBandSlots(branch.Then, loopId, available, demandCache, drawSlots, slotOrder, ordered);
                    MatchBandSlots(branch.Else, loopId, available, demandCache, drawSlots, slotOrder, ordered);
                    return;
            }
        }

        private void RecordBandLoopDraws(
            PlacementNode node,
            int? loopId,
            int loopCount,
            Dictionary<DrawNode, int> drawSlots,
            BandSlot[] slots)
        {
            switch (node)
            {
                case DrawNode draw when draw.BandLoopId == loopId:
                    if (draw.Pieces == 0)
                    {
                        RecordDraw(draw, new SpriteDrawPlan(cursor, Stride: 0, loopCount, Pieces: 0));
                        return;
                    }

                    var slot = slots[drawSlots[draw]];
                    RecordDraw(draw, new SpriteDrawPlan(slot.First, slot.Stride, loopCount, draw.Pieces));
                    return;
                case DrawNode nonLoopDraw:
                    // Reachable inside a nested 0-pass or non-banded for loop whose body is still emitted; place outside the bands.
                    PlaceSingleDraw(nonLoopDraw);
                    return;
                case SequenceNode sequence:
                    foreach (var item in sequence.Items)
                    {
                        RecordBandLoopDraws(item, loopId, loopCount, drawSlots, slots);
                    }

                    return;
                case BranchNode branch:
                    RecordBandLoopDraws(branch.Then, loopId, loopCount, drawSlots, slots);
                    RecordBandLoopDraws(branch.Else, loopId, loopCount, drawSlots, slots);
                    return;
                default:
                    Place(node);
                    return;
            }
        }

        private void RecordDraw(DrawNode draw, SpriteDrawPlan plan)
        {
            if (!draws.TryAdd(draw.Site, plan))
            {
                throw new InternalCompilerError($"Duplicate hardware sprite placement site for '{draw.SpriteName}'.");
            }

            maxEnd = Math.Max(maxEnd, plan.End);
        }

        // Places count passes of stride pieces from next. When namesPassesByFirstSprite is set (#4516), every pass
        // starting at a given reserved sprite must have the same stride: a single-pass draw takes an existing larger
        // stride at next and hides its spare; any other advances next until none of its passes meets a different stride.
        private (int First, int Stride) AllocateRun(int next, int pieces, int count)
        {
            if (!namesPassesByFirstSprite)
            {
                return (next, pieces);
            }

            if (count == 1 && passStrides.TryGetValue(next, out var held) && held >= pieces)
            {
                return (next, held);
            }

            while (HasPassStrideConflict(next, pieces, count))
            {
                next++;
            }

            for (var pass = 0; pass < count; pass++)
            {
                passStrides[next + (pass * pieces)] = pieces;
            }

            return (next, pieces);
        }

        private bool HasPassStrideConflict(int first, int stride, int count)
        {
            for (var pass = 0; pass < count; pass++)
            {
                if (passStrides.TryGetValue(first + (pass * stride), out var other) && other != stride)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
