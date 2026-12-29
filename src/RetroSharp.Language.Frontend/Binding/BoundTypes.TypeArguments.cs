using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The type arguments of the program's generic calls as written, as Roslyn's binder gives each invocation its constructed
/// method: written, or inferred by unifying each parameter's type, as its function writes it, with its argument's type by
/// the one type rule, in the terms of the code the call is written in, for each declaration the call may name
/// (<see cref="Take"/>). The choice of a call's function and the types of generic members and results read them.
/// </summary>
internal sealed partial class BoundTypes
{
    private Dictionary<FunctionSyntax, AggregateSyntax>? methodOwners;
    private Dictionary<Syntax, ExpressionSyntax>? implicitReceivers;

    // A function's type parameters, its type's included; a type's own; and an interface member's body's receiver, the one
    // type parameter of the member, which a call gives the type of the receiver it passes (Taken), as the language compiles
    // the body once for each type that takes it (InterfaceBodies).
    public IReadOnlyList<NameSymbol> TypeParametersOf(Syntax generic) => generic switch
    {
        FunctionSyntax function => TypeParametersOf(function),
        InterfaceMethodSyntax { Body: { } body } => [binding.ReceiverOf(body)],
        _ => OwnParameters(generic).Select(parameter => parameter.Symbol).ToList(),
    };

    private IReadOnlyList<NameSymbol> TypeParametersOf(FunctionSyntax function)
    {
        var owner = Owners().GetValueOrDefault(function);
        return function.TypeParameters.Select(parameter =>
                binding.DeclaredOf(parameter.IsInherited && owner?.TypeParameters.FirstOrDefault(own => own.Name == parameter.Name) is { } own ? own : parameter)
                ?? throw new InternalCompilerError($"The bind declared no symbol for type parameter '{parameter.Name}' of '{function.Name}'."))
            .ToList();
    }

    // The functions a call through a value runs in a build for the target, each with the type arguments it takes them
    // with: the one it names there, or on a value of a union whose lookup reaches its interfaces' method, each case
    // type's function, chosen for that target as the call's with its receiver of that case's type, a case of a closed
    // generic union being the type its argument gives; one function for two cases is two where their type arguments differ.
    public IReadOnlyList<(NameSymbol Function, Syntax Declaration, IReadOnlyList<ResolvedType>? TypeArguments)> ImplementationsOf(Syntax call, string target, bool closedOnly = false)
    {
        if (ChoiceOf(call) is not { } choice || ChosenFor(choice, target) is not { } chosen
            || binding.SymbolOf(chosen) is not { } found || closedOnly && !Judged(choice.Site))
        {
            return [];
        }

        if (chosen is not InterfaceMethodSyntax
            || choice.Site.Through is not { } type
            || Declarations(type.Symbol).OfType<UnionSyntax>().FirstOrDefault() is not { } union)
        {
            return [(found, chosen, TypeArgumentsOf(call, chosen))];
        }

        var implementations = new List<(NameSymbol Function, Syntax Declaration, IReadOnlyList<ResolvedType>? TypeArguments)>();
        foreach (var caseType in CaseTypesOf(union, type))
        {
            if (Choose(call, caseType) is { } projected && ChosenFor(projected, target) is { } implementation && binding.SymbolOf(implementation) is { } symbol)
            {
                var typeArguments = Take(projected.Site, implementation)?.TypeArguments;
                if (!implementations.Any(known => known.Declaration == implementation && Same(known.TypeArguments, typeArguments)))
                {
                    implementations.Add((symbol, implementation, typeArguments));
                }
            }
        }

        return implementations;

        static bool Same(IReadOnlyList<ResolvedType>? left, IReadOnlyList<ResolvedType>? right) =>
            left is null ? right is null : right is not null && left.SequenceEqual(right);
    }

    // How a candidate takes a call's values, found once per call: null where it takes a receiver and the call passes none,
    // or where its parameter list declares a name twice, which the bind reports at the list (NameBinding.Misdeclared).
    private Taking? Take(CallSite site, Syntax candidate)
    {
        if (!site.Takings.TryGetValue(candidate, out var taking))
        {
            site.Takings[candidate] = null;
            site.Takings[candidate] = taking = Taken(site, candidate);
        }

        return taking;
    }

