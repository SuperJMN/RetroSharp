using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Stores call arguments and statement-bodied helper values in compiler-owned fixed locals declared just before the
/// statement that evaluates them (<see cref="InPlaceOperandCapture"/> and <see cref="ArgumentEvaluation"/>), keeping
/// source order and guarding conditional operands (<c>&amp;&amp;</c>, <c>||</c>, <c>?:</c>, <c>switch</c>, #3793).
/// A loop position evaluated after the body (<c>do</c>-<c>while</c> condition, <c>for</c> increment, range end, #2987)
/// binds its locals in place, inside a <see cref="BoundArgumentsExpressionSyntax"/>. A value with a write inside it is
/// stored whole, as the targets evaluate an assignment as a value (#4015).
/// </summary>
internal abstract class ArgumentCapture
{
    private readonly string prefix;
    private readonly NameBinding? binding;
    private readonly ProgramFunctions functions;
    private ExpressionTypes? types;
    private StaticMethodSpellings? spellings;
    private TypeScope? globalScope;
    private readonly HashSet<string> declared;
    private int next;
    private bool changed;

    // The function being rewritten, whose author's spelling a stored construct is quoted in.
    private FunctionSyntax? function;

    // The storage each ref local and case designation of the function being rewritten names, written out, by the scope
    // that declares it (#2921): before the ref locals and unions are lowered, each is another name for that storage.
    private readonly Dictionary<TypeScope, Dictionary<string, ExpressionSyntax>> aliases = new(ReferenceEqualityComparer.Instance);

    protected ArgumentCapture(ProgramSyntax program, string prefix, NameBinding? binding)
    {
        Program = program;
        this.prefix = prefix;
        this.binding = binding;
        functions = ProgramFunctions.Of(program, binding);
        Names = binding?.Names ?? ConstantNames.None;
        var collector = new LocalNames();
        foreach (var function in program.Functions)
        {
            collector.Visit(function.Block);
        }

        declared = collector.Names;
    }

    protected ProgramSyntax Program { get; }

    protected ExpressionTypes Types => types!;

    // The leaves of a constant expression the capture reads: the bind's while the program is not folded (#4048), none
    // once it is, where each constant is its literal.
    protected ConstantNames Names { get; }

    protected IReadOnlyDictionary<string, FunctionSyntax> Functions => functions;

    // What each function of the program reads and writes.
    protected FunctionEffects Effects => functions.Effects;

    // The function being rewritten when it is a value helper, whose body stays one expression, and its parameters.
    protected FunctionSyntax? ValueHelper { get; private set; }

    protected IReadOnlySet<string> Parameters { get; private set; } = new HashSet<string>();

    public ProgramSyntax Run()
    {
        types = new ExpressionTypes(Program, binding);
        var globals = globalScope = types.ProgramScope(Names);

        var reachable = EveryFunction ? null : Reachable(Program);
        var rewrittenAny = false;
        var rewritten = Program.Functions
            .Select(function =>
            {
                var result = function.IsExtern || reachable?.Contains(function) == false ? function : RewriteFunction(function, globals);
                rewrittenAny |= !ReferenceEquals(result, function);
                return result;
            })
            .ToList();
        return rewrittenAny ? Program.With(functions: rewritten) : Program;
    }

    // Whether the pass rewrites every function, for a pass that runs before one that reads them all, and not only
    // those Main reaches (Reachable).
    protected virtual bool EveryFunction => false;

    // Whether a struct, a class or a union can be held in a local: until the lowerings that copy one have run.
    protected virtual bool HoldsAggregates => true;

    // Whether a local can hold a value of type: a string has no storage, and only a flat struct or class can be copied.
    private bool CanHold(string type) =>
        IsScalar(type)
        || (HoldsAggregates
            && type != ExpressionTypes.StringType
            && !(functions.Structs.TryGetValue(type, out var structure) && structure.Fields.Any(field => field.ArrayLength.HasValue || !IsScalar(field.Type))));

    // Whether a selection (?: or switch expression) of type is lowered to a local assigned in each branch (#3843).
    protected virtual bool LowersSelection(string type) => false;

    // Called with each argument of a call once it is rewritten, bound to parameter slot; returns what the call passes.
    protected virtual ExpressionSyntax Argument(Site site, FunctionCall call, FunctionSyntax? callee, int slot, int position, ExpressionSyntax argument) =>
        argument;

    // Called with all the rewritten arguments of a call, which it may replace (Site.Pass).
    protected virtual void Arguments(Site site, FunctionCall call, FunctionSyntax? callee, IReadOnlyList<ExpressionSyntax> arguments)
    {
    }

    // Called with each call once its arguments are rewritten, written being the call as the statement holds it;
    // returns what the statement evaluates in its place.
    protected virtual ExpressionSyntax Value(Site site, FunctionCall written, FunctionCall call, FunctionSyntax? callee) => call;

    // The expression with each ref local and case designation it names, as the site's statement sees them, replaced by
    // the storage that name stands for: the expression as the ref locals' and unions' lowerings will write it.
    protected ExpressionSyntax WrittenOut(Site site, ExpressionSyntax expression) => WrittenOut(site.Scope, expression);

    protected ExpressionSyntax WrittenOut(TypeScope scope, ExpressionSyntax expression)
    {
        if (aliases.Count == 0)
        {
            return expression;
        }

        // An alias is seen where the scope that declares it owns its name: a name declared again inside is another.
        var named = aliases
            .SelectMany(scoped => scoped.Value.Where(alias => ReferenceEquals(scope.Owner(alias.Key), scoped.Key)))
            .ToDictionary(StringComparer.Ordinal);
        return named.Count == 0 ? expression : ParameterSubstitution.SubstituteAliases(expression, named, Names);
    }

    // Records that name, declared in scope, stands for the storage target names there.
    private void Alias(TypeScope scope, string name, ExpressionSyntax target)
    {
        if (!aliases.TryGetValue(scope, out var declared))
        {
            aliases[scope] = declared = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        }

        declared[name] = target;
    }

    // Whether name is a local of the function being rewritten, declared where scope sees it.
    protected bool IsLocal(Site site, string name) => IsLocal(site.Scope, name);

    private bool IsLocal(TypeScope scope, string name) =>
        !Parameters.Contains(name) && scope.Owner(name) is { } owner && !ReferenceEquals(owner, globalScope);

    private bool IsAliased(TypeScope scope, string name) =>
        aliases.Any(scoped => ReferenceEquals(scope.Owner(name), scoped.Key) && scoped.Value.ContainsKey(name));

    private string? LoweredSelectionType(ExpressionSyntax expression, TypeScope scope) =>
        expression is ConditionalExpressionSyntax or SwitchExpressionSyntax
        && types!.Of(expression, scope).Type is { } type
        && LowersSelection(type)
            ? type
            : null;

