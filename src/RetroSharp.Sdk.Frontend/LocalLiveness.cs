namespace RetroSharp.Sdk;

using System.Collections.Immutable;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>
/// Backward dataflow liveness analysis over a structured statement block (<see cref="BlockSyntax"/>) or
/// <see cref="BoundArgumentsExpressionSyntax"/> (#1485). Assigns each tracked local declaration a binding id
/// respecting lexical shadowing, treats every read or write as a use (since dead stores are still emitted),
/// accounts for roots freely named by called functions (<see cref="ProgramFunctions.FreelyNamedRootsOf"/>),
/// and produces a parallel plan (<see cref="BlockPlan"/>) with O(1) indexed liveness sets for emission.
/// </summary>
internal sealed class LocalLiveness
{
    internal static readonly ImmutableHashSet<int> EmptyLive = [];

    internal abstract class StatementPlan;

    internal sealed class DeclarationPlan(int bindingId) : StatementPlan
    {
        public int BindingId { get; } = bindingId;
    }

    internal sealed class BlockPlan(int count) : StatementPlan
    {
        public ImmutableHashSet<int>[] LiveAfter { get; } = new ImmutableHashSet<int>[count];

        public StatementPlan?[] Children { get; } = new StatementPlan?[count];
    }

    internal sealed class IfPlan(
        ImmutableHashSet<int> thenIn,
        BlockPlan? thenPlan,
        ImmutableHashSet<int> elseIn,
        BlockPlan? elsePlan) : StatementPlan
    {
        public ImmutableHashSet<int> ThenIn { get; } = thenIn;

        public BlockPlan? ThenPlan { get; } = thenPlan;

        public ImmutableHashSet<int> ElseIn { get; } = elseIn;

        public BlockPlan? ElsePlan { get; } = elsePlan;
    }

    internal sealed class WhilePlan(
        ImmutableHashSet<int> loopHead,
        ImmutableHashSet<int> bodyIn,
        BlockPlan? bodyPlan) : StatementPlan
    {
        public ImmutableHashSet<int> LoopHead { get; } = loopHead;

        public ImmutableHashSet<int> BodyIn { get; } = bodyIn;

        public BlockPlan? BodyPlan { get; } = bodyPlan;
    }

    internal sealed class DoWhilePlan(
        ImmutableHashSet<int> bodyIn,
        ImmutableHashSet<int> continueLive,
        BlockPlan bodyPlan) : StatementPlan
    {
        public ImmutableHashSet<int> BodyIn { get; } = bodyIn;

        public ImmutableHashSet<int> ContinueLive { get; } = continueLive;

        public BlockPlan BodyPlan { get; } = bodyPlan;
    }

    internal sealed class ForPlan(
        DeclarationPlan? initializer,
        ImmutableHashSet<int> afterInit,
        ImmutableHashSet<int> bodyIn,
        ImmutableHashSet<int> continueLive,
        BlockPlan bodyPlan) : StatementPlan
    {
        public DeclarationPlan? Initializer { get; } = initializer;

        public ImmutableHashSet<int> AfterInit { get; } = afterInit;

        public ImmutableHashSet<int> BodyIn { get; } = bodyIn;

        public ImmutableHashSet<int> ContinueLive { get; } = continueLive;

        public BlockPlan BodyPlan { get; } = bodyPlan;
    }

    internal sealed record Analysis(int BindingCount, BlockPlan Root, ImmutableHashSet<int> LiveAfterBindings);

    private readonly ProgramFunctions functions;
    private readonly bool trackTopLevel;
    private int bindingCount;

    private LocalLiveness(ProgramFunctions functions, bool trackTopLevel)
    {
        this.functions = functions;
        this.trackTopLevel = trackTopLevel;
    }

    /// <summary>Analyzes a function or block body emitted by <see cref="Statements{TWord, TLoop, TFlow}.EmitBlockWithReturnTarget"/>.</summary>
    public static Analysis AnalyzeBlock(BlockSyntax block, ProgramFunctions functions, bool trackTopLevel)
    {
        var analyzer = new LocalLiveness(functions, trackTopLevel);
        var bound = analyzer.BindBlock(block.Statements, new LexicalEnv(null), scopeDepth: 0);
        if (analyzer.bindingCount == 0)
        {
            return new Analysis(0, EmptyBlockPlan(block.Statements.Count), EmptyLive);
        }

        analyzer.AnalyzeBoundBlock(bound, EmptyLive, EmptyLive, EmptyLive, out var plan);
        return new Analysis(analyzer.bindingCount, plan, EmptyLive);
    }