    // A member taking a receiver takes the implicit one or the value passed first, a receiver function as its 'this'
    // parameter, and its parameters the values after it; on a call that passes no value apart, its first argument named,
    // a receiver function takes its receiver by its 'this' parameter's name, as any other argument (#2756). Any other
    // function takes every value.
    private Taking? Taken(CallSite site, Syntax candidate)
    {
        if (binding.Misdeclared.Contains(candidate))
        {
            return null;
        }

        var function = candidate as FunctionSyntax;
        var parameters = ParameterSubstitution.Signature(candidate).Parameters;
        var self = parameters.FirstOrDefault() is { IsReceiver: true } ? parameters[0] : null;
        var apart = site.SelfValue ?? site.First;
        var onReceiver = TakesReceiver(candidate);
        var takesApart = onReceiver && apart is not null;
        IReadOnlyList<ExpressionSyntax> values = takesApart || site.First is null ? site.Rest : [site.First, .. site.Rest];
        var written = takesApart && self is not null ? parameters.Skip(1).ToList() : parameters;
        var call = new FunctionCall(Called(site.Node)!.Value.Name, values);
        if (ParameterSubstitution.TryBindSuppliedArguments(written, call) is not { } bound)
        {
            return null;
        }

        var receiver = takesApart ? apart : self is null ? null : bound.GetValueOrDefault(self.Name);
        if (onReceiver && receiver is null)
        {
            return null;
        }

        var supplied = takesApart && self is not null ? new Dictionary<string, ExpressionSyntax>(bound) { [self.Name] = receiver! } : bound;
        return new Taking(
            parameters,
            supplied,
            onReceiver && self is null ? receiver : null,
            ParameterSubstitution.TryBindCallShape(written, call, out _) is not null,
            candidate is InterfaceMethodSyntax { Body: { } body } ? [ReceiverTypeOf(site, receiver!, body)]
            : function is null ? []
            : Infer(site, function, supplied, receiver));
    }

    // The type an interface member's body takes as its receiver's type argument: that of the receiver the call passes,
    // else, for one of no known type, the interface's own.
    private ResolvedType ReceiverTypeOf(CallSite site, ExpressionSyntax receiver, FunctionSyntax body) =>
        site.TypeOf(receiver) is { Error: null, Type: not null } type ? ResolvedOf(type) : DeclaredBy(binding.ReceiverOf(body).Owner);

    private IReadOnlyList<ResolvedType>? Infer(CallSite site, FunctionSyntax function, IReadOnlyDictionary<string, ExpressionSyntax> supplied, ExpressionSyntax? receiver)
    {
        var (written, owner) = WrittenTypeArguments(site.Node);
        if (function.TypeParameters.Count == 0)
        {
            return written.Count == 0 ? [] : null;
        }

        var parameters = TypeParametersOf(function);
        var bound = new Dictionary<NameSymbol, ResolvedType>();
        if (!Given(written, Where(function, parameters, inherited: false), bound) || !Given(owner, Where(function, parameters, inherited: true), bound))
        {
            return null;
        }

        var source = Owners().GetValueOrDefault(function);
        if (source is not null && source.InstanceMethods.Contains(function)
            && !(receiver is not null && site.TypeOf(receiver) is { } value && OfAggregate(source, ResolvedOf(value), bound)))
        {
            return null;
        }

        // A static method's type is closed by the owner the call writes, never inferred from the call's arguments, as C#
        // never infers a type's type arguments from a call.
        if (source is not null && source.StaticMethods.Contains(function) && owner.Count == 0 && function.TypeParameters.Any(parameter => parameter.IsInherited))
        {
            return null;
        }

        // Only the parameters no type argument is written for are inferred, from the arguments whose parameters name them.
        var inferred = parameters.Where(parameter => !bound.ContainsKey(parameter)).ToHashSet();
        foreach (var parameter in function.Parameters)
        {
            if (parameter.WrittenType is null || !supplied.TryGetValue(parameter.Name, out var argument))
            {
                continue;
            }

            var pattern = ParameterType(parameter);
            if (!Mentions(pattern, inferred))
            {
                continue;
            }

            if (site.ArgumentTypeOf(argument) is not { } actual || !Unify(pattern, ResolvedOf(actual), parameters.ToHashSet(), inferred, bound))
            {
                return null;
            }
        }

        return parameters.All(bound.ContainsKey) ? parameters.Select(parameter => bound[parameter]).ToList() : null;
    }