    protected string Spelling(FunctionSyntax function) => Spellings.Spell(function.Name);

    // The next name with the pass's prefix that no function of the program declares yet, an earlier run's locals included.
    private string FreshName()
    {
        string name;
        do
        {
            name = $"{prefix}{next++}";
        }
        while (!declared.Add(name));

        return name;
    }

    protected string Spelling(ParameterSyntax parameter) => Spellings.Variable(parameter.Name);
    protected string TypeSpelling(string type) => Spellings.TypeName(type);
    protected string FunctionSpelling => Spelling(function!);

    // An expression of the function being rewritten as its author wrote it, for the build report and messages.
    protected string Quote(ExpressionSyntax expression) => ExpressionSourceText.Write(expression, function, Spellings);

    private StaticMethodSpellings Spellings => spellings ??= StaticMethodSpellings.Build(Program);

    // Whether evaluating an expression writes a variable, through the helpers it calls included.
    protected bool WritesStorage(ExpressionSyntax expression) => AccessOf(expression).WritesStorage;

    // Whether evaluating the two expressions, written out, in either order may give a different result.
    private bool Meets(TypeScope scope, ExpressionSyntax first, ExpressionSyntax second) =>
        new ParameterStorage(function, name => IsLocal(scope, name) && !IsAliased(scope, name), functions)
            .Meets(first, second, Effects.AccessOf, Effects.PathsOf);

    // The path of the variable, field or element a value is stored in, if it names one.
    protected static IReadOnlyList<string>? PathOf(ISyntax value) => StoragePath.OfTarget(value);

    protected bool IsScalar(string type) => Effects.IsScalar(type);

    // The functions the entry function Main calls, directly or through others, or every function of a program
    // without one, both arms of each branch: folding has not decided them yet. A function nothing calls is left as
    // written: it is never compiled, so it needs no local and reports nothing.
    internal static HashSet<FunctionSyntax> Reachable(ProgramSyntax program)
    {
        var walk = new CompiledCodeWalker(pruneConstantArms: false);
        walk.VisitReached(program.Functions);
        return new HashSet<FunctionSyntax>(walk.Reached, ReferenceEqualityComparer.Instance);
    }

    // Each argument a call supplies, positional or named, with the index of its parameter, its position among the
    // arguments and the expression it passes (ArgumentBinding.Slots). A call of an undeclared name binds its positional
    // arguments only.
    protected static IEnumerable<(int Slot, int Position, ExpressionSyntax Value)> BoundArguments(
        FunctionSyntax? callee,
        IReadOnlyList<ExpressionSyntax> arguments) =>
        ArgumentBinding.Slots(callee?.Parameters.Select(parameter => parameter.Name).ToArray(), arguments);

    protected static int IndexOf(FunctionSyntax function, string parameterName) =>
        ArgumentBinding.IndexOf(function.Parameters.Select(parameter => parameter.Name).ToArray(), parameterName);

    // A function whose body is one returned value: it expands where it is called, so its body stays one expression.
    protected static bool IsValueHelper(FunctionSyntax function) =>
        function.Block.Statements is [ReturnSyntax { Expression.HasValue: true }];

    protected static bool Mentions(ExpressionSyntax expression, IReadOnlySet<string> names) =>
        names.Count != 0 && IdentifierFinder.Any(expression, names);

    private FunctionSyntax RewriteFunction(FunctionSyntax function, TypeScope globals)
    {
        changed = false;
        this.function = function;
        aliases.Clear();
        ValueHelper = IsValueHelper(function) ? function : null;
        Parameters = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        var scope = globals.CreateChild();
        foreach (var parameter in function.Parameters)
        {
            scope.Declare(parameter.Name, parameter.Type);
        }

        var block = RewriteBlock(function.Block, scope);
        return !changed
            ? function
            : function.WithBlock(block);
    }

    private BlockSyntax RewriteBlock(BlockSyntax block, TypeScope scope) => RewriteBlockCore(block, scope).From(block);

    private BlockSyntax RewriteBlockCore(BlockSyntax block, TypeScope scope)
    {
        var statements = new List<StatementSyntax>(block.Statements.Count);
        foreach (var statement in block.Statements)
        {
            statements.AddRange(RewriteStatement(statement, scope));
        }

        return block.WithStatements(statements);
    }

    // The statement, preceded by the locals of the arguments it stores, all written where the statement is.
    private List<StatementSyntax> RewriteStatement(StatementSyntax statement, TypeScope scope, bool direct = true)
    {
        var rewritten = RewriteStatementCore(statement, scope, direct).ToList();
        rewritten.ForEach(item => item.From(statement));
        return rewritten;
    }