    /// <summary>Analyzes <see cref="BoundArgumentsExpressionSyntax.Bindings"/> with <paramref name="expression"/> as their live-out uses.</summary>
    public static Analysis AnalyzeBoundArguments(
        IReadOnlyList<StatementSyntax> bindings,
        ExpressionSyntax expression,
        ProgramFunctions functions)
    {
        var analyzer = new LocalLiveness(functions, trackTopLevel: true);
        var bound = analyzer.BindBlock(bindings, new LexicalEnv(null), scopeDepth: 1);
        if (analyzer.bindingCount == 0)
        {
            return new Analysis(0, EmptyBlockPlan(bindings.Count), EmptyLive);
        }

        var expressionUses = analyzer.CollectUses(expression, bound.EndEnv);
        analyzer.AnalyzeBoundBlock(bound, expressionUses, EmptyLive, EmptyLive, out var plan, keepDeclaredLiveAfter: true);
        return new Analysis(analyzer.bindingCount, plan, expressionUses);
    }

    private static BlockPlan EmptyBlockPlan(int count)
    {
        var plan = new BlockPlan(count);
        Array.Fill(plan.LiveAfter, EmptyLive);
        return plan;
    }

    // --- Phase 1: Lexical binding and use collection ---

    private sealed class LexicalEnv(LexicalEnv? parent)
    {
        private readonly Dictionary<string, int> bindings = new(StringComparer.Ordinal);

        public void Bind(string name, int id) => bindings[name] = id;

        public bool TryResolve(string name, out int id)
        {
            for (var current = this; current is not null; current = current.Parent)
            {
                if (current.bindings.TryGetValue(name, out id))
                {
                    return id >= 0;
                }
            }

            id = -1;
            return false;
        }

        public LexicalEnv? Parent { get; } = parent;

        public LexicalEnv Snapshot()
        {
            var copy = new LexicalEnv(Parent);
            foreach (var (k, v) in bindings)
            {
                copy.bindings[k] = v;
            }

            return copy;
        }
    }

    private abstract class BoundStatement;

    private sealed class BoundBlock(BoundStatement[] statements, ImmutableHashSet<int> declared, LexicalEnv endEnv) : BoundStatement
    {
        public BoundStatement[] Statements { get; } = statements;

        public ImmutableHashSet<int> Declared { get; } = declared;

        public LexicalEnv EndEnv { get; } = endEnv;
    }

    private sealed class BoundDeclaration(int bindingId, ImmutableHashSet<int> uses) : BoundStatement
    {
        public int BindingId { get; } = bindingId;

        public ImmutableHashSet<int> Uses { get; } = uses;
    }

    private sealed class BoundExpression(ImmutableHashSet<int> uses) : BoundStatement
    {
        public ImmutableHashSet<int> Uses { get; } = uses;
    }

    private sealed class BoundBreak : BoundStatement;

    private sealed class BoundContinue : BoundStatement;

    private sealed class BoundReturn(ImmutableHashSet<int> uses) : BoundStatement
    {
        public ImmutableHashSet<int> Uses { get; } = uses;
    }

    private sealed class BoundIf(bool? constantTaken, ImmutableHashSet<int> conditionUses, BoundBlock? thenBlock, BoundBlock? elseBlock) : BoundStatement
    {
        public bool? ConstantTaken { get; } = constantTaken;

        public ImmutableHashSet<int> ConditionUses { get; } = conditionUses;

        public BoundBlock? ThenBlock { get; } = thenBlock;

        public BoundBlock? ElseBlock { get; } = elseBlock;
    }

    private sealed class BoundWhile(bool? constantCondition, ImmutableHashSet<int> conditionUses, BoundBlock? body) : BoundStatement
    {
        public bool? ConstantCondition { get; } = constantCondition;

        public ImmutableHashSet<int> ConditionUses { get; } = conditionUses;

        public BoundBlock? Body { get; } = body;
    }