    // The type arguments a call gives its function's own type parameters and those of its function's type, in its own
    // terms: as written, and for a static call through an alias of a closed generic struct, the alias's, as Roslyn binds
    // 'using B = Box<byte>; B.Make()' to the member of the constructed type.
    private (IReadOnlyList<ResolvedType> Own, IReadOnlyList<ResolvedType> Owner) WrittenTypeArguments(Syntax call)
    {
        var (own, owner) = call switch
        {
            FunctionCall named => (named.WrittenTypeArguments, []),
            QualifiedCallSyntax qualified => (qualified.WrittenTypeArguments, qualified.WrittenOwnerTypeArguments),
            _ => ((IReadOnlyList<TypeArgumentSyntax>)[], (IReadOnlyList<TypeArgumentSyntax>)[]),
        };
        return (Substituted(own), owner.Count == 0 && call is QualifiedCallSyntax { Receiver: { } receiver } && binding.SymbolOf(receiver) is { } alias
                                  && AliasTarget.WrittenAs(alias, binding.SymbolOf) is { } target
            ? Written(target).Substitute(substitution).Arguments
            : Substituted(owner));
    }

    private IReadOnlyList<ResolvedType> Substituted(IReadOnlyList<TypeArgumentSyntax> written) =>
        written.Select(argument => Argument(argument).Substitute(substitution)).ToList();

    private static IReadOnlyList<NameSymbol> Where(FunctionSyntax function, IReadOnlyList<NameSymbol> parameters, bool inherited) =>
        function.TypeParameters.Select((parameter, index) => (parameter, index)).Where(entry => entry.parameter.IsInherited == inherited)
            .Select(entry => parameters[entry.index]).ToList();

    // Type arguments as written at the call fill the parameters they are written for, in order, in the caller's terms.
    private static bool Given(IReadOnlyList<ResolvedType> written, IReadOnlyList<NameSymbol> parameters, Dictionary<NameSymbol, ResolvedType> bound)
    {
        if (written.Count == 0)
        {
            return true;
        }

        if (written.Count != parameters.Count)
        {
            return false;
        }

        foreach (var (parameter, argument) in parameters.Zip(written))
        {
            bound[parameter] = argument;
        }

        return true;
    }

    // The value a call passes first, which a member it names is looked up through and which a member taking a receiver
    // takes as it: x of x.M() or of a qualified call on a value, or a bare call's first argument when it is positional;
    // none for a static or namespace call, for a bare call on the implicit receiver, which passes the receiver of the
    // method it is written in, nor for a bare call whose first argument is named, which names the parameter it binds
    // (Taken). And the values it passes after that one.
    private (ExpressionSyntax? First, IReadOnlyList<ExpressionSyntax> After) Passed(Syntax call)
    {
        (IReadOnlyList<ExpressionSyntax> Values, bool ThroughFirst) passed = call switch
        {
            QualifiedCallSyntax qualified when binding.SymbolOf(qualified.Receiver)?.Kind is NameSymbolKind.Type or NameSymbolKind.Namespace => (qualified.Parameters.ToList(), false),
            QualifiedCallSyntax qualified => ([qualified.Receiver, .. qualified.Parameters], true),
            FunctionCall named => (named.Parameters.ToList(), !binding.IsOnReceiver(call) && named.Parameters.FirstOrDefault() is not NamedArgumentSyntax),
            _ => ([], false),
        };
        return passed.ThroughFirst && passed.Values.Count != 0 ? (passed.Values[0], passed.Values.Skip(1).ToList()) : (null, passed.Values);
    }

    // A receiver of the method's type gives its type arguments to the type's parameters, which the method inherits; a
    // bare call passes the receiver of the method it is written in (ReceiverOf).
    private bool OfAggregate(AggregateSyntax source, ResolvedType receiver, Dictionary<NameSymbol, ResolvedType> bound) =>
        ReferenceEquals(receiver.Symbol, binding.SymbolOf(source))
        && OwnArguments(source, receiver) is { } arguments
        && arguments.All(pair => Bind(pair.Key, pair.Value, bound));

    private IReadOnlyList<(NameSymbol Symbol, string Name)> OwnParameters(Syntax declaration) =>
        (declaration switch
        {
            AggregateSyntax source => source.TypeParameters,
            StructSyntax structure => structure.TypeParameters,
            UnionSyntax union => union.TypeParameters,
            _ => [],
        }).Where(parameter => parameter.IsDeclared)
        .Select(parameter => (binding.DeclaredOf(parameter) ?? throw new InternalCompilerError($"The bind declared no symbol for type parameter '{parameter.Name}'."), parameter.Name))
        .ToList();