    private IEnumerable<StatementSyntax> RewriteStatementCore(StatementSyntax statement, TypeScope scope, bool direct)
    {
        switch (statement)
        {
            case ExpressionStatementSyntax { Expression: AssignmentSyntax { OperatorSymbol: "=", Left: IdentifierLValue target, Right: var right } }
                when direct
                     && IsLocal(scope, target.Identifier)
                     && !IsAliased(scope, target.Identifier)
                     && scope.TypeOf(target.Identifier)?.Type is { } targetType
                     && LoweredSelectionType(right, scope) == targetType:
                return DirectSelect(right, scope, statement, target.Identifier, targetType, declaration: null);
            case ExpressionStatementSyntax expressionStatement:
                {
                    var (first, expression) = Once(expressionStatement.Expression, scope, statement, widths => default);
                    return first.Append(ReferenceEquals(expression, expressionStatement.Expression) ? expressionStatement : new ExpressionStatementSyntax(expression));
                }
            case DeclarationSyntax { Initialization.HasValue: true, IsImmutable: false, ArrayLength.HasNoValue: true, IsRefLocal: false } declaration
                when direct && LoweredSelectionType(declaration.Initialization.Value, scope) == declaration.Type:
                {
                    scope.Declare(declaration.Name, declaration.Type);
                    return DirectSelect(
                        declaration.Initialization.Value,
                        scope,
                        statement,
                        declaration.Name,
                        declaration.Type,
                        declaration.With(initialization: Maybe<ExpressionSyntax>.None));
                }
            case DeclarationSyntax { Initialization.HasValue: true } declaration:
                {
                    var (first, initialization) = Once(declaration.Initialization.Value, scope, statement, widths => widths.For(declaration.Type));
                    var target = initialization is RefArgumentSyntax reference ? WrittenOut(scope, reference.Target) : null;
                    scope.Declare(declaration.Name, declaration.Type);
                    if (target is not null)
                    {
                        Alias(scope, declaration.Name, target);
                    }

                    return first.Append(ReferenceEquals(initialization, declaration.Initialization.Value)
                        ? declaration
                        : declaration.With(initialization: Maybe.From(initialization)));
                }
            case DeclarationSyntax declaration:
                scope.Declare(declaration.Name, declaration.Type);
                return [declaration];
            case ConstDeclarationSyntax constant:
                types!.DeclareConstant(scope, constant);
                return [constant];
            case ReturnSyntax { Expression.HasValue: true } returned:
                {
                    var (first, expression) = Once(returned.Expression.Value, scope, statement, widths => widths.For(function!.Type));
                    return first.Append(ReferenceEquals(expression, returned.Expression.Value) ? returned : new ReturnSyntax(Maybe.From(expression)));
                }
            case BlockSyntax nested:
                return [RewriteBlock(nested, scope.CreateChild())];
            case IfElseSyntax ifElse:
                {
                    var (first, condition) = Once(ifElse.Condition, scope, statement, widths => ValuePlace.Tested);
                    return first.Append(new IfElseSyntax(
                        condition,
                        RewriteBlock(ifElse.ThenBlock, scope.CreateChild()),
                        ifElse.ElseBlock.Map(block => RewriteBlock(block, scope.CreateChild()))));
                }
            case WhileSyntax loop:
                {
                    var bodyScope = scope.CreateChild();
                    var (first, condition) = Once(loop.Condition, bodyScope, statement, widths => ValuePlace.Tested);
                    var body = RewriteBlock(loop.Body, bodyScope);
                    return first.Count == 0
                        ? [new WhileSyntax(condition, body)]
                        : [new WhileSyntax(new IdentifierSyntax("true"), TestedAtTop(first, condition, body, loop.Condition))];
                }
            case DoWhileSyntax loop:
                {
                    var condition = Repeatedly(loop.Condition, scope, statement, widths => ValuePlace.Tested);
                    return [new DoWhileSyntax(RewriteBlock(loop.Body, scope.CreateChild()), condition)];
                }
            case RangeForSyntax loop:
                {
                    // The start initializes the loop local once, before the loop; the end is its condition's bound,
                    // evaluated on each pass.
                    var (first, start) = Once(loop.Start, scope, statement, widths => widths.For(loop.Type));
                    var end = Repeatedly(loop.End, scope, statement, widths => widths.For(loop.Type));
                    var loopScope = scope.CreateChild();
                    loopScope.Declare(loop.Identifier, loop.Type);
                    return first.Append(loop.With(start: start, end: end, body: RewriteBlock(loop.Body, loopScope)));
                }
            case ForSyntax loop:
                {
                    // The initializer runs once, before the loop, so the locals it stores precede the loop.
                    var loopScope = scope.CreateChild();
                    var initializer = loop.Initializer.HasValue
                        ? RewriteStatement(loop.Initializer.Value, loopScope, direct: false).ToList()
                        : [];
                    var bodyScope = loopScope.CreateChild();
                    (List<StatementSyntax> first, ExpressionSyntax? condition) = loop.Condition.HasValue
                        ? Once(loop.Condition.Value, bodyScope, statement, widths => ValuePlace.Tested)
                        : ([], null);
                    var increment = loop.Increment.Map(value => Repeatedly(value, loopScope, statement, widths => default));
                    var body = RewriteBlock(loop.Body, bodyScope);
                    var rewrittenLoop = first.Count == 0
                        ? new ForSyntax(
                            initializer.Count == 0 ? loop.Initializer : Maybe.From(initializer[^1]),
                            condition is null ? Maybe<ExpressionSyntax>.None : Maybe.From(condition),
                            increment,
                            body)
                        : new ForSyntax(
                            initializer.Count == 0 ? loop.Initializer : Maybe.From(initializer[^1]),
                            Maybe.From<ExpressionSyntax>(new IdentifierSyntax("true")),
                            increment,
                            TestedAtTop(first, condition!, body, loop.Condition.Value));
                    return initializer.SkipLast(1).Append(rewrittenLoop);
                }
            case SwitchSyntax switchSyntax:
                {
                    var (first, subject) = Once(
                        switchSyntax.Subject, scope, statement, widths => widths.Subject(switchSyntax.Subject, switchSyntax.Cases.SelectMany(switchCase => switchCase.Patterns)));
                    // A designation is another name for the subject when the subject names storage; of a value, it is
                    // a copy of its own.
                    var storage = PathOf(subject) is null ? null : WrittenOut(scope, subject);
                    TypeScope CaseScope(IReadOnlyList<SwitchCasePatternSyntax> patterns)
                    {
                        var caseScope = scope.CreateCase(patterns);
                        foreach (var pattern in storage is null ? [] : patterns.Where(pattern => pattern.TypePattern is { HasValue: true, Value.Designation.Length: > 0 }))
                        {
                            Alias(caseScope, pattern.TypePattern.Value.Designation, storage!);
                        }

                        return caseScope;
                    }

                    return first.Append(new SwitchSyntax(
                        subject,
                        switchSyntax.Cases
                            .Select(switchCase => new SwitchCaseSyntax(switchCase.Patterns, RewriteBlock(switchCase.Block, CaseScope(switchCase.Patterns))).From(switchCase))
                            .ToList(),
                        switchSyntax.DefaultBlock.Map(block => RewriteBlock(block, scope.CreateChild()))));
                }
            default:
                return [statement];
        }
    }

    // place says where the expression stands in its statement: what the statement computes it for.
    private (List<StatementSyntax> First, ExpressionSyntax Expression) Once(
        ExpressionSyntax expression, TypeScope scope, StatementSyntax statement, Func<ExpressionWidths, ValuePlace> place)
    {
        var site = new Site(this, scope, statement);
        var rewritten = site.At(expression, place(site.Widths));
        changed |= site.First.Count != 0 || !ReferenceEquals(rewritten, expression);
        return (site.First, rewritten);
    }

    // Lowers a selection that is the whole value of a local declaration or assignment directly into that local.
    private List<StatementSyntax> DirectSelect(
        ExpressionSyntax selection,
        TypeScope scope,
        StatementSyntax statement,
        string target,
        string type,
        DeclarationSyntax? declaration)
    {
        changed = true;
        var site = new Site(this, scope, statement, directRoot: selection, directTarget: new IdentifierSyntax(target));
        if (declaration is not null)
        {
            site.First.Add(declaration);
        }

        site.At(selection, site.Widths.For(type));
        return site.First;
    }

    // A while or for condition whose values are stored first is tested at the top of each pass, after them, as the
    // same loop written with those locals by hand: `while (true) { <locals>; if (!condition) { break; } <body> }`. A
    // continue still runs a for loop's increment, then the locals and the test (#1872). The locals and the test are
    // written where the condition is, not at the body they now stand in.
    private static BlockSyntax TestedAtTop(List<StatementSyntax> first, ExpressionSyntax condition, BlockSyntax body, ExpressionSyntax written) =>
        new BlockSyntax(
        [
            .. first.Select(stored => stored.From(written)),
            new IfElseSyntax(
                new UnaryExpressionSyntax("!", condition),
                new BlockSyntax([new BreakSyntax().From(written)]).From(written),
                Maybe<BlockSyntax>.None).From(written),
            .. body.Statements,
        ]).From(body);