    private sealed class BoundDoWhile(bool? constantCondition, ImmutableHashSet<int> conditionUses, BoundBlock body) : BoundStatement
    {
        public bool? ConstantCondition { get; } = constantCondition;

        public ImmutableHashSet<int> ConditionUses { get; } = conditionUses;

        public BoundBlock Body { get; } = body;
    }

    private sealed class BoundFor(
        BoundStatement? initializer,
        int? initBindingId,
        bool testsOnEntry,
        bool condCanBeFalse,
        ImmutableHashSet<int> conditionUses,
        ImmutableHashSet<int> incrementUses,
        BoundBlock body) : BoundStatement
    {
        public BoundStatement? Initializer { get; } = initializer;

        public int? InitBindingId { get; } = initBindingId;

        public bool TestsOnEntry { get; } = testsOnEntry;

        public bool CondCanBeFalse { get; } = condCanBeFalse;

        public ImmutableHashSet<int> ConditionUses { get; } = conditionUses;

        public ImmutableHashSet<int> IncrementUses { get; } = incrementUses;

        public BoundBlock Body { get; } = body;
    }

    private BoundBlock BindBlock(IReadOnlyList<StatementSyntax> statements, LexicalEnv env, int scopeDepth)
    {
        var bound = new BoundStatement[statements.Count];
        var declared = EmptyLive;
        for (var i = 0; i < statements.Count; i++)
        {
            bound[i] = BindStatement(statements[i], env, scopeDepth, ref declared);
        }

        return new BoundBlock(bound, declared, env.Snapshot());
    }

