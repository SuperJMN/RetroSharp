using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Erases the calls of statement-bodied value helpers, inline or not, before target collectors and backends observe
/// the program; any use of such a value but as the whole value of a local was first stored in a local of its own
/// (<see cref="ArgumentEvaluation"/>). A helper that is not inline and returns a scalar or an enum is called through
/// its result form (<see cref="ResultForms.Get"/>, #3825), a void function a target shares or expands as any other; an
/// inline one, and one that returns a struct, is expanded here, in the local the call fills
/// (<see cref="Fill"/>).
/// A value function called as a statement of its own, and a <c>=&gt;</c> body of a void function,
/// keep what the returned expression does: its calls and writes stay as statements, in the order
/// the expression evaluates them.
/// </summary>
internal static class InlineValueStatementLowerer
{
    /// <param name="binding">The bind of the program, which is not yet folded: its expansions read constants through it (#4048).</param>
    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding)
    {
        // A value helper whose returned expression holds such a value takes it in a local and so becomes one
        // computed by statements, whose callers store its value in turn.
        var helpers = -1;
        while (program.Functions.Count(function => InlineValueStatementContract.IsStatementBodiedValueHelper(function, binding.Names)) is var count && count > helpers)
        {
            helpers = count;
            program = ArgumentEvaluation.Evaluate(program, binding);
        }

        Diagnostics.ThrowIfAny(ValidateHelperContracts(program.Functions.Where(InlineValueStatementContract.HasStatementValueBody), StaticMethodSpellings.Build(program), binding.Names));

        // A call names its function (ProgramFunctions): the bind has judged the arguments of every call it names, and a
        // call it did not judge that the function does not take fails where its arguments are bound. The program's
        // functions keep the bind, which each expansion below reads its constants through.
        var named = ProgramFunctions.Of(program, binding).Values;
        var candidates = named.Where(function => InlineValueStatementContract.IsStatementBodiedValueHelper(function, binding.Names)).ToDictionary(function => function.Name, StringComparer.Ordinal);
        var valueFunctions = named.Where(function => InlineValueStatementContract.IsExpandedValueFunction(function, binding.Names)).ToDictionary(function => function.Name, StringComparer.Ordinal);

        var ordinal = 0;
        var loweredHelpers = new Dictionary<FunctionSyntax, FunctionSyntax>();
        var loweringHelpers = new HashSet<FunctionSyntax>();

        var resultForms = new ResultForms(program, binding);

        // Only the functions ArgumentEvaluation judged: a function nothing calls is never compiled, so it stays as written.
        var reachable = ArgumentCapture.Reachable(program);
        var functions = new List<FunctionSyntax>(program.Functions.Count);
        foreach (var function in program.Functions)
        {
            if (!reachable.Contains(function))
            {
                functions.Add(function);
                continue;
            }

            if (InlineValueStatementContract.IsStatementBodiedValueHelper(function, binding.Names))
            {
                functions.Add(LowerHelper(
                    function,
                    candidates,
                    valueFunctions,
                    program,
                    loweredHelpers,
                    loweringHelpers,
                    resultForms,
                    ref ordinal));
                continue;
            }

            var lowered = LowerBlock(
                DiscardVoidReturnValue(function),
                function,
                candidates,
                valueFunctions,
                program,
                loweredHelpers,
                loweringHelpers,
                resultForms,
                ref ordinal);
            functions.Add(function.WithBlock(lowered));
        }

        functions.AddRange(resultForms.Added);
        var result = program.With(functions: functions);
        Diagnostics.ThrowIfAny(ResidualCallDiagnostics(result, candidates.Keys).ToList());

        return result;
    }

    /// <summary>The name of the parameter a result form stores its value in, which no identifier an author writes is.</summary>
    internal const string ResultParameterName = "$result";

    /// <summary>The parameter of a result form that receives the value (<see cref="ParameterSyntax.ResultOf"/>); null for any other function.</summary>
    internal static ParameterSyntax? ResultParameter(FunctionSyntax function) =>
        function.Parameters.FirstOrDefault(parameter => parameter.ResultOf is not null);

    // Whether the calls of a value function computed by statements go through its result form: it returns a scalar
    // or an enum, which a slot holds, and is not inline. An inline function is expanded at each call whatever a
    // target would choose, so its calls are expanded here, as those that return a struct are, and the
    // later passes fold each copy with the constants its call gives.
    private static bool HasResultForm(FunctionSyntax helper, ProgramSyntax program) =>
        !helper.IsInline && IsScalar(helper.Type, program);

    // A lowered body can already call a result form before this pass publishes its output.
    // Expand against the functions that body can call, so the usual effect analysis sees their writes.
    private sealed class ResultForms(ProgramSyntax program, NameBinding binding)
    {
        private readonly Dictionary<string, FunctionSyntax> byHelper = program.Functions
            .Where(function => ResultParameter(function) is not null)
            .ToDictionary(function => ResultParameter(function)!.ResultOf!, StringComparer.Ordinal);
        private ProgramFunctions? functions;

        public List<FunctionSyntax> Added { get; } = [];

        public ProgramFunctions Functions => functions ??= ProgramFunctions.Of(
            Added.Count == 0 ? program : program.With(functions: [.. program.Functions, .. Added]), binding);

        // The result form of a value function computed by statements that returns a scalar or an enum (#3825): a void
        // function with the same body and one more parameter, a ref one of the function's type, which each return stores
        // before it returns, as a compiler returns in a place its caller names what no register holds (clang's sret). The
        // call that is the whole value of a local calls it with that local (Stored), so the function is one more void
        // function for every stage after this one: a target expands it where it is called, each return writing the local
        // and leaving the copy, or shares one body whose result a slot holds (SharedBody.Result). The value function
        // itself stays, for a call that stands as a statement of its own and for the functions nothing reaches, which
        // call it as written. helper is the value function with its own calls lowered.
        public FunctionSyntax Get(FunctionSyntax helper)
        {
            if (byHelper.TryGetValue(helper.Name, out var form))
            {
                return form;
            }

            var result = new ParameterSyntax(helper.Type, ResultParameterName, Maybe<ExpressionSyntax>.None, isRef: true) { ResultOf = helper.Name }.From(helper);
            form = new FunctionSyntax(
                "void",
                $"{helper.Name}{ResultParameterName}",
                [.. helper.Parameters, result],
                StoredReturns(helper.Block),
                attributes: helper.Attributes).From(helper).Rebuilt(helper);
            byHelper.Add(helper.Name, form);
            Added.Add(form);
            functions = null;
            return form;
        }
    }

    // A block with each return of a value storing it in the result parameter before it returns, both in the return's
    // place among the block's statements. ends says that nothing of the function runs after the block: a return that
    // is the last statement of such a block, or of a branch of an if or a switch that is, only stores, since the
    // function ends there without a jump to its end. No transient capture is held there for a jump to release: the
    // release of one taken in a block is a statement after it, so a statement that follows a capture is never last.
    private static BlockSyntax StoredReturns(BlockSyntax block, bool ends = true) =>
        block.WithStatements([.. block.Statements.SelectMany((statement, at) => StoredReturns(statement, ends && at == block.Statements.Count - 1))]).From(block);

    private static IEnumerable<StatementSyntax> StoredReturns(StatementSyntax statement, bool ends) => statement switch
    {
        ReturnSyntax { Expression.HasValue: true } returned =>
        [
            new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue(ResultParameterName), returned.Expression.Value)).From(returned),
            .. ends ? Array.Empty<StatementSyntax>() : [new ReturnSyntax(Maybe<ExpressionSyntax>.None).From(returned)],
        ],
        BlockSyntax nested => [StoredReturns(nested, ends)],
        IfElseSyntax conditional =>
        [
            new IfElseSyntax(
                conditional.Condition,
                StoredReturns(conditional.ThenBlock, ends),
                conditional.ElseBlock.Map(otherwise => StoredReturns(otherwise, ends))).From(conditional),
        ],
        WhileSyntax loop => [new WhileSyntax(loop.Condition, StoredReturns(loop.Body, ends: false)).From(loop)],
        DoWhileSyntax loop => [new DoWhileSyntax(StoredReturns(loop.Body, ends: false), loop.Condition).From(loop)],
        ForSyntax loop => [new ForSyntax(loop.Initializer, loop.Condition, loop.Increment, StoredReturns(loop.Body, ends: false)).From(loop)],
        RangeForSyntax loop => [loop.With(body: StoredReturns(loop.Body, ends: false))],
        SwitchSyntax choice =>
        [
            new SwitchSyntax(
                choice.Subject,
                [.. choice.Cases.Select(item => new SwitchCaseSyntax(item.Patterns, StoredReturns(item.Block, ends)).From(item))],
                choice.DefaultBlock.Map(fallback => StoredReturns(fallback, ends))).From(choice),
        ],
        _ => [statement],
    };

    // The call of a result form that stores in destination the value call asks its value function for.
    private static StatementSyntax Stored(FunctionSyntax form, FunctionCall call, string destination) =>
        new ExpressionStatementSyntax(new FunctionCall(
            form.Name,
            [.. call.Parameters, new NamedArgumentSyntax(ResultParameterName, new RefArgumentSyntax(new IdentifierSyntax(destination)))]).From(call).Rebuilt(call));

    // A void function's terminal return keeps what its expression does, as a void => body states.
    private static BlockSyntax DiscardVoidReturnValue(FunctionSyntax function) =>
        function.Type == "void" && function.Block.Statements is [.., ReturnSyntax { Expression.HasValue: true } returned]
            ? new BlockSyntax([.. function.Block.Statements.SkipLast(1), .. KeptEffects(returned.Expression.Value)])
            : function.Block;

    private static FunctionSyntax LowerHelper(
        FunctionSyntax helper,
        IReadOnlyDictionary<string, FunctionSyntax> candidates,
        IReadOnlyDictionary<string, FunctionSyntax> valueFunctions,
        ProgramSyntax program,
        IDictionary<FunctionSyntax, FunctionSyntax> loweredHelpers,
        ISet<FunctionSyntax> loweringHelpers,
        ResultForms resultForms,
        ref int ordinal)
    {
        if (loweredHelpers.TryGetValue(helper, out var lowered))
        {
            return lowered;
        }

        if (!loweringHelpers.Add(helper))
        {
            throw Diagnostics.Error(
                helper.Span,
                DiagnosticCodes.InlineValueHelperCycle,
                $"value helper composition cycle involving '{StaticMethodSpellings.Build(program).Spell(helper.Name)}' is unsupported.");
        }

        try
        {
            var block = LowerBlock(
                helper.Block,
                helper,
                candidates,
                valueFunctions,
                program,
                loweredHelpers,
                loweringHelpers,
                resultForms,
                ref ordinal);
            lowered = helper.WithBlock(block);
            loweredHelpers.Add(helper, lowered);
            return lowered;
        }
        finally
        {
            loweringHelpers.Remove(helper);
        }
    }

    private static Diagnostic Contract(SourceSpan location, string message) =>
        Diagnostics.At(location, DiagnosticCodes.InlineValueHelperContract, message);

    private static List<Diagnostic> ValidateHelperContracts(IEnumerable<FunctionSyntax> functions, StaticMethodSpellings spellings, ConstantNames names)
    {
        var errors = new List<Diagnostic>();
        foreach (var function in functions)
        {
            var helper = spellings.Spell(function.Name);
            foreach (var bare in InlineValueStatementContract.EnumerateReturns(function.Block).Where(returned => returned.Expression.HasNoValue))
            {
                errors.Add(Contract(bare.Span, $"value helper '{helper}' returns without a value; write the value it returns, as 'return <value>;'."));
            }

            if (!InlineValueStatementContract.AlwaysReturns(function.Block, names))
            {
                errors.Add(Contract(function.Span, $"value helper '{helper}' does not return a value on every path; end each path with 'return <value>;'."));
            }
        }

        return errors;
    }

    // owner is the function whose author wrote the block's calls.
    private static BlockSyntax LowerBlock(
        BlockSyntax block,
        FunctionSyntax owner,
        IReadOnlyDictionary<string, FunctionSyntax> candidates,
        IReadOnlyDictionary<string, FunctionSyntax> valueFunctions,
        ProgramSyntax program,
        IDictionary<FunctionSyntax, FunctionSyntax> loweredHelpers,
        ISet<FunctionSyntax> loweringHelpers,
        ResultForms resultForms,
        ref int ordinal)
    {
        var statements = new List<StatementSyntax>();
        var spellings = new Lazy<StaticMethodSpellings>(() => StaticMethodSpellings.Build(program));
        string Quote(FunctionCall call) => ExpressionSourceText.Write(call, owner, spellings.Value);
        var nextOrdinal = ordinal;
        var exprLowerer = new BoundExpressionLowerer(bindings =>
        {
            var loweredBindings = LowerBlock(
                new BlockSyntax([.. bindings]), owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal).Statements;
            return loweredBindings;
        });
        ExpressionSyntax LowerExpr(ExpressionSyntax expr) => exprLowerer.Lower(expr);
        foreach (var statement in block.Statements)
        {
            var first = statements.Count;
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    statements.Add(LowerBlock(
                        nestedBlock,
                        owner,
                        candidates,
                        valueFunctions,
                        program,
                        loweredHelpers,
                        loweringHelpers,
                        resultForms,
                        ref nextOrdinal));
                    break;
                case DeclarationSyntax declaration:
                    // The missing call would build the aggregate in this local. Keep the call for
                    // emission in place of its stores, leaving no aggregate initializer to copy.
                    if (declaration.Initialization is { HasValue: true, Value: FunctionCall { MissingVariant: not null } missing }
                        && !IsScalar(declaration.Type, program))
                    {
                        statements.Add(Declared(declaration, Maybe<ExpressionSyntax>.None));
                        statements.Add(new ExpressionStatementSyntax(missing).From(missing));
                    }
                    else if (declaration.Initialization.HasValue
                        && declaration.Initialization.Value is FunctionCall call
                        && candidates.TryGetValue(call.Name, out var helper))
                    {
                        helper = LowerHelper(
                            helper,
                            candidates,
                            valueFunctions,
                            program,
                            loweredHelpers,
                            loweringHelpers,
                            resultForms,
                            ref nextOrdinal);
                        statements.AddRange(HasResultForm(helper, program)
                            ? [Declared(declaration, Maybe<ExpressionSyntax>.None), Stored(resultForms.Get(helper), call, declaration.Name)]
                            : Fill(helper, call, Quote(call), declaration.Name, declaration, nextOrdinal++, name => spellings.Value.Spell(name), resultForms.Functions, caller: owner));
                    }
                    else if (declaration.Initialization.HasValue)
                    {
                        var init = LowerExpr(declaration.Initialization.Value);
                        statements.Add(ReferenceEquals(init, declaration.Initialization.Value) ? declaration : declaration.With(initialization: Maybe.From(init)));
                    }
                    else
                    {
                        statements.Add(declaration);
                    }
                    break;
                // A value assigned whole to a local of its type is filled in place, as ArgumentEvaluation decided; it
                // stored every other value first in a local of its type.
                case ExpressionStatementSyntax { Expression: AssignmentSyntax { OperatorSymbol: "=", Right: FunctionCall { MissingVariant.ResultType: { } type } unavailable } }
                    when !IsScalar(type, program):
                    statements.Add(new ExpressionStatementSyntax(unavailable).From(unavailable));
                    break;
                case ExpressionStatementSyntax
                {
                    Expression: AssignmentSyntax { OperatorSymbol: "=", Left: IdentifierLValue identifier, Right: FunctionCall assignmentCall },
                }
                    when candidates.TryGetValue(assignmentCall.Name, out var assignmentHelper):
                    assignmentHelper = LowerHelper(
                        assignmentHelper,
                        candidates,
                        valueFunctions,
                        program,
                        loweredHelpers,
                        loweringHelpers,
                        resultForms,
                        ref nextOrdinal);
                    statements.AddRange(HasResultForm(assignmentHelper, program)
                        ? [Stored(resultForms.Get(assignmentHelper), assignmentCall, identifier.Identifier)]
                        : Fill(assignmentHelper, assignmentCall, Quote(assignmentCall), identifier.Identifier, null, nextOrdinal++, name => spellings.Value.Spell(name), resultForms.Functions, caller: owner));
                    break;
                case ExpressionStatementSyntax { Expression: FunctionCall discardedCall }
                    when valueFunctions.TryGetValue(discardedCall.Name, out var valueFunction):
                    // The body runs where the call stands, and its returned expression for what it does; an argument
                    // with effects has run before the statement (ArgumentEvaluation).
                    if (!loweringHelpers.Add(valueFunction))
                    {
                        throw Diagnostics.Error(
                            discardedCall.Span,
                            DiagnosticCodes.InlineValueHelperCycle,
                            $"value helper composition cycle involving '{spellings.Value.Spell(valueFunction.Name)}' is unsupported.");
                    }

                    try
                    {
                        statements.AddRange(LowerBlock(
                            new BlockSyntax([.. Discarded(valueFunction, discardedCall, Quote(discardedCall), nextOrdinal++, name => spellings.Value.Spell(name), origins: null, program: program, caller: owner)]),
                            valueFunction,
                            candidates,
                            valueFunctions,
                            program,
                            loweredHelpers,
                            loweringHelpers,
                            resultForms,
                            ref nextOrdinal).Statements);
                    }
                    finally
                    {
                        loweringHelpers.Remove(valueFunction);
                    }

                    break;
                case ExpressionStatementSyntax expressionStatement:
                    var loweredExpr = LowerExpr(expressionStatement.Expression);
                    statements.Add(ReferenceEquals(loweredExpr, expressionStatement.Expression) ? expressionStatement : new ExpressionStatementSyntax(loweredExpr));
                    break;
                case IfElseSyntax conditional:
                    var elseBlock = conditional.ElseBlock.HasValue
                        ? Maybe.From(LowerBlock(conditional.ElseBlock.Value, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal))
                        : Maybe<BlockSyntax>.None;
                    statements.Add(new IfElseSyntax(
                        LowerExpr(conditional.Condition),
                        LowerBlock(conditional.ThenBlock, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal),
                        elseBlock));
                    break;
                case WhileSyntax loop:
                    statements.Add(new WhileSyntax(LowerExpr(loop.Condition), LowerBlock(loop.Body, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal)));
                    break;
                case DoWhileSyntax loop:
                    statements.Add(new DoWhileSyntax(LowerBlock(loop.Body, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal), LowerExpr(loop.Condition)));
                    break;
                case ForSyntax loop:
                    IReadOnlyList<StatementSyntax> initializer = loop.Initializer.HasValue
                        ? LowerBlock(new BlockSyntax([loop.Initializer.Value]), owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal).Statements
                        : [];
                    var body = LowerBlock(loop.Body, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal);
                    statements.Add(Loop(initializer, slot => new ForSyntax(slot, loop.Condition.Map(LowerExpr), loop.Increment.Map(LowerExpr), body).From(loop)));
                    break;
                case RangeForSyntax loop:
                    statements.Add(loop.With(start: LowerExpr(loop.Start), end: LowerExpr(loop.End), body: LowerBlock(loop.Body, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal)));
                    break;
                case SwitchSyntax switchSyntax:
                    var cases = new List<SwitchCaseSyntax>();
                    foreach (var item in switchSyntax.Cases)
                    {
                        cases.Add(new SwitchCaseSyntax(
                            item.Patterns,
                            LowerBlock(item.Block, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal)).From(item));
                    }
                    var defaultBlock = switchSyntax.DefaultBlock.HasValue
                        ? Maybe.From(LowerBlock(switchSyntax.DefaultBlock.Value, owner, candidates, valueFunctions, program, loweredHelpers, loweringHelpers, resultForms, ref nextOrdinal))
                        : Maybe<BlockSyntax>.None;
                    statements.Add(new SwitchSyntax(
                        LowerExpr(switchSyntax.Subject),
                        cases,
                        defaultBlock).From(switchSyntax));
                    break;
                case ReturnSyntax { Expression.HasValue: true } returnSyntax:
                    var retExpr = LowerExpr(returnSyntax.Expression.Value);
                    statements.Add(ReferenceEquals(retExpr, returnSyntax.Expression.Value) ? returnSyntax : new ReturnSyntax(Maybe.From(retExpr)));
                    break;
                default:
                    statements.Add(statement);
                    break;
            }

            // What the statement lowers to is written where it is; a statement an expansion brings keeps its call's.
            foreach (var lowered in statements.Skip(first))
            {
                lowered.From(statement);
            }
        }

        ordinal = nextOrdinal;
        return block.WithStatements(statements).From(block);
    }

    // A for loop whose initializer is these statements: one stands in the loop's own slot, and several, as when an
    // initializer is filled in place by statements, run in a block that holds the loop, as C# defines a for loop: the
    // locals they declare live for the loop alone.
    internal static StatementSyntax Loop(IReadOnlyList<StatementSyntax> initializer, Func<Maybe<StatementSyntax>, ForSyntax> loop)
    {
        var built = loop(initializer is [var single] ? Maybe.From(single) : Maybe<StatementSyntax>.None);
        return initializer.Count > 1 ? new BlockSyntax([.. initializer, built]) : built;
    }

    // The statements that run a value function where its call stands as a statement of its own: its body, each return
    // running what its returned expression does, in the order it evaluates it; an argument with effects has run before
    // the statement (ArgumentEvaluation). quoted is the call as its author wrote it. Without an ordinal the copy is a
    // block of its own, which names its locals as a statement copy does; with origins it hands back the declaration's
    // call of each call it rebuilds.
    internal static IReadOnlyList<StatementSyntax> Discarded(
        FunctionSyntax function,
        FunctionCall call,
        string quoted,
        int? ordinal,
        Func<string, string> spell,
        IDictionary<FunctionCall, FunctionCall>? origins,
        ProgramSyntax program,
        FunctionSyntax? caller) =>
        CallExpansion.ExpandStatementValue(function, call, quoted, null, ordinal, spell, ProgramFunctions.Of(program), origins, caller).Statements;

    // The statements that keep what a dropped value does, in the order it evaluates them: none for a value that calls
    // and writes nothing, and the value itself for a call or a write, which is a statement already.
    internal static IReadOnlyList<StatementSyntax> KeptEffects(ExpressionSyntax value)
    {
        if (FunctionEffects.OfNoFunction.WritesNothing(value))
        {
            return [];
        }

        return value switch
        {
            FunctionCall or QualifiedCallSyntax or AssignmentSyntax or PostfixMutationSyntax => [new ExpressionStatementSyntax(value)],
            UnaryExpressionSyntax unary => KeptEffects(unary.Operand),
            CastSyntax cast => KeptEffects(cast.Expression),
            MemberAccessSyntax member => KeptEffects(member.Target),
            IndexExpressionSyntax index => KeptEffects(index.Index),
            RefArgumentSyntax reference => KeptEffects(reference.Target),
            ArrayInitializerSyntax array => [.. array.Elements.SelectMany(KeptEffects)],
            StructInitializerSyntax structure => [.. structure.Fields.SelectMany(field => KeptEffects(field.Expression))],
            SwitchExpressionSyntax choice =>
            [
                new SwitchSyntax(
                    choice.Subject,
                    [.. choice.Arms.Select(arm => new SwitchCaseSyntax(arm.Patterns, new BlockSyntax([.. KeptEffects(arm.Value)])))],
                    choice.DefaultValue.Map(fallback => new BlockSyntax([.. KeptEffects(fallback)]))),
            ],
            // The captures live for the statements that keep what the expression does, as they live for one statement.
            TransientCaptureExpressionSyntax transient =>
            [
                .. transient.Captures,
                .. KeptEffects(transient.Expression),
                .. transient.Captures.Reverse().Select(capture => new TransientReleaseSyntax(capture.Name)),
            ],
            BoundArgumentsExpressionSyntax bound =>
            [
                new BlockSyntax([.. bound.Bindings, .. KeptEffects(bound.Expression)]),
            ],
            BinaryExpressionSyntax { Operator.Symbol: "&&" } and =>
                [new IfElseSyntax(and.Left, new BlockSyntax([.. KeptEffects(and.Right)]), Maybe<BlockSyntax>.None)],
            BinaryExpressionSyntax { Operator.Symbol: "||" } or =>
                [new IfElseSyntax(or.Left, new BlockSyntax([]), Maybe.From(new BlockSyntax([.. KeptEffects(or.Right)])))],
            BinaryExpressionSyntax binary => [.. KeptEffects(binary.Left), .. KeptEffects(binary.Right)],
            ConditionalExpressionSyntax conditional =>
            [
                new IfElseSyntax(
                    conditional.Condition,
                    new BlockSyntax([.. KeptEffects(conditional.WhenTrue)]),
                    Maybe.From(new BlockSyntax([.. KeptEffects(conditional.WhenFalse)]))),
            ],
            _ => throw Diagnostics.Error(
                value.Span,
                DiagnosticCodes.DroppedValueNotStatement,
                $"a value dropped by a call that stands as a statement holds a '{value.GetType().Name}' whose calls and writes cannot run as statements; store the call's value in a local instead."),
        };
    }

    // The statements that compute the helper's value into the local destination, which declared declares when the call
    // is the value of its declaration. A struct value that the helper returns in a local of its body is built
    // in the destination itself, as clang builds the named local of a single return in the result (NRVO): that local is
    // the destination, its declaration the destination's or, for an assignment, the value the destination starts with.
    // ArgumentEvaluation filled it in place only when no argument names the destination. Any other value is computed
    // apart and stored in the destination where it returns, after which nothing of the copy runs; a scalar always is
    // (#2993). A body with several returns ends in no single store of that local, so its value is built apart too.
    // Without an ordinal or with origins, the copy is named and hands back its calls as Discarded's is.
    internal static IEnumerable<StatementSyntax> Fill(
        FunctionSyntax helper,
        FunctionCall call,
        string quoted,
        string destination,
        DeclarationSyntax? declared,
        int? ordinal,
        Func<string, string> spell,
        ProgramFunctions functions,
        IDictionary<FunctionCall, FunctionCall>? origins = null,
        FunctionSyntax? caller = null)
    {
        var expanded = CallExpansion.ExpandStatementValue(helper, call, quoted, destination, ordinal, spell, functions, origins, caller).Statements;
        if (functions.Effects.IsScalar(helper.Type) || BuiltLocal(expanded, helper.Type) is not var (index, local))
        {
            return declared is null ? expanded : [Declared(declared, Maybe<ExpressionSyntax>.None), .. expanded];
        }

        var target = new IdentifierSyntax(destination);
        StatementSyntax start = declared is not null
            ? Declared(declared, local.Initialization)
            : new ExpressionStatementSyntax(local.Initialization.HasValue
                ? new AssignmentSyntax(new IdentifierLValue(destination), Typed(local.Initialization.Value, helper.Type))
                : new FunctionCall(StorageZeroLowerer.FormName, [target]));
        return expanded.SkipLast(1).Select((statement, at) => at == index ? start : ParameterSubstitution.SubstituteAlias(statement, local.Name, target, functions.Names));
    }

    // The top-level declaration, among the expansion's statements, of the local of the helper's type that its last
    // statement, destination = local, stores.
    private static (int Index, DeclarationSyntax Local)? BuiltLocal(IReadOnlyList<StatementSyntax> expanded, string type)
    {
        if (expanded[^1] is not ExpressionStatementSyntax { Expression: AssignmentSyntax { Right: IdentifierSyntax returned } })
        {
            return null;
        }

        for (var index = 0; index < expanded.Count - 1; index++)
        {
            if (expanded[index] is DeclarationSyntax { ArrayLength.HasValue: false } local && local.Name == returned.Identifier)
            {
                return local.Type == type ? (index, local) : null;
            }
        }

        return null;
    }

    // The destination's own declaration, its spans included, with the value the helper's local starts with.
    private static DeclarationSyntax Declared(DeclarationSyntax declared, Maybe<ExpressionSyntax> initialization) =>
        declared.With(initialization: initialization);

    // A declaration's struct initializer takes its type from the declaration; assigned, it names it.
    internal static ExpressionSyntax Typed(ExpressionSyntax value, string type) =>
        value is StructInitializerSyntax { Type: null } initializer ? new StructInitializerSyntax(initializer.Fields, type).From(initializer) : value;


    private static IEnumerable<CallableReference> EnumerateCalls(ExpressionSyntax expression)
    {
        if (expression is FunctionCall call)
        {
            yield return new CallableReference(call.Name, call.Span);
            foreach (var argument in call.Parameters.SelectMany(EnumerateCalls)) yield return argument;
            yield break;
        }

        if (expression is QualifiedCallSyntax qualified)
        {
            yield return new CallableReference(qualified.Method, qualified.Span);
            foreach (var argument in qualified.Parameters.SelectMany(EnumerateCalls)) yield return argument;
            yield break;
        }

        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            foreach (var reference in EnumerateStatementCalls(new BlockSyntax([.. bound.Bindings]))) yield return reference;
            foreach (var reference in EnumerateCalls(bound.Expression)) yield return reference;
            yield break;
        }

        IEnumerable<ExpressionSyntax> children = expression switch
        {
            NamedArgumentSyntax named => [named.Expression],
            RefArgumentSyntax reference => [reference.Target],
            AssignmentSyntax assignment => LValueExpressions(assignment.Left).Append(assignment.Right),
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            UnaryExpressionSyntax unary => [unary.Operand],
            CastSyntax cast => [cast.Expression],
            MemberAccessSyntax member => [member.Target],
            IndexExpressionSyntax index => [index.Index],
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            SwitchExpressionSyntax switchExpression => SwitchExpressionChildren(switchExpression),
            ArrayInitializerSyntax array => array.Elements,
            StructInitializerSyntax structure => structure.Fields.Select(field => field.Expression),
            PostfixMutationSyntax postfix => LValueExpressions(postfix.Target),
            TransientCaptureExpressionSyntax transient => transient.Captures
                .SelectMany(declaration =>
                    (declaration.ArrayLength.HasValue ? [declaration.ArrayLength.Value] : Array.Empty<ExpressionSyntax>())
                    .Concat(declaration.Initialization.HasValue ? [declaration.Initialization.Value] : []))
                .Append(transient.Expression),
            _ => [],
        };
        foreach (var child in children.SelectMany(EnumerateCalls)) yield return child;
    }

    private static IEnumerable<ExpressionSyntax> SwitchExpressionChildren(SwitchExpressionSyntax switchExpression)
    {
        yield return switchExpression.Subject;
        foreach (var arm in switchExpression.Arms)
        {
            foreach (var pattern in arm.Patterns)
            {
                yield return pattern.Start;
                if (pattern.End.HasValue)
                {
                    yield return pattern.End.Value;
                }
            }

            yield return arm.Value;
        }

        if (switchExpression.DefaultValue.HasValue)
        {
            yield return switchExpression.DefaultValue.Value;
        }
    }

    private static IEnumerable<ExpressionSyntax> LValueExpressions(LValue value) => value switch
    {
        IndexLValue index => [index.Index],
        PointerDerefLValue pointer => [pointer.Expression],
        MemberAccessLValue member => [member.MemberAccess],
        _ => [],
    };

    private static IEnumerable<ExpressionSyntax> EnumerateOwnedExpressions(StatementSyntax statement)
    {
        switch (statement)
        {
            case DeclarationSyntax declaration:
                if (declaration.ArrayLength.HasValue) yield return declaration.ArrayLength.Value;
                if (declaration.Initialization.HasValue) yield return declaration.Initialization.Value;
                break;
            case ConstDeclarationSyntax constant:
                yield return constant.Value;
                break;
            case ExpressionStatementSyntax expression:
                yield return expression.Expression;
                break;
            case IfElseSyntax conditional:
                yield return conditional.Condition;
                break;
            case WhileSyntax loop:
                yield return loop.Condition;
                break;
            case DoWhileSyntax loop:
                yield return loop.Condition;
                break;
            case ForSyntax loop:
                if (loop.Initializer.HasValue)
                {
                    foreach (var expression in EnumerateOwnedExpressions(loop.Initializer.Value)) yield return expression;
                }
                if (loop.Condition.HasValue) yield return loop.Condition.Value;
                if (loop.Increment.HasValue) yield return loop.Increment.Value;
                break;
            case RangeForSyntax loop:
                yield return loop.Start;
                yield return loop.End;
                break;
            case SwitchSyntax switchSyntax:
                yield return switchSyntax.Subject;
                foreach (var pattern in switchSyntax.Cases.SelectMany(item => item.Patterns))
                {
                    yield return pattern.Start;
                    if (pattern.End.HasValue) yield return pattern.End.Value;
                }
                break;
            case ReturnSyntax returnSyntax when returnSyntax.Expression.HasValue:
                yield return returnSyntax.Expression.Value;
                break;
        }
    }

    internal static IEnumerable<string> ResidualCallViolations(ProgramSyntax program, ConstantNames? names) =>
        ResidualCallDiagnostics(program, names).Select(diagnostic => diagnostic.Message);

    private static IEnumerable<Diagnostic> ResidualCallDiagnostics(ProgramSyntax program, ConstantNames? names)
    {
        var helperNames = program.Functions
            .Where(function => InlineValueStatementContract.IsStatementBodiedValueHelper(function, names))
            .Select(function => function.Name)
            .ToHashSet(StringComparer.Ordinal);
        return ResidualCallDiagnostics(program, helperNames);
    }

    private static IEnumerable<Diagnostic> ResidualCallDiagnostics(ProgramSyntax program, IEnumerable<string> helperNames)
    {
        // A function nothing calls is never compiled, so it reports nothing, as ArgumentEvaluation leaves it as written.
        // ArgumentEvaluation stores every other value it meets, so one left here stands where the language needs a
        // constant.
        var helpers = helperNames.ToHashSet(StringComparer.Ordinal);
        var spellings = StaticMethodSpellings.Build(program);
        foreach (var function in program.Functions.Where(ArgumentCapture.Reachable(program).Contains))
            foreach (var call in EnumerateStatementCalls(function.Block))
                if (helpers.Contains(call.Name))
                    yield return Diagnostics.At(
                        call.At,
                        DiagnosticCodes.InlineValueHelperPlacement,
                        $"value helper '{spellings.Spell(call.Name)}' in function '{spellings.Spell(function.Name)}' computes its value with statements at run time, " +
                        "but it stands where the language needs a constant, such as an array length or a case pattern; write a constant there, or compare the value in an if.");
    }

    private static IEnumerable<CallableReference> EnumerateStatementCalls(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            foreach (var call in EnumerateOwnedExpressions(statement).SelectMany(EnumerateCalls)) yield return call;
            foreach (var nested in NestedBlocks(statement))
                foreach (var call in EnumerateStatementCalls(nested)) yield return call;
        }
    }

    private static IEnumerable<BlockSyntax> NestedBlocks(StatementSyntax statement) => statement switch
    {
        BlockSyntax nestedBlock => [nestedBlock],
        IfElseSyntax conditional => new[] { conditional.ThenBlock }
            .Concat(conditional.ElseBlock.HasValue ? [conditional.ElseBlock.Value] : []),
        WhileSyntax loop => [loop.Body],
        DoWhileSyntax loop => [loop.Body],
        ForSyntax loop => [loop.Body],
        RangeForSyntax loop => [loop.Body],
        SwitchSyntax switchSyntax => switchSyntax.Cases.Select(item => item.Block)
            .Concat(switchSyntax.DefaultBlock.HasValue ? [switchSyntax.DefaultBlock.Value] : []),
        _ => [],
    };

    private static bool IsScalar(string type, ProgramSyntax program) =>
        LetTypeInference.IsScalarOrEnumType(type, program.Enums.Select(value => value.Name));

    private sealed record CallableReference(string Name, SourceSpan At);

    private sealed class BoundExpressionLowerer(Func<IReadOnlyList<StatementSyntax>, IReadOnlyList<StatementSyntax>> lowerBindings) : SyntaxRewriter
    {
        public ExpressionSyntax Lower(ExpressionSyntax expression) => (ExpressionSyntax)Rewrite(expression);

        protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
        {
            var bindings = lowerBindings(node.Bindings);
            var expression = (ExpressionSyntax)Rewrite(node.Expression);
            return bindings.Count == node.Bindings.Count
                   && bindings.Zip(node.Bindings).All(pair => ReferenceEquals(pair.First, pair.Second))
                   && ReferenceEquals(expression, node.Expression)
                ? node
                : new BoundArgumentsExpressionSyntax(bindings, expression);
        }
    }
}
