using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class StaticInterfaceLowerer
{
    // The lowered program, and the implementations of pure requirements, which the contract check judges once every
    // call names one function and recursion has been reported.
    public static (ProgramSyntax Program, IReadOnlyList<PureImplementation> PureImplementations) LowerOrThrow(
        ProgramSyntax program,
        NameBinding binding,
        IReadOnlyDictionary<string, string> specializations)
    {
        var (specialized, types) = GenericSpecializationLowerer.LowerOrThrow(program, binding, specializations);
        var normalized = TypeAliasResolver.ResolveAliases(specialized);
        var interfaces = StaticInterfaceValidator.CatalogOrThrow(normalized, binding);
        var projected = UnionInterfaceProjectionLowerer.AddOrThrow(normalized, interfaces, binding, types);
        var receivers = ReceiverMethodCatalog.Build(projected.Program, binding);
        Diagnostics.ThrowIfAny(receivers.Errors);

        var engine = new LoweringEngine(projected.Program, interfaces, receivers, binding, types, new LoweredCallees(binding, types, projected));
        var lowered = engine.Lower();
        return (lowered.With(declarations: [.. lowered.Declarations, .. receivers.Declarations, .. engine.Specializations]), interfaces.PureImplementations);
    }

    private sealed class LoweringEngine
    {
        private readonly ProgramSyntax program;
        private readonly StaticInterfaceCatalog interfaces;
        private readonly ReceiverMethodCatalog receivers;
        private readonly IReadOnlySet<string> interfaceNames;
        private readonly StaticMethodSpellings spellings;
        private readonly IReadOnlyDictionary<string, FunctionSyntax> templates;
        private readonly IReadOnlyDictionary<string, FunctionSyntax> nonReceiverFunctions;
        // The function each name a call may have here binds to: a function without a receiver or a template by its
        // name, a receiver method by its lowered name, a specialization by its generated name. The names are the
        // engine's own symbols, unique by construction, and a second rewrite of an argument keeps them.
        private readonly Dictionary<string, FunctionSyntax> callables;
        private readonly Dictionary<SpecializationKey, Specialization> specializations = [];
        private readonly HashSet<DefaultExpansionKey> expandingDefaults = [];
        private readonly List<DefaultExpansionKey> defaultExpansionStack = [];
        // The expression type rule over the program, and the interface each parameter of a specialization is seen
        // through, by the scope that declares it, so an inner name of its spelling hides it.
        private readonly ExpressionTypes types;
        private readonly Dictionary<(TypeScope Scope, string Name), string> constraints = [];
        private readonly BindingScope globals;
        private bool deferTemplateSpecialization;

        private readonly DiagnosticSite site = new();
        private readonly NameBinding binding;
        private readonly LoweredTypes boundTypes;
        private readonly LoweredCallees callees;
        // The bind the body being rewritten is read under: a helper specialization's, which judges the calls that pass
        // its interface values as values of their concrete types; null for any other body.
        private NameBinding? under;
        private string caller = "Main";
        private int missingOrdinal;

        public LoweringEngine(
            ProgramSyntax program,
            StaticInterfaceCatalog interfaces,
            ReceiverMethodCatalog receivers,
            NameBinding binding,
            LoweredTypes boundTypes,
            LoweredCallees callees)
        {
            this.binding = binding;
            this.boundTypes = boundTypes;
            this.callees = callees;
            this.program = program;
            this.interfaces = interfaces;
            this.receivers = receivers;
            interfaceNames = interfaces.InterfaceNames;
            spellings = StaticMethodSpellings.Build(program);
            templates = program.Functions
                .Where(IsTemplate)
                .Where(function => function.Parameters.FirstOrDefault() is not { IsReceiver: true })
                .ToDictionary(function => function.Name, StringComparer.Ordinal);
            nonReceiverFunctions = program.Functions
                .Where(function => function.Parameters.FirstOrDefault() is not { IsReceiver: true })
                .Where(function => !IsTemplate(function))
                .ToDictionary(function => function.Name, StringComparer.Ordinal);
            callables = templates.Values.Concat(nonReceiverFunctions.Values).ToDictionary(function => function.Name, StringComparer.Ordinal);
            foreach (var descriptor in receivers.Methods)
            {
                callables[descriptor.LoweredName] = descriptor.Function;
            }

            types = new ExpressionTypes(program, binding, rejectsUnstorable: false);
            // Any other call, such as an SDK call, names no function here and so has no type.
            globals = new BindingScope(
                types.ProgramScope(binding.Names),
                call => call is FunctionCall { Name: var name } && callables.TryGetValue(name, out var function) ? [function] : []);
        }

        // What each specialization closes: a receiver method's is a method of its receiver's type under the name its author
        // wrote, any other's is the helper it specializes.
        public IEnumerable<DeclarationSymbol> Specializations => specializations
            .Select(pair => (pair.Value.Name, Template: program.Functions[pair.Key.TemplateOrdinal]))
            .Select(specialization => receivers.TryGet(specialization.Template, out var descriptor)
                ? new DeclarationSymbol(DeclarationKind.InstanceMethod, specialization.Name, descriptor.Identity.ReceiverType, descriptor.Identity.SourceName)
                : DeclarationSymbol.Specialization(specialization.Name, specialization.Template.Name));

        public ProgramSyntax Lower()
        {
            var constants = program.Constants
                .Select(constant => new ConstDeclarationSyntax(
                    constant.TypeAnnotation,
                    constant.Name,
                    RewriteConcreteValue(constant.Value, globals, $"constant '{constant.Name}'")).From(constant))
                .ToList();
            var enums = program.Enums
                .Select(enumeration => new EnumSyntax(
                    enumeration.Name,
                    enumeration.Members
                        .Select(member => new EnumMemberSyntax(
                            member.Name,
                            member.Value.Map(value => RewriteConcreteValue(
                                value,
                                globals,
                                $"enum member '{spellings.TypeName(enumeration.Name)}.{member.Name}'"))).From(member))
                        .ToList()).From(enumeration))
                .ToList();
            var declarations = program.TopLevelDeclarations
                .Select(declaration => declaration.With(
                    arrayLength: declaration.ArrayLength.Map(expression =>
                        RewriteConcreteValue(expression, globals, $"array length for '{declaration.Name}'")),
                    initialization: declaration.Initialization.Map(expression =>
                        RewriteConcreteValue(expression, globals, $"global '{declaration.Name}' initializer"))))
                .ToList();
            var concreteFunctions = new Dictionary<int, FunctionSyntax>();
            for (var index = 0; index < program.Functions.Count; index++)
            {
                var function = program.Functions[index];
                if (!IsTemplate(function))
                {
                    concreteFunctions.Add(index, RewriteFunction(
                        function,
                        receivers.LoweredName(function),
                        function.Parameters,
                        new Dictionary<string, string>(StringComparer.Ordinal)));
                }
            }

            var loweredFunctions = new List<FunctionSyntax>();
            for (var index = 0; index < program.Functions.Count; index++)
            {
                if (concreteFunctions.TryGetValue(index, out var concrete))
                {
                    loweredFunctions.Add(concrete);
                    continue;
                }

                loweredFunctions.AddRange(specializations
                    .Where(pair => pair.Key.TemplateOrdinal == index)
                    .OrderBy(pair => pair.Key.TypeVector, StringComparer.Ordinal)
                    .Select(pair => pair.Value.Function
                                    ?? throw new InternalCompilerError($"Static interface specialization '{pair.Value.Name}' was not completed.")));
            }

            var structures = program.Structs
                .Select(structure => new StructSyntax(
                    structure.Name,
                    structure.Fields,
                    [],
                    structure.DeclarationKind,
                    explicitSize: structure.ExplicitSize).From(structure))
                .ToList();
            var unions = program.Unions
                .Select(union => new UnionSyntax(
                    union.Name,
                    union.CaseTypes,
                    union.TypeParameters,
                    []).From(union))
                .ToList();
            var lowered = program.With(
                interfaces: [],
                structs: structures,
                unions: unions,
                constants: constants,
                enums: enums,
                topLevelDeclarations: declarations,
                functions: loweredFunctions);
            AssertErased(lowered);
            return lowered;
        }

        private FunctionSyntax RewriteFunction(
            FunctionSyntax source,
            string emittedName,
            IList<ParameterSyntax> parameters,
            IReadOnlyDictionary<string, string> interfaceConstraints,
            NameBinding? functionBind = null)
        {
            var outer = under;
            var enclosing = caller;
            under = functionBind;
            caller = spellings.Spell(source.Name);
            try
            {
                return RewriteFunctionBody(source, emittedName, parameters, interfaceConstraints);
            }
            finally
            {
                under = outer;
                caller = enclosing;
            }
        }

        private FunctionSyntax RewriteFunctionBody(
            FunctionSyntax source,
            string emittedName,
            IList<ParameterSyntax> parameters,
            IReadOnlyDictionary<string, string> interfaceConstraints)
        {
            var scope = CreateFunctionScope(parameters, interfaceConstraints);

            var rewrittenParameters = parameters
                .Select(parameter => new ParameterSyntax(
                    parameter.Type,
                    parameter.Name,
                    parameter.DefaultValue.Map(expression => RewriteExpression(expression, scope)),
                    parameter.IsReceiver,
                    parameter.IsRef, parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength,
                    Attributes = parameter.Attributes,
                }.From(parameter))
                .ToList();
            var rewrittenAttributes = source.Attributes
                .Select(attribute => attribute with
                {
                    Arguments = attribute.Arguments
                        .Select(argument => RewriteConcreteValue(
                            argument,
                            scope,
                            $"attribute '{attribute.Name}' on helper '{spellings.Spell(source.Name)}'"))
                        .ToList(),
                })
                .ToList();
            return new FunctionSyntax(
                source.Type,
                emittedName,
                rewrittenParameters,
                // The body is a scope of its own, so a local named like a parameter hides it, its interface included.
                RewriteBlock(source.Block, scope.CreateChild()),
                source.IsExpressionBodied,
                source.IsInline,
                source.IsPure,
                source.IsExtern,
                rewrittenAttributes,
                source.IsCompilerGenerated,
                returnsRef: source.ReturnsRef).From(source).Rebuilt(source);
        }

        private BindingScope CreateFunctionScope(
            IEnumerable<ParameterSyntax> parameters,
            IReadOnlyDictionary<string, string> interfaceConstraints)
        {
            var scope = globals.CreateChild();
            foreach (var parameter in parameters)
            {
                scope.Declare(parameter.Name, parameter.Type);
                if (interfaceConstraints.TryGetValue(parameter.Name, out var constraint))
                {
                    constraints[(scope.Names, parameter.Name)] = constraint;
                }
            }

            return scope;
        }

        private ExpressionSyntax RewriteDeferredDefault(ExpressionSyntax expression, BindingScope scope)
        {
            var wasDeferred = deferTemplateSpecialization;
            deferTemplateSpecialization = true;
            try
            {
                return RewriteExpression(expression, scope);
            }
            finally
            {
                deferTemplateSpecialization = wasDeferred;
            }
        }

        private BlockSyntax RewriteBlock(BlockSyntax block, BindingScope scope)
        {
            var statements = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                statements.Add(RewriteStatement(statement, scope));
            }

            return block.WithStatements(statements).From(block);
        }

        private StatementSyntax RewriteStatement(StatementSyntax statement, BindingScope scope)
        {
            using var _ = site.At(statement);
            return RewriteStatementCore(statement, scope).From(statement);
        }

        private StatementSyntax RewriteStatementCore(StatementSyntax statement, BindingScope scope)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    return RewriteBlock(nestedBlock, scope.CreateChild());
                case ConstDeclarationSyntax constant:
                    {
                        var rewritten = new ConstDeclarationSyntax(
                            constant.TypeAnnotation,
                            constant.Name,
                            RewriteConcreteValue(constant.Value, scope, $"constant '{constant.Name}'"));
                        types.DeclareConstant(scope.Names, rewritten);
                        return rewritten;
                    }
                case DeclarationSyntax declaration:
                    {
                        var initialization = declaration.Initialization.Map(expression => RewriteExpression(expression, scope));
                        if (initialization.HasValue && InterfaceOf(initialization.Value, scope) is { } interfaceName)
                        {
                            throw site.Error(DiagnosticCodes.InterfaceValueUse,
                                $"Interface value '{spellings.TypeName(interfaceName)}' may only flow through helper parameters and interface member calls; local '{spellings.Variable(declaration.Name)}' would require interface storage.");
                        }

                        var rewritten = declaration.With(
                            arrayLength: declaration.ArrayLength.Map(expression =>
                                RewriteConcreteValue(expression, scope, $"array length for '{spellings.Variable(declaration.Name)}'")),
                            initialization: initialization);
                        // A let takes its initializer's type, as LetTypeInference gives it later; without one it has
                        // no type yet.
                        var scopeType = declaration.IsImmutable
                                        && declaration.Type == DeclarationSyntax.InferredTypeName
                                        && initialization.HasValue
                            ? TypeOf(initialization.Value, scope) ?? declaration.Type
                            : declaration.Type;
                        scope.Declare(declaration.Name, scopeType);
                        return rewritten;
                    }
                case ExpressionStatementSyntax expressionStatement:
                    return new ExpressionStatementSyntax(
                        RewriteConcreteValue(expressionStatement.Expression, scope, "expression statement"));
                case IfElseSyntax conditional:
                    return new IfElseSyntax(
                        RewriteConcreteValue(conditional.Condition, scope, "if condition"),
                        RewriteBlock(conditional.ThenBlock, scope.CreateChild()),
                        conditional.ElseBlock.Map(block => RewriteBlock(block, scope.CreateChild())));
                case WhileSyntax loop:
                    return new WhileSyntax(
                        RewriteConcreteValue(loop.Condition, scope, "while condition"),
                        RewriteBlock(loop.Body, scope.CreateChild()));
                case DoWhileSyntax loop:
                    return new DoWhileSyntax(
                        RewriteBlock(loop.Body, scope.CreateChild()),
                        RewriteConcreteValue(loop.Condition, scope, "do-while condition"));
                case RangeForSyntax loop:
                    {
                        var loopScope = scope.CreateChild();
                        loopScope.Declare(loop.Identifier, loop.Type);
                        return loop.With(
                            start: RewriteConcreteValue(loop.Start, scope, "range start"),
                            end: RewriteConcreteValue(loop.End, scope, "range end"),
                            body: RewriteBlock(loop.Body, loopScope));
                    }
                case ForSyntax loop:
                    {
                        var loopScope = scope.CreateChild();
                        return new ForSyntax(
                            loop.Initializer.Map(initializer => RewriteStatement(initializer, loopScope)),
                            loop.Condition.Map(condition =>
                                RewriteConcreteValue(condition, loopScope, "for condition")),
                            loop.Increment.Map(increment =>
                                RewriteConcreteValue(increment, loopScope, "for increment")),
                            RewriteBlock(loop.Body, loopScope.CreateChild()));
                    }
                case SwitchSyntax switchSyntax:
                    return new SwitchSyntax(
                        RewriteConcreteValue(switchSyntax.Subject, scope, "switch subject"),
                        switchSyntax.Cases.Select(switchCase => new SwitchCaseSyntax(
                            switchCase.Patterns.Select(pattern => RewritePattern(pattern, scope)).ToList(),
                            RewriteBlock(switchCase.Block, scope.CreateCase(switchCase.Patterns))).From(switchCase)).ToList(),
                        switchSyntax.DefaultBlock.Map(block => RewriteBlock(block, scope.CreateChild())));
                case ReturnSyntax returnSyntax:
                    return new ReturnSyntax(returnSyntax.Expression.Map(expression =>
                        RewriteConcreteValue(expression, scope, "return expression")));
                case BreakSyntax or ContinueSyntax:
                    return statement;
                default:
                    throw new InternalCompilerError($"Static interface lowering does not recognize statement '{statement.GetType().Name}'.");
            }
        }

        private SwitchCasePatternSyntax RewritePattern(SwitchCasePatternSyntax pattern, BindingScope scope)
        {
            if (pattern.TypePattern.HasValue)
            {
                return pattern;
            }

            var start = RewriteConcreteValue(pattern.Start, scope, "switch pattern");
            return pattern.End.Match(
                end => new SwitchCasePatternSyntax(
                    start,
                    RewriteConcreteValue(end, scope, "switch pattern")),
                () => new SwitchCasePatternSyntax(start));
        }

        private ExpressionSyntax RewriteExpression(ExpressionSyntax expression, BindingScope scope)
        {
            using var _ = site.At(expression);
            return RewriteExpressionCore(expression, scope).From(expression);
        }

        private ExpressionSyntax RewriteExpressionCore(ExpressionSyntax expression, BindingScope scope)
        {
            return expression switch
            {
                AssignmentSyntax assignment => RewriteAssignment(assignment, scope),
                PostfixMutationSyntax mutation => RewritePostfixMutation(mutation, scope),
                FunctionCall call => RewriteFunctionCall(
                    new FunctionCall(
                        call.Name,
                        call.Parameters.Select(parameter => RewriteExpression(parameter, scope)),
                        call.HasExplicitReceiver).From(call).Rebuilt(call),
                    scope),
                QualifiedCallSyntax call => RewriteQualifiedCall(
                    call.WithParameters(call.Parameters.Select(parameter => RewriteExpression(parameter, scope))).From(call),
                    scope),
                NamedArgumentSyntax named => new NamedArgumentSyntax(named.Name, RewriteExpression(named.Expression, scope)),
                RefArgumentSyntax reference => new RefArgumentSyntax(RewriteExpression(reference.Target, scope)),
                BinaryExpressionSyntax binary => RewriteBinary(binary, scope),
                UnaryExpressionSyntax unary => RewriteUnary(unary, scope),
                ConditionalExpressionSyntax conditional => RewriteConditional(conditional, scope),
                CastSyntax cast => RewriteCast(cast, scope),
                TransientCaptureExpressionSyntax capture => new TransientCaptureExpressionSyntax(
                    capture.Captures.Select(declaration => declaration.With(initialization: declaration.Initialization.Map(value => RewriteExpression(value, scope)))).ToList(),
                    RewriteExpression(capture.Expression, scope)),
                MemberAccessSyntax member => RewriteMemberAccess(member, scope),
                IndexExpressionSyntax index => RewriteIndex(index, scope),
                ArrayInitializerSyntax array => RewriteArrayInitializer(array, scope),
                StructInitializerSyntax structure => RewriteStructInitializer(structure, scope),
                SwitchExpressionSyntax switchExpression => RewriteSwitchExpression(switchExpression, scope),
                CountOfSyntax count => RewriteCountOf(count, scope),
                ConstantSyntax or IdentifierSyntax or SizeOfSyntax or OffsetOfSyntax => expression,
                _ => throw new InternalCompilerError($"Static interface lowering does not recognize expression '{expression.GetType().Name}'."),
            };
        }

        private BinaryExpressionSyntax RewriteBinary(BinaryExpressionSyntax binary, BindingScope scope)
        {
            var left = RewriteExpression(binary.Left, scope);
            var right = RewriteExpression(binary.Right, scope);
            RejectInterfaceValue(left, scope, $"binary operator '{binary.Operator.Symbol}'");
            RejectInterfaceValue(right, scope, $"binary operator '{binary.Operator.Symbol}'");
            return binary.With(left, right);
        }

        private UnaryExpressionSyntax RewriteUnary(UnaryExpressionSyntax unary, BindingScope scope)
        {
            var operand = RewriteExpression(unary.Operand, scope);
            RejectInterfaceValue(operand, scope, $"unary operator '{unary.OperatorSymbol}'");
            return new UnaryExpressionSyntax(unary.OperatorSymbol, operand);
        }

        private ConditionalExpressionSyntax RewriteConditional(
            ConditionalExpressionSyntax conditional,
            BindingScope scope)
        {
            var condition = RewriteExpression(conditional.Condition, scope);
            var whenTrue = RewriteExpression(conditional.WhenTrue, scope);
            var whenFalse = RewriteExpression(conditional.WhenFalse, scope);
            RejectInterfaceValue(condition, scope, "conditional expression condition");
            RejectInterfaceValue(whenTrue, scope, "conditional expression branch");
            RejectInterfaceValue(whenFalse, scope, "conditional expression branch");
            return new ConditionalExpressionSyntax(condition, whenTrue, whenFalse);
        }

        private CastSyntax RewriteCast(CastSyntax cast, BindingScope scope)
        {
            var value = RewriteExpression(cast.Expression, scope);
            RejectInterfaceValue(value, scope, $"cast to '{spellings.TypeName(cast.Type)}'");
            return cast.With(value);
        }

        private ArrayInitializerSyntax RewriteArrayInitializer(
            ArrayInitializerSyntax array,
            BindingScope scope)
        {
            var elements = array.Elements.Select(element =>
            {
                var rewritten = RewriteExpression(element, scope);
                RejectInterfaceValue(rewritten, scope, "array initializer");
                return rewritten;
            }).ToList();
            return new ArrayInitializerSyntax(elements);
        }

        private StructInitializerSyntax RewriteStructInitializer(
            StructInitializerSyntax structure,
            BindingScope scope)
        {
            var fields = structure.Fields.Select(field =>
            {
                var rewritten = RewriteExpression(field.Expression, scope);
                RejectInterfaceValue(rewritten, scope, $"struct initializer field '{field.Name}'");
                return field.With(rewritten);
            }).ToList();
            return new StructInitializerSyntax(fields, structure.Type);
        }

        private SwitchExpressionSyntax RewriteSwitchExpression(
            SwitchExpressionSyntax switchExpression,
            BindingScope scope)
        {
            var subject = RewriteExpression(switchExpression.Subject, scope);
            RejectInterfaceValue(subject, scope, "switch expression subject");
            var arms = switchExpression.Arms.Select(arm =>
            {
                var armScope = scope.CreateCase(arm.Patterns);
                var value = RewriteExpression(arm.Value, armScope);
                RejectInterfaceValue(value, armScope, "switch expression result");
                return new SwitchExpressionArmSyntax(
                    arm.Patterns.Select(pattern => RewritePattern(pattern, scope)).ToList(),
                    value);
            }).ToList();
            var defaultValue = switchExpression.DefaultValue.Map(value =>
            {
                var rewritten = RewriteExpression(value, scope);
                RejectInterfaceValue(rewritten, scope, "switch expression result");
                return rewritten;
            });
            return new SwitchExpressionSyntax(subject, arms, defaultValue);
        }

        private CountOfSyntax RewriteCountOf(CountOfSyntax count, BindingScope scope)
        {
            if (InterfaceOf(count.Base, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"countof cannot consume interface value '{spellings.TypeName(interfaceName)}'; static interfaces do not define aggregate or collection layout.");
            }

            return count;
        }

        private ExpressionSyntax RewriteConcreteValue(
            ExpressionSyntax expression,
            BindingScope scope,
            string context)
        {
            var rewritten = RewriteExpression(expression, scope);
            RejectInterfaceValue(rewritten, scope, context);
            return rewritten;
        }

        private void RejectInterfaceValue(
            ExpressionSyntax expression,
            BindingScope scope,
            string context)
        {
            if (InterfaceOf(expression, scope) is { } interfaceName)
            {
                throw site.Error(
                    DiagnosticCodes.InterfaceValueUse,
                    $"{context} cannot consume interface value '{spellings.TypeName(interfaceName)}'; static interfaces expose behavior only and define no runtime value.",
                    expression);
            }
        }

        // The function the bind chose for the call (LoweredCallees): for a member taking a receiver, the function of that
        // member that its receiver argument's type has, whose parameters then judge the call's arguments; any other call
        // names its function by its own name, its declaration's or the one the specializer coined, or one the pipeline
        // declares later. The bind reports a call through a value that names no function (NameBinding.NamesNoMember).
        private ExpressionSyntax RewriteFunctionCall(FunctionCall call, BindingScope scope)
        {
            var (declaration, missing) = callees.Resolve(call, under, caller, spellings);
            if (missing is not null)
            {
                return Unavailable(call, call.Parameters, missing);
            }

            if (declaration is not null && binding.TakesReceiver(declaration))
            {
                var receiver = ReceiverArgument(declaration, call);
                var method = BindReceiverMethod(call, declaration, receiver is null ? null : TypeOf(receiver, scope), call.Name,
                    receiver is null ? null : InterfaceOf(receiver, scope));
                return LowerReceiverCall(method, call, scope);
            }

            var first = call.Parameters.FirstOrDefault() is { } argument ? UnwrapArgument(argument) : null;
            if (declaration is null && call.HasExplicitReceiver && first is not null && TypeOf(first, scope) is not null)
            {
                throw new InternalCompilerError($"A call of '{call.Name}' through a value names no function the bind chose, and the bind reported none.");
            }

            var function = templates.GetValueOrDefault(call.Name) ?? nonReceiverFunctions.GetValueOrDefault(call.Name);
            if (function is null)
            {
                RejectInterfaceArguments(call, scope);
                return call;
            }

            // A call whose shape does not bind is left to the stage that binds its arguments, as an SDK resource
            // declaration's is to its plugin: here only an argument the function does not take is reported.
            if (RefusalOf(call, declaration) is { Kind: RefusalKind.Argument } refusal)
            {
                throw ArgumentsDoNotApply(
                    function,
                    function,
                    call,
                    scope,
                    HelperCandidate(function),
                    refusal);
            }

            if (IsTemplate(function))
            {
                return deferTemplateSpecialization
                    ? call
                    : Specialize(function, call, scope);
            }

            RejectInterfaceArguments(call, scope);
            return call;
        }

        // The argument a call passes as the receiver of a member taking one, as the bind takes it (BoundTypes.Taken): the
        // first when positional; when the call names its first argument, the one named as the member's 'this' parameter,
        // and none for a member that declares no such parameter, a struct's method or an interface's member (#2756).
        private static ExpressionSyntax? ReceiverArgument(Syntax declaration, FunctionCall call)
        {
            var argument = call.Parameters.FirstOrDefault() switch
            {
                NamedArgumentSyntax => declaration is FunctionSyntax function && function.Parameters.FirstOrDefault() is { IsReceiver: true } self
                    ? call.Parameters.OfType<NamedArgumentSyntax>().FirstOrDefault(named => named.Name == self.Name)
                    : null,
                var first => first,
            };
            return argument is null ? null : UnwrapArgument(argument);
        }

        // The receiver method a call of the declaration runs on a receiver of the type, with the type arguments the bind
        // gives the call (LoweredCallees); a union's member that returns by ref has none (RejectUnionRefRequirement).
        private ReceiverMethodCall BindReceiverMethod(Syntax call, Syntax declaration, string? receiverType, string called, string? receiverConstraint)
        {
            if (receiverType is null)
            {
                throw site.Error(DiagnosticCodes.InterfaceReceiverCall, $"Cannot resolve direct receiver helper call '{spellings.Spell(called)}': the concrete receiver type is unknown.");
            }

            // A receiver function takes a conversion of its receiver where the bind accepts it. As for an
            // instance method, a type the receiver parameter refuses has no such member.
            var refusal = RefusalOf(call, declaration);
            if (callees.FunctionOf(call, declaration, receiverType) is not { } function
                || refusal?.Arguments.Any(argument => argument.Parameter.IsReceiver) == true)
            {
                var member = declaration is InterfaceMethodSyntax interfaceMember ? interfaceMember.Name : called;
                RejectUnionRefRequirement(receiverType, member);
                throw site.Error(DiagnosticCodes.InterfaceReceiverCall, $"Type '{spellings.TypeName(receiverType)}' has no receiver method '{spellings.Spell(member)}'.");
            }

            return receivers.TryGet(function, out var descriptor)
                ? new ReceiverMethodCall(descriptor, receiverConstraint, DirectReceiverContract(descriptor, receiverConstraint), refusal)
                : throw new InternalCompilerError($"Function '{function.Name}' takes a receiver but is no receiver method of the lowered program.");
        }

        // A name a call may have here as its author spells it: a specialization this engine coined as its template.
        private string SpellCallable(string name) => spellings.Spell(callables.TryGetValue(name, out var function) ? function.Name : name);

        // A receiver method as its author spells it: its receiver's type and the name the author wrote, Plain.Touch.
        private string Spell(ReceiverMethodDescriptor descriptor) =>
            $"{spellings.TypeName(descriptor.Identity.ReceiverType)}.{descriptor.Identity.SourceName}";

        // Why the bind does not take a call's arguments to the declaration the lowering reads for it
        // (LoweredCallees.Resolve), as NameBinding.RefusalOf; null where it takes them, and for a call no bind holds,
        // one a pass generated from a call the bind judged. A call the bind as written chose an interface's member for, its
        // value seen through that interface, takes that verdict, under the names its member declares; any other takes the
        // verdict of the bind the lowering reads its declaration from, a helper specialization's under its substitution.
        private Refusal? RefusalOf(Syntax call, Syntax? declaration)
        {
            if (declaration is null || binding.BoundNodeOf(call) is not { } bound)
            {
                return null;
            }

            var written = binding.InstanceOf(call) ?? binding;
            return written.FunctionOf(bound, binding.Target) is InterfaceMethodSyntax member
                ? written.RefusalOf(bound, member)
                : (under ?? written).RefusalOf(bound, declaration);
        }

        // A call the receiver method takes, its receiver first and its arguments as the author wrote them, in their
        // order and with their names, since the binding only decides that it applies. A call whose arguments do not bind
        // is reported, at an argument of a template's interface parameter that does not implement it, at an argument
        // that is missing, extra or unknown, at an interface value for a concrete parameter, or else as not matching.
        private ExpressionSyntax LowerReceiverCall(
            ReceiverMethodCall receiver,
            FunctionCall call,
            BindingScope scope)
        {
            var function = receiver.Descriptor.Function;
            // A type argument that breaks its constraint is reported before this lowering (GenericSpecializationLowerer).
            if (receiver.Refusal is { Kind: not RefusalKind.Constraint } refusal)
            {
                throw ArgumentsDoNotApply(
                    function,
                    receiver.Contract,
                    call,
                    scope,
                    CallMessages.ReceiverMethod(Spell(receiver.Descriptor)),
                    refusal);
            }

            if (IsTemplate(function))
            {
                return deferTemplateSpecialization
                    ? call
                    : Specialize(function, call, scope);
            }

            var contract = receiver.Contract;
            RejectInterfaceArgumentsPastReceiver(
                contract,
                call,
                ParameterSubstitution.TryBindCallShape(contract, call, out _)
                ?? throw new InternalCompilerError($"Call '{call.Name}' applies to {Spell(receiver.Descriptor)}, yet its arguments do not bind to it."),
                scope);
            return new FunctionCall(receiver.Descriptor.LoweredName, call.Parameters, hasExplicitReceiver: call.HasExplicitReceiver).Rebuilt(call);
        }

        private AssignmentSyntax RewriteAssignment(AssignmentSyntax assignment, BindingScope scope)
        {
            if (InterfaceOf(assignment.Left, scope) is { } leftInterface)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface value '{spellings.TypeName(leftInterface)}' cannot be rebound or assigned because static interface parameters define no runtime storage.");
            }

            var right = RewriteExpression(assignment.Right, scope);
            if (InterfaceOf(right, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface value '{spellings.TypeName(interfaceName)}' may only flow through helper parameters and interface member calls; assignment would require interface storage.");
            }

            return new AssignmentSyntax(
                RewriteLValue(assignment.Left, scope),
                assignment.OperatorSymbol,
                right);
        }

        private PostfixMutationSyntax RewritePostfixMutation(
            PostfixMutationSyntax mutation,
            BindingScope scope)
        {
            if (InterfaceOf(mutation.Target, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface value '{spellings.TypeName(interfaceName)}' cannot be mutated as scalar storage; call a required mutating member through a ref interface parameter.");
            }

            return new PostfixMutationSyntax(
                RewriteLValue(mutation.Target, scope),
                mutation.OperatorSymbol);
        }

        // A separate name keeps a different method of the same name from running in its place.
        // The call retains its operands for the effect and type checks that precede emission.
        private FunctionCall Unavailable(Syntax call, IEnumerable<ExpressionSyntax> arguments, MissingTargetVariant missing) =>
            new FunctionCall($"<missing:{missingOrdinal++}>", arguments,
                call is QualifiedCallSyntax or FunctionCall { HasExplicitReceiver: true }, missing).From(call).Rebuilt(call);

        private ExpressionSyntax RewriteQualifiedCall(QualifiedCallSyntax call, BindingScope scope)
        {
            // The receiver is a value like any other: a field through an interface value is rejected as anywhere else.
            var receiverExpression = RewriteExpression(call.Receiver, scope);
            var (declaration, missing) = callees.Resolve(call, under, caller, spellings);
            if (missing is not null)
            {
                return Unavailable(call, [receiverExpression, .. call.Parameters], missing);
            }

            if (TypeOf(receiverExpression, scope) is not { } receiverType)
            {
                RejectInterfaceArguments(new FunctionCall(call.Method, call.Parameters), scope);
                return call;
            }

            IReadOnlyList<ExpressionSyntax> explicitArguments = call.Parameters.ToList();
            var receiverConstraint = InterfaceOf(receiverExpression, scope);
            if (receiverConstraint is { } interfaceName)
            {
                var requirement = interfaces.RequirementsFor(interfaceName)
                    .SingleOrDefault(candidate => candidate.Name == call.Method)
                    ?? throw site.Error(DiagnosticCodes.InterfaceReceiverCall,
                        $"Interface '{spellings.TypeName(interfaceName)}' has no requirement '{call.Method}'.");
                var requirementFunction = new FunctionSyntax(
                    requirement.Type,
                    requirement.Name,
                    requirement.Parameters,
                    new BlockSyntax([]));
                explicitArguments = BindOrdered(
                    requirementFunction,
                    new FunctionCall(call.Method, explicitArguments).From(call));
            }

            if (declaration is null || !binding.TakesReceiver(declaration))
            {
                RejectUnionRefRequirement(receiverType, call.Method);
                if (receiverConstraint is not null)
                {
                    throw site.Error(DiagnosticCodes.InterfaceReceiverCall,
                        $"Type '{spellings.TypeName(receiverType)}' has no receiver method '{call.Method}' required by interface '{spellings.TypeName(receiverConstraint)}'.");
                }

                // A call the bind names no member for is its error (NameBinding.NamesNoMember); one it names a function
                // that takes no receiver for, such as an SDK resource's, is the lowering's of that function.
                RejectInterfaceArguments(new FunctionCall(call.Method, call.Parameters), scope);
                return call;
            }

            var method = BindReceiverMethod(call, declaration, receiverType, call.Method, receiverConstraint);
            var receiverCall = new FunctionCall(call.Method, [receiverExpression, .. explicitArguments], hasExplicitReceiver: true).From(call).Rebuilt(call);
            return LowerReceiverCall(method, receiverCall, scope);
        }

        // A union does not answer a ref requirement (UnionInterfaceProjectionLowerer), which its cases answer each with storage
        // of its own.
        private void RejectUnionRefRequirement(string receiverType, string method)
        {
            if (interfaces.RequirementsForUnion(receiverType).FirstOrDefault(item => item.Requirement.Name == method && item.Requirement.ReturnsRef) is { } required)
            {
                throw site.Error(
                    DiagnosticCodes.RefReturnTarget,
                    $"Union '{spellings.TypeName(receiverType)}' cannot return '{method}' by ref: '{required.Requirement.Qualified(spellings)}' returns storage that each case keeps in a place of its own. Switch on the case and call '{method}' there, or call a member that uses it.");
            }
        }

        private FunctionSyntax DirectReceiverContract(
            ReceiverMethodDescriptor descriptor,
            string? receiverConstraint)
        {
            if (receiverConstraint is not { } interfaceName)
            {
                return descriptor.Function;
            }

            var requirement = interfaces.RequirementsFor(interfaceName)
                .SingleOrDefault(candidate => candidate.Name == descriptor.Identity.SourceName)
                ?? throw site.Error(DiagnosticCodes.InterfaceReceiverCall,
                    $"Interface '{spellings.TypeName(interfaceName)}' has no requirement '{descriptor.Identity.SourceName}'.");
            return new FunctionSyntax(
                requirement.Type,
                requirement.Name,
                new[] { descriptor.Function.Parameters[0] }.Concat(requirement.Parameters).ToList(),
                new BlockSyntax([]));
        }

        // A function without a receiver as a candidate of a call, as messages name it.
        private string HelperCandidate(FunctionSyntax function) =>
            IsTemplate(function)
                ? CallMessages.InterfaceHelper(spellings.Spell(function.Name))
                : ArgumentApplicability.HelperCandidate(function.Name, spellings);

        // The error of a call that its candidate does not take: an argument of a template's interface parameter that does
        // not implement it, an argument that is missing, extra or unknown, an interface value for a concrete parameter,
        // and else the first argument the bind refuses (RefusalOf), at that argument.
        private CompilerDiagnosticException ArgumentsDoNotApply(
            FunctionSyntax function,
            FunctionSyntax contract,
            FunctionCall call,
            BindingScope scope,
            string candidate,
            Refusal refusal)
        {
            if (IsTemplate(function))
            {
                _ = InterfaceArgumentTypes(function, call, scope);
            }

            var supplied = ParameterSubstitution.TryBindCallShape(contract, call, out var rejection)
                           ?? throw new CompilerDiagnosticException(rejection!);
            if (IsTemplate(function))
            {
                RejectInterfaceValuesForConcreteParameters(
                    contract.Parameters.Where(parameter => supplied.ContainsKey(parameter.Name)).Select(parameter => (parameter, supplied[parameter.Name])).ToList(),
                    scope);
            }
            else
            {
                RejectInterfaceArgumentsPastReceiver(contract, call, supplied, scope);
            }

            return refusal.Arguments.FirstOrDefault() is not { } refused
                ? throw new InternalCompilerError($"Call '{call.Name}' does not bind to {candidate}, yet the bind refuses none of its arguments.")
                : site.Error(
                    DiagnosticCodes.CallArgumentMismatch,
                    CallMessages.DoesNotApply(
                        spellings.Spell(call.Name),
                        candidate,
                        refused,
                        binding.Unaliased),
                    refused.Value);
        }

        // An interface value among the arguments a call supplies to a function past its receiver, whichever argument the
        // call writes first, the receiver named after another one (#2756).
        private void RejectInterfaceArgumentsPastReceiver(
            FunctionSyntax function,
            FunctionCall call,
            IReadOnlyDictionary<string, ExpressionSyntax> supplied,
            BindingScope scope) =>
            RejectInterfaceArguments(
                new FunctionCall(call.Name, function.Parameters.Where(parameter => !parameter.IsReceiver && supplied.ContainsKey(parameter.Name)).Select(parameter => supplied[parameter.Name])),
                scope);

        private void RejectInterfaceArguments(FunctionCall call, BindingScope scope)
        {
            foreach (var argument in call.Parameters.Select(UnwrapArgument))
            {
                if (InterfaceOf(argument, scope) is { } interfaceName)
                {
                    throw site.Error(
                        DiagnosticCodes.InterfaceValueUse,
                        $"Interface value '{spellings.TypeName(interfaceName)}' may only be forwarded to an interface-typed helper parameter or used for an interface member call; '{spellings.Spell(call.Name)}' requires a concrete helper contract.",
                        argument);
                }
            }
        }

        private ExpressionSyntax RewriteMemberAccess(MemberAccessSyntax member, BindingScope scope)
        {
            if (InterfaceOf(member.Target, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface '{spellings.TypeName(interfaceName)}' exposes required methods only; member access '{member.Member}' would depend on concrete storage layout.");
            }

            return member.With(RewriteExpression(member.Target, scope));
        }

        private ExpressionSyntax RewriteIndex(IndexExpressionSyntax index, BindingScope scope)
        {
            if (InterfaceOf(index.Base, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface '{spellings.TypeName(interfaceName)}' cannot be indexed because static interfaces do not define storage layout.");
            }

            return index.WithIndex(RewriteConcreteValue(index.Index, scope, "index expression"));
        }

        // The concrete type of each argument a template takes for an interface parameter, with its parameter's index. An
        // argument that is missing, whose aggregate type is unknown, or that does not implement the interface is reported.
        private List<(int Index, string Type)> InterfaceArgumentTypes(FunctionSyntax template, FunctionCall call, BindingScope scope)
        {
            var suppliedArguments = ParameterSubstitution.BindSuppliedArguments(
                template,
                call);
            var concreteTypes = new List<(int Index, string Type)>();
            for (var index = 0; index < template.Parameters.Count; index++)
            {
                var parameter = template.Parameters[index];
                if (!interfaceNames.Contains(parameter.Type))
                {
                    continue;
                }

                if (!suppliedArguments.TryGetValue(parameter.Name, out var suppliedArgument))
                {
                    throw site.Error(DiagnosticCodes.StaticInterfaceSpecialization,
                        $"Static interface target expected argument {index + 1} for '{spellings.Spell(call.Name)}' because parameter '{spellings.Variable(parameter.Name)}' has no default value.");
                }

                var argument = UnwrapArgument(RewriteExpression(suppliedArgument, scope));

                if (TypeOf(argument, scope) is not { } argumentType
                    || !interfaces.IsConcreteAggregate(argumentType))
                {
                    throw site.Error(DiagnosticCodes.StaticInterfaceSpecialization, CallMessages.NoConcreteAggregate(spellings.Spell(template.Name), parameter.Name));
                }

                if (InterfaceOf(argument, scope) is { } sourceConstraint
                    && !interfaces.ConstraintIncludes(sourceConstraint, parameter.Type))
                {
                    throw site.Error(DiagnosticCodes.StaticInterfaceSpecialization,
                        $"Cannot specialize helper '{spellings.Spell(template.Name)}': constraint '{spellings.TypeName(sourceConstraint)}' does not include required interface '{spellings.TypeName(parameter.Type)}' for forwarded parameter '{spellings.Variable(parameter.Name)}'.");
                }

                if (!interfaces.Implements(argumentType, parameter.Type))
                {
                    throw site.Error(DiagnosticCodes.StaticInterfaceSpecialization,
                        CallMessages.NotImplemented(spellings.Spell(template.Name), spellings.TypeName(argumentType), spellings.TypeName(parameter.Type), parameter.Name));
                }

                concreteTypes.Add((index, argumentType));
            }

            return concreteTypes;
        }

        private FunctionCall Specialize(FunctionSyntax template, FunctionCall call, BindingScope scope)
        {
            var concreteTypes = InterfaceArgumentTypes(template, call, scope);
            var templateOrdinal = program.Functions.IndexOf(template);
            var typeVector = string.Join("|", concreteTypes.Select(item => $"{item.Index}:{item.Type}"));
            var key = new SpecializationKey(templateOrdinal, typeVector);
            // A call made while the specialization's own body is rewritten binds to it as well: its binding contract
            // is set before the body, and a recursion it closes is the language's recursion check's to report.
            if (specializations.TryGetValue(key, out var existing))
            {
                return BindSpecializationCall(key, template, existing, call, scope);
            }

            var generatedName = SpecializationName(template, concreteTypes);
            var specialization = new Specialization(generatedName);
            specializations.Add(key, specialization);
            callables[generatedName] = template;
            var concreteByIndex = concreteTypes.ToDictionary(item => item.Index, item => item.Type);
            var constraints = new Dictionary<string, string>(StringComparer.Ordinal);
            var concreteParameters = template.Parameters.Select((parameter, index) =>
            {
                if (!concreteByIndex.TryGetValue(index, out var concreteType))
                {
                    return new ParameterSyntax(
                        parameter.Type,
                        parameter.Name,
                        parameter.DefaultValue,
                        parameter.IsReceiver,
                        parameter.IsRef, parameter.IsImplicitReceiver)
                    {
                        ArrayLength = parameter.ArrayLength,
                        Attributes = parameter.Attributes,
                    }.From(parameter);
                }

                constraints.Add(parameter.Name, parameter.Type);
                return new ParameterSyntax(
                    concreteType,
                    parameter.Name,
                    parameter.DefaultValue,
                    parameter.IsReceiver,
                    parameter.IsRef, parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength,
                    Attributes = parameter.Attributes,
                }.From(parameter);
            }).ToList();
            var bindingScope = CreateFunctionScope(concreteParameters, constraints);
            var bindingParameters = concreteParameters
                .Select(parameter => new ParameterSyntax(
                    parameter.Type,
                    parameter.Name,
                    parameter.DefaultValue.Map(defaultValue => RewriteDeferredDefault(defaultValue, bindingScope)),
                    parameter.IsReceiver,
                    parameter.IsRef, parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength,
                    Attributes = parameter.Attributes,
                }.From(parameter))
                .ToList();
            specialization.BindingFunction = new FunctionSyntax(
                template.Type,
                generatedName,
                bindingParameters,
                new BlockSyntax([]));
            var emittedParameters = bindingParameters
                .Select(parameter => new ParameterSyntax(
                    parameter.Type,
                    parameter.Name,
                    Maybe<ExpressionSyntax>.None,
                    parameter.IsReceiver,
                    parameter.IsRef, parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength,
                    Attributes = parameter.Attributes,
                }.From(parameter))
                .ToList();
            specialization.Function = RewriteFunction(template, generatedName, emittedParameters, constraints, SpecializationBind(template, concreteTypes));
            return BindSpecializationCall(key, template, specialization, call, scope);
        }

        // The bind a specialization's body is read under: each interface-typed parameter of the template, as the bind declares
        // it, holds a value of the type the specialization gives it (NameBinding.Under). The bound template has the
        // parameters the lowered one has after the implicit receiver a struct method's lowered form adds; the lowering
        // renames some (#2251), so they are matched by position.
        private NameBinding SpecializationBind(FunctionSyntax template, IEnumerable<(int Index, string Type)> concreteTypes)
        {
            var bound = binding.BoundNodeOf(template) as FunctionSyntax
                        ?? throw new InternalCompilerError($"Static interface helper '{template.Name}' stands for no function of the bound program.");
            var offset = template.Parameters.FirstOrDefault() is { IsImplicitReceiver: true } ? 1 : 0;
            return binding.Under(concreteTypes.ToDictionary(
                item => binding.SymbolOf(bound.Parameters[item.Index - offset])
                        ?? throw new InternalCompilerError($"The bind declared no symbol for parameter '{bound.Parameters[item.Index - offset].Name}' of '{bound.Name}'."),
                item => boundTypes.Of(item.Type)));
        }

        private FunctionCall BindSpecializationCall(
            SpecializationKey specializationKey,
            FunctionSyntax template,
            Specialization specialization,
            FunctionCall sourceCall,
            BindingScope scope)
        {
            var bindingFunction = specialization.BindingFunction
                                  ?? throw new InternalCompilerError(
                                      $"Static interface specialization '{specialization.Name}' has no binding contract.");
            var bindingCall = new FunctionCall(bindingFunction.Name, sourceCall.Parameters);
            var suppliedArguments = ParameterSubstitution.BindSuppliedArguments(
                bindingFunction,
                bindingCall);
            var orderedArguments = BindOrderedPreservingIndexedRefEvaluation(
                bindingFunction,
                bindingCall);
            var boundArguments = new List<ExpressionSyntax>(orderedArguments.Count);
            for (var index = 0; index < orderedArguments.Count; index++)
            {
                var parameter = bindingFunction.Parameters[index];
                if (suppliedArguments.ContainsKey(parameter.Name))
                {
                    boundArguments.Add(RewriteExpression(orderedArguments[index], scope));
                    continue;
                }

                var expansion = new DefaultExpansionKey(specializationKey, parameter.Name);
                if (!expandingDefaults.Add(expansion))
                {
                    var cycle = defaultExpansionStack
                        .SkipWhile(item => item != expansion)
                        .Append(expansion)
                        .Select(item => $"{spellings.Spell(program.Functions[item.Specialization.TemplateOrdinal].Name)}.{item.Parameter}");
                    throw site.Error(DiagnosticCodes.StaticInterfaceSpecialization,
                        $"Recursive static interface specialization is unsupported: {string.Join(" -> ", cycle)}.");
                }

                defaultExpansionStack.Add(expansion);
                try
                {
                    boundArguments.Add(RewriteExpression(orderedArguments[index], scope));
                }
                finally
                {
                    defaultExpansionStack.RemoveAt(defaultExpansionStack.Count - 1);
                    expandingDefaults.Remove(expansion);
                }
            }

            RejectInterfaceValuesForConcreteParameters(template.Parameters.Zip(boundArguments).ToList(), scope);
            return new FunctionCall(specialization.Name, boundArguments, hasExplicitReceiver: sourceCall.HasExplicitReceiver).Rebuilt(sourceCall);
        }

        // A template takes an interface value for an interface parameter only.
        private void RejectInterfaceValuesForConcreteParameters(
            IReadOnlyList<(ParameterSyntax Parameter, ExpressionSyntax Argument)> arguments,
            BindingScope scope)
        {
            foreach (var (parameter, argument) in arguments.Where(item => !interfaceNames.Contains(item.Parameter.Type)))
            {
                RejectInterfaceValue(UnwrapArgument(argument), scope, $"argument for concrete helper parameter '{spellings.Variable(parameter.Name)}'");
            }
        }

        private IReadOnlyList<ExpressionSyntax> BindOrdered(
            FunctionSyntax function,
            FunctionCall call)
        {
            var bound = ParameterSubstitution.BindParameters(function, call, SpellCallable, binding.Names);
            return function.Parameters.Select(parameter =>
            {
                var argument = bound[parameter.Name];
                return parameter.IsRef ? new RefArgumentSyntax(argument) : argument;
            }).ToList();
        }

        private IReadOnlyList<ExpressionSyntax> BindOrderedPreservingIndexedRefEvaluation(
            FunctionSyntax function,
            FunctionCall call)
        {
            var bound = ParameterSubstitution.BindParametersPreservingIndexedRefEvaluation(
                function,
                call,
                SpellCallable,
                binding.Names);
            return function.Parameters.Select(parameter =>
            {
                var argument = bound[parameter.Name];
                return parameter.IsRef ? new RefArgumentSyntax(argument) : argument;
            }).ToList();
        }

        // The type the expression type rule gives a value, or null when it gives none.
        private string? TypeOf(ExpressionSyntax expression, BindingScope scope) =>
            types.Of(expression, scope) is { Error: null, Type: { } type } ? type : null;

        // The interface a value is seen through: only a constrained parameter's name carries one, through a named, ref
        // or capture argument, since every reader of a larger expression (a selection, an operator, a member, an
        // element, a store) rejects an interface value before an enclosing expression is read.
        private string? InterfaceOf(ExpressionSyntax expression, BindingScope scope) => expression switch
        {
            NamedArgumentSyntax named => InterfaceOf(named.Expression, scope),
            RefArgumentSyntax reference => InterfaceOf(reference.Target, scope),
            TransientCaptureExpressionSyntax capture => InterfaceOf(capture.Expression, scope),
            IdentifierSyntax identifier => InterfaceOf(identifier.Identifier, scope),
            _ => null,
        };

        // An assignment target names an interface value as a name or as the base of an element.
        private string? InterfaceOf(LValue value, BindingScope scope) => value switch
        {
            IdentifierLValue identifier => InterfaceOf(identifier.Identifier, scope),
            IndexLValue index => InterfaceOf(index.Base, scope),
            _ => null,
        };

        private string? InterfaceOf(string name, BindingScope scope) =>
            scope.Names.Owner(name) is { } owner && constraints.TryGetValue((owner, name), out var constraint) ? constraint : null;

        private LValue RewriteLValue(LValue value, BindingScope scope) => value switch
        {
            IdentifierLValue identifier => identifier,
            IndexLValue index => RewriteIndexLValue(index, scope),
            PointerDerefLValue pointer => new PointerDerefLValue(
                RewriteConcreteValue(pointer.Expression, scope, "pointer dereference")),
            MemberAccessLValue member => new MemberAccessLValue(
                (MemberAccessSyntax)RewriteExpression(member.MemberAccess, scope)),
            CallLValue call => new CallLValue(RewriteExpression(call.Call, scope)),
            _ => throw new InternalCompilerError($"Static interface lowering does not recognize lvalue '{value.GetType().Name}'."),
        };

        private IndexLValue RewriteIndexLValue(IndexLValue index, BindingScope scope)
        {
            if (InterfaceOf(index.Base, scope) is { } interfaceName)
            {
                throw site.Error(DiagnosticCodes.InterfaceValueUse,
                    $"Interface '{spellings.TypeName(interfaceName)}' cannot be indexed because static interfaces do not define storage layout.");
            }

            return index.WithIndex(RewriteConcreteValue(index.Index, scope, "index expression"));
        }

        private bool IsTemplate(FunctionSyntax function) =>
            function.Parameters.Any(parameter => interfaceNames.Contains(parameter.Type));

        private static ExpressionSyntax UnwrapArgument(ExpressionSyntax argument) => argument switch
        {
            NamedArgumentSyntax named => UnwrapArgument(named.Expression),
            RefArgumentSyntax reference => UnwrapArgument(reference.Target),
            _ => argument,
        };

        private string SpecializationName(
            FunctionSyntax template,
            IEnumerable<(int Index, string Type)> concreteTypes) =>
            concreteTypes.Aggregate(
                $"__rs_spec_{ReceiverMethodCatalog.Hex(receivers.LoweredName(template))}",
                (name, item) => $"{name}_{item.Index}_{ReceiverMethodCatalog.Hex(item.Type)}");

        private static IEnumerable<FunctionCall> CallsIn(BlockSyntax block) =>
            block.Statements.SelectMany(CallsIn);

        private static IEnumerable<FunctionCall> CallsIn(StatementSyntax statement) => statement switch
        {
            BlockSyntax nestedBlock => CallsIn(nestedBlock),
            ConstDeclarationSyntax constant => CallsIn(constant.Value),
            DeclarationSyntax declaration => declaration.ArrayLength.Match(CallsIn, Enumerable.Empty<FunctionCall>)
                .Concat(declaration.Initialization.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
            ExpressionStatementSyntax expression => CallsIn(expression.Expression),
            IfElseSyntax conditional => CallsIn(conditional.Condition)
                .Concat(CallsIn(conditional.ThenBlock))
                .Concat(conditional.ElseBlock.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
            WhileSyntax loop => CallsIn(loop.Condition).Concat(CallsIn(loop.Body)),
            DoWhileSyntax loop => CallsIn(loop.Body).Concat(CallsIn(loop.Condition)),
            RangeForSyntax loop => CallsIn(loop.Start).Concat(CallsIn(loop.End)).Concat(CallsIn(loop.Body)),
            ForSyntax loop => loop.Initializer.Match(CallsIn, Enumerable.Empty<FunctionCall>)
                .Concat(loop.Condition.Match(CallsIn, Enumerable.Empty<FunctionCall>))
                .Concat(loop.Increment.Match(CallsIn, Enumerable.Empty<FunctionCall>))
                .Concat(CallsIn(loop.Body)),
            SwitchSyntax switchSyntax => CallsIn(switchSyntax.Subject)
                .Concat(switchSyntax.Cases.SelectMany(switchCase =>
                    switchCase.Patterns.SelectMany(CallsIn).Concat(CallsIn(switchCase.Block))))
                .Concat(switchSyntax.DefaultBlock.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
            ReturnSyntax returnSyntax => returnSyntax.Expression.Match(CallsIn, Enumerable.Empty<FunctionCall>),
            BreakSyntax or ContinueSyntax => [],
            _ => throw new InternalCompilerError(
                $"Static interface erasure check does not recognize statement '{statement.GetType().Name}'."),
        };

        private static IEnumerable<FunctionCall> CallsIn(SwitchCasePatternSyntax pattern) =>
            CallsIn(pattern.Start).Concat(pattern.End.Match(CallsIn, Enumerable.Empty<FunctionCall>));

        private static IEnumerable<FunctionCall> CallsIn(LValue value) => value switch
        {
            IdentifierLValue => [],
            IndexLValue index => CallsIn(index.Index),
            PointerDerefLValue pointer => CallsIn(pointer.Expression),
            MemberAccessLValue member => CallsIn(member.MemberAccess),
            CallLValue call => CallsIn(call.Call),
            _ => throw new InternalCompilerError(
                $"Static interface erasure check does not recognize lvalue '{value.GetType().Name}'."),
        };

        private static IEnumerable<FunctionCall> CallsIn(ExpressionSyntax expression)
        {
            if (expression is FunctionCall call)
            {
                yield return call;
            }

            var nested = expression switch
            {
                AssignmentSyntax assignment => CallsIn(assignment.Left).Concat(CallsIn(assignment.Right)),
                PostfixMutationSyntax postfix => CallsIn(postfix.Target),
                FunctionCall functionCall => functionCall.Parameters.SelectMany(CallsIn),
                QualifiedCallSyntax qualified => qualified.Parameters.SelectMany(CallsIn),
                NamedArgumentSyntax named => CallsIn(named.Expression),
                RefArgumentSyntax reference => CallsIn(reference.Target),
                BinaryExpressionSyntax binary => CallsIn(binary.Left).Concat(CallsIn(binary.Right)),
                UnaryExpressionSyntax unary => CallsIn(unary.Operand),
                ConditionalExpressionSyntax conditional => CallsIn(conditional.Condition)
                    .Concat(CallsIn(conditional.WhenTrue))
                    .Concat(CallsIn(conditional.WhenFalse)),
                CastSyntax cast => CallsIn(cast.Expression),
                TransientCaptureExpressionSyntax capture => capture.Captures
                    .SelectMany(declaration => declaration.Initialization.Match(CallsIn, Enumerable.Empty<FunctionCall>))
                    .Concat(CallsIn(capture.Expression)),
                MemberAccessSyntax member => CallsIn(member.Target),
                IndexExpressionSyntax index => CallsIn(index.Index),
                ArrayInitializerSyntax array => array.Elements.SelectMany(CallsIn),
                StructInitializerSyntax structure => structure.Fields.SelectMany(field => CallsIn(field.Expression)),
                SwitchExpressionSyntax switchExpression => CallsIn(switchExpression.Subject)
                    .Concat(switchExpression.Arms.SelectMany(arm =>
                        arm.Patterns.SelectMany(CallsIn).Concat(CallsIn(arm.Value))))
                    .Concat(switchExpression.DefaultValue.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
                ConstantSyntax or IdentifierSyntax or SizeOfSyntax or OffsetOfSyntax or CountOfSyntax => [],
                _ => throw new InternalCompilerError(
                    $"Static interface erasure check does not recognize expression '{expression.GetType().Name}'."),
            };
            foreach (var nestedCall in nested)
            {
                yield return nestedCall;
            }
        }

        private void AssertErased(ProgramSyntax lowered)
        {
            var runtimeUses = StaticInterfaceValidator.RuntimeInterfaceUses(lowered, interfaceNames)
                .Select(diagnostic => diagnostic.Message)
                .ToList();
            if (runtimeUses.Count != 0)
            {
                throw new InternalCompilerError(
                    "Static interface erasure left runtime interface types:" + Environment.NewLine
                    + string.Join(Environment.NewLine, runtimeUses));
            }

            if (lowered.Interfaces.Count != 0
                || lowered.Structs.Any(structure => structure.Conformances.Count != 0)
                || lowered.Unions.Any(union => union.Conformances.Count != 0))
            {
                throw new InternalCompilerError("Static interface erasure left interface declarations or conformance metadata.");
            }

            var duplicates = lowered.Functions
                .GroupBy(function => function.Name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToList();
            if (duplicates.Count != 0)
            {
                throw new InternalCompilerError(
                    $"Static interface erasure left duplicate callable names: {string.Join(", ", duplicates)}.");
            }

            var templateNames = program.Functions
                .Where(IsTemplate)
                .Select(function => function.Parameters.FirstOrDefault() is { IsReceiver: true }
                    ? receivers.LoweredName(function)
                    : function.Name)
                .ToHashSet(StringComparer.Ordinal);
            var survivingTemplateCalls = lowered.Constants.SelectMany(constant => CallsIn(constant.Value))
                .Concat(lowered.Enums.SelectMany(enumeration => enumeration.Members.SelectMany(member =>
                    member.Value.Match(CallsIn, Enumerable.Empty<FunctionCall>))))
                .Concat(lowered.TopLevelDeclarations.SelectMany(declaration =>
                    declaration.ArrayLength.Match(CallsIn, Enumerable.Empty<FunctionCall>)
                        .Concat(declaration.Initialization.Match(CallsIn, Enumerable.Empty<FunctionCall>))))
                .Concat(lowered.Functions.SelectMany(function =>
                    function.Parameters.SelectMany(parameter =>
                            parameter.DefaultValue.Match(CallsIn, Enumerable.Empty<FunctionCall>))
                        .Concat(function.Attributes.SelectMany(attribute => attribute.Arguments.SelectMany(CallsIn)))
                        .Concat(CallsIn(function.Block))))
                .Where(call => templateNames.Contains(call.Name))
                .Select(call => call.Name)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (survivingTemplateCalls.Count != 0)
            {
                throw new InternalCompilerError(
                    $"Static interface erasure left calls to template helpers: {string.Join(", ", survivingTemplateCalls)}.");
            }
        }
    }

    private readonly record struct SpecializationKey(int TemplateOrdinal, string TypeVector);

    private readonly record struct DefaultExpansionKey(SpecializationKey Specialization, string Parameter);

    private sealed class Specialization(string name)
    {
        public string Name { get; } = name;

        public FunctionSyntax? BindingFunction { get; set; }

        public FunctionSyntax? Function { get; set; }
    }

    // A receiver method a call runs, the interface its receiver is seen through, the parameters the call is written
    // against, and why the bind does not take the call's arguments, null where it takes them.
    private sealed record ReceiverMethodCall(
        ReceiverMethodDescriptor Descriptor,
        string? ReceiverConstraint,
        FunctionSyntax Contract,
        Refusal? Refusal);
}
