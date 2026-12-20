namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// Whole-program sprite residency inference (#4569, roadmap #4565): one flow-sensitive AST traversal of Main
// (followsEmission: true, SkipUnreachableStatements: true) combining strictly two SDK-owned facts:
//   1. pool.SpawnLayer(scene, layer) / pool.SpawnWindow(scene, layer, ...): actor types spawned by Tiled in S.
//   2. Draws dominated by if (Scene.IsActive(S)).
// Everything else (user-variable guards, draws outside actors, code-spawned pools, HUD) remains Resident.
public static partial class Portable2DAnalysis
{
    internal static SpriteResidencyPlan AnalyzeSpriteResidency(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options,
        IReadOnlyList<SdkResourceHandle> declaredScenes,
        IReadOnlyList<TiledSpawnPoolFact> tiledSpawnPools,
        bool hasSceneActivations,
        Sdk2DFrameRegionSummary frameRegions)
    {
        var sceneNames = declaredScenes.ToDictionary(scene => scene.Symbol, scene => scene.Name, StringComparer.Ordinal);
        var collector = new SpriteResidencyCollector(
            functions,
            capabilities,
            options with { SkipUnreachableStatements = true },
            declaredScenes,
            tiledSpawnPools);
        collector.WalkBlock(mainBlock);
        return collector.BuildPlan(sceneNames, hasSceneActivations, frameRegions);
    }

    private sealed class SpriteResidencyCollector : Traversal
    {
        private readonly IReadOnlyList<string> declaredScenes;
        private readonly Dictionary<string, int> sceneIndices;
        private readonly Dictionary<StoragePathKey, TiledSpawnPoolFact> poolsByPath;
        private readonly HashSet<string> actorSlotsTypes;
        private readonly Dictionary<string, (string Owner, string Name)> instanceMethods;
        private readonly Dictionary<string, string> specializationOwners;
        private readonly List<RecordedDraw> draws = [];
        private readonly HashSet<string> activationAdvanceFunctions;

        private SceneDomain currentScenes;
        private TiledSpawnPoolFact? pendingTiledPool;
        private SceneDomain? activeActorScenes;
        private string currentAuthoredFunction = "Main";
        private SourceSpan innermostAuthoredCallSpan;

        public SpriteResidencyCollector(
            ProgramFunctions functions,
            Target2DCapabilities capabilities,
            Sdk2DCollectionOptions options,
            IReadOnlyList<SdkResourceHandle> declaredSceneHandles,
            IReadOnlyList<TiledSpawnPoolFact> tiledSpawnPools)
            : base(functions, capabilities, options, followsEmission: true)
        {
            declaredScenes = declaredSceneHandles.Select(scene => scene.Symbol).ToArray();
            sceneIndices = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < declaredSceneHandles.Count; i++)
            {
                sceneIndices[declaredSceneHandles[i].Symbol] = i;
            }

            currentScenes = SceneDomain.Any(declaredScenes.Count);
            poolsByPath = new Dictionary<StoragePathKey, TiledSpawnPoolFact>();
            foreach (var pool in tiledSpawnPools)
            {
                poolsByPath[new StoragePathKey(pool.StoragePath)] = pool;
            }

            var actorSlotsLowered = SdkProgramIndex.LoweredType(options.Declarations, Portable2DIds.ActorSlotsType);
            actorSlotsTypes = actorSlotsLowered is null
                ? []
                : SdkProgramIndex.SpecializationsOf(options.Declarations, actorSlotsLowered)
                    .Select(symbol => symbol.Lowered)
                    .ToHashSet(StringComparer.Ordinal);
            instanceMethods = options.Declarations
                .Where(symbol => symbol.Kind == DeclarationKind.InstanceMethod)
                .ToDictionary(symbol => symbol.Lowered, symbol => (symbol.Owner, symbol.Name), StringComparer.Ordinal);
            specializationOwners = options.Declarations
                .Where(symbol => symbol.Kind == DeclarationKind.Specialization)
                .ToDictionary(symbol => symbol.Lowered, symbol => symbol.Owner, StringComparer.Ordinal);
            activationAdvanceFunctions = CollectActivationAdvanceFunctions(functions, options.TargetIntrinsics);
        }