    // A type parameter as itself, as the code inside its declaration names it.
    private static ResolvedType Itself((NameSymbol Symbol, string Name) parameter) => new(parameter.Name, parameter.Symbol);

    // A callee's parameter takes the type it is unified with, or must be the type it took before.
    private static bool Bind(NameSymbol parameter, ResolvedType actual, Dictionary<NameSymbol, ResolvedType> bound)
    {
        if (bound.TryGetValue(parameter, out var earlier))
        {
            return earlier.Equals(actual);
        }

        bound[parameter] = actual;
        return true;
    }

    // A parameter's type, as its function writes it, against its argument's type: a callee's type parameter being
    // inferred binds, one written at the call stays as written; any other type is the argument's type (TypeIdentity: its
    // symbol, or a built-in's name, which holds its type arguments, so ptr<T> is not unified) and its type arguments
    // unify in order, a constant one by its value.
    private static bool Unify(ResolvedType pattern, ResolvedType actual, IReadOnlySet<NameSymbol> parameters, IReadOnlySet<NameSymbol> inferred, Dictionary<NameSymbol, ResolvedType> bound)
    {
        if (pattern.Symbol is { } named && parameters.Contains(named))
        {
            if (actual.IsArray)
            {
                return false;
            }

            return !inferred.Contains(named) || Bind(named, actual, bound);
        }

        return TypeIdentity.Of(pattern) == TypeIdentity.Of(actual)
               && pattern.Arguments.Count == actual.Arguments.Count
               && pattern.Arguments.Zip(actual.Arguments).All(pair => Unify(pair.First, pair.Second, parameters, inferred, bound));
    }

    private static bool Mentions(ResolvedType type, IReadOnlySet<NameSymbol> parameters) =>
        type.Symbol is { } named && parameters.Contains(named) || type.Arguments.Any(argument => Mentions(argument, parameters));

    // A value's type by the type rule; none where the rule gives it none.
    private ExpressionTypes.TypeResult? ValueType(ExpressionSyntax value) =>
        types.Of(value, this) is { Error: null, Type: not null } result ? result : null;

    // A call one of whose functions returns a type that names its own type parameters is typed by its type arguments
    // alone: each function every target chose, its return type, as written, with its own type arguments in place of its
    // parameters, the one type they all give, a function that is not generic giving its return type. A call whose type
    // arguments the bind cannot complete, or whose functions give it different types, has none: its type is known only
    // once specialized. A call whose functions name none is the rule's (ExpressionTypes.ReturnType), as is an interface's
    // member, which declares no type parameters.
    private ExpressionTypes.TypeResult? GenericResult(Syntax call)
    {
        var functions = FunctionsOf(call).OfType<FunctionSyntax>().ToList();
        if (!functions.Any(ReturnsOwnParameters))
        {
            return null;
        }

        var each = functions.Select(function => Returned(function, TypeArgumentsOf(call, function))).ToList();
        return each is [{ } first, ..] && each.All(first.Equals)
            ? ExpressionTypes.TypeResult.Of(first)
            : ExpressionTypes.TypeResult.Failure($"call of '{functions[0].Name}' whose result's type its type arguments do not give");
    }

    private bool ReturnsOwnParameters(FunctionSyntax function) =>
        function is { TypeParameters.Count: > 0, WrittenType: { } returned } && Mentions(Written(returned), TypeParametersOf(function).ToHashSet());

    // A function's return type, as it writes it, with the call's type arguments in place of its parameters; none where
    // it names them and the call does not give them.
    private ResolvedType? Returned(FunctionSyntax function, IReadOnlyList<ResolvedType>? arguments)
    {
        var returned = function.WrittenType is { } written ? Written(written) : new ResolvedType(resolve(function.Type), null);
        var parameters = TypeParametersOf(function);
        return !Mentions(returned, parameters.ToHashSet()) ? returned
            : arguments is null ? null
            : returned.Substitute(parameters.Zip(arguments).ToDictionary(pair => pair.First, pair => pair.Second));
    }

    private Dictionary<FunctionSyntax, AggregateSyntax> Owners() =>
        Root.methodOwners ??= program.Aggregates
            .SelectMany(source => source.InstanceMethods.Concat(source.StaticMethods).Select(method => (Method: method, Source: source)))
            .ToDictionary<(FunctionSyntax Method, AggregateSyntax Source), FunctionSyntax, AggregateSyntax>(entry => entry.Method, entry => entry.Source, ReferenceEqualityComparer.Instance);