    // A do-while condition, a for increment or a range end bound is evaluated on each pass after the body, where a
    // continue goes, so what it stores binds in place, inside a BoundArgumentsExpressionSyntax (#2987).
    private ExpressionSyntax Repeatedly(
        ExpressionSyntax expression, TypeScope scope, StatementSyntax statement, Func<ExpressionWidths, ValuePlace> place)
    {
        var site = new Site(this, scope, statement, repeated: true);
        var rewritten = site.At(expression, place(site.Widths));
        if (site.First.Count != 0)
        {
            changed = true;
            return new BoundArgumentsExpressionSyntax(site.First, rewritten).From(expression);
        }

        changed |= !ReferenceEquals(rewritten, expression);
        return rewritten;
    }

    private Access AccessOf(ISyntax expression) => Effects.AccessOf(expression);

    // Rewrites the calls in one expression, keeping
    // what each call stores in source order and under the conditions that decide whether the call runs.
    protected sealed class Site : SyntaxRewriter
    {
        private readonly ArgumentCapture owner;
        private readonly Stack<Frame> frames = new();

        // What the statement stores whenever it runs, and where the site is storing now: there, or in the operand
        // of an operator that a condition guards.
        private readonly Region root;
        private Region region;
        private readonly ExpressionSyntax? directRoot;
        private IdentifierSyntax? directTarget;
        private readonly bool repeated;

        public Site(ArgumentCapture owner, TypeScope scope, StatementSyntax statement, ExpressionSyntax? directRoot = null, IdentifierSyntax? directTarget = null, bool repeated = false)
        {
            this.owner = owner;
            Statement = statement;
            root = region = new Region(scope);
            this.directRoot = directRoot;
            this.directTarget = directTarget;
            this.repeated = repeated;
        }

        private IdentifierSyntax? TakeDirect(ExpressionSyntax node)
        {
            if (directTarget is null || !ReferenceEquals(node, directRoot))
            {
                return null;
            }

            var target = directTarget;
            directTarget = null;
            return target;
        }

        // Where each value of the statement stands (ExpressionWidths.Place); one no rule reaches has no place.
        private readonly Dictionary<ISyntax, ValuePlace> places = new(ReferenceEqualityComparer.Instance);

        public ExpressionWidths Widths => region.Widths ??= new ExpressionWidths(owner.types!, Scope);

        // Rewrites a value that stands at place, and everything in it by the places that one gives.
        public ExpressionSyntax At(ExpressionSyntax value, ValuePlace place)
        {
            Widths.Place(value, place, places);
            return (ExpressionSyntax)Rewrite(value);
        }

        private ValuePlace PlaceOf(ExpressionSyntax value) => places.GetValueOrDefault(value);

        // The type of a local that holds value where it stands: its destination's when that is a scalar, and
        // otherwise the one its width gives, as a number passed to a union parameter is still that number.
        private string? TypeAt(ExpressionSyntax value, ValuePlace place) =>
            Widths.TypeAt(value, place.Destination is { } destination && !owner.IsScalar(destination) ? place with { Destination = null } : place);

        // The values a transient capture holds while the expression it wraps is evaluated, which a local stored
        // before the statement cannot read.
        private readonly HashSet<string> transient = new(StringComparer.Ordinal);

        // The statements that precede the statement: the stored locals, the effects of discarded arguments and
        // the statements that run, under its condition, what a guarded operand stores.
        public List<StatementSyntax> First => root.Statements;

        // The names the value being rewritten sees: the statement's, and in an arm of a switch expression its
        // patterns' designations.
        public TypeScope Scope => region.Scope;

        // The statement whose expression the site rewrites.
        public StatementSyntax Statement { get; }

        // The sign a 16-bit parameter keeps is a cast the compiler wrote around the argument; the report is placed at the argument.
        private static SourceSpan Place(ExpressionSyntax value) =>
            value is CastSyntax { Span.Length: 0 } cast ? Place(cast.Expression) : value.Span;

        // Reports a value that cannot be evaluated once before its statement; need says why it would be.
        public void Require(ExpressionSyntax value, string need) => Require(value, need, grows: false);

        // With grows, a value helper takes the local before its return, its body becoming statements.
        private void Require(ExpressionSyntax value, string need, bool grows)
        {
            var at = Place(value);
            if (owner.ValueHelper is { } helper && !grows)
            {
                throw Diagnostics.Error(
                    at,
                    DiagnosticCodes.ArgumentNotStorableFirst,
                    $"{need}, but it is written in the body of value helper '{owner.Spelling(helper)}', which is one expression; " +
                    "compute it before calling the helper and pass it as a parameter.");
            }

            if (Mentions(value, transient))
            {
                throw Diagnostics.Error(
                    at,
                    DiagnosticCodes.ArgumentNotStorableFirst,
                    $"{need}, but it reads a value the compiler holds only while its expression is evaluated, so it cannot be stored " +
                    "before its statement; store it in a local first.");
            }
        }

        // A local of type that holds value, the argument at position of the call being rewritten, declared before
        // the statement. The build report lists it as written, the argument the author wrote, for reason.
        public IdentifierSyntax Store(
            ExpressionSyntax value, string type, int position, string need, ExpressionSyntax written, string reason) =>
            Store(value, type, position, need, written, reason, grows: false);

        // A local of type that holds value, which the statement evaluates where it now stands, after everything the
        // frames around it hold, as the argument the innermost call is judging, if any. A value helper whose
        // returned expression holds it becomes statement-bodied, as if its author had declared the local.
        public IdentifierSyntax Store(ExpressionSyntax value, string type, string need, ExpressionSyntax written, string reason) =>
            Store(value, type, frames.TryPeek(out var frame) ? frame.Count : 0, need, written, reason, grows: true);

        private IdentifierSyntax Store(ExpressionSyntax value, string type, int position, string need, ExpressionSyntax written, string reason, bool grows)
        {
            Require(value, need, grows);
            region.Need ??= need;
            Order(value, position, need);
            var origin = Origin(written, reason);
            if (value is FunctionCall call)
            {
                origin = origin with { StoredCall = call };
            }

            return Declare(value, type, origin, region);
        }

        protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
        {
            var innerScope = Scope.CreateChild();
            var bindings = new List<StatementSyntax>(node.Bindings.Count);
            foreach (var binding in node.Bindings)
            {
                bindings.AddRange(owner.RewriteStatement(binding, innerScope));
            }

            var (first, expression) = owner.Once(node.Expression, innerScope, Statement, _ => PlaceOf(node));
            bindings.AddRange(first);
            return bindings.Count == node.Bindings.Count
                   && bindings.Zip(node.Bindings).All(pair => ReferenceEquals(pair.First, pair.Second))
                   && ReferenceEquals(expression, node.Expression)
                ? node
                : new BoundArgumentsExpressionSyntax(bindings, expression);
        }

        protected override TransientCaptureExpressionSyntax RewriteTransientCaptureExpression(TransientCaptureExpressionSyntax node)
        {
            var added = node.Captures.Select(capture => capture.Name).Where(transient.Add).ToList();
            var frame = Open();
            try
            {
                // The captured values are computed first, where they are written, so they cannot be stored earlier.
                var captures = new List<DeclarationSyntax>(node.Captures.Count);
                foreach (var capture in node.Captures)
                {
                    var rewritten = (DeclarationSyntax)Rewrite(capture);
                    captures.Add(rewritten);
                    if (rewritten.Initialization.HasValue)
                    {
                        frame.Add(new Entry(rewritten.Initialization.Value, default, Fixed: true));
                    }
                }

                var expression = (ExpressionSyntax)Rewrite(node.Expression);
                return captures.Zip(node.Captures).All(pair => ReferenceEquals(pair.First, pair.Second)) && ReferenceEquals(expression, node.Expression)
                    ? node
                    : new TransientCaptureExpressionSyntax(captures, expression);
            }
            finally
            {
                frames.Pop();
                transient.ExceptWith(added);
            }
        }

        protected override AssignmentSyntax RewriteAssignment(AssignmentSyntax node)
        {
            // The target's index is evaluated before the value, and a compound assignment reads the target too.
            var left = (LValue)Rewrite(node.Left);
            var frame = Open();
            try
            {
                var index = Indexes(left).FirstOrDefault();
                if (index is not null)
                {
                    frame.Add(new Entry(index, ExpressionWidths.Index));
                }

                var read = node.OperatorSymbol == "=" ? null : left.Reading();
                if (read is not null)
                {
                    frame.Add(new Entry(read, default, AtFirst: index is not null));
                }

                // The targets compute the value and then the index and what the target holds, so what a value left in the
                // statement may write is stored first too.
                var right = (ExpressionSyntax)Rewrite(node.Right);
                if (frame.Count != 0)
                {
                    Order(right, frame.Count, $"'{owner.Quote(node)}' in function '{owner.FunctionSpelling}' reads its target before a value that may write it");
                }

                if (index is not null && !ReferenceEquals(frame[0].Value, index))
                {
                    left = (LValue)AtIndex(left, frame[0].Value);
                }

                var assignment = ReferenceEquals(left, node.Left) && ReferenceEquals(right, node.Right)
                    ? node
                    : new AssignmentSyntax(left, node.OperatorSymbol, right);
                return read is null || ReferenceEquals(frame[^1].Value, read)
                    ? assignment
                    : new AssignmentSyntax(left, "=", assignment.From(node).LongForm()!.With(frame[^1].Value, right));
            }
            finally
            {
                frames.Pop();
            }
        }

        protected override ExpressionSyntax RewriteBinaryExpressionValue(BinaryExpressionSyntax node)
        {
            var place = PlaceOf(node);
            if (node is { IsRangeMembership: true, Left: BinaryExpressionSyntax lower, Right: BinaryExpressionSyntax upper })
            {
                var subject = lower.Left;
                bool ChangesSubject(ExpressionSyntax bound) =>
                    owner.Meets(Scope, owner.WrittenOut(Scope, subject), owner.WrittenOut(Scope, bound));

                // Both comparisons can reference the same syntax object. Ask each for its width
                // directly, before choosing a single place for the subject.
                var first = new ValuePlace(Widths.Operand(lower, subject, place.Width), null);
                var last = new ValuePlace(Widths.Operand(upper, upper.Left, place.Width), null);
                var at = first.Width == ComputedWidth.Word ? first : last;
                if ((!FunctionEffects.OfNoFunction.WritesNothing(subject) || ChangesSubject(lower.Right) || ChangesSubject(upper.Right)
                     || TypeAt(subject, first) != TypeAt(subject, last))
                    && TypeAt(subject, at) is { } type && owner.IsScalar(type))
                {
                    var value = At(subject, at);
                    var held = value is IdentifierSyntax { CompilerStorage.EvaluatedAhead: true } local ? local
                        : Store(value, type, $"'{owner.Quote(subject)}' is tested against both range bounds",
                            subject, "subject of 'in', evaluated once before testing the bounds");
                    var test = new BinaryExpressionSyntax(lower.With(held, lower.Right), upper.With(ReadOf(held), upper.Right), node.Operator);
                    return At(test.From(node), place);
                }
            }

            if (node.Operator.Symbol is "&&" or "||")
            {
                var condition = (ExpressionSyntax)Rewrite(node.Left);
                var (right, stored) = Guarded(node.Right, Scope);
                if (stored.Statements.Count == 0)
                {
                    return ReferenceEquals(condition, node.Left) && ReferenceEquals(right, node.Right) ? node : node.With(condition, right);
                }

                // The left side is the value unless it lets the right side run, which then is.
                if (TypeOf(condition).Type != "bool" || TypeOf(right).Type != "bool")
                {
                    throw Unordered(node, stored.Need!);
                }

                var held = Store(condition, "bool", stored.Need!, node, $"value of '{node.Operator.Symbol}', whose right side is evaluated only when its left side lets it");
                ExpressionSyntax runs = ReadOf(held);
                region.Statements.Add(new IfElseSyntax(
                    node.Operator.Symbol == "&&" ? runs : new UnaryExpressionSyntax("!", runs),
                    Assigned(stored, held, right),
                    Maybe<BlockSyntax>.None));
                return ReadOf(held);
            }

            var frame = Open();
            try
            {
                frame.Add(new Entry((ExpressionSyntax)Rewrite(node.Left), PlaceOf(node.Left)));
                var right = (ExpressionSyntax)Rewrite(node.Right);
                var left = frame[0].Value;
                return ReferenceEquals(left, node.Left) && ReferenceEquals(right, node.Right)
                    ? node
                    : Widths.Typed(node, node.With(left, right), place.Width);
            }
            finally
            {
                frames.Pop();
            }
        }