        public SpriteResidencyPlan BuildPlan(
            IReadOnlyDictionary<string, string> sceneNames,
            bool hasSceneActivations,
            Sdk2DFrameRegionSummary frameRegions)
        {
            var concurrency = frameRegions.EvaluateSpriteConcurrency();
            var byAsset = new Dictionary<string, List<RecordedDraw>>(StringComparer.Ordinal);
            foreach (var draw in draws)
            {
                if (!byAsset.TryGetValue(draw.SpriteId, out var list))
                {
                    list = [];
                    byAsset[draw.SpriteId] = list;
                }

                list.Add(draw);
            }

            var assets = new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal);
            var drawGuards = new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>();

            foreach (var (spriteId, siteDraws) in byAsset)
            {
                var hasPeak = concurrency.TryGetValue(spriteId, out var peak);
                var maxInstances = hasPeak ? Math.Max(1, peak.Count) : 1;
                IReadOnlyList<SpriteResidentDraw>? multiInstanceDraws = maxInstances > 1 && hasPeak && peak.Sites.Count > 0
                    ? peak.Sites
                    : maxInstances > 1
                        ? siteDraws.Select(draw => new SpriteResidentDraw(draw.AuthoredSpan, draw.EnclosingFunction)).Distinct().ToArray()
                        : null;

                if (declaredScenes.Count == 0 || siteDraws.Any(draw => !draw.EffectiveScenes.IsScoped))
                {
                    var reasons = siteDraws
                        .Where(draw => !draw.EffectiveScenes.IsScoped)
                        .Select(draw => new SpriteResidentDraw(draw.AuthoredSpan, draw.EnclosingFunction))
                        .Distinct()
                        .ToArray();
                    assets[spriteId] = new SpriteAssetResidency(spriteId, SpriteResidency.Resident, [], reasons, maxInstances, multiInstanceDraws);
                    continue;
                }

                var combined = SceneDomain.Empty(declaredScenes.Count);
                foreach (var draw in siteDraws)
                {
                    combined = combined.Union(draw.EffectiveScenes);
                }

                var allowedScenes = combined.SceneList(declaredScenes);
                // An asset scoped to every declared scene (or none) stays Resident with zero draw-guard overhead.
                if (allowedScenes.Count == 0 || allowedScenes.Count == declaredScenes.Count)
                {
                    var reasons = siteDraws
                        .Select(draw => new SpriteResidentDraw(draw.AuthoredSpan, draw.EnclosingFunction))
                        .Distinct()
                        .ToArray();
                    assets[spriteId] = new SpriteAssetResidency(spriteId, SpriteResidency.Resident, [], reasons, maxInstances, multiInstanceDraws);
                    continue;
                }

                assets[spriteId] = new SpriteAssetResidency(spriteId, SpriteResidency.Scene, allowedScenes, [], maxInstances, multiInstanceDraws);

                if (!hasSceneActivations)
                {
                    continue;
                }

                var guard = new SpriteSceneDrawGuard(allowedScenes);
                foreach (var draw in siteDraws)
                {
                    if (draw.DominatedBySceneIsActive.IsScoped && draw.DominatedBySceneIsActive.IsSubsetOf(combined))
                    {
                        continue;
                    }

                    drawGuards[draw.Site] = guard;
                }
            }

