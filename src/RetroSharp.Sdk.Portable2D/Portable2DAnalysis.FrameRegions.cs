namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Peak concurrent draws of one sprite asset within a single displayed frame, and the sites producing it.</summary>
internal readonly record struct SpriteConcurrencyPeak(int Count, IReadOnlyList<SpriteResidentDraw> Sites);

/// <summary>
/// One target-neutral summary of the displayed frame regions of <c>Main</c> (the paths between <c>Frame.Wait</c>
/// boundaries), built once in <see cref="Portable2DAnalysis.AnalyzeFrameRegions"/> and read by:
/// <list type="bullet">
/// <item>frame-budget validation (<see cref="EvaluateFrameBudgets"/>),</item>
/// <item>hardware sprite loop banding (<see cref="RequireLoopFacts"/> and <see cref="TryGetLoopFacts"/>), and</item>
/// <item>sprite residency concurrency (<see cref="EvaluateSpriteConcurrency"/>).</item>
/// </list>
/// </summary>
public sealed class Sdk2DFrameRegionSummary
{
    private static readonly IReadOnlyDictionary<string, SpriteConcurrencyPeak> EmptyPeaks =
        new Dictionary<string, SpriteConcurrencyPeak>(StringComparer.Ordinal);
    private static readonly Dictionary<int, int> EmptySiteCounts = [];

    /// <summary>An empty summary for programs without a <c>Main</c> block or with no sprite draws.</summary>
    public static Sdk2DFrameRegionSummary Empty { get; } = new(
        [],
        [],
        new Dictionary<Sdk2DLoopSite, Portable2DAnalysis.LoopDrawFacts>());

    private readonly IReadOnlyList<FrameDrawSite> draws;
    private readonly IReadOnlyList<RegionExpr> frameRegions;
    private readonly IReadOnlyDictionary<Sdk2DLoopSite, Portable2DAnalysis.LoopDrawFacts> loopFacts;

    internal Sdk2DFrameRegionSummary(
        IReadOnlyList<FrameDrawSite> draws,
        IReadOnlyList<RegionExpr> frameRegions,
        IReadOnlyDictionary<Sdk2DLoopSite, Portable2DAnalysis.LoopDrawFacts> loopFacts)
    {
        this.draws = draws;
        this.frameRegions = frameRegions;
        this.loopFacts = loopFacts;
    }

    internal bool TryGetLoopFacts(Sdk2DLoopSite site, out Portable2DAnalysis.LoopDrawFacts facts) =>
        loopFacts.TryGetValue(site, out facts);

    internal Portable2DAnalysis.LoopDrawFacts RequireLoopFacts(Sdk2DLoopSite site) =>
        loopFacts.TryGetValue(site, out var facts)
            ? facts
            : throw new InternalCompilerError($"Frame-region summary has no loop facts for loop site {site}.");

    /// <summary>Peak concurrent instances per sprite asset across every reachable displayed frame region.</summary>
    internal IReadOnlyDictionary<string, SpriteConcurrencyPeak> EvaluateSpriteConcurrency()
    {
        if (frameRegions.Count == 0)
        {
            return EmptyPeaks;
        }

        var memo = new Dictionary<RegionExpr, Dictionary<string, SpriteConcurrencyPeak>>(ReferenceEqualityComparer.Instance);
        var overall = new Dictionary<string, SpriteConcurrencyPeak>(StringComparer.Ordinal);
        foreach (var region in frameRegions)
        {
            overall = MaxDict(overall, EvalConcurrency(region, memo));
        }

        return overall;
    }