        protected override ExpressionSyntax RewriteConditionalExpressionValue(ConditionalExpressionSyntax node)
        {
            var place = PlaceOf(node);
            var direct = TakeDirect(node);
            var lowered = owner.LoweredSelectionType(node, Scope);
            var condition = (ExpressionSyntax)Rewrite(node.Condition);
            var (whenTrue, chosen) = Guarded(node.WhenTrue, Scope);
            var (whenFalse, otherwise) = Guarded(node.WhenFalse, Scope);
            var selection = ReferenceEquals(condition, node.Condition)
                            && ReferenceEquals(whenTrue, node.WhenTrue)
                            && ReferenceEquals(whenFalse, node.WhenFalse)
                ? node
                : node.With(condition, whenTrue, whenFalse);
            if (lowered is null && chosen.Statements.Count == 0 && otherwise.Statements.Count == 0)
            {
                return Widths.Typed(node, selection, place.Width);
            }

            var need = chosen.Need ?? otherwise.Need ?? SelectionNeed(node, lowered!);
            var local = direct ?? Select(node, selection, place, need, "value of '?:', assigned where its condition lets each of its values be evaluated", lowered is not null);
            region.Statements.Add(new IfElseSyntax(condition, Assigned(chosen, local, whenTrue), Maybe.From(Assigned(otherwise, local, whenFalse))).From(node));
            return ReadOf(local);
        }

        protected override ExpressionSyntax RewriteSwitchExpressionValue(SwitchExpressionSyntax node)
        {
            // The subject is evaluated whenever the switch is, and each arm only when its patterns match, which a
            // switch statement over the same patterns, in the same order, decides for what the arms store.
            var place = PlaceOf(node);
            var direct = TakeDirect(node);
            var lowered = owner.LoweredSelectionType(node, Scope);
            var subjectPlace = Widths.Subject(node.Subject, node.Arms.SelectMany(arm => arm.Patterns));
            var subject = At(node.Subject, subjectPlace);
            (ExpressionSyntax Value, Region Stored) Arm(ExpressionSyntax value, TypeScope scope) =>
                Guarded(value, scope, () => Widths.Place(value, place, places));
            var arms = node.Arms.Select(arm => Arm(arm.Value, Scope.CreateCase(arm.Patterns))).ToList();
            var otherwise = node.DefaultValue.HasValue ? Arm(node.DefaultValue.Value, Scope) : ((ExpressionSyntax Value, Region Stored)?)null;
            var same = ReferenceEquals(subject, node.Subject)
                       && node.Arms.Zip(arms).All(arm => ReferenceEquals(arm.First.Value, arm.Second.Value))
                       && (otherwise is null || ReferenceEquals(otherwise.Value.Value, node.DefaultValue.Value));
            var selection = same
                ? node
                : node.With(
                    subject,
                    node.Arms.Zip(arms, (arm, rewritten) => arm.With(arm.Patterns, rewritten.Value)).ToList(),
                    otherwise is null ? node.DefaultValue : Maybe.From(otherwise.Value.Value));
            var need = arms.Select(arm => arm.Stored.Need).Append(otherwise?.Stored.Need).FirstOrDefault(each => each is not null);
            if (lowered is null && need is null)
            {
                return Widths.Typed(node, selection, place.Width);
            }

            need ??= SelectionNeed(node, lowered!);
            var subjectType = TypeOf(subject).Type;
            var union = node.Arms.SelectMany(arm => arm.Patterns).Any(pattern => pattern.TypePattern.HasValue)
                        || owner.Types.IsUnion(subjectType);
            if (!union && node.DefaultValue.HasNoValue)
            {
                throw new CompilerDiagnosticException(SwitchExpressionValidator.RequireDefault(node));
            }

            var local = direct ?? Select(node, selection, place, need, "value of 'switch', assigned in the arm its subject selects", lowered is not null);
            if (union && PathOf(subject) is null && subjectType is not null)
            {
                subject = Store(
                    subject,
                    subjectType,
                    $"'{owner.Quote(node.Subject)}' in function '{owner.FunctionSpelling}' is the union subject of a switch expression that names no storage",
                    node.Subject,
                    "subject of 'switch', held once before testing its cases");
            }
            else if (!union && !SwitchExpressionValidator.IsSimpleSubject(subject)
                     && TypeAt(subject, subjectPlace) is { } heldScalar && owner.IsScalar(heldScalar))
            {
                subject = Store(
                    subject,
                    heldScalar,
                    $"'{owner.Quote(node.Subject)}' in function '{owner.FunctionSpelling}' is the subject of a switch expression that may be tested more than once",
                    node.Subject,
                    "subject of 'switch', held once before testing its cases");
            }
            if (!union && arms.Count == 0 && otherwise is not null)
            {
                region.Statements.AddRange(Assigned(otherwise.Value.Stored, local, otherwise.Value.Value).Statements);
            }
            else
            {
                region.Statements.Add(new SwitchSyntax(
                    subject,
                    node.Arms.Zip(arms, (arm, rewritten) => new SwitchCaseSyntax(arm.Patterns, Assigned(rewritten.Stored, local, rewritten.Value))).ToList(),
                    otherwise is null ? Maybe<BlockSyntax>.None : Maybe.From(Assigned(otherwise.Value.Stored, local, otherwise.Value.Value))).From(node));
            }

            return ReadOf(local);
        }

        private string SelectionNeed(ExpressionSyntax node, string type) =>
            $"'{owner.Quote(node)}' in function '{owner.FunctionSpelling}' selects a value of '{owner.TypeSpelling(type)}', which is assigned in each branch to a local before the statement";

        // The local a selection one of whose values stores something first becomes, of the type its place computes it
        // at: each branch assigns it after what that branch stores, so the condition or subject is read once.
        private IdentifierSyntax Select(ExpressionSyntax written, ExpressionSyntax selection, ValuePlace place, string need, string reason, bool aggregate = false)
        {
            if (aggregate && repeated)
            {
                throw Diagnostics.Error(
                    Place(written),
                    DiagnosticCodes.ArgumentNotStorableFirst,
                    $"{need}, which cannot run in a do-while condition, for increment or range end; assign it to a local before or inside the loop instead.");
            }

            Require(selection, need, grows: true);
            region.Need ??= need;
            Order(selection, frames.TryPeek(out var frame) ? frame.Count : 0, need);
            return TypeAt(selection, place) is { } type && type != ExpressionTypes.StringType ? Local(type, Origin(written, reason)) : throw Unordered(written, need);
        }