    private BoundStatement BindStatement(StatementSyntax statement, LexicalEnv env, int scopeDepth, ref ImmutableHashSet<int> declared)
    {
        switch (statement)
        {
            case TextSinkCallSyntax textSinkCall:
                return BindBlock(textSinkCall.Statements, new LexicalEnv(env), scopeDepth + 1);

            case BlockSyntax nestedBlock:
                return BindBlock(nestedBlock.Statements, new LexicalEnv(env), scopeDepth + 1);

            case DeclarationSyntax declaration:
            {
                var uses = EmptyLive;
                if (declaration.ArrayLength.HasValue)
                {
                    uses = uses.Union(CollectUses(declaration.ArrayLength.Value, env));
                }

                if (declaration.Initialization.HasValue)
                {
                    uses = uses.Union(CollectUses(declaration.Initialization.Value, env));
                }

                var tracked = !declaration.IsTransient
                    && (trackTopLevel
                        || scopeDepth > 0
                        || declaration.ExpandedFrom is not null
                        || declaration.CompilerStorage is { WholeProgram: false });

                if (tracked)
                {
                    var id = bindingCount++;
                    env.Bind(declaration.Name, id);
                    declared = declared.Add(id);
                    return new BoundDeclaration(id, uses);
                }

                env.Bind(declaration.Name, -1);
                return new BoundDeclaration(-1, uses);
            }

            case TransientReleaseSyntax:
                return new BoundExpression(EmptyLive);

            case ExpressionStatementSyntax expressionStatement:
                return new BoundExpression(CollectUses(expressionStatement.Expression, env));

            case BreakSyntax:
                return new BoundBreak();

            case ContinueSyntax:
                return new BoundContinue();

            case ReturnSyntax returnSyntax:
                return new BoundReturn(returnSyntax.Expression.HasValue
                    ? CollectUses(returnSyntax.Expression.Value, env)
                    : EmptyLive);

            case IfElseSyntax ifElse:
            {
                var constant = LanguageFrontend.ConstantCondition(ifElse.Condition);
                if (constant == true)
                {
                    var thenOnly = BindBlock(ifElse.ThenBlock.Statements, new LexicalEnv(env), scopeDepth + 1);
                    return new BoundIf(true, EmptyLive, thenOnly, null);
                }

                if (constant == false)
                {
                    var elseOnly = ifElse.ElseBlock.HasValue
                        ? BindBlock(ifElse.ElseBlock.Value.Statements, new LexicalEnv(env), scopeDepth + 1)
                        : null;
                    return new BoundIf(false, EmptyLive, null, elseOnly);
                }

                var condUses = CollectUses(ifElse.Condition, env);
                var thenBlock = BindBlock(ifElse.ThenBlock.Statements, new LexicalEnv(env), scopeDepth + 1);
                var elseBlock = ifElse.ElseBlock.HasValue
                    ? BindBlock(ifElse.ElseBlock.Value.Statements, new LexicalEnv(env), scopeDepth + 1)
                    : null;
                return new BoundIf(null, condUses, thenBlock, elseBlock);
            }

            case WhileSyntax whileSyntax:
            {
                var constant = LanguageFrontend.ConstantCondition(whileSyntax.Condition);
                if (constant == false)
                {
                    return new BoundWhile(false, EmptyLive, null);
                }

                var condUses = CollectUses(whileSyntax.Condition, env);
                var body = BindBlock(whileSyntax.Body.Statements, new LexicalEnv(env), scopeDepth + 1);
                return new BoundWhile(constant, condUses, body);
            }

            case DoWhileSyntax doWhileSyntax:
            {
                var body = BindBlock(doWhileSyntax.Body.Statements, new LexicalEnv(env), scopeDepth + 1);
                var condUses = CollectUses(doWhileSyntax.Condition, env);
                var constant = LanguageFrontend.ConstantCondition(doWhileSyntax.Condition);
                return new BoundDoWhile(constant, condUses, body);
            }

            case RangeForSyntax rangeFor:
            {
                var forEnv = new LexicalEnv(env);
                var startUses = CollectUses(rangeFor.Start, forEnv);
                var id = bindingCount++;
                forEnv.Bind(rangeFor.Identifier, id);
                var init = new BoundDeclaration(id, startUses);

                var normalized = LanguageFrontend.NormalizeRangeFor(rangeFor);
                var testsOnEntry = normalized.Condition.HasValue && !LanguageFrontend.ForConditionHoldsOnEntry(normalized);
                var condUses = CollectUses(rangeFor.End, forEnv).Add(id);
                var incUses = EmptyLive.Add(id);
                var body = BindBlock(rangeFor.Body.Statements, new LexicalEnv(forEnv), scopeDepth + 2);
                return new BoundFor(init, id, testsOnEntry, condCanBeFalse: true, condUses, incUses, body);
            }

            case ForSyntax forSyntax:
            {
                var forEnv = new LexicalEnv(env);
                var forDeclared = EmptyLive;
                BoundStatement? init = null;
                int? initId = null;
                if (forSyntax.Initializer.HasValue)
                {
                    init = BindStatement(forSyntax.Initializer.Value, forEnv, scopeDepth + 1, ref forDeclared);
                    if (init is BoundDeclaration { BindingId: >= 0 } decl)
                    {
                        initId = decl.BindingId;
                    }
                }

                var testsOnEntry = forSyntax.Condition.HasValue && !LanguageFrontend.ForConditionHoldsOnEntry(forSyntax);
                var condCanBeFalse = forSyntax.Condition.HasValue && LanguageFrontend.ConstantCondition(forSyntax.Condition.Value) != true;
                var condUses = forSyntax.Condition.HasValue ? CollectUses(forSyntax.Condition.Value, forEnv) : EmptyLive;
                var incUses = forSyntax.Increment.HasValue ? CollectUses(forSyntax.Increment.Value, forEnv) : EmptyLive;
                var body = BindBlock(forSyntax.Body.Statements, new LexicalEnv(forEnv), scopeDepth + 2);
                return new BoundFor(init, initId, testsOnEntry, condCanBeFalse, condUses, incUses, body);
            }

            default:
                return new BoundExpression(EmptyLive);
        }
    }

    private ImmutableHashSet<int> CollectUses(ExpressionSyntax expression, LexicalEnv env)
    {
        var collector = new UseCollector(env, functions);
        collector.Visit(expression);
        return collector.Uses;
    }

    private sealed class UseCollector(LexicalEnv env, ProgramFunctions functions) : SyntaxWalker
    {
        private readonly Stack<HashSet<string>> shadows = [];

        public ImmutableHashSet<int> Uses { get; private set; } = EmptyLive;

        protected override void VisitIdentifier(IdentifierSyntax node) => RecordName(node.Identifier);

        protected override void VisitIdentifierLValue(IdentifierLValue node) => RecordName(node.Identifier);

        protected override void VisitFunctionCall(FunctionCall node)
        {
            base.VisitFunctionCall(node);
            foreach (var root in functions.FreelyNamedRootsOf(node.Name))
            {
                RecordName(root);
            }
        }

        protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
        {
            if (node.Selects is { } selectsTrue)
            {
                Visit(selectsTrue ? node.WhenTrue : node.WhenFalse);
                return;
            }

            base.VisitConditionalExpression(node);
        }

        protected override void VisitBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
        {
            var shadow = new HashSet<string>(StringComparer.Ordinal);
            shadows.Push(shadow);
            try
            {
                foreach (var binding in node.Bindings)
                {
                    Visit(binding);
                }

                Visit(node.Expression);
            }
            finally
            {
                shadows.Pop();
            }
        }

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            if (node.ArrayLength.HasValue)
            {
                Visit(node.ArrayLength.Value);
            }

            if (node.Initialization.HasValue)
            {
                Visit(node.Initialization.Value);
            }

            if (shadows.TryPeek(out var current))
            {
                current.Add(node.Name);
            }
        }

        protected override void VisitBlock(BlockSyntax node)
        {
            shadows.Push(new HashSet<string>(StringComparer.Ordinal));
            try
            {
                base.VisitBlock(node);
            }
            finally
            {
                shadows.Pop();
            }
        }

        // Compile-time only operators never read runtime storage.
        protected override void VisitSizeOf(SizeOfSyntax node) { }
        protected override void VisitOffsetOf(OffsetOfSyntax node) { }
        protected override void VisitCountOf(CountOfSyntax node) { }

