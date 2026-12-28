using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Lowers text passed to a text sink (<see cref="InterpolatedText"/>, #1224), as Roslyn lowers an interpolated string
/// handler: a statement that calls a function with a sink parameter becomes the calls of the sink's members that write the
/// text, then the call, which receives the sink's one instance. <c>Show(x, $"HP {hp,3}")</c> becomes
/// <c>{ Begin(sink, x); Text(sink, "HP "); Signed(sink, hp, 3, 0, 4); Show(x, sink); }</c>, where <c>sink</c> is a static
/// field of the sink's type that the lowering declares for the whole program and the build report lists. That block is
/// one node (<see cref="TextSinkCallSyntax"/>) that keeps which call is the start, each part and the call (#3404). An argument
/// before the text, or a hole, that may have effects is stored once first, in written order, so each is evaluated once
/// and before the sink starts. It runs before the static interfaces are lowered, so the passes that judge a call's
/// arguments by the lowered program's types meet the instance, a value of the parameter's type; each hole's type and the
/// sink parameter are the bind's, through the nodes the lowered program links back to.
/// </summary>
internal sealed class TextSinkLowerer : SyntaxRewriter
{
    private const string InstanceName = "__rs_text";

    private readonly NameBinding binding;
    private readonly ProvenRange proven;
    private readonly Dictionary<StatementSyntax, NameTypes> scopes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AggregateSyntax, DeclarationSyntax> instances = new(ReferenceEqualityComparer.Instance);
    private int next;

    private TextSinkLowerer(ProgramSyntax program, NameBinding binding)
    {
        this.binding = binding;
        var types = new ExpressionTypes(program, TypeAliasResolver.Resolution(program, binding), binding.EnumMemberTypeOf);
        var globals = types.ProgramScope(binding.Names);
        // Before the static interface lowering: a call on a receiver is still a qualified call, which no function by name
        // runs, so each call runs what the bind chose for it (#4662).
        proven = new ProvenRange(types, program.Enums, globals, LanguageFrontend.BoundEffects(program, binding));
    }

    public static ProgramSyntax Lower(ProgramSyntax program, NameBinding binding)
    {
        if (!binding.Program.Aggregates.Any(type => type.IsTextSink))
        {
            return program;
        }

        var lowerer = new TextSinkLowerer(program, binding);
        var functions = program.Functions.Select(function => (FunctionSyntax)lowerer.Rewrite(function)).ToList();
        var instances = lowerer.instances.Values.ToList();
        return program.With(
            functions: functions,
            topLevelDeclarations: [.. program.TopLevelDeclarations, .. instances],
            declarations: [.. program.Declarations, .. lowerer.instances.Select(pair =>
                new DeclarationSymbol(DeclarationKind.StaticField, pair.Value.Name, pair.Key.Name, InstanceName))]);
    }

    // Callees a call names before StaticInterfaceLowerer binds receivers and interfaces, through NameTypes.FunctionsOf.
    private IReadOnlyList<IMethodSignature>? CallFunctions(Syntax call) =>
        binding.BoundNodeOf(call) is { } bound && binding.FunctionOf(bound).OfType<IMethodSignature>().ToList() is { Count: > 0 } callees
            ? callees
            : null;

    protected override FunctionSyntax RewriteFunction(FunctionSyntax node)
    {
        scopes.Clear();
        proven.Walk(node, scope => new BindingScope(scope, CallFunctions), (statement, scope) =>
        {
            if (statement is ExpressionStatementSyntax or ReturnSyntax)
            {
                scopes[statement] = scope;
            }
        });
        return base.RewriteFunction(node);
    }

    protected override BlockSyntax RewriteBlock(BlockSyntax node)
    {
        var block = base.RewriteBlock(node);
        var statements = block.Statements.Select(Lower).ToList();
        return statements.SequenceEqual(block.Statements) ? block : block.WithStatements(statements);
    }

    // A call that passes text, standing as a statement or as the value a void function's expression body returns.
    private StatementSyntax Lower(StatementSyntax statement)
    {
        var scope = scopes.GetValueOrDefault(statement);
        return statement switch
        {
            ExpressionStatementSyntax { Expression: var call } when Lower(call, scope) is { } lowered => lowered,
            ReturnSyntax { Expression: { HasValue: true } returned } when Lower(returned.Value, scope) is { } lowered =>
                new BlockSyntax([lowered, new ReturnSyntax(Maybe<ExpressionSyntax>.None).From(statement)]).From(statement),
            _ => statement,
        };
    }

    // The statements that write the text a call passes to a sink, then the call; null for a call that passes none.
    private TextSinkCallSyntax? Lower(ExpressionSyntax call, NameTypes? scope)
    {
        var arguments = call switch { FunctionCall function => function.Parameters.ToList(), QualifiedCallSyntax qualified => qualified.Parameters.ToList(), _ => null };
        var bound = binding.BoundNodeOf(call);
        var written = bound switch
        {
            FunctionCall function => function.Parameters.ToList(),
            QualifiedCallSyntax qualified => qualified.Parameters.ToList(),
            _ => null,
        };
        if (arguments is null || written is null || written.Count < arguments.Count)
        {
            return null;
        }

        // A receiver the call is written on is its first argument as written, and none once lowered.
        written = written.Skip(written.Count - arguments.Count).ToList();
        var index = written.FindIndex(argument => SinkText(bound!, argument) is not null);
        if (index < 0)
        {
            return null;
        }

        var (sink, parameter) = SinkText(bound!, written[index])!.Value;
        var instance = Instance(sink);
        var text = Value(arguments[index]);
        var parts = text is InterpolatedStringSyntax interpolated
            ? interpolated.Parts.Zip(((InterpolatedStringSyntax)Value(written[index])).Parts).ToList()
            : [];
        var holes = parts.Where(pair => pair.First.Hole is not null).Select(pair => (First: pair.First.Hole!, Second: pair.Second.Hole!)).ToList();

        // The values in written order: the arguments before the text, its holes, the arguments after it. Each one up to the
        // last that may have effects is evaluated once, in that order, before the sink starts, so each reads as where it is
        // written and none runs twice; the rest are read where they are used.
        var order = arguments.Zip(written).Take(index).Concat(holes).Concat(arguments.Zip(written).Skip(index + 1)).ToList();
        var last = order.FindLastIndex(each => !FunctionEffects.OfNoFunction.WritesNothing(Value(each.First)));
        var statements = new List<StatementSyntax>();
        var settled = order.Select((each, position) => position <= last ? Once(each.First, each.Second, statements) : each.First).ToList();
        var values = settled.Take(index).Append(arguments[index]).Concat(settled.Skip(index + holes.Count)).ToList();
        var holeValues = new Queue<ExpressionSyntax>(settled.Skip(index).Take(holes.Count));
        var calls = text is InterpolatedStringSyntax shown
            ? parts.Select(pair => Part(sink, instance, shown, pair.First, pair.Second, holeValues, scope)).ToList()
            : [Member(sink, "Text", text, instance, text)];

        statements.Add(Block(Member(sink, "Begin", text, instance, [.. BeginArguments(bound!, written, values, parameter)])));
        statements.AddRange(calls.Select(Block));
        values[index] = values[index] is NamedArgumentSyntax named ? new NamedArgumentSyntax(named.Name, Use(instance, text)).From(named) : Use(instance, text);
        statements.Add(Block(call switch
        {
            FunctionCall function => new FunctionCall(function.Name, values, function.HasExplicitReceiver) { IsGlobal = function.IsGlobal }.Rebuilt(function).From(function),
            QualifiedCallSyntax qualified => qualified.With(qualified.Receiver, values),
            _ => throw new InternalCompilerError($"A call of a text sink is a {call.GetType().Name}."),
        }));
        return new TextSinkCallSyntax(statements, calls.Count).From(call);
    }

    // A call as a statement in a block of its own, a child of the call that passes text (TextSinkCallSyntax).
    private static BlockSyntax Block(ExpressionSyntax call) => new BlockSyntax([Statement(call)]).From(call);

    // The sink parameter an argument of the bound call passes text to, a string or interpolated text; null for any other.
    private (AggregateSyntax Sink, ParameterSyntax Parameter)? SinkText(Syntax call, ExpressionSyntax argument) =>
        binding.TypeOf(Value(argument)) is { Symbol: null, Name: ExpressionTypes.StringType } ? InterpolatedText.SinkArgument(binding, call, argument) : null;

    // The call of the member that writes a part: a segment's text, or a hole's value with its width, digits and radix.
    private ExpressionSyntax Part(AggregateSyntax sink, DeclarationSyntax instance, InterpolatedStringSyntax text, InterpolationPart part, InterpolationPart written, Queue<ExpressionSyntax> holeValues, NameTypes? scope)
    {
        if (part.Hole is not { } hole)
        {
            return Member(sink, "Text", text, instance, ConstantSyntax.OfString(part.Text!).From(text));
        }

        var plan = InterpolatedText.Read(binding, sink, written, binding.ArgumentTypeOf(written.Hole!), out _, scope is not null ? proven.Of(hole, scope) : null)
                   ?? throw new InternalCompilerError($"The hole '{LanguageFrontend.SourceText(written.Hole!)}' reached the lowering of text sinks unjudged.");
        var value = holeValues.Dequeue();
        return plan.Kind switch
        {
            TextHoleKind.Text => Member(sink, "Text", hole, instance, value),
            TextHoleKind.Unsigned => Member(sink, "Unsigned", hole, instance, plan.UnsignedAs is { } unsigned ? new CastSyntax(unsigned, value).From(hole) : value, Integer(plan.Alignment, hole), Integer(plan.Digits, hole), Integer(plan.Radix, hole), Integer(plan.Width, hole)),
            TextHoleKind.Signed => Member(sink, "Signed", hole, instance, value, Integer(plan.Alignment, hole), Integer(plan.Digits, hole), Integer(plan.Width, hole)),
            _ => Member(plan.ValueMethod ?? throw new InternalCompilerError($"Text sink '{sink.Name}' matched no 'Value' method."), plan.TypeArguments ?? [], hole, instance, value),
        };
    }

    // The arguments of Begin: those the call passes to the parameters the sink parameter's [text_sink_args] names, in that
    // order, or their default values.
    private IEnumerable<ExpressionSyntax> BeginArguments(Syntax call, IReadOnlyList<ExpressionSyntax> written, IReadOnlyList<ExpressionSyntax> values, ParameterSyntax parameter)
    {
        var callee = binding.FunctionOf(call)[0];
        var passed = written.Select((argument, position) => (binding.ParameterOf(call, callee, argument)?.Name, position))
            .Where(each => each.Name is not null)
            .ToDictionary(each => each.Name!, each => Value(values[each.position]), StringComparer.Ordinal);
        var parameters = callee is FunctionSyntax function ? function.Parameters : [];
        return InterpolatedText.StartOf(parameter)
            .Select(name => passed.TryGetValue(name, out var value) ? value
                : parameters.First(declared => declared.Name == name).DefaultValue.GetValueOrThrow($"'{name}' has no argument and no default value."));
    }

    // A value stored once, before the sink starts, in a let, whose type is the one the value has in place; a constant or a
    // value a let does not hold, a string (a compile-time value) or a struct (passed as it is, with no hidden
    // copy, as a ref argument, which only an aggregate takes, is), is read where it is used.
    private ExpressionSyntax Once(ExpressionSyntax argument, ExpressionSyntax written, List<StatementSyntax> statements)
    {
        var value = Value(argument);
        if (value is ConstantSyntax || !LetHolds(binding.TypeOf(Value(written))))
        {
            return argument;
        }

        var name = $"{InstanceName}_{next++}";
        statements.Add(new DeclarationSyntax(DeclarationSyntax.InferredTypeName, name, Maybe<ExpressionSyntax>.None, Maybe.From(value), isImmutable: true)
        {
            CompilerStorage = new CompilerStorageOrigin(LanguageFrontend.SourceText(value), "evaluated once before a text sink writes the text it is passed with", value.Span),
        }.From(value));
        var stored = new IdentifierSyntax(name).From(value);
        return argument is NamedArgumentSyntax named ? new NamedArgumentSyntax(named.Name, stored).From(named) : stored;
    }

    // A let holds a built-in number or bool, and an enum; not another type no symbol declares, such as a compile-time
    // resource's (a font), which names a declaration and so has nothing to evaluate (#3235).
    private static bool LetHolds(ResolvedType? type) =>
        type is { Symbol: null } && LetTypeInference.IsScalarType(type.Name) || type?.Symbol?.Declarations.Any(declaration => declaration.Node is EnumSyntax) == true;

    // The sink's one instance: a static field of its type, declared once.
    private DeclarationSyntax Instance(AggregateSyntax sink)
    {
        if (!instances.TryGetValue(sink, out var instance))
        {
            instance = new DeclarationSyntax(sink.Name, StaticMemberName.Of(sink.Name, InstanceName), Maybe<ExpressionSyntax>.None)
            {
                CompilerStorage = new CompilerStorageOrigin(sink.Name, $"the one instance of the text sink '{sink.Name}', which every text passed to it is written through", sink.NameSpan),
            }.From(sink);
            instances[sink] = instance;
        }

        return instance;
    }

    // A call of a member of the sink on its instance, bound to its declaration so generic specialization and static
    // interface lowering resolve its specialization and lowered receiver name through the bind.
    private ExpressionSyntax Member(AggregateSyntax sink, string member, Syntax at, DeclarationSyntax instance, params ExpressionSyntax[] arguments)
    {
        var method = sink.InstanceMethods.FirstOrDefault(each => each.Name == member && each.IsKeptFor(binding.Target))
                     ?? throw new InternalCompilerError($"Text sink '{sink.Name}' has no member '{member}', which the bind requires.");
        return Member(method, [], at, instance, arguments);
    }

    private ExpressionSyntax Member(FunctionSyntax method, IReadOnlyList<ResolvedType> typeArguments, Syntax at, DeclarationSyntax instance, params ExpressionSyntax[] arguments)
    {
        var call = new FunctionCall(method.Name, [Use(instance, at), .. arguments], hasExplicitReceiver: true).Generated().From(at);
        binding.BindGeneratedCall(call, method, typeArguments);
        return call;
    }

    private static IdentifierSyntax Use(DeclarationSyntax instance, Syntax at) => new IdentifierSyntax(instance.Name).From(at);

    private static ExpressionStatementSyntax Statement(ExpressionSyntax call) => new ExpressionStatementSyntax(call).From(call);

    // A constant of a hole's plan, at the hole, so that what the sink's code reports of it points there.
    private static ConstantSyntax Integer(int value, Syntax hole) => new ConstantSyntax(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).From(hole);

    private static ExpressionSyntax Value(ExpressionSyntax argument) => argument is NamedArgumentSyntax named ? named.Expression : argument;
}