            return new SpriteResidencyPlan(declaredScenes, sceneNames, assets, drawGuards);
        }

        protected override void VisitDraw(SpriteDraw draw)
        {

            var site = Sites.ForDraw(draw.Span);
            var effective = activeActorScenes is { } actorScope
                ? currentScenes.Intersect(actorScope)
                : currentScenes;
            var authoredSpan = draw.Span.IsAuthored ? draw.Span : innermostAuthoredCallSpan;
            draws.Add(new RecordedDraw(draw.SpriteId, site, authoredSpan, currentAuthoredFunction, effective, currentScenes));
        }

        protected override void OnExternCall(FunctionSyntax function, FunctionCall call)
        {
            if (Options.TargetIntrinsics is { } intrinsics
                && SdkWorldActivationOperations.TryClassify(TargetIntrinsicResolver.Resolve(function, intrinsics), out var activationKind)
                && activationKind == SdkWorldActivationOperationKind.AdvanceActivation)
            {
                currentScenes = SceneDomain.Any(declaredScenes.Count);
            }
        }

        // A loop that may advance activation, in its body or in a condition read between passes, may run a later pass
        // and leave in another scene.
        protected override void LoopBody(StatementSyntax loop, BlockSyntax body)
        {
            var before = currentScenes;
            var advances = MayAdvanceActivation(loop);
            if (advances)
            {
                currentScenes = SceneDomain.Any(declaredScenes.Count);
            }

            _ = Block(body);

            currentScenes = advances ? SceneDomain.Any(declaredScenes.Count) : before;
        }

        protected override void ForBody(ForSyntax loop)
        {
            var before = currentScenes;
            var advances = MayAdvanceActivation(loop);
            if (advances)
            {
                currentScenes = SceneDomain.Any(declaredScenes.Count);
            }

            _ = Block(loop.Body);

            if (loop.Increment.HasValue)
            {
                Expression(loop.Increment.Value);
            }

            currentScenes = advances ? SceneDomain.Any(declaredScenes.Count) : before;
        }

        protected override bool Arms(IfElseSyntax branch)
        {
            var (whenTrue, whenFalse) = MayAdvanceActivation(branch.Condition)
                ? (SceneDomain.Any(declaredScenes.Count), SceneDomain.Any(declaredScenes.Count))
                : EvaluateCondition(branch.Condition, currentScenes);

            currentScenes = whenTrue;
            var thenTerminates = Block(branch.ThenBlock);
            var thenOut = currentScenes;

            SceneDomain elseOut;
            bool elseTerminates;
            if (branch.ElseBlock.HasValue)
            {
                currentScenes = whenFalse;
                elseTerminates = Block(branch.ElseBlock.Value);
                elseOut = currentScenes;
            }
            else
            {
                elseOut = whenFalse;
                elseTerminates = false;
            }

            currentScenes = (thenTerminates, elseTerminates) switch
            {
                (true, true) => SceneDomain.Empty(declaredScenes.Count),
                (true, false) => elseOut,
                (false, true) => thenOut,
                (false, false) => thenOut.Union(elseOut),
            };
            return thenTerminates && elseTerminates;
        }

        protected override bool Block(BlockSyntax block)
        {
            if (block.ExpandedFrom is not { } expanded)
            {
                return base.Block(block);
            }

            var savedPending = pendingTiledPool;
            var savedActor = activeActorScenes;
            var savedFunction = currentAuthoredFunction;

            if (expanded.Span.IsAuthored)
            {
                currentAuthoredFunction = SpellFunction(expanded.Name);
            }

            if (pendingTiledPool is { } pool
                && !expanded.IsCompilerGenerated
                && instanceMethods.TryGetValue(expanded.Name, out var method)
                && TryActorScenes(pool, method.Owner, out var actorScenes))
            {
                activeActorScenes = actorScenes;
                pendingTiledPool = null;
            }

            try
            {
                return base.Block(block);
            }
            finally
            {
                pendingTiledPool = savedPending;
                activeActorScenes = savedActor;
                currentAuthoredFunction = savedFunction;
            }
        }

        protected override void UserFunction(FunctionCall call, FunctionSyntax function)
        {
            var savedScenes = currentScenes;
            var savedPending = pendingTiledPool;
            var savedActor = activeActorScenes;
            var savedFunction = currentAuthoredFunction;
            var savedSpan = innermostAuthoredCallSpan;

            if (call.Span.IsAuthored)
            {
                innermostAuthoredCallSpan = call.Span;
            }

            if (function.Span.IsAuthored)
            {
                currentAuthoredFunction = SpellFunction(function.Name);
            }

            ApplyPoolScopeForCall(call, function);

            try
            {
                base.UserFunction(call, function);
            }
            finally
            {
                currentScenes = activationAdvanceFunctions.Contains(function.Name)
                    ? SceneDomain.Any(declaredScenes.Count)
                    : savedScenes;
                pendingTiledPool = savedPending;
                activeActorScenes = savedActor;
                currentAuthoredFunction = savedFunction;
                innermostAuthoredCallSpan = savedSpan;
            }
        }

        private void ApplyPoolScopeForCall(FunctionCall call, FunctionSyntax function)
        {
            if (!instanceMethods.TryGetValue(function.Name, out var method))
            {
                return;
            }

            var firstArgument = call.Parameters.FirstOrDefault();

            // Case 1: Method on an ActorSlots<T, N> pool (e.g. pool.Draw(...)).
            if (actorSlotsTypes.Contains(method.Owner))
            {
                if (firstArgument is not null
                    && TryExtractStoragePath(firstArgument, out var poolPath)
                    && poolsByPath.TryGetValue(new StoragePathKey(poolPath), out var matchedPool))
                {
                    pendingTiledPool = matchedPool;
                    activeActorScenes = null;
                }
                else
                {
                    // Code-spawned pool: never inherit an outer pool's actor scope.
                    pendingTiledPool = null;
                    activeActorScenes = null;
                }

                return;
            }

            // Case 2: Method called directly on an element of pool.slots[i] (manual loop over a Tiled-filled pool).
            if (firstArgument is not null
                && TryExtractPoolSlotStoragePath(firstArgument, out var slotPoolPath)
                && poolsByPath.TryGetValue(new StoragePathKey(slotPoolPath), out var slotPool))
            {
                if (!function.IsCompilerGenerated && TryActorScenes(slotPool, method.Owner, out var directScenes))
                {
                    activeActorScenes = directScenes;
                    pendingTiledPool = null;
                }
                else if (function.IsCompilerGenerated)
                {
                    pendingTiledPool = slotPool;
                    activeActorScenes = null;
                }

                return;
            }

            // Case 3: Actor method reached inside a Tiled-filled pool's ActorSlots.Draw or union projection.
            if (pendingTiledPool is { } pool)
            {
                if (!function.IsCompilerGenerated && TryActorScenes(pool, method.Owner, out var actorScenes))
                {
                    activeActorScenes = actorScenes;
                    pendingTiledPool = null;
                }
            }
        }

        private bool TryActorScenes(TiledSpawnPoolFact pool, string loweredOwnerType, out SceneDomain domain)
        {
            if ((pool.ScenesByActorType.TryGetValue(loweredOwnerType, out var scenes)
                    || (specializationOwners.TryGetValue(loweredOwnerType, out var template)
                        && pool.ScenesByActorType.TryGetValue(template, out scenes)))
                && scenes.Count > 0)
            {
                var bits = new bool[declaredScenes.Count];
                foreach (var scene in scenes)
                {
                    if (!sceneIndices.TryGetValue(scene, out var index))
                    {
                        throw new InternalCompilerError($"Spawn pool fact referenced unknown SceneAsset symbol '{scene}'.");
                    }

                    bits[index] = true;
                }

                domain = SceneDomain.FromBits(bits);
                return true;
            }

            domain = default;
            return false;
        }

        private bool TryExtractPoolSlotStoragePath(ExpressionSyntax expression, out List<string> path)
        {
            var unwrapped = UnwrapArgument(expression);
            if (unwrapped is IndexExpressionSyntax { Base: MemberAccessSyntax { Member: "slots" } slotsMember })
            {
                return TryExtractStoragePath(slotsMember.Target, out path);
            }

            path = [];
            return false;
        }

        private bool TryExtractStoragePath(ExpressionSyntax expression, out List<string> path)
        {
            var unwrapped = UnwrapArgument(expression);
            switch (unwrapped)
            {
                case IdentifierSyntax id:
                    var authored = Options.AuthoredLocals.GetValueOrDefault(id.Identifier, id.Identifier);
                    path = [authored];
                    return true;
                case MemberAccessSyntax member:
                    if (TryExtractStoragePath(member.Target, out path))
                    {
                        path.Add(member.Member);
                        return true;
                    }

                    return false;
                default:
                    path = [];
                    return false;
            }
        }

        private static ExpressionSyntax UnwrapArgument(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case NamedArgumentSyntax named:
                        expression = named.Expression;
                        continue;
                    case RefArgumentSyntax reference:
                        expression = reference.Target;
                        continue;
                    default:
                        return expression;
                }
            }
        }

        private (SceneDomain WhenTrue, SceneDomain WhenFalse) EvaluateCondition(ExpressionSyntax expression, SceneDomain input)
        {
            switch (expression)
            {
                case FunctionCall call:
                    return EvaluateCallCondition(call, input);
                case UnaryExpressionSyntax { OperatorSymbol: "!" } unary:
                {
                    var (yes, no) = EvaluateCondition(unary.Operand, input);
                    return (no, yes);
                }
                case BinaryExpressionSyntax { Operator.Symbol: "&&" } and:
                {
                    var left = EvaluateCondition(and.Left, input);
                    var right = EvaluateCondition(and.Right, left.WhenTrue);
                    return (right.WhenTrue, left.WhenFalse.Union(right.WhenFalse));
                }
                case BinaryExpressionSyntax { Operator.Symbol: "||" } or:
                {
                    var left = EvaluateCondition(or.Left, input);
                    var right = EvaluateCondition(or.Right, left.WhenFalse);
                    return (left.WhenTrue.Union(right.WhenTrue), right.WhenFalse);
                }
                case BinaryExpressionSyntax { Operator.Symbol: "==" or "!=" } compare:
                {
                    var equals = compare.Operator.Symbol == "==";
                    if (TryBoolLiteral(compare.Right, out var rightBool))
                    {
                        var (yes, no) = EvaluateCondition(compare.Left, input);
                        return (equals == rightBool) ? (yes, no) : (no, yes);
                    }

                    if (TryBoolLiteral(compare.Left, out var leftBool))
                    {
                        var (yes, no) = EvaluateCondition(compare.Right, input);
                        return (equals == leftBool) ? (yes, no) : (no, yes);
                    }

                    return (input, input);
                }
                case TransientCaptureExpressionSyntax capture:
                    return EvaluateCondition(capture.Expression, input);
                case BoundArgumentsExpressionSyntax bound:
                    return EvaluateCondition(bound.Expression, input);
                default:
                    // User variables, comparisons (player.scene == Lair), and runtime SceneAsset ternaries are never speculated upon.
                    return (input, input);
            }
        }

        private (SceneDomain WhenTrue, SceneDomain WhenFalse) EvaluateCallCondition(FunctionCall call, SceneDomain input)
        {
            if (!Functions.TryGetValue(call.Name, out var function))
            {
                return (input, input);
            }

            if (!function.IsExtern)
            {
                var expanded = LanguageFrontend.ExpandValueHelper(function, call, Functions);
                return EvaluateCondition(expanded, input);
            }

            if (Options.TargetIntrinsics is not { } intrinsics)
            {
                return (input, input);
            }

            var descriptor = TargetIntrinsicResolver.Resolve(function, intrinsics);
            if (!SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind)
                || activationKind != SdkWorldActivationOperationKind.IsActive)
            {
                return (input, input);
            }

            var resolved = TargetIntrinsicResolver.ResolveCall(function, call, intrinsics, Options.ResourceDeclarations);
            var worldName = resolved.CompileTimeOperands
                .Single(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef)
                .Identifier;
            if (worldName is null
                || !Options.ResourceDeclarations.TryResolveHandle(worldName, out var handle)
                || !sceneIndices.TryGetValue(handle.Symbol, out var sceneIndex))
            {
                return (input, input);
            }

            var exact = SceneDomain.Single(declaredScenes.Count, sceneIndex);
            return (input.Intersect(exact), input.WithoutScene(sceneIndex));
        }

        private static bool TryBoolLiteral(ExpressionSyntax expression, out bool value)
        {
            if (expression is IdentifierSyntax { Identifier: "true" })
            {
                value = true;
                return true;
            }

            if (expression is IdentifierSyntax { Identifier: "false" })
            {
                value = false;
                return true;
            }

            value = false;
            return false;
        }

        private string SpellFunction(string loweredName) =>
            Options.TargetIntrinsics?.SpellFunction(loweredName) ?? loweredName;

        // Whether the code of node may advance scene activation: whether a call in it, constant arms pruned as the
        // emitter prunes them, names an advance extern or a function that calls one.
        private bool MayAdvanceActivation(ISyntax node)
        {
            var walk = new CompiledCodeWalker(pruneConstantArms: true);
            walk.Visit(node);
            return walk.Calls.Any(call => activationAdvanceFunctions.Contains(call.Name));
        }

        // The advance externs, and the functions that call one directly or through another.
        private static HashSet<string> CollectActivationAdvanceFunctions(ProgramFunctions functions, TargetIntrinsicCatalog? intrinsics)
        {
            if (intrinsics is null)
            {
                return [];
            }

            var externs = functions.Values
                .Where(function => function.IsExtern
                    && TargetIntrinsicResolver.TryResolve(function, intrinsics, out var descriptor, out _)
                    && SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind)
                    && activationKind == SdkWorldActivationOperationKind.AdvanceActivation)
                .Select(function => function.Name)
                .ToHashSet(StringComparer.Ordinal);
            var result = CompiledCodeWalker.Callers(functions.Values, call => externs.Contains(call.Name));
            result.UnionWith(externs);
            return result;
        }

        private sealed record RecordedDraw(
            string SpriteId,
            Sdk2DCallSite Site,
            SourceSpan AuthoredSpan,
            string EnclosingFunction,
            SceneDomain EffectiveScenes,
            SceneDomain DominatedBySceneIsActive);

        private readonly struct StoragePathKey : IEquatable<StoragePathKey>
        {
            private readonly string[] parts;
            private readonly int hash;

            public StoragePathKey(IReadOnlyList<string> parts)
            {
                this.parts = [.. parts];
                var h = new HashCode();
                foreach (var part in this.parts)
                {
                    h.Add(part, StringComparer.Ordinal);
                }

                hash = h.ToHashCode();
            }

            public bool Equals(StoragePathKey other) => parts.AsSpan().SequenceEqual(other.parts);

            public override bool Equals(object? obj) => obj is StoragePathKey other && Equals(other);

            public override int GetHashCode() => hash;
        }

        // Finite lattice over {NoScene} U DeclaredScenes:
        //   IncludesNoScene == true  => unconstrained (draw may run when no known scene is active -> Resident)
        //   IncludesNoScene == false => scoped to exactly the scenes whose bit is set
        private readonly struct SceneDomain
        {
            private readonly bool includesNoScene;
            private readonly bool[] scenes;

            private SceneDomain(bool includesNoScene, bool[] scenes)
            {
                this.includesNoScene = includesNoScene;
                this.scenes = scenes;
            }

            public bool IsScoped => !includesNoScene;

            public bool IsAny => includesNoScene && scenes.All(present => present);

            public static SceneDomain Any(int sceneCount)
            {
                var bits = new bool[sceneCount];
                Array.Fill(bits, true);
                return new SceneDomain(includesNoScene: true, bits);
            }

            public static SceneDomain Empty(int sceneCount) =>
                new(includesNoScene: false, new bool[sceneCount]);

            public static SceneDomain Single(int sceneCount, int sceneIndex)
            {
                var bits = new bool[sceneCount];
                bits[sceneIndex] = true;
                return new SceneDomain(includesNoScene: false, bits);
            }

            public static SceneDomain FromBits(bool[] bits) =>
                new(includesNoScene: false, bits);

            public SceneDomain Intersect(SceneDomain other)
            {
                var bits = new bool[scenes.Length];
                for (var i = 0; i < bits.Length; i++)
                {
                    bits[i] = scenes[i] && other.scenes[i];
                }

                return new SceneDomain(includesNoScene && other.includesNoScene, bits);
            }

            public SceneDomain Union(SceneDomain other)
            {
                var bits = new bool[scenes.Length];
                for (var i = 0; i < bits.Length; i++)
                {
                    bits[i] = scenes[i] || other.scenes[i];
                }

                return new SceneDomain(includesNoScene || other.includesNoScene, bits);
            }

            public SceneDomain WithoutScene(int sceneIndex)
            {
                var bits = (bool[])scenes.Clone();
                bits[sceneIndex] = false;
                return new SceneDomain(includesNoScene, bits);
            }

            public bool IsSubsetOf(SceneDomain other)
            {
                if (includesNoScene && !other.includesNoScene)
                {
                    return false;
                }

                for (var i = 0; i < scenes.Length; i++)
                {
                    if (scenes[i] && !other.scenes[i])
                    {
                        return false;
                    }
                }

                return true;
            }

            public IReadOnlyList<string> SceneList(IReadOnlyList<string> declaredScenes)
            {
                var result = new List<string>();
                for (var i = 0; i < scenes.Length; i++)
                {
                    if (scenes[i])
                    {
                        result.Add(declaredScenes[i]);
                    }
                }

                return result;
            }
        }
    }
}