    /// <summary>How a candidate takes a call (<see cref="Take"/>).</summary>
    /// <param name="Parameters">Its parameters, a receiver function's 'this' first.</param>
    /// <param name="Supplied">The value each parameter the call supplies takes, a receiver function's 'this' the receiver.</param>
    /// <param name="Receiver">The receiver a member taking one with no 'this' parameter takes (an instance method's, an interface member's).</param>
    /// <param name="Shaped">Whether the values bind to its parameters by the rule of a call's shape (<see cref="ParameterSubstitution.TryBindCallShape(IReadOnlyList{ParameterSyntax}, FunctionCall, out Diagnostic?)"/>).</param>
    /// <param name="TypeArguments">Its type arguments, written or inferred; null where they do not complete.</param>
    private sealed record Taking(
        IReadOnlyList<ParameterSyntax> Parameters,
        IReadOnlyDictionary<string, ExpressionSyntax> Supplied,
        ExpressionSyntax? Receiver,
        bool Shaped,
        IReadOnlyList<ResolvedType>? TypeArguments)
    {
        /// <summary>The parameter that takes a value the call supplies, the value's node as <see cref="Supplied"/> holds it.</summary>
        public ParameterSyntax? ParameterOf(ExpressionSyntax value) =>
            Parameters.FirstOrDefault(parameter => Supplied.TryGetValue(parameter.Name, out var supplied) && ReferenceEquals(supplied, value));
    }

    /// <summary>
    /// A call as its candidates take it: the value it passes first and those after it (<see cref="Passed"/>), the
    /// receiver of the method it is written in when it is called on it, and the type of each value, the first one's
    /// given in its place where the choice takes the receiver as of another type (<see cref="ImplementationsOf"/>).
    /// </summary>
    private sealed class CallSite
    {
        private readonly BoundTypes bound;
        private readonly ResolvedType? receiver;
        private ResolvedType? through;
        private bool throughFound;

        public CallSite(BoundTypes bound, Syntax node, ResolvedType? receiver)
        {
            this.bound = bound;
            this.receiver = receiver;
            Node = node;
            (First, Rest) = bound.Passed(node);
            Self = bound.binding.ReceiverOfCall(node) is { } self ? bound.ReceiverOf(self) : null;
            SelfValue = Self is null ? null : bound.ImplicitReceiver(node);
        }

        private CallSite(BoundTypes bound, FunctionCall synthetic, ResolvedType self)
        {
            this.bound = bound;
            Node = synthetic;
            Rest = synthetic.Parameters.ToList();
            Self = self;
            SelfValue = new MissingExpressionSyntax();
        }

        /// <summary>A synthesized member call on <paramref name="self"/> passing <paramref name="argument"/>.</summary>
        public static CallSite ForMember(BoundTypes bound, ResolvedType self, string name, ExpressionSyntax argument) =>
            new(bound, new FunctionCall(name, [argument]), self);

        public Syntax Node { get; }

        public ExpressionSyntax? First { get; }

        public IReadOnlyList<ExpressionSyntax> Rest { get; }

        /// <summary>The type of the implicit receiver a bare call on it passes, null for any other call.</summary>
        public ResolvedType? Self { get; }

        /// <summary>The implicit receiver a bare call on it passes, as a value (<see cref="ImplicitReceiver"/>); null for any other call.</summary>
        public ExpressionSyntax? SelfValue { get; }

        public Dictionary<Syntax, Taking?> Takings { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>The type of the value passed first, or of the implicit receiver, which the call's member is looked up in.</summary>
        public ResolvedType? Through
        {
            get
            {
                if (!throughFound)
                {
                    throughFound = true;
                    through = receiver ?? Self ?? (First is not null && bound.ValueType(First) is { } type ? ResolvedOf(type) : null);
                }

                return through;
            }
        }

        public ExpressionTypes.TypeResult? TypeOf(ExpressionSyntax value) =>
            ReferenceEquals(value, SelfValue) ? ExpressionTypes.TypeResult.Of(Self!)
            : ReferenceEquals(value, First) && receiver is not null ? ExpressionTypes.TypeResult.Of(receiver)
            : bound.ValueType(value);

        public ExpressionTypes.TypeResult? ArgumentTypeOf(ExpressionSyntax value) =>
            TypeOf(value) ?? bound.ArrayArgumentType(value);
    }
}