        // What a branch stores, then the branch's value assigned to the selection's local.
        private static BlockSyntax Assigned(Region stored, IdentifierSyntax local, ExpressionSyntax value) =>
            new([.. stored.Statements, new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue(local.Identifier), "=", value)).From(value)]);

        // Another read of a compiler local.
        private static IdentifierSyntax ReadOf(IdentifierSyntax local) => new IdentifierSyntax(local.Identifier).Reads(local.CompilerStorage);

        // Rewrites an operand that its operator evaluates only when a condition lets it, in scope; what it stores is
        // returned apart, for the operator to run under that condition.
        private (ExpressionSyntax Value, Region Stored) Guarded(ExpressionSyntax operand, TypeScope scope, Action? enter = null)
        {
            var outer = region;
            var stored = region = new Region(scope);
            try
            {
                enter?.Invoke();
                return ((ExpressionSyntax)Rewrite(operand), stored);
            }
            finally
            {
                region = outer;
            }
        }

        protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
        {
            var callee = owner.Functions.GetValueOrDefault(node.Name);
            var arguments = node.Parameters.ToList();
            var slots = BoundArguments(callee, arguments).ToDictionary(bound => bound.Position, bound => bound.Slot);
            var frame = Open();
            List<ExpressionSyntax> passed;
            try
            {
                for (var position = 0; position < arguments.Count; position++)
                {
                    var bound = slots.TryGetValue(position, out var slot);
                    var place = Widths.For(bound ? callee?.Parameters[slot].Type : null);
                    var argument = At(arguments[position], place);
                    if (bound)
                    {
                        argument = owner.Argument(this, node, callee, slot, position, argument);
                    }

                    var parameter = bound ? callee?.Parameters[slot] : null;
                    var names = parameter?.ArrayLength.HasValue == true
                        || (parameter is { IsReceiver: true } && !owner.IsScalar(parameter.Type) && PathOf(argument) is not null)
                        || Unnamed(argument) is RefArgumentSyntax;
                    frame.Add(new Entry(argument, place, Storage: names));
                }

                owner.Arguments(this, node, callee, frame.Select(entry => entry.Value).ToList());
                passed = frame.Select(entry => entry.Value).ToList();
            }
            finally
            {
                frames.Pop();
            }

            var call = passed.Count == arguments.Count && passed.Zip(arguments).All(pair => ReferenceEquals(pair.First, pair.Second))
                ? node
                : new FunctionCall(node.Name, passed, node.HasExplicitReceiver).Rebuilt(node);
            return owner.Value(this, node, call, callee);
        }

        // Passes value, the default of a parameter the call leaves out, as a named argument written after what the call
        // passes so far, its own calls judged as a written argument's are.
        public void Supply(ParameterSyntax parameter, ExpressionSyntax value)
        {
            var place = Widths.For(parameter.Type);
            var rewritten = At(value, place);
            frames.Peek().Add(new Entry(new NamedArgumentSyntax(parameter.Name, rewritten), place));
        }

        // Substitution into a default must not repeat a supplied value or select a different element.
        public ExpressionSyntax DefaultInput(ParameterSyntax parameter, int position, bool mutable, bool used, bool laterDefaultWrites)
        {
            var frame = frames.Peek();
            var entry = frame[position];
            var value = NamedPlace(entry.Value);
            var reason = mutable ? $"a default argument writes a parameter, so '{parameter.Name}' needs its own value"
                : $"the call and a default argument share '{parameter.Name}'";
            if (entry.Storage || !owner.IsScalar(parameter.Type))
            {
                if (used && ParameterSubstitution.TrySplitSelectedElement(value, out var element, out _)
                    && ParameterSubstitution.NeedsIndexCapture(element))
                {
                    var index = Store(element.Index, ParameterSubstitution.ElementIndexType, position, reason, element.Index, reason, grows: true);
                    frame[position] = entry with { Value = (ExpressionSyntax)AtIndex(entry.Value, index) };
                }

                return NamedPlace(frame[position].Value);
            }

            bool Stable() => FunctionEffects.OfNoFunction.WritesNothing(value)
                && (!laterDefaultWrites || value is ConstantSyntax)
                && !frame.Skip(position + 1).Any(later =>
                    owner.Meets(Scope, owner.WrittenOut(Scope, value), owner.WrittenOut(Scope, later.Value)));

            if (parameter.IsCompileTime || !mutable && (!used || Stable()))
            {
                return value;
            }

            var local = Store(value, parameter.Type, position, reason, value, reason, grows: true);
            // Later defaults can change this location before the call reads it.
            frame[position] = entry with
            {
                Value = entry.Value is NamedArgumentSyntax named
                    ? new NamedArgumentSyntax(named.Name, local).From(named) : local,
                Storage = true,
            };
            return local;
        }

        private Frame Open()
        {
            var frame = new Frame(region);
            frames.Push(frame);
            return frame;
        }

        // The build report places a local at the value it holds.
        private CompilerStorageOrigin Origin(ExpressionSyntax written, string reason) =>
            new(owner.Quote(written), reason, written.Span);

        // Stores first what the statement evaluates before the value that writes what the value reads or reads what
        // it writes: the earlier entries of the frames around it, outermost first, and in the innermost frame those
        // before position. An entry left where it is must not meet the value or any entry stored after it.
        private void Order(ExpressionSyntax value, int position, string need)
        {
            var later = new List<ExpressionSyntax> { owner.WrittenOut(Scope, value) };
            var stored = new List<(Frame Frame, int Index)>();
            var limit = position;
            foreach (var frame in frames)
            {
                for (var index = Math.Min(limit, frame.Count) - 1; index >= 0; index--)
                {
                    // Storage is read where the call uses it, so only the index it names is evaluated first.
                    var earlier = (frame[index].Storage ? Indexes(NamedPlace(frame[index].Value)) : [frame[index].Value])
                        .Select(evaluated => owner.WrittenOut(Scope, evaluated))
                        .ToList();
                    if (!earlier.Any(one => later.Any(other => owner.Meets(Scope, one, other))))
                    {
                        continue;
                    }

                    if (frame[index].Fixed || Mentions(frame[index].Value, transient))
                    {
                        throw frame[index].Value is AssignmentSyntax ? Unwritten(frame[index].Value, need) : Unordered(frame[index].Value, need);
                    }

                    stored.Add((frame, index));
                    frame.Stores.Need ??= need;
                    later.AddRange(earlier);
                }

                limit = int.MaxValue;
            }

            var reason = $"evaluated before '{owner.Quote(value)}', stored first to keep source order";
            foreach (var (frame, index) in Enumerable.Reverse(stored))
            {
                var entry = frame[index];
                frame[index] = entry with
                {
                    Value = entry.Storage
                        ? (ExpressionSyntax)AtIndex(entry.Value, Spill(Indexes(NamedPlace(entry.Value)).Single(), ExpressionWidths.Index, need, reason, frame.Stores))
                        : Spill(entry.AtFirst ? (ExpressionSyntax)AtIndex(entry.Value, frame[0].Value) : entry.Value, entry.Place, need, reason, frame.Stores),
                };
            }
        }

        // The value stored in a local of the type its place computes it at (ExpressionWidths.TypeAt): an assignment, or
        // a value with one inside it, is stored whole, as the targets evaluate an assignment as a value (#4015).
        private ExpressionSyntax Spill(ExpressionSyntax value, ValuePlace place, string need, string reason, Region into)
        {
            if (value is NamedArgumentSyntax named)
            {
                return new NamedArgumentSyntax(named.Name, Spill(named.Expression, place, need, reason, into));
            }

            if (value is ConstantSyntax)
            {
                return value;
            }

            if (TypeAt(value, place) is not { } local || !owner.CanHold(local))
            {
                throw value is AssignmentSyntax ? Unwritten(value, need) : Unordered(value, need);
            }

            // A declaration takes no other struct, class or union as its value, so one is declared and then assigned.
            var origin = Origin(value, reason);
            return owner.IsScalar(local) ? Declare(value, local, origin, into) : Assign(value, local, origin, into);
        }

        // The type let gives value, or null with why it cannot.
        public (string? Type, string? Error) TypeOf(ExpressionSyntax value)
        {
            var result = owner.types!.Of(value, Scope);
            return (result.Type, result.Error);
        }

        // The type of the variable, field or element value reads, or null for any other expression.
        public string? StorageTypeOf(ExpressionSyntax value) => owner.types!.StorageOf(value, Scope);

        // The statement reads the local where it stands, so one stored under a condition is declared before the
        // statement, without a value, and assigned where the condition lets it.
        private IdentifierSyntax Declare(ExpressionSyntax value, string type, CompilerStorageOrigin origin, Region into)
        {
            if (ReferenceEquals(into, root))
            {
                return Local(type, origin, value);
            }

            return Assign(value, type, origin, into);
        }

        private IdentifierSyntax Assign(ExpressionSyntax value, string type, CompilerStorageOrigin origin, Region into)
        {
            var assigned = Local(type, origin);
            into.Statements.Add(new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue(assigned.Identifier), "=", value)));
            return assigned;
        }

        // A local declared before the statement, without a value when a condition decides what is assigned to it.
        private IdentifierSyntax Local(string type, CompilerStorageOrigin origin, ExpressionSyntax? value = null)
        {
            var name = owner.FreshName();
            var local = origin with { EvaluatedAhead = true };
            root.Statements.Add(new DeclarationSyntax(type, name, value is null ? Maybe<ExpressionSyntax>.None : Maybe.From(value)) { CompilerStorage = local });
            root.Scope.Declare(name, type);
            return new IdentifierSyntax(name).Reads(local);
        }

        private CompilerDiagnosticException Unordered(ExpressionSyntax value, string need)
        {
            var text = owner.Quote(value);
            return Diagnostics.Error(
                value.Span,
                DiagnosticCodes.ArgumentEvaluationOrder,
                $"{need}, but the statement evaluates '{text}' before it, which the compiler cannot store ahead of it; " +
                $"store '{text}' in a local before the statement.");
        }

        private CompilerDiagnosticException Unwritten(ExpressionSyntax value, string need)
        {
            var text = owner.Quote(value);
            return Diagnostics.Error(
                value.Span,
                DiagnosticCodes.ArgumentEvaluationOrder,
                $"{need}, but the statement evaluates '{text}' before it, a write whose value the compiler cannot hold ahead of it; " +
                $"make '{text}' a statement of its own before this one.");
        }

        // Storage is an argument that names a place, a receiver, an array or a ref, of which only the index is evaluated
        // before the call; Fixed is a value that cannot be stored first; AtFirst is a read of the element whose index is the
        // frame's first entry, which is stored before it when both are, so the index is evaluated once.
        private sealed record Entry(ExpressionSyntax Value, ValuePlace Place, bool Fixed = false, bool Storage = false, bool AtFirst = false);

        // What the statement evaluates within one call, operator or capture, in order, and where an entry stored
        // first goes: where the site was storing when the statement began to evaluate them.
        private sealed class Frame(Region stores) : List<Entry>
        {
            public Region Stores { get; } = stores;
        }

        // What is stored for the whole statement, or where a condition lets one operand of an operator run: the
        // statements, the names its values see, and why the first of them is stored.
        private sealed class Region(TypeScope scope)
        {
            public List<StatementSyntax> Statements { get; } = [];

            public TypeScope Scope { get; } = scope;

            public string? Need { get; set; }

            public ExpressionWidths? Widths { get; set; }
        }
    }

    private static IEnumerable<ExpressionSyntax> Indexes(ISyntax target) => FunctionEffects.Indexes(target);

    // The same target or storage with index as the one Indexes gives of it.
    private static ISyntax AtIndex(ISyntax target, ExpressionSyntax index) => target switch
    {
        IndexLValue element => element.WithIndex(index).From(element),
        MemberAccessLValue member => new MemberAccessLValue((MemberAccessSyntax)AtIndex(member.MemberAccess, index)).From(member),
        PointerDerefLValue pointer => new PointerDerefLValue(index).From(pointer),
        IndexExpressionSyntax element => element.WithIndex(index).From(element),
        MemberAccessSyntax member => member.With((ExpressionSyntax)AtIndex(member.Target, index)).From(member),
        RefArgumentSyntax reference => new RefArgumentSyntax((ExpressionSyntax)AtIndex(reference.Target, index)).From(reference),
        NamedArgumentSyntax named => new NamedArgumentSyntax(named.Name, (ExpressionSyntax)AtIndex(named.Expression, index)).From(named),
        _ => target,
    };

    // The storage an argument names, taken by ref or not.
    private static ExpressionSyntax NamedPlace(ExpressionSyntax argument) => Unnamed(argument) is RefArgumentSyntax reference ? reference.Target : Unnamed(argument);

    // The expression an argument passes, without its name.
    private static ExpressionSyntax Unnamed(ExpressionSyntax argument) => argument is NamedArgumentSyntax named ? named.Expression : argument;

    internal sealed class CallCollector : SyntaxWalker
    {
        private readonly List<FunctionCall> calls = [];

        public static IReadOnlyList<FunctionCall> Collect(ISyntax syntax)
        {
            var collector = new CallCollector();
            collector.Visit(syntax);
            return collector.calls;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            calls.Add(node);
            base.VisitFunctionCall(node);
        }
    }

    private sealed class IdentifierFinder(IReadOnlySet<string> names) : SyntaxWalker
    {
        private bool found;

        public static bool Any(ExpressionSyntax expression, IReadOnlySet<string> names)
        {
            var finder = new IdentifierFinder(names);
            finder.Visit(expression);
            return finder.found;
        }

        protected override void VisitIdentifier(IdentifierSyntax node) => found |= names.Contains(node.Identifier);
    }

    // The names the program's functions declare, among them the locals an earlier run of a pass declared.
    private sealed class LocalNames : SyntaxWalker
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            Names.Add(node.Name);
            base.VisitDeclaration(node);
        }
    }
}