    /// <summary>Evaluates each displayed frame region's sprite budget using <paramref name="drawSpriteBudget"/>.</summary>
    internal IReadOnlyList<Sdk2DFrameBudget> EvaluateFrameBudgets(
        Func<SpriteDraw, Sdk2DFrameBudget>? drawSpriteBudget,
        Func<string, string> spriteName)
    {
        if (frameRegions.Count == 0)
        {
            return [];
        }

        var drawBudgets = new Sdk2DFrameBudget[draws.Count];
        for (var i = 0; i < draws.Count; i++)
        {
            var draw = draws[i];
            drawBudgets[i] = (drawSpriteBudget?.Invoke(draw.Operation) ?? Sdk2DFrameBudget.Empty)
                .At(draw.Operation.Span)
                .WithSingleDrawContext(spriteName(draw.Operation.SpriteId), draw.Actor);
        }

        var budgetMemo = new Dictionary<RegionExpr, Sdk2DFrameBudget>(ReferenceEqualityComparer.Instance);
        var unwaitedLoopMemo = new Dictionary<RegionExpr, Sdk2DFrameBudget>(ReferenceEqualityComparer.Instance);
        var siteCountMemo = new Dictionary<RegionExpr, Dictionary<int, int>>(ReferenceEqualityComparer.Instance);
        var budgets = new List<Sdk2DFrameBudget>(frameRegions.Count);
        foreach (var region in frameRegions)
        {
            var budget = EvalBudget(region, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
            if (!budget.IsEmpty)
            {
                budgets.Add(budget);
            }
        }

        return budgets;
    }

    private Dictionary<string, SpriteConcurrencyPeak> EvalConcurrency(
        RegionExpr expr,
        Dictionary<RegionExpr, Dictionary<string, SpriteConcurrencyPeak>> memo)
    {
        if (memo.TryGetValue(expr, out var cached))
        {
            return cached;
        }

        var result = expr switch
        {
            EmptyRegion => new Dictionary<string, SpriteConcurrencyPeak>(StringComparer.Ordinal),
            DrawRegion draw => SinglePeak(draws[draw.DrawId]),
            SequenceRegion seq => AddDict(EvalConcurrency(seq.Left, memo), EvalConcurrency(seq.Right, memo)),
            ChoiceRegion choice => MaxDict(EvalConcurrency(choice.Left, memo), EvalConcurrency(choice.Right, memo)),
            ExitMergeRegion exitMerge => MaxDict(EvalConcurrency(exitMerge.Left, memo), EvalConcurrency(exitMerge.Right, memo)),
            LoopRepeatRegion loopRepeat => AddDict(UnboundedDict(EvalConcurrency(loopRepeat.UnwaitedLoop, memo)), EvalConcurrency(loopRepeat.Tail, memo)),
            _ => new Dictionary<string, SpriteConcurrencyPeak>(StringComparer.Ordinal),
        };
        memo[expr] = result;
        return result;
    }

    private static Sdk2DFrameBudget EvalBudget(
        RegionExpr expr,
        Sdk2DFrameBudget[] drawBudgets,
        Dictionary<RegionExpr, Sdk2DFrameBudget> budgetMemo,
        Dictionary<RegionExpr, Sdk2DFrameBudget> unwaitedLoopMemo,
        Dictionary<RegionExpr, Dictionary<int, int>> siteCountMemo)
    {
        if (budgetMemo.TryGetValue(expr, out var cached))
        {
            return cached;
        }

        // Uncounted loop repetition (LoopRepeatRegion) reuses the hardware sprite reservations of any draw site
        // that runs again across passes (Portable2DSprites.md), while distinct draw sites reached on a non-waiting
        // pass and on the following pass of the same loop both show in the same displayed frame and add.
        var result = expr switch
        {
            EmptyRegion => Sdk2DFrameBudget.Empty,
            DrawRegion draw => drawBudgets[draw.DrawId],
            SequenceRegion seq => EvalBudget(seq.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
                .Add(EvalBudget(seq.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)),
            ChoiceRegion choice => EvalBudget(choice.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
                .Join(EvalBudget(choice.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)),
            ExitMergeRegion exitMerge => EvalBudget(exitMerge.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
                .Join(EvalBudget(exitMerge.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)),
            LoopRepeatRegion loopRepeat => EvalLoopRepeatBudget(loopRepeat, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo),
            _ => Sdk2DFrameBudget.Empty,
        };
        budgetMemo[expr] = result;
        return result;
    }

    // Evaluates the repeating non-waiting pass of a loop: arms of one if/else (ChoiceRegion) share hardware sprite
    // reservations and join, while distinct exits merged from separate statements (ExitMergeRegion) can run on
    // consecutive passes of the same frame and add their distinct draw sites.
    private static Sdk2DFrameBudget EvalUnwaitedLoopBudget(
        RegionExpr expr,
        Sdk2DFrameBudget[] drawBudgets,
        Dictionary<RegionExpr, Sdk2DFrameBudget> budgetMemo,
        Dictionary<RegionExpr, Sdk2DFrameBudget> unwaitedLoopMemo,
        Dictionary<RegionExpr, Dictionary<int, int>> siteCountMemo)
    {
        if (unwaitedLoopMemo.TryGetValue(expr, out var cached))
        {
            return cached;
        }

        Sdk2DFrameBudget result;
        switch (expr)
        {
            case EmptyRegion:
                result = Sdk2DFrameBudget.Empty;
                break;
            case DrawRegion draw:
                result = drawBudgets[draw.DrawId];
                break;
            case SequenceRegion seq:
                result = EvalUnwaitedLoopBudget(seq.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
                    .Add(EvalUnwaitedLoopBudget(seq.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo));
                break;
            case ChoiceRegion choice:
                result = EvalUnwaitedLoopBudget(choice.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
                    .Join(EvalUnwaitedLoopBudget(choice.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo));
                break;
            case ExitMergeRegion exitMerge:
            {
                var leftBudget = EvalUnwaitedLoopBudget(exitMerge.Left, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var rightBudget = EvalUnwaitedLoopBudget(exitMerge.Right, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var leftCounts = CollectLoopSiteCounts(exitMerge.Left, siteCountMemo);
                var (rightExtra, _) = EvalExtraBudget(
                    exitMerge.Right,
                    leftCounts,
                    repeatExits: true,
                    drawBudgets,
                    budgetMemo,
                    unwaitedLoopMemo,
                    siteCountMemo);
                result = leftBudget.Add(rightExtra).Join(rightBudget);
                break;
            }
            case LoopRepeatRegion loopRepeat:
                result = EvalLoopRepeatBudget(loopRepeat, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                break;
            default:
                result = Sdk2DFrameBudget.Empty;
                break;
        }

        unwaitedLoopMemo[expr] = result;
        return result;
    }

    private static Sdk2DFrameBudget EvalLoopRepeatBudget(
        LoopRepeatRegion loopRepeat,
        Sdk2DFrameBudget[] drawBudgets,
        Dictionary<RegionExpr, Sdk2DFrameBudget> budgetMemo,
        Dictionary<RegionExpr, Sdk2DFrameBudget> unwaitedLoopMemo,
        Dictionary<RegionExpr, Dictionary<int, int>> siteCountMemo)
    {
        var unwaitedCounts = CollectLoopSiteCounts(loopRepeat.UnwaitedLoop, siteCountMemo);
        var tailBudget = EvalBudget(loopRepeat.Tail, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
        if (unwaitedCounts.Count == 0)
        {
            return tailBudget;
        }

        var baseBudget = EvalUnwaitedLoopBudget(loopRepeat.UnwaitedLoop, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
        var (tailExtra, _) = EvalExtraBudget(
            loopRepeat.Tail,
            unwaitedCounts,
            repeatExits: false,
            drawBudgets,
            budgetMemo,
            unwaitedLoopMemo,
            siteCountMemo);
        return baseBudget.Add(tailExtra).Join(tailBudget);
    }

    // Evaluates only the sprite budget of expr not already paid for by remaining site counts.
    // repeatExits is true when evaluating inside a repeating non-waiting pass (where merged exits from separate
    // statements can run on consecutive passes and add), and false in a loop's single final tail pass (where exits join).
    private static (Sdk2DFrameBudget Extra, Dictionary<int, int> Remaining) EvalExtraBudget(
        RegionExpr expr,
        Dictionary<int, int> remaining,
        bool repeatExits,
        Sdk2DFrameBudget[] drawBudgets,
        Dictionary<RegionExpr, Sdk2DFrameBudget> budgetMemo,
        Dictionary<RegionExpr, Sdk2DFrameBudget> unwaitedLoopMemo,
        Dictionary<RegionExpr, Dictionary<int, int>> siteCountMemo)
    {
        Sdk2DFrameBudget FullBudget(RegionExpr node) => repeatExits
            ? EvalUnwaitedLoopBudget(node, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo)
            : EvalBudget(node, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);

        if (remaining.Count == 0)
        {
            return (FullBudget(expr), remaining);
        }

        var exprCounts = CollectLoopSiteCounts(expr, siteCountMemo);
        if (exprCounts.Count == 0)
        {
            return (Sdk2DFrameBudget.Empty, remaining);
        }

        var anyOverlap = false;
        var allCovered = true;
        foreach (var (drawId, needed) in exprCounts)
        {
            if (remaining.TryGetValue(drawId, out var available) && available > 0)
            {
                anyOverlap = true;
                if (needed > available)
                {
                    allCovered = false;
                }
            }
            else
            {
                allCovered = false;
            }
        }

        if (!anyOverlap)
        {
            return (FullBudget(expr), remaining);
        }

        if (allCovered)
        {
            return (Sdk2DFrameBudget.Empty, SubtractSiteCounts(remaining, exprCounts));
        }

        switch (expr)
        {
            case SequenceRegion seq:
            {
                var (leftExtra, afterLeft) = EvalExtraBudget(seq.Left, remaining, repeatExits, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var (rightExtra, afterRight) = EvalExtraBudget(seq.Right, afterLeft, repeatExits, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                return (leftExtra.Add(rightExtra), afterRight);
            }
            case ChoiceRegion choice:
            {
                var (leftExtra, leftRem) = EvalExtraBudget(choice.Left, remaining, repeatExits, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var (rightExtra, rightRem) = EvalExtraBudget(choice.Right, remaining, repeatExits, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                return (leftExtra.Join(rightExtra), IntersectMinSiteCounts(leftRem, rightRem));
            }
            case ExitMergeRegion exitMerge when repeatExits:
            {
                var (leftExtra, afterLeft) = EvalExtraBudget(exitMerge.Left, remaining, repeatExits: true, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var leftCounts = CollectLoopSiteCounts(exitMerge.Left, siteCountMemo);
                var mergedRemaining = MaxSiteCounts(remaining, leftCounts);
                var (rightExtra, afterRight) = EvalExtraBudget(exitMerge.Right, mergedRemaining, repeatExits: true, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                return (leftExtra.Add(rightExtra), IntersectMinSiteCounts(afterLeft, afterRight));
            }
            case ExitMergeRegion exitMerge:
            {
                var (leftExtra, leftRem) = EvalExtraBudget(exitMerge.Left, remaining, repeatExits: false, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var (rightExtra, rightRem) = EvalExtraBudget(exitMerge.Right, remaining, repeatExits: false, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                return (leftExtra.Join(rightExtra), IntersectMinSiteCounts(leftRem, rightRem));
            }
            case LoopRepeatRegion inner:
            {
                var (innerLoopExtra, _) = EvalExtraBudget(inner.UnwaitedLoop, remaining, repeatExits: true, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                var innerCounts = CollectLoopSiteCounts(inner.UnwaitedLoop, siteCountMemo);
                var mergedRemaining = MaxSiteCounts(remaining, innerCounts);
                var (tailExtra, afterTail) = EvalExtraBudget(inner.Tail, mergedRemaining, repeatExits: false, drawBudgets, budgetMemo, unwaitedLoopMemo, siteCountMemo);
                return (innerLoopExtra.Add(tailExtra), IntersectMinSiteCounts(remaining, afterTail));
            }
            default:
                return (FullBudget(expr), remaining);
        }
    }

    private static Dictionary<int, int> CollectLoopSiteCounts(
        RegionExpr expr,
        Dictionary<RegionExpr, Dictionary<int, int>> memo)
    {
        if (memo.TryGetValue(expr, out var cached))
        {
            return cached;
        }

        var result = expr switch
        {
            EmptyRegion => EmptySiteCounts,
            DrawRegion draw => new Dictionary<int, int>(1) { [draw.DrawId] = 1 },
            SequenceRegion seq => AddSiteCounts(CollectLoopSiteCounts(seq.Left, memo), CollectLoopSiteCounts(seq.Right, memo)),
            ChoiceRegion choice => MaxSiteCounts(CollectLoopSiteCounts(choice.Left, memo), CollectLoopSiteCounts(choice.Right, memo)),
            ExitMergeRegion exitMerge => MaxSiteCounts(CollectLoopSiteCounts(exitMerge.Left, memo), CollectLoopSiteCounts(exitMerge.Right, memo)),
            LoopRepeatRegion loopRepeat => MaxSiteCounts(
                CollectLoopSiteCounts(loopRepeat.UnwaitedLoop, memo),
                CollectLoopSiteCounts(loopRepeat.Tail, memo)),
            _ => EmptySiteCounts,
        };
        memo[expr] = result;
        return result;
    }

    private static Dictionary<int, int> AddSiteCounts(Dictionary<int, int> left, Dictionary<int, int> right)
    {
        if (left.Count == 0)
        {
            return right;
        }

        if (right.Count == 0)
        {
            return left;
        }

        var result = new Dictionary<int, int>(left);
        foreach (var (drawId, count) in right)
        {
            result[drawId] = SaturatingAdd(result.GetValueOrDefault(drawId), count);
        }

        return result;
    }

    private static Dictionary<int, int> MaxSiteCounts(Dictionary<int, int> left, Dictionary<int, int> right)
    {
        if (left.Count == 0)
        {
            return right;
        }

        if (right.Count == 0)
        {
            return left;
        }

        var result = new Dictionary<int, int>(left);
        foreach (var (drawId, count) in right)
        {
            if (!result.TryGetValue(drawId, out var existing) || count > existing)
            {
                result[drawId] = count;
            }
        }

        return result;
    }

    private static Dictionary<int, int> SubtractSiteCounts(Dictionary<int, int> remaining, Dictionary<int, int> used)
    {
        var result = new Dictionary<int, int>(remaining.Count);
        foreach (var (drawId, available) in remaining)
        {
            var left = available - used.GetValueOrDefault(drawId);
            if (left > 0)
            {
                result[drawId] = left;
            }
        }

        return result.Count == 0 ? EmptySiteCounts : result;
    }

    private static Dictionary<int, int> IntersectMinSiteCounts(Dictionary<int, int> left, Dictionary<int, int> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            return EmptySiteCounts;
        }

        var result = new Dictionary<int, int>(Math.Min(left.Count, right.Count));
        foreach (var (drawId, leftCount) in left)
        {
            if (right.TryGetValue(drawId, out var rightCount))
            {
                var min = Math.Min(leftCount, rightCount);
                if (min > 0)
                {
                    result[drawId] = min;
                }
            }
        }

        return result.Count == 0 ? EmptySiteCounts : result;
    }

    private static Dictionary<string, SpriteConcurrencyPeak> SinglePeak(FrameDrawSite draw) =>
        new(1, StringComparer.Ordinal)
        {
            [draw.Operation.SpriteId] = new(1, [draw.AuthoredDraw]),
        };

    private static Dictionary<string, SpriteConcurrencyPeak> AddDict(
        Dictionary<string, SpriteConcurrencyPeak> left,
        Dictionary<string, SpriteConcurrencyPeak> right)
    {
        if (left.Count == 0)
        {
            return right;
        }

        if (right.Count == 0)
        {
            return left;
        }

        var result = new Dictionary<string, SpriteConcurrencyPeak>(left, StringComparer.Ordinal);
        foreach (var (key, value) in right)
        {
            result[key] = result.TryGetValue(key, out var existing)
                ? new SpriteConcurrencyPeak(SaturatingAdd(existing.Count, value.Count), MergeSites(existing.Sites, value.Sites))
                : value;
        }

        return result;
    }

    private static Dictionary<string, SpriteConcurrencyPeak> MaxDict(
        Dictionary<string, SpriteConcurrencyPeak> left,
        Dictionary<string, SpriteConcurrencyPeak> right)
    {
        if (left.Count == 0)
        {
            return right;
        }

        if (right.Count == 0)
        {
            return left;
        }

        var result = new Dictionary<string, SpriteConcurrencyPeak>(left, StringComparer.Ordinal);
        foreach (var (key, value) in right)
        {
            if (!result.TryGetValue(key, out var existing) || value.Count > existing.Count)
            {
                result[key] = value;
            }
            else if (value.Count == existing.Count)
            {
                result[key] = new SpriteConcurrencyPeak(existing.Count, MergeSites(existing.Sites, value.Sites));
            }
        }

        return result;
    }

    private static Dictionary<string, SpriteConcurrencyPeak> UnboundedDict(Dictionary<string, SpriteConcurrencyPeak> source)
    {
        if (source.Count == 0)
        {
            return source;
        }

        var result = new Dictionary<string, SpriteConcurrencyPeak>(source.Count, StringComparer.Ordinal);
        foreach (var (key, value) in source)
        {
            result[key] = new SpriteConcurrencyPeak(int.MaxValue, value.Sites);
        }

        return result;
    }

    private static IReadOnlyList<SpriteResidentDraw> MergeSites(
        IReadOnlyList<SpriteResidentDraw> left,
        IReadOnlyList<SpriteResidentDraw> right)
    {
        if (left.Count == 0)
        {
            return right;
        }

        if (right.Count == 0)
        {
            return left;
        }

        var merged = new List<SpriteResidentDraw>(left.Count + right.Count);
        foreach (var site in left)
        {
            if (!merged.Contains(site))
            {
                merged.Add(site);
            }
        }

        foreach (var site in right)
        {
            if (!merged.Contains(site))
            {
                merged.Add(site);
            }
        }

        return merged;
    }

    private static int SaturatingAdd(int a, int b) =>
        a == int.MaxValue || b == int.MaxValue || a > int.MaxValue - b ? int.MaxValue : a + b;

    internal sealed record FrameDrawSite(
        SpriteDraw Operation,
        SpriteResidentDraw AuthoredDraw,
        string? Actor);

    internal abstract record RegionExpr
    {
        public static RegionExpr Empty { get; } = EmptyRegion.Instance;

        public static RegionExpr Single(int drawId) => new DrawRegion(drawId);

        public static RegionExpr Seq(RegionExpr left, RegionExpr right) =>
            ReferenceEquals(left, Empty) ? right
            : ReferenceEquals(right, Empty) ? left
            : new SequenceRegion(left, right);

        public static RegionExpr? Choice(RegionExpr? left, RegionExpr? right) =>
            left is null ? right
            : right is null ? left
            : ReferenceEquals(left, right) ? left
            : new ChoiceRegion(left, right);

        public static RegionExpr? ExitMerge(RegionExpr? left, RegionExpr? right) =>
            left is null ? right
            : right is null ? left
            : ReferenceEquals(left, right) ? left
            : ReferenceEquals(left, Empty) ? right
            : ReferenceEquals(right, Empty) ? left
            : new ExitMergeRegion(left, right);

        public static RegionExpr LoopRepeat(RegionExpr unwaitedLoop, RegionExpr tail) =>
            ReferenceEquals(unwaitedLoop, Empty) ? tail
            : new LoopRepeatRegion(unwaitedLoop, tail);
    }

    private sealed record EmptyRegion : RegionExpr
    {
        public static EmptyRegion Instance { get; } = new();
    }

    private sealed record DrawRegion(int DrawId) : RegionExpr;

    private sealed record SequenceRegion(RegionExpr Left, RegionExpr Right) : RegionExpr;

    private sealed record ChoiceRegion(RegionExpr Left, RegionExpr Right) : RegionExpr;

    private sealed record ExitMergeRegion(RegionExpr Left, RegionExpr Right) : RegionExpr;

    private sealed record LoopRepeatRegion(RegionExpr UnwaitedLoop, RegionExpr Tail) : RegionExpr;
}

public static partial class Portable2DAnalysis
{
    /// <summary>
    /// Builds the unified displayed-frame region summary of <paramref name="mainBlock"/> in one emission-following
    /// traversal (with <see cref="Sdk2DCollectionOptions.SkipUnreachableStatements"/> enabled).
    /// </summary>
    internal static Sdk2DFrameRegionSummary AnalyzeFrameRegions(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options)
    {
        var effectiveOptions = options with { SkipUnreachableStatements = true };
        var builder = new FrameRegionBuilder(functions, capabilities, effectiveOptions);
        return builder.Build(mainBlock);
    }

    private sealed class FrameRegionBuilder : Traversal
    {
        private readonly List<Sdk2DFrameRegionSummary.FrameDrawSite> draws = [];
        private readonly DrawLoops loops;
        private readonly HashSet<int> ownedDrawLoops = [];
        private readonly Dictionary<Sdk2DLoopSite, LoopDrawFacts> loopFacts = [];
        private readonly HashSet<string> actorSlotsTypes;
        private readonly HashSet<string> actorSlotElementTypes;
        private readonly Dictionary<string, (string Owner, string Name)> instanceMethods;

        private FlowSummary current = FlowSummary.Empty;
        private bool awaitingActorDraw;
        private string? currentActor;
        private string currentAuthoredFunction = "Main";
        private RetroSharp.Core.SourceSpan innermostAuthoredCallSpan;

        public FrameRegionBuilder(
            ProgramFunctions functions,
            Target2DCapabilities capabilities,
            Sdk2DCollectionOptions options)
            : base(functions, capabilities, options, followsEmission: true)
        {
            loops = new DrawLoops(functions.Effects);
            var actorSlotsLowered = SdkProgramIndex.LoweredType(options.Declarations, Portable2DIds.ActorSlotsType);
            var actorSlotsSpecializations = actorSlotsLowered is null
                ? []
                : SdkProgramIndex.SpecializationsOf(options.Declarations, actorSlotsLowered);
            actorSlotsTypes = actorSlotsSpecializations
                .Select(symbol => symbol.Lowered)
                .ToHashSet(StringComparer.Ordinal);
            actorSlotElementTypes = actorSlotsSpecializations
                .Where(symbol => symbol.TypeArguments.Count > 0)
                .Select(symbol => symbol.TypeArguments[0])
                .ToHashSet(StringComparer.Ordinal);
            instanceMethods = options.Declarations
                .Where(symbol => symbol.Kind == DeclarationKind.InstanceMethod)
                .ToDictionary(symbol => symbol.Lowered, symbol => (symbol.Owner, symbol.Name), StringComparer.Ordinal);
        }

        public Sdk2DFrameRegionSummary Build(BlockSyntax mainBlock)
        {
            WalkBlock(mainBlock);

            var regions = new List<Sdk2DFrameRegionSummary.RegionExpr>();
            var seen = new HashSet<Sdk2DFrameRegionSummary.RegionExpr>(ReferenceEqualityComparer.Instance);
            void AddRegion(Sdk2DFrameRegionSummary.RegionExpr? region)
            {
                if (region is not null
                    && !ReferenceEquals(region, Sdk2DFrameRegionSummary.RegionExpr.Empty)
                    && seen.Add(region))
                {
                    regions.Add(region);
                }
            }

            AddRegion(current.PreWait);
            foreach (var closed in current.ClosedFrames)
            {
                AddRegion(closed);
            }

            AddRegion(current.NormalOut.Unwaited);
            AddRegion(current.NormalOut.Waited);
            AddRegion(current.ReturnOut.Unwaited);
            AddRegion(current.ReturnOut.Waited);

            return new Sdk2DFrameRegionSummary(draws, regions, loopFacts);
        }

        protected override void FrameBoundary() => current = CombineSequence(current, FlowSummary.Wait);

        protected override void VisitDraw(SpriteDraw draw)
        {

            if (loops.EnclosingBand() is { Loop: var bandLoopId, Owner: not null })
            {
                ownedDrawLoops.Add(bandLoopId);
            }

            var authoredSpan = draw.Span.IsAuthored ? draw.Span : innermostAuthoredCallSpan;
            var drawId = draws.Count;
            draws.Add(new Sdk2DFrameRegionSummary.FrameDrawSite(
                draw,
                new SpriteResidentDraw(authoredSpan, currentAuthoredFunction),
                currentActor));
            current = CombineSequence(current, FlowSummary.SingleDraw(drawId));
        }

        protected override void BreakLoop() =>
            current = CombineSequence(current, FlowSummary.Break);

        protected override void ContinuePass() =>
            current = CombineSequence(current, FlowSummary.Continue);

        protected override void ReturnFromCall() =>
            current = CombineSequence(current, FlowSummary.Return);

        protected override void LoopBody(StatementSyntax loop, BlockSyntax body) =>
            LoopBody(loop, body, runsAtLeastOnce: false, canExitOnCondition: true, constantIterations: null);

        protected override void LoopBody(StatementSyntax loop, BlockSyntax body, bool runsAtLeastOnce, bool canExitOnCondition, int? constantIterations)
        {
            var loopSite = Sites.Loop(loop, body);
            var before = current;
            current = FlowSummary.Empty;
            _ = Block(body);
            var summary = CombineLoop(current, constantIterations, runsAtLeastOnce, canExitOnCondition, out var facts);
            loopFacts[loopSite] = facts;
            current = CombineSequence(before, summary);
        }

        protected override void ForBody(ForSyntax loop)
        {
            var before = current;
            var (id, band, _) = loops.Enter(loop);
            var loopSite = Sites.Loop(loop);

            var count = ConstantByteLoop(loop, Functions.Effects)?.Iterations;
            bool runsAtLeastOnce;
            bool canExitOnCondition;
            if (count is { } fixedCount)
            {
                runsAtLeastOnce = fixedCount > 0;
                canExitOnCondition = true;
            }
            else if (loop.Condition.HasValue && FollowsEmission && LanguageFrontend.ConstantCondition(loop.Condition.Value) == false)
            {
                count = 0;
                runsAtLeastOnce = false;
                canExitOnCondition = true;
            }
            else
            {
                runsAtLeastOnce = !loop.Condition.HasValue
                    || (FollowsEmission && LanguageFrontend.ConstantCondition(loop.Condition.Value) == true);
                canExitOnCondition = !runsAtLeastOnce;
            }

            current = FlowSummary.Empty;
            try
            {
                _ = Block(loop.Body);
            }
            finally
            {
                loops.Leave();
            }

            var bodySummary = current;
            var loopSummary = CombineLoop(bodySummary, count, runsAtLeastOnce, canExitOnCondition, out var facts);
            loopFacts[loopSite] = facts with { HasOwnedDraws = band is not null && ownedDrawLoops.Contains(id) };

            current = CombineSequence(before, loopSummary);
            if (loop.Increment.HasValue)
            {
                Expression(loop.Increment.Value);
            }
        }

        protected override bool Arms(IfElseSyntax branch)
        {
            var before = current;

            current = FlowSummary.Empty;
            var thenTerminates = Block(branch.ThenBlock);
            var thenSummary = current;

            FlowSummary elseSummary;
            bool elseTerminates;
            if (branch.ElseBlock.HasValue)
            {
                current = FlowSummary.Empty;
                elseTerminates = Block(branch.ElseBlock.Value);
                elseSummary = current;
            }
            else
            {
                elseSummary = FlowSummary.Empty;
                elseTerminates = false;
            }

            current = CombineSequence(before, CombineBranch(thenSummary, elseSummary));
            return thenTerminates && elseTerminates;
        }

        protected override bool Block(BlockSyntax block) =>
            block.ExpandedFrom is { } expanded
                ? InFunction(expanded, () => base.Block(block))
                : base.Block(block);

        protected override void UserFunction(FunctionCall call, FunctionSyntax function)
        {
            var before = current;
            var enclosingLoops = loops.Save();
            var savedSpan = innermostAuthoredCallSpan;
            if (call.Span.IsAuthored)
            {
                innermostAuthoredCallSpan = call.Span;
            }

            loops.EnterExpandedCall(call, function);
            current = FlowSummary.Empty;
            try
            {
                _ = InFunction(function, () =>
                {
                    base.UserFunction(call, function);
                    return false;
                });
            }
            finally
            {
                loops.Restore(enclosingLoops);
                innermostAuthoredCallSpan = savedSpan;
            }

            var callBody = current;
            current = CombineSequence(before, CombineCall(callBody));
        }

        private T InFunction<T>(FunctionSyntax function, Func<T> walk)
        {
            var previousAwaiting = awaitingActorDraw;
            var previousActor = currentActor;
            var previousFunction = currentAuthoredFunction;

            if (function.Span.IsAuthored)
            {
                currentAuthoredFunction = SpellFunction(function.Name);
            }

            if (instanceMethods.TryGetValue(function.Name, out var method) && method.Name == "Draw")
            {
                if (actorSlotsTypes.Contains(method.Owner))
                {
                    awaitingActorDraw = true;
                    currentActor = null;
                }
                else if (actorSlotElementTypes.Contains(method.Owner))
                {
                    awaitingActorDraw = function.IsCompilerGenerated;
                    currentActor = SpellActorType(method.Owner);
                }
                else if (awaitingActorDraw && !function.IsCompilerGenerated)
                {
                    awaitingActorDraw = false;
                    currentActor = SpellActorType(method.Owner);
                }
            }

            try
            {
                return walk();
            }
            finally
            {
                awaitingActorDraw = previousAwaiting;
                currentActor = previousActor;
                currentAuthoredFunction = previousFunction;
            }
        }

        private string SpellFunction(string loweredName) =>
            Options.TargetIntrinsics?.SpellFunction(loweredName) ?? loweredName;

        private string SpellActorType(string loweredType) =>
            Options.TargetIntrinsics is { } intrinsics && intrinsics.TrySpellAggregateType(loweredType, out var spelled)
                ? spelled
                : loweredType;

        private static FlowSummary CombineSequence(FlowSummary a, FlowSummary b)
        {
            if (!a.NormalOut.IsReachable)
            {
                return a;
            }

            var preWait = a.PreWait;
            Sdk2DFrameRegionSummary.RegionExpr? bridgedClosed = null;
            if (b.PreWait is { } bPre)
            {
                if (a.NormalOut.Unwaited is { } au)
                {
                    preWait = Sdk2DFrameRegionSummary.RegionExpr.Choice(preWait, Sdk2DFrameRegionSummary.RegionExpr.Seq(au, bPre));
                }

                if (a.NormalOut.Waited is { } aw)
                {
                    bridgedClosed = Sdk2DFrameRegionSummary.RegionExpr.Seq(aw, bPre);
                }
            }

            return new FlowSummary(
                preWait,
                MergeClosed(a.ClosedFrames, b.ClosedFrames, bridgedClosed),
                NormalOut: Extend(a.NormalOut, b.NormalOut),
                BreakOut: MergeExits(a.BreakOut, Extend(a.NormalOut, b.BreakOut)),
                ContinueOut: MergeExits(a.ContinueOut, Extend(a.NormalOut, b.ContinueOut)),
                ReturnOut: MergeExits(a.ReturnOut, Extend(a.NormalOut, b.ReturnOut)));
        }

        private static FlowSummary CombineBranch(FlowSummary a, FlowSummary b) =>
            new(
                Sdk2DFrameRegionSummary.RegionExpr.Choice(a.PreWait, b.PreWait),
                MergeClosed(a.ClosedFrames, b.ClosedFrames, extra: null),
                MergeBranch(a.NormalOut, b.NormalOut),
                MergeBranch(a.BreakOut, b.BreakOut),
                MergeBranch(a.ContinueOut, b.ContinueOut),
                MergeBranch(a.ReturnOut, b.ReturnOut));

        private static FlowSummary CombineCall(FlowSummary body) =>
            new(
                body.PreWait,
                body.ClosedFrames,
                NormalOut: MergeExits(body.NormalOut, body.ReturnOut),
                BreakOut: ExitState.None,
                ContinueOut: ExitState.None,
                ReturnOut: ExitState.None);

        private static FlowSummary CombineLoop(
            FlowSummary body,
            int? count,
            bool runsAtLeastOnce,
            bool canExitOnCondition,
            out LoopDrawFacts facts)
        {
            var loopBack = MergeExits(body.NormalOut, body.ContinueOut);
            var canRepeatWithoutWait = loopBack.Unwaited is not null;
            // A loop waits every pass when it contains a Frame.Wait and no repeating path reaches the loop header
            // without waiting (a loop that draws and always breaks without waiting still fails banding checks).
            // The tail after one wait and the prefix before the next may
            // both draw, even when every pass waits. Those draws still
            // occupy the same table until the second wait publishes it.
            static bool Draws(Sdk2DFrameRegionSummary.RegionExpr? part) =>
                part is not null && !ReferenceEquals(part, Sdk2DFrameRegionSummary.RegionExpr.Empty);
            bool drawsBeforeExit = Draws(body.PreWait) || Draws(body.BreakOut.Unwaited) || Draws(body.ReturnOut.Unwaited);
            facts = new(
                WaitsEveryPass: body.PreWait is not null && !canRepeatWithoutWait,
                HasOwnedDraws: false,
                DrawsCrossBackEdge: count is not (0 or 1) &&
                    (Draws(loopBack.Unwaited) || Draws(loopBack.Waited) && drawsBeforeExit));

            if (count == 0)
            {
                return FlowSummary.Empty;
            }

            if (count == 1)
            {
                return new FlowSummary(
                    body.PreWait,
                    body.ClosedFrames,
                    NormalOut: MergeExits(loopBack, body.BreakOut),
                    BreakOut: ExitState.None,
                    ContinueOut: ExitState.None,
                    ReturnOut: body.ReturnOut);
            }

            if (canRepeatWithoutWait && count is { } fixedCount)
            {
                var onePass = new FlowSummary(
                    body.PreWait,
                    body.ClosedFrames,
                    NormalOut: loopBack,
                    BreakOut: body.BreakOut,
                    ContinueOut: ExitState.None,
                    ReturnOut: body.ReturnOut);
                var repeated = Power(onePass, fixedCount);
                return new FlowSummary(
                    repeated.PreWait,
                    repeated.ClosedFrames,
                    NormalOut: MergeExits(repeated.NormalOut, repeated.BreakOut),
                    BreakOut: ExitState.None,
                    ContinueOut: ExitState.None,
                    ReturnOut: repeated.ReturnOut);
            }

            // Unified Kleene-star closure over repeating passes:
            //   unwaitedBack == null => no unwaited back-edge (empty prefix)
            //   unwaitedBack != null => uncounted loop that can repeat unwaitedBack arbitrarily before the next pass
            var unwaitedBack = loopBack.Unwaited ?? Sdk2DFrameRegionSummary.RegionExpr.Empty;
            var preWait = body.PreWait is { } pw
                ? Sdk2DFrameRegionSummary.RegionExpr.LoopRepeat(unwaitedBack, pw)
                : null;
            var wrapClosed = loopBack.Waited is { } waitedBack && body.PreWait is { } pw2
                ? Sdk2DFrameRegionSummary.RegionExpr.LoopRepeat(unwaitedBack, Sdk2DFrameRegionSummary.RegionExpr.Seq(waitedBack, pw2))
                : null;
            var closedFrames = MergeClosed(body.ClosedFrames, [], wrapClosed);

            ExitState ExtendFromHeader(ExitState exit)
            {
                if (!exit.IsReachable)
                {
                    return ExitState.None;
                }

                var unwaited = exit.Unwaited is { } eu
                    ? Sdk2DFrameRegionSummary.RegionExpr.LoopRepeat(unwaitedBack, eu)
                    : null;
                var waitedFromBack = loopBack.Waited is { } wb && unwaited is not null
                    ? Sdk2DFrameRegionSummary.RegionExpr.Seq(wb, unwaited)
                    : null;
                return new ExitState(unwaited, Sdk2DFrameRegionSummary.RegionExpr.Choice(waitedFromBack, exit.Waited));
            }

            var afterBody = MergeExits(canExitOnCondition ? loopBack : ExitState.None, body.BreakOut);
            var normalFromPasses = ExtendFromHeader(afterBody);
            var normalOut = runsAtLeastOnce
                ? normalFromPasses
                : MergeBranch(normalFromPasses, ExitState.EmptyUnwaited);
            var returnOut = ExtendFromHeader(body.ReturnOut);

            // An infinite loop with no Frame.Wait and no exit still executes unwaitedBack within one displayed frame.
            if (preWait is null
                && !normalOut.IsReachable
                && !returnOut.IsReachable
                && !ReferenceEquals(unwaitedBack, Sdk2DFrameRegionSummary.RegionExpr.Empty))
            {
                preWait = Sdk2DFrameRegionSummary.RegionExpr.LoopRepeat(unwaitedBack, Sdk2DFrameRegionSummary.RegionExpr.Empty);
            }

            return new FlowSummary(
                preWait,
                closedFrames,
                NormalOut: normalOut,
                BreakOut: ExitState.None,
                ContinueOut: ExitState.None,
                ReturnOut: returnOut);
        }

        private static FlowSummary Power(FlowSummary step, int count)
        {
            var result = FlowSummary.Empty;
            var power = step;
            var remaining = count;
            while (remaining > 0)
            {
                if ((remaining & 1) != 0)
                {
                    result = CombineSequence(result, power);
                }

                remaining >>= 1;
                if (remaining > 0)
                {
                    power = CombineSequence(power, power);
                }
            }

            return result;
        }

        private static ExitState MergeBranch(ExitState left, ExitState right) =>
            new(
                Sdk2DFrameRegionSummary.RegionExpr.Choice(left.Unwaited, right.Unwaited),
                Sdk2DFrameRegionSummary.RegionExpr.Choice(left.Waited, right.Waited));

        private static ExitState MergeExits(ExitState left, ExitState right) =>
            new(
                Sdk2DFrameRegionSummary.RegionExpr.ExitMerge(left.Unwaited, right.Unwaited),
                Sdk2DFrameRegionSummary.RegionExpr.ExitMerge(left.Waited, right.Waited));

        private static ExitState Extend(ExitState prefix, ExitState suffix)
        {
            if (!prefix.IsReachable || !suffix.IsReachable)
            {
                return ExitState.None;
            }

            var unwaited = prefix.Unwaited is { } pu && suffix.Unwaited is { } su
                ? Sdk2DFrameRegionSummary.RegionExpr.Seq(pu, su)
                : null;
            var waitedFromPrefix = prefix.Waited is { } pw && suffix.Unwaited is { } su2
                ? Sdk2DFrameRegionSummary.RegionExpr.Seq(pw, su2)
                : null;
            var waited = Sdk2DFrameRegionSummary.RegionExpr.Choice(waitedFromPrefix, suffix.Waited);
            return new ExitState(unwaited, waited);
        }

        private static IReadOnlyList<Sdk2DFrameRegionSummary.RegionExpr> MergeClosed(
            IReadOnlyList<Sdk2DFrameRegionSummary.RegionExpr> first,
            IReadOnlyList<Sdk2DFrameRegionSummary.RegionExpr> second,
            Sdk2DFrameRegionSummary.RegionExpr? extra)
        {
            var hasExtra = extra is not null && !ReferenceEquals(extra, Sdk2DFrameRegionSummary.RegionExpr.Empty);
            if (!hasExtra)
            {
                if (first.Count == 0)
                {
                    return second;
                }

                if (second.Count == 0)
                {
                    return first;
                }
            }

            var merged = new List<Sdk2DFrameRegionSummary.RegionExpr>(first.Count + second.Count + (hasExtra ? 1 : 0));
            var seen = new HashSet<Sdk2DFrameRegionSummary.RegionExpr>(ReferenceEqualityComparer.Instance);
            foreach (var item in first)
            {
                if (seen.Add(item))
                {
                    merged.Add(item);
                }
            }

            foreach (var item in second)
            {
                if (seen.Add(item))
                {
                    merged.Add(item);
                }
            }

            if (hasExtra && seen.Add(extra!))
            {
                merged.Add(extra!);
            }

            return merged;
        }

        private readonly record struct ExitState(
            Sdk2DFrameRegionSummary.RegionExpr? Unwaited,
            Sdk2DFrameRegionSummary.RegionExpr? Waited)
        {
            public static ExitState None => default;

            public static ExitState EmptyUnwaited => new(Sdk2DFrameRegionSummary.RegionExpr.Empty, null);

            public static ExitState EmptyWaited => new(null, Sdk2DFrameRegionSummary.RegionExpr.Empty);

            public bool IsReachable => Unwaited is not null || Waited is not null;
        }

        private sealed record FlowSummary(
            Sdk2DFrameRegionSummary.RegionExpr? PreWait,
            IReadOnlyList<Sdk2DFrameRegionSummary.RegionExpr> ClosedFrames,
            ExitState NormalOut,
            ExitState BreakOut,
            ExitState ContinueOut,
            ExitState ReturnOut)
        {
            public static FlowSummary Empty { get; } = new(null, [], ExitState.EmptyUnwaited, ExitState.None, ExitState.None, ExitState.None);

            public static FlowSummary Wait { get; } = new(Sdk2DFrameRegionSummary.RegionExpr.Empty, [], ExitState.EmptyWaited, ExitState.None, ExitState.None, ExitState.None);

            public static FlowSummary Break { get; } = new(null, [], ExitState.None, ExitState.EmptyUnwaited, ExitState.None, ExitState.None);

            public static FlowSummary Continue { get; } = new(null, [], ExitState.None, ExitState.None, ExitState.EmptyUnwaited, ExitState.None);

            public static FlowSummary Return { get; } = new(null, [], ExitState.None, ExitState.None, ExitState.None, ExitState.EmptyUnwaited);

            public static FlowSummary SingleDraw(int drawId) =>
                new(null, [], new(Sdk2DFrameRegionSummary.RegionExpr.Single(drawId), null), ExitState.None, ExitState.None, ExitState.None);
        }
    }
}