        private void RecordName(string name)
        {
            foreach (var shadow in shadows)
            {
                if (shadow.Contains(name))
                {
                    return;
                }
            }

            if (env.TryResolve(name, out var id))
            {
                Uses = Uses.Add(id);
            }
        }
    }

    // --- Phase 2: Backward dataflow liveness ---

    private ImmutableHashSet<int> AnalyzeBoundBlock(
        BoundBlock block,
        ImmutableHashSet<int> liveAfter,
        ImmutableHashSet<int> liveBreak,
        ImmutableHashSet<int> liveContinue,
        out BlockPlan plan,
        bool keepDeclaredLiveAfter = false)
    {
        plan = new BlockPlan(block.Statements.Length);
        var live = keepDeclaredLiveAfter ? liveAfter : liveAfter.Except(block.Declared);
        for (var i = block.Statements.Length - 1; i >= 0; i--)
        {
            plan.LiveAfter[i] = live;
            live = AnalyzeBoundStatement(block.Statements[i], live, liveBreak, liveContinue, out plan.Children[i]);
        }

        return live.Except(block.Declared);
    }

    private ImmutableHashSet<int> AnalyzeBoundStatement(
        BoundStatement statement,
        ImmutableHashSet<int> liveAfter,
        ImmutableHashSet<int> liveBreak,
        ImmutableHashSet<int> liveContinue,
        out StatementPlan? plan)
    {
        switch (statement)
        {
            case BoundBlock nested:
            {
                var liveIn = AnalyzeBoundBlock(nested, liveAfter, liveBreak, liveContinue, out var blockPlan);
                plan = blockPlan;
                return liveIn;
            }

            case BoundDeclaration decl:
            {
                plan = decl.BindingId >= 0 ? new DeclarationPlan(decl.BindingId) : null;
                var afterWithoutSelf = decl.BindingId >= 0 ? liveAfter.Remove(decl.BindingId) : liveAfter;
                return afterWithoutSelf.Union(decl.Uses);
            }

            case BoundExpression expr:
                plan = null;
                return liveAfter.Union(expr.Uses);

            case BoundBreak:
                plan = null;
                return liveBreak;

            case BoundContinue:
                plan = null;
                return liveContinue;

            case BoundReturn ret:
                plan = null;
                return ret.Uses;

            case BoundIf ifStmt:
            {
                if (ifStmt.ConstantTaken == true)
                {
                    var thenIn = AnalyzeBoundBlock(ifStmt.ThenBlock!, liveAfter, liveBreak, liveContinue, out var thenPlan);
                    plan = new IfPlan(thenIn, thenPlan, EmptyLive, null);
                    return thenIn;
                }

                if (ifStmt.ConstantTaken == false)
                {
                    if (ifStmt.ElseBlock is null)
                    {
                        plan = new IfPlan(EmptyLive, null, liveAfter, null);
                        return liveAfter;
                    }

                    var elseIn = AnalyzeBoundBlock(ifStmt.ElseBlock, liveAfter, liveBreak, liveContinue, out var elsePlan);
                    plan = new IfPlan(EmptyLive, null, elseIn, elsePlan);
                    return elseIn;
                }

                var tIn = AnalyzeBoundBlock(ifStmt.ThenBlock!, liveAfter, liveBreak, liveContinue, out var tPlan);
                BlockPlan? ePlan = null;
                var eIn = ifStmt.ElseBlock is not null
                    ? AnalyzeBoundBlock(ifStmt.ElseBlock, liveAfter, liveBreak, liveContinue, out ePlan)
                    : liveAfter;
                plan = new IfPlan(tIn, tPlan, eIn, ePlan);
                return ifStmt.ConditionUses.Union(tIn).Union(eIn);
            }

            case BoundWhile whileStmt:
            {
                if (whileStmt.ConstantCondition == false)
                {
                    plan = new WhilePlan(liveAfter, EmptyLive, null);
                    return liveAfter;
                }

                var exitLive = whileStmt.ConstantCondition == true ? EmptyLive : liveAfter;
                var loopHead = whileStmt.ConditionUses.Union(exitLive);
                ImmutableHashSet<int> bodyIn;
                BlockPlan bodyPlan;
                while (true)
                {
                    bodyIn = AnalyzeBoundBlock(whileStmt.Body!, loopHead, liveAfter, loopHead, out bodyPlan);
                    var nextHead = whileStmt.ConditionUses.Union(bodyIn).Union(exitLive);
                    if (nextHead.SetEquals(loopHead))
                    {
                        break;
                    }

                    loopHead = nextHead;
                }

                plan = new WhilePlan(loopHead, bodyIn, bodyPlan);
                return loopHead;
            }

            case BoundDoWhile doWhileStmt:
            {
                var exitLive = doWhileStmt.ConstantCondition == true ? EmptyLive : liveAfter;
                var bodyIn = EmptyLive;
                ImmutableHashSet<int> continueLive;
                BlockPlan bodyPlan;
                while (true)
                {
                    continueLive = doWhileStmt.ConditionUses.Union(bodyIn).Union(exitLive);
                    var nextBodyIn = AnalyzeBoundBlock(doWhileStmt.Body, continueLive, liveAfter, continueLive, out bodyPlan);
                    if (nextBodyIn.SetEquals(bodyIn))
                    {
                        break;
                    }

                    bodyIn = nextBodyIn;
                }

                plan = new DoWhilePlan(bodyIn, continueLive, bodyPlan);
                return bodyIn;
            }

            case BoundFor forStmt:
            {
                var exitLive = forStmt.CondCanBeFalse ? liveAfter : EmptyLive;
                var condLive = forStmt.ConditionUses.Union(exitLive);
                var bodyIn = EmptyLive;
                ImmutableHashSet<int> continueLive;
                BlockPlan bodyPlan;
                while (true)
                {
                    continueLive = forStmt.IncrementUses.Union(condLive);
                    var nextBodyIn = AnalyzeBoundBlock(forStmt.Body, continueLive, liveAfter, continueLive, out bodyPlan);
                    var nextCondLive = forStmt.ConditionUses.Union(nextBodyIn).Union(exitLive);
                    if (nextBodyIn.SetEquals(bodyIn) && nextCondLive.SetEquals(condLive))
                    {
                        break;
                    }

                    bodyIn = nextBodyIn;
                    condLive = nextCondLive;
                }

                var afterInit = forStmt.TestsOnEntry ? condLive : bodyIn;
                ImmutableHashSet<int> initIn;
                DeclarationPlan? initPlan = null;
                if (forStmt.Initializer is not null)
                {
                    initIn = AnalyzeBoundStatement(forStmt.Initializer, afterInit, liveBreak, liveContinue, out var rawInitPlan);
                    initPlan = rawInitPlan as DeclarationPlan;
                }
                else
                {
                    initIn = afterInit;
                }

                if (forStmt.InitBindingId is { } initId)
                {
                    initIn = initIn.Remove(initId);
                }

                plan = new ForPlan(initPlan, afterInit, bodyIn, continueLive, bodyPlan);
                return initIn;
            }

            default:
                plan = null;
                return liveAfter;
        }
    }
}
