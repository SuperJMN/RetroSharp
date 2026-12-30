using System.Globalization;
namespace RetroSharp.Language.Frontend;

/// <summary>
/// The function a call names among the declarations it may name, as Roslyn's overload resolution over the candidates its
/// member lookup gives, by the one applicability rule (<see cref="ArgumentTypes{T}"/>). Each declaration is a candidate
/// of its own: those of the symbol the walk names; else, on the implicit receiver, those of its first lookup tier;
/// else those of the group that take no receiver, with the members of the first lookup tier that names the call through
/// the value it passes first (<see cref="Tiers"/>), or a lone receiver function if that lookup finds none.
/// Lookup excludes declarations written for another instance of the value's generic type.
/// A build keeps the declarations naming no target and those of its own
/// target, and chooses among those, so the bind chooses once for each target a candidate is written for and once for
/// every other target. One candidate is the choice, also one that does not take the arguments, as Roslyn keeps an
/// invalid call's one candidate. Of several, those that apply; of those, the ones that take every argument as it is
/// beat those that convert one; and on a tie, one that is not generic beats the templates of its kind (both taking a
/// receiver, or neither), as <c>docs/RetroSharp.Language.md</c> says. Through a value, two receiver functions that are
/// not generic and whose receiver is the value's type make the call ambiguous, as two namespaces' are
/// (<c>docs/LanguageReference.md</c>). Interface members of one name that composition merges are one member, which its
/// declaration stands for (<see cref="InterfaceMember"/>), so they never tie. Any other tie, or none applying, is no
/// choice on that target, and the pass keeps why (<see cref="OverloadFailure"/>), as Roslyn's
/// <c>OverloadResolutionResult</c> does, which the bind reports.
/// </summary>
internal sealed partial class BoundTypes
{
    private readonly Dictionary<Syntax, Choice?> choices = new(ReferenceEqualityComparer.Instance);
    private BoundArgumentTypes? argumentTypes;
    private Func<Syntax, bool>? takesReceiver;
    private IReadOnlyList<(string Name, FunctionSyntax Function)>? receiverTemplates;

    /// <summary>The declarations the targets chose for a call, each once; empty for none.</summary>
    public IReadOnlyList<Syntax> FunctionOf(Syntax call) => ChoiceOf(call)?.Named ?? [];

    // Keep every candidate of a successful pass as well as a failed one. Signature help needs the other
    // overloads of an invocation even when the arguments select one of them.
    public IReadOnlyList<NameSymbol> CandidatesOf(Syntax call) =>
        ChoiceOf(call)?.Passes.SelectMany(pass => pass.Candidates).Select(binding.SymbolOf).OfType<NameSymbol>().Distinct().ToList() ?? [];

    /// <summary>
    /// The declaration a build for the target chooses for a call: the choice of its own pass where a variant for it is
    /// a candidate, else that of the pass for every other target; null for none.
    /// </summary>
    public Syntax? FunctionOf(Syntax call, string? target) => ChosenFor(ChoiceOf(call), target);

    // A choice's declaration for a build for the target: its own pass's, else that of the pass for every other target.
    private static Syntax? ChosenFor(Choice? choice, string? target) => PassFor(choice, target)?.Chosen;

    private static Pass? PassFor(Choice? choice, string? target) =>
        choice?.Passes.Where(pass => pass.Target == target || pass.Target is null).OrderBy(pass => pass.Target is null).FirstOrDefault();

    /// <summary>
    /// Why a build for the target (null for none in particular) chose no function for a call; null where it chose one,
    /// and for a call it cannot judge: one that depends on a type parameter, which specialization judges per
    /// instantiation, or that passes a value of a type the bind does not know, which the choice takes as applying.
    /// </summary>
    public OverloadFailure? FailureOf(Syntax call, string? target) =>
        ChoiceOf(call) is { } choice && PassFor(choice, target)?.Failure is { } failure && Judged(choice.Site) ? failure : null;

    // Whether every value a call passes, the implicit receiver included, has a type the bind knows, and neither those nor
    // the type arguments it writes are or mention a type parameter or an interface, whose value is an implicit type
    // parameter that StaticInterfaceLowerer specializes for each call.
    private bool Judged(CallSite site)
    {
        var values = (site.SelfValue is null ? site.Rest : [site.SelfValue, .. site.Rest]).Prepend(site.First).OfType<ExpressionSyntax>()
            .Select(value => site.ArgumentTypeOf(value) is { } type ? ResolvedOf(type) : null).ToList();
        var (own, owner) = WrittenTypeArguments(site.Node);
        return values.All(type => type is not null) && !values.Concat(own.Concat(owner)).Any(type => Open(type!));
    }

    /// <summary>
    /// Why a declaration the call names does not take it (<see cref="Analyze"/>), as Roslyn's <c>MemberAnalysisResult</c>;
    /// null where it takes it, or the call names it not.
    /// </summary>
    public Refusal? RefusalOf(Syntax call, Syntax declaration) =>
        ChoiceOf(call) is { } choice && choice.Named.Contains(declaration) ? Analyze(choice.Site, declaration).Refusal : null;

    /// <summary>
    /// Why a build for the target cannot call what a call names, for a pass that judges each call where it is
    /// instantiated: the build's failure (<see cref="FailureOf"/>); else the refusal of the one declaration it chose, as
    /// that candidate's failure; else, for a call with no candidate, through a value the receiver templates of its name
    /// whose constraints the value's type breaks, which lookup leaves out, as Roslyn reports the only candidate's broken
    /// constraint (CS0311), or with none, a call that names no member (<see cref="NamesNoMember"/>). Null where it can
    /// call what it names, and for a call that names candidates the build does not judge.
    /// </summary>
    public OverloadFailure? ErrorOf(Syntax call, string? target)
    {
        if (FailureOf(call, target) is { } failure)
        {
            return failure;
        }

        if (Called(call) is not { } called)
        {
            return null;
        }

        var choice = ChoiceOf(call);
        var site = choice?.Site ?? new CallSite(this, call, null);
        if (ChosenFor(choice, target) is { } chosen)
        {
            return Analyze(site, chosen).Refusal is { } refusal ? Failure(site, [chosen], [], [refusal]) : null;
        }

        if (PassFor(choice, target) is not null)
        {
            return null;
        }

        var reached = site.Through is { } value ? ReceiverTemplatesOf(TypeIdentity.Of(value)).Select(each => each.Node).ToHashSet() : [];
        var broken = site.Through is not null
            ? ReceiverTemplates.Where(template => Names((template.Name, template.Function), called) && !reached.Contains(template.Function))
                .Select(template => Analyze(site, template.Function).Refusal).OfType<Refusal>().Where(refusal => refusal.Kind == RefusalKind.Constraint).ToList()
            : [];
        var written = WrittenTypeArguments(call);
        return broken.Count != 0 || written.Own.Count + written.Owner.Count != 0 || NamesNoMember(call, target)
            ? Failure(site, broken.Select(refusal => refusal.Candidate).ToList(), [], broken)
            : null;
    }

    /// <summary>
    /// Whether a call written through a value names no member of the value's type in a build for the target: the bind
    /// knows the type and it is closed, and its lookup keeps no candidate of the call's name there, as Roslyn's member
    /// lookup finds none (CS1061). A value of a type parameter or an interface, or over one, is looked up where it is
    /// instantiated, so it names no member only under a substitution that closes it. A member an interface the type
    /// conforms to requires, which the type does not write, is no unknown member but the type's broken conformance, the
    /// error at its declaration that the static interfaces' lowering gives.
    /// </summary>
    public bool NamesNoMember(Syntax call, string? target)
    {
        if (Called(call) is not { ReceiverSyntax: true } called)
        {
            return false;
        }

        var choice = ChoiceOf(call);
        var site = choice?.Site ?? new CallSite(this, call, null);
        return site.Self is null && site.Through is { } value && !Open(value) && PassFor(choice, target) is null
            && !Conformance.Members(Conformance.Interfaces(Conformances(value.Symbol) ?? [], Composed)).Any(member => member.Name == called.Name);
    }

    private OverloadFailure Failure(CallSite site, IReadOnlyList<Syntax> candidates, IReadOnlyList<Syntax> tied, IReadOnlyList<Refusal> refused)
    {
        var (own, owner) = WrittenTypeArguments(site.Node);
        return new OverloadFailure(candidates, tied, refused, site.Through, own.Count) { OwnerTypeArguments = owner.Count, First = site.First };
    }

    private static bool Open(ResolvedType type) =>
        type.Symbol is TypeSymbol { Parameter: not null }
        || type.Symbol is LocalSymbol { Parameter.IsConst: true }
        || IsInterface(type.Symbol)
        || type.Arguments.Any(Open);

    /// <summary>Whether a type is an interface, whose value is an implicit type parameter constrained by it.</summary>
    internal static bool IsInterface(NameSymbol? type) => Declarations(type).Any(declaration => declaration is InterfaceSyntax);

    /// <summary>Whether a type is a concrete aggregate, declared by a struct or a union, which conforms to interfaces.</summary>
    internal static bool IsAggregate(NameSymbol? type) => Declarations(type).Any(declaration => declaration is StructSyntax or AggregateSyntax or UnionSyntax);

    /// <summary>A declaration's type arguments in a call that chose it; null where they do not complete or it did not.</summary>
    public IReadOnlyList<ResolvedType>? TypeArgumentsOf(Syntax call, Syntax declaration) =>
        TakingOf(call, declaration)?.TypeArguments;

    /// <summary>
    /// The parameter of a declaration the call names that takes one of its arguments, as the call writes it (a named
    /// argument, a ref argument, or the value itself); null where the call does not name the declaration, its arguments do
    /// not bind to it, or it passes that argument to none of its parameters.
    /// </summary>
    public ParameterSyntax? ParameterOf(Syntax call, Syntax declaration, ExpressionSyntax argument) =>
        TakingOf(call, declaration)?.ParameterOf(argument is NamedArgumentSyntax named ? named.Expression : argument);

    /// <summary>
    /// The value a call passes as the receiver of a declaration it names that takes one with no 'this' parameter (a type's
    /// instance method, an interface's member); null where the call does not name it, its values do not bind to it, or it
    /// takes no such receiver, a receiver function's being the value its 'this' takes (<see cref="ParameterOf"/>).
    /// </summary>
    public ExpressionSyntax? ReceiverValueOf(Syntax call, Syntax declaration) => TakingOf(call, declaration)?.Receiver;

    /// <summary>
    /// The implicit receiver a call on it passes (a bare call on the receiver of the method it is written in), as
    /// a value of its own that the call does not write: one node per call, under every substitution; null for any other call.
    /// </summary>
    public ExpressionSyntax? ImplicitReceiverOf(Syntax call) => binding.ReceiverOfCall(call) is null ? null : ImplicitReceiver(call);

    private ExpressionSyntax ImplicitReceiver(Syntax call)
    {
        var receivers = Root.implicitReceivers ??= new Dictionary<Syntax, ExpressionSyntax>(ReferenceEqualityComparer.Instance);
        if (!receivers.TryGetValue(call, out var receiver))
        {
            receivers[call] = receiver = new MissingExpressionSyntax();
        }

        return receiver;
    }

    private Taking? TakingOf(Syntax call, Syntax declaration) =>
        ChoiceOf(call) is { } choice && choice.Named.Contains(declaration) ? Take(choice.Site, declaration) : null;

    // What every target chose, when each that keeps candidates chose one: the target-neutral answers read it.
    private static IReadOnlyList<Syntax>? Agreed(Choice? choice) =>
        choice is { Passes: { Count: > 0 } passes } && passes.All(pass => pass.Chosen is not null) ? choice.Named : null;

    // The one symbol of the declarations every target chose.
    private NameSymbol? OneSymbol(Choice? choice) => Agreed(choice) is { } named ? One(named) : null;

    // A call's choice, made once; a call met again while it is being made, as an argument of itself, has none.
    private Choice? ChoiceOf(Syntax call)
    {
        if (!choices.TryGetValue(call, out var choice))
        {
            choices[call] = null;
            choices[call] = choice = Choose(call, receiver: null);
        }

        return choice;
    }

    // The choice of each target among the candidates it keeps, the call's receiver taken as of the type given, if any.
    private Choice? Choose(Syntax call, ResolvedType? receiver)
    {
        if (Called(call) is not { } called)
        {
            return null;
        }

        var site = new CallSite(this, call, receiver);
        var passes = TargetsOf(site, called).Append<string?>(null)
            .Select(target => (Target: target, Candidates: Candidates(site, called, declaration => declaration is not FunctionSyntax function || function.IsKeptFor(target))))
            .Where(pass => pass.Candidates.Count != 0)
            .Select(pass => Pick(site, pass.Target, pass.Candidates))
            .ToList();
        return new Choice(site, passes.Select(pass => pass.Chosen).OfType<Syntax>().Distinct().ToList(), passes);
    }

    // The targets a variant among the call's candidates is written for: each next one in the first tier that holds a
    // variant for a target not found yet, as a tier hides what follows it only from the targets it keeps members for.
    private List<string> TargetsOf(CallSite site, (string Name, bool ReceiverSyntax) called)
    {
        var targets = new List<string>();
        while (Candidates(site, called, declaration => declaration is FunctionSyntax function && function.VariantTarget() is { } target && !targets.Contains(target))
                   .Select(declaration => ((FunctionSyntax)declaration).VariantTarget()).FirstOrDefault() is { } found)
        {
            targets.Add(found);
        }

        return targets;
    }

    // The declarations a call may name among those a target keeps, each once, but a receiver function written for another
    // instance of the generic type of the value the call passes first. The receiver tier finds it by the type's identity,
    // which has no type arguments (Conformance.ReceiverFunctions), but it does not take the value: the build looks a
    // receiver function up by its receiver's type, arguments included (ReceiverMethodIdentity), as C# applies an
    // extension method only to a value its 'this' parameter takes.
    private IReadOnlyList<Syntax> Candidates(CallSite site, (string Name, bool ReceiverSyntax) called, Func<Syntax, bool> keeps) =>
        Named(site, called, keeps).Where(declaration => site.Through is not { } value || !ForAnotherInstance(declaration, value)).ToList();

    // A call on the implicit receiver is looked up through the receiver's type, as one through a value of it is, by its
    // member name: under a substitution of an interface body's receiver, the member of the type that takes the body; for
    // a target a member is written for another target only, the body the type takes on this one. A bare call whose first
    // argument is named passes no value to look up through: its group's receiver functions are candidates beside its
    // other functions, each taking its receiver by its 'this' parameter's name (Taken).
    private IEnumerable<Syntax> Named(CallSite site, (string Name, bool ReceiverSyntax) called, Func<Syntax, bool> keeps)
    {
        if (site.Self is { } self)
        {
            return FirstTier(TypeIdentity.Of(self), (called.Name, true), keeps);
        }

        if (binding.SymbolOf(site.Node) is { } named)
        {
            return Callable(named).Where(keeps);
        }

        var symbols = binding.LookupGroupOf(site.Node);
        var group = symbols.SelectMany(Callable).Where(keeps);
        var members = site.Through is { } type ? FirstTier(TypeIdentity.Of(type), called, keeps) : [];
        // A lone receiver function can take a conversion, such as a value of a union case to the union,
        // or explain why the call fails. Keep it when the first argument offers no member of its own.
        if (members.Count == 0 && symbols.Count == 1)
        {
            return group;
        }

        // A namespace-qualified call also passes a receiver function's 'this' in its ordinary argument list.
        var inArguments = site.Node is QualifiedCallSyntax || site.Node is FunctionCall bare && bare.Parameters.FirstOrDefault() is NamedArgumentSyntax;
        return group.Where(declaration => !TakesReceiver(declaration) || inArguments && declaration is FunctionSyntax function && function.Parameters.FirstOrDefault() is { IsReceiver: true })
            .Concat(members).Distinct();
    }

    // A receiver function that is not generic whose receiver is of the value's generic type, with other arguments.
    private bool ForAnotherInstance(Syntax candidate, ResolvedType value) =>
        candidate is FunctionSyntax function && !IsTemplate(function)
        && function.Parameters.FirstOrDefault() is { IsReceiver: true, WrittenType: { } self } && Written(self) is var receiver
        && TypeIdentity.Of(receiver) == TypeIdentity.Of(value) && !receiver.Equals(value);

    // The functions and interface members a symbol declares.
    private static IEnumerable<Syntax> Callable(NameSymbol symbol) =>
        symbol.Declarations.Select(declaration => declaration.Node).Where(node => node is FunctionSyntax or InterfaceMethodSyntax);

    // Every member of the first tier after the fields that names the call, among the declarations keeps keeps: several
    // that one tier gives are all there, and no later tier is read past them.
    private IReadOnlyList<Syntax> FirstTier(TypeIdentity type, (string Name, bool ReceiverSyntax) called, Func<Syntax, bool> keeps) =>
        Tiers(type).Skip(1)
            .Select(tier => tier.Where(member => Names(member, called) && keeps(member.Node)).Select(member => member.Node).ToList())
            .FirstOrDefault(found => found.Count != 0) ?? [];

    // A pass's choice: the one candidate, or of several the one that applies best (the type's summary); else why none.
    // When exactOnly is true (interpolated text sink Value hole resolution), a single candidate is still judged and only
    // exact matches apply.
    private Pass Pick(CallSite site, string? target, IReadOnlyList<Syntax> candidates, bool exactOnly = false)
    {
        Pass Failed(IReadOnlyList<Syntax> tied, IReadOnlyList<Refusal> refused) => new(target, candidates, null, Failure(site, candidates, tied, refused));

        if (!exactOnly && candidates is [var one])
        {
            return new Pass(target, candidates, one, null);
        }

        if (site.Through is { } value && candidates.Where(candidate => IsReceiverFunctionOf(candidate, value)).ToList() is { Count: > 1 } same)
        {
            return Failed(same, []);
        }

        var analyses = candidates.Select(candidate => Analyze(site, candidate)).ToList();
        var applicable = new List<(Syntax Candidate, ArgumentMatch Match)>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var match = analyses[i].Match;
            if (exactOnly ? match == ArgumentMatch.Exact : match != ArgumentMatch.None)
            {
                applicable.Add((candidates[i], match));
            }
        }

        if (applicable.Count == 0)
        {
            return Failed([], analyses.Select(analysis => analysis.Refusal).OfType<Refusal>().ToList());
        }

        var tied = ArgumentApplicability.Best(applicable, IsTemplate, takesReceiver ??= TakesReceiver);
        return tied is [var only] ? new Pass(target, candidates, only, null) : Failed(tied, []);
    }

    // A receiver function that is not generic, whose receiver is the type, arguments included.
    private bool IsReceiverFunctionOf(Syntax candidate, ResolvedType type) =>
        candidate is FunctionSyntax function && !IsTemplate(function)
        && function.Parameters.FirstOrDefault() is { IsReceiver: true, WrittenType: { } self } && Written(self).Equals(type);

    // A function with type parameters of its own, besides those of its type.
    internal static bool IsTemplate(Syntax candidate) =>
        candidate is FunctionSyntax function && function.TypeParameters.Any(parameter => !parameter.IsInherited);

    // A member called on a receiver: a struct's instance method, a receiver function or an interface's member.
    internal bool TakesReceiver(Syntax candidate) => candidate is InterfaceMethodSyntax || candidate is FunctionSyntax function
        && (function.Parameters.FirstOrDefault() is { IsReceiver: true } || IsInstanceMethod(function));

    private bool IsInstanceMethod(FunctionSyntax function) =>
        Owners().TryGetValue(function, out var source) && source.InstanceMethods.Contains(function);

    // Whether a failure's candidates hold one declaration twice as the build counts declarations, which it reports where
    // they are declared rather than at the call (#3093): a function that is not generic by its name and, for a receiver
    // function, its receiver's type as bound, aliases followed and arguments included, as the receiver methods' catalog
    // judges a function declared twice once aliases are resolved (ReceiverMethodIdentity.Declared); an interface's body by
    // its name, as a member of the type the call reaches it through, which takes one body of a name (InterfaceBodies). A
    // template and a struct's instance method, which its type declares once by name (RS1011), are each their own.
    internal bool HoldsDeclarationTwice(OverloadFailure failure)
    {
        var declarations = failure.Candidates.Select(candidate => candidate switch
        {
            InterfaceMethodSyntax member => (failure.Through, member.Name),
            FunctionSyntax function when !IsTemplate(function) && !IsInstanceMethod(function) =>
                (function.Parameters.FirstOrDefault() is { IsReceiver: true, WrittenType: { } self } ? Written(self) : null, function.Name),
            _ => ((ResolvedType? Type, string Name)?)null,
        }).OfType<(ResolvedType? Type, string Name)>().ToList();
        return declarations.Distinct().Count() < declarations.Count;
    }

    // How a candidate takes a call's arguments, as Roslyn's MemberAnalysisResult: when its type arguments complete, they
    // meet its type parameters' constraints, the arguments bind to its parameters by the rule of a call's shape and each
    // argument of a known type applies to its parameter, as it is or by a conversion, but for one a later stage binds
    // (NameBinding.ParametersBoundLater); else not at all, and why, in that order.
    private (ArgumentMatch Match, Refusal? Refusal) Analyze(CallSite site, Syntax candidate)
    {
        if (Take(site, candidate) is not { TypeArguments: { } typeArguments } taking)
        {
            return (ArgumentMatch.None, new Refusal(candidate, RefusalKind.Unnamed));
        }

        var typeParameters = TypeParametersOf(candidate);
        foreach (var (parameter, argument) in typeParameters.Zip(typeArguments))
        {
            if (binding.TypeParameterOf(parameter) is { } declared && Breaks(declared, argument, out var unmet))
            {
                return (ArgumentMatch.None, new Refusal(candidate, RefusalKind.Constraint) { Constraint = (declared, argument, unmet) });
            }
        }

        if (!taking.Shaped)
        {
            return (ArgumentMatch.None, new Refusal(candidate, RefusalKind.Shape));
        }

        var substitution = typeParameters.Zip(typeArguments).ToDictionary(pair => pair.First, pair => pair.Second);
        var match = ArgumentMatch.Exact;
        var refused = new List<RefusedArgument>();
        foreach (var parameter in taking.Parameters)
        {
            if (!taking.Supplied.TryGetValue(parameter.Name, out var argument) || site.ArgumentTypeOf(argument) is not { } type
                || binding.ParametersBoundLater.Contains(parameter))
            {
                continue;
            }

            var parameterType = ParameterType(parameter, substitution);
            var applies = Arguments.Match(ResolvedOf(type), ArgumentTypes<ResolvedType>.Constant(type), parameterType);
            match = applies < match ? applies : match;
            if (applies == ArgumentMatch.None)
            {
                var resolved = ResolvedOf(type);
                var wholeArrayOfElement = resolved.IsArray
                    && !parameterType.IsArray
                    && Arguments.Match(resolved.Arguments[0], parameterType) == ArgumentMatch.Exact;
                refused.Add(new RefusedArgument(parameter, argument, resolved, parameterType, wholeArrayOfElement));
            }
        }

        return refused.Count == 0 ? (match, null) : (ArgumentMatch.None, new Refusal(candidate, RefusalKind.Argument) { Arguments = refused });
    }

    internal ResolvedType ParameterType(ParameterSyntax parameter, IReadOnlyDictionary<NameSymbol, ResolvedType>? subst = null)
    {
        var element = parameter.WrittenType is { } written ? Written(written) : new ResolvedType(resolve(parameter.Type), null);
        if (subst is { Count: > 0 })
        {
            element = element.Substitute(subst);
        }

        if (!parameter.ArrayLength.HasValue)
        {
            return element;
        }

        var scope = subst is { Count: > 0 } ? Root.Under(binding.Under(subst), subst) : this;
        var length = ArrayLengthType(parameter.ArrayLength.Value, scope);
        return ResolvedType.Array(element, length);
    }

    // The interfaces a type conforms to, as written: a type parameter's constraints, an interface type's own, whose value
    // is an implicit type parameter constrained by it (StaticInterfaceLowerer), or those its struct or union
    // declarations name; none for any other type, which is no concrete closed aggregate.
    private IEnumerable<InterfaceSyntax>? ConformancesOf(NameSymbol? type) =>
        type is TypeSymbol { Parameter: not null } || IsInterface(type) ? Interfaces(type) : Conformances(type);

    private IEnumerable<InterfaceSyntax> Composed(InterfaceSyntax contract) => contract.WrittenComposedInterfaces.SelectMany(Named);

    /// <summary>
    /// Whether a type argument breaks its type parameter, as a call's and a written type's arguments are judged alike: a
    /// value outside 1..255 filling a constant parameter; a constant type parameter filling a type parameter; a type that
    /// does not meet a type parameter's constraints, with those it does not meet (<paramref name="unmet"/>), null for one
    /// that is no concrete closed aggregate, such as a value. A type filling a constant parameter is the specializer's to
    /// judge, which closes it.
    /// </summary>
    internal bool Breaks(TypeParameterSyntax parameter, ResolvedType argument, out IReadOnlyList<InterfaceSyntax>? unmet)
    {
        unmet = null;
        if (parameter.IsConst)
        {
            return argument.IsValue && int.TryParse(argument.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && !TakesConstant(value);
        }

        if (IsConstParameter(argument))
        {
            return true;
        }

        unmet = Unmet(argument.Symbol, parameter);
        return unmet is not [];
    }

    /// <summary>Whether a type argument is a constant type parameter, which stands for a value.</summary>
    internal bool IsConstParameter(ResolvedType argument) => argument.Symbol is { } symbol && binding.TypeParameterOf(symbol) is { IsConst: true };

    /// <summary>Whether a constant parameter takes the value: one from 1 to 255.</summary>
    internal static bool TakesConstant(int value) => value is >= 1 and <= byte.MaxValue;

    // The constraints of a type parameter a type argument does not meet (Conformance.Unmet); null when it is no concrete
    // closed aggregate.
    private IReadOnlyList<InterfaceSyntax>? Unmet(NameSymbol? argument, TypeParameterSyntax parameter) =>
        Conformance.Unmet<InterfaceSyntax>(ConformancesOf(argument), parameter.WrittenConstraints.SelectMany(Named), Composed, ReferenceEqualityComparer.Instance);

    // The receiver functions over a type parameter of their own (void Bump<T>(this T self) where T : IKind), each by the
    // name its author wrote: a member of each type that meets the parameter's constraints.
    private IReadOnlyList<(string Name, FunctionSyntax Function)> ReceiverTemplates => Root.receiverTemplates ??= program.Functions
        .Where(function => function.Parameters.FirstOrDefault() is { IsReceiver: true, WrittenType: { } self } && SymbolOf(self) is TypeSymbol { Parameter: not null })
        .Select(function => (ReceiverMethodIdentity.Of(function, WrittenNames)!.Value.SourceName, function))
        .ToList();

    // Those a value of the type reaches: those whose receiver's constraints it meets.
    private IEnumerable<(string Name, Syntax Node)> ReceiverTemplatesOf(TypeIdentity type) =>
        ReceiverTemplates.Where(template => binding.TypeParameterOf(SymbolOf(template.Function.Parameters[0].WrittenType)!) is { } parameter
                && Unmet(type.Symbol, parameter) is [])
            .Select(template => (template.Name, (Syntax)template.Function));

    private BoundArgumentTypes Arguments => argumentTypes ??= new BoundArgumentTypes(this);

    /// <summary>
    /// Resolves the <c>Value</c> instance method of text sink <paramref name="sink"/> that takes <paramref name="hole"/>
    /// in a build for <paramref name="target"/>, through the binder's own candidate choice (<see cref="Pick"/>) over a
    /// synthesized member call site requiring an exact match.
    /// </summary>
    internal TextSinkValueMatch MatchTextSinkValue(AggregateSyntax sink, ExpressionSyntax hole, string? target)
    {
        if (ValueType(hole) is null && ArrayArgumentType(hole) is null)
        {
            return TextSinkValueMatch.None;
        }

        IReadOnlyList<Syntax> candidates = sink.InstanceMethods
            .Where(candidate => candidate.Name == "Value" && candidate.IsKeptFor(target))
            .Cast<Syntax>()
            .ToList();
        if (candidates.Count == 0)
        {
            return TextSinkValueMatch.None;
        }

        var site = CallSite.ForMember(this, DeclaredBy(sink), "Value", hole);
        var pass = Pick(site, target, candidates, exactOnly: true);
        if (pass.Chosen is FunctionSyntax chosen)
        {
            return TextSinkValueMatch.Matched(chosen, Take(site, chosen)?.TypeArguments ?? []);
        }

        return pass.Failure is { Tied.Count: > 1 } ? TextSinkValueMatch.Ambiguous
            : pass.Failure?.Refused.FirstOrDefault(refusal => refusal is { Kind: RefusalKind.Constraint, Constraint.Parameter.IsConst: true }) is { } broken
                ? TextSinkValueMatch.Rejected(broken)
            : TextSinkValueMatch.None;
    }

    /// <summary>Whether <paramref name="declaration"/> is a <c>Value</c> instance method of a <c>[text_sink]</c> type.</summary>
    internal bool IsTextSinkValueOverload(Syntax declaration) =>
        declaration is FunctionSyntax { Name: "Value" } function
        && Owners().TryGetValue(function, out var owner)
        && owner.IsTextSink
        && owner.InstanceMethods.Contains(function);

    // An enum whose values fit no byte is stored as the integer type the bind chooses for it (WideStorageOf).
    private ResolvedType Stored(ResolvedType type) =>
        !preLayout && Declarations(type.Symbol).OfType<EnumSyntax>().FirstOrDefault() is { } enumeration
        && WideStorageOf(enumeration) is { } storage
            ? new ResolvedType(storage, null)
            : type;

    /// <summary>The declarations a call names on each target and the call as its candidates take it.</summary>
    /// <param name="Named">The declarations chosen, each once, in the order of the passes.</param>
    /// <param name="Passes">The choice of each pass that keeps candidates.</param>
    private sealed record Choice(CallSite Site, IReadOnlyList<Syntax> Named, IReadOnlyList<Pass> Passes);

    /// <summary>A choice among the candidates a build keeps.</summary>
    /// <param name="Target">The target whose variants the build keeps; null for a build for every target none is written for.</param>
    /// <param name="Candidates">The declarations lookup offered on this target, before testing the arguments.</param>
    /// <param name="Chosen">The declaration chosen; null for none.</param>
    /// <param name="Failure">Why it chose none; null when it chose one.</param>
    private sealed record Pass(string? Target, IReadOnlyList<Syntax> Candidates, Syntax? Chosen, OverloadFailure? Failure);

    /// <summary>
    /// The rule's questions (<see cref="ArgumentTypes{T}"/>) answered by the bind's types: one type is another by the
    /// symbols and arguments (<see cref="ResolvedType"/>), so a type parameter named like a struct is not that struct; a
    /// known type has a symbol or is built in; an enum stored as another type is that type (<see cref="Stored"/>); a
    /// union's cases are its written case types under its arguments; an interface is implemented by the constraint rule.
    /// </summary>
    private sealed class BoundArgumentTypes(BoundTypes bound) : ArgumentTypes<ResolvedType>
    {
        protected override bool Same(ResolvedType one, ResolvedType other) => bound.Stored(one).Equals(bound.Stored(other));

        protected override bool Known(ResolvedType type) =>
            type.IsArray ? Known(type.Arguments[0])
            : bound.Stored(type) is { } stored && (stored.Symbol is not null || ArgumentApplicability.BuiltInTypes.Contains(stored.Arguments.Count == 0 ? stored.Name : stored.Head));

        protected override bool Implements(ResolvedType argument, ResolvedType parameter) =>
            Declarations(parameter.Symbol).OfType<InterfaceSyntax>().FirstOrDefault() is { } contract
            && Conformance.Unmet<InterfaceSyntax>(bound.ConformancesOf(argument.Symbol), [contract], bound.Composed, ReferenceEqualityComparer.Instance) is [];

        protected override bool IsScalarOrEnum(ResolvedType type) =>
            bound.Stored(type) is { Symbol: { } symbol } ? Declarations(symbol).Any(declaration => declaration is EnumSyntax) : LetTypeInference.IsScalarType(bound.Stored(type).Name);

        protected override bool Holds(ResolvedType type, long min, long max) => bound.Stored(type) is { Symbol: null } stored && IntegerRange.Holds(stored.Name, min, max);

        protected override IEnumerable<ResolvedType> CasesOf(ResolvedType union) =>
            Declarations(union.Symbol).OfType<UnionSyntax>().FirstOrDefault() is { } declaration ? bound.CaseTypesOf(declaration, union) : [];

        protected override bool TakesText(ResolvedType argument, ResolvedType parameter) =>
            argument is { Symbol: null, Name: ExpressionTypes.StringType } && Declarations(parameter.Symbol).OfType<AggregateSyntax>().Any(type => type.IsTextSink);
    }
}

/// <summary>
/// Why a build chose no function for a call among several candidates, as Roslyn's <c>OverloadResolutionResult</c>: the
/// candidates that tie, or, when none applies, each candidate with why it does not.
/// </summary>
/// <param name="Candidates">Every candidate the build chose among, in their order.</param>
/// <param name="Tied">The candidates that tie, in the order of the candidates; empty when none applies.</param>
/// <param name="Refused">Each candidate with why it does not apply, in their order; empty for a tie.</param>
/// <param name="Through">The type of the value the call passes first, which members taking a receiver take.</param>
/// <param name="TypeArguments">How many type arguments the call writes for its function's own type parameters.</param>
internal sealed record OverloadFailure(IReadOnlyList<Syntax> Candidates, IReadOnlyList<Syntax> Tied, IReadOnlyList<Refusal> Refused, ResolvedType? Through, int TypeArguments)
{
    /// <summary>How many type arguments the call writes for its function's type, the owner of a static method.</summary>
    public int OwnerTypeArguments { get; init; }

    /// <summary>The value the call passes first, through which it looks its member up; null for none.</summary>
    public ExpressionSyntax? First { get; init; }
}

/// <summary>Why a candidate does not take a call (<see cref="OverloadFailure"/>), in the order the rule asks.</summary>
internal sealed record Refusal(Syntax Candidate, RefusalKind Kind)
{
    /// <summary>
    /// For <see cref="RefusalKind.Constraint"/>, the type parameter, its argument and the constraints that argument does not
    /// meet; null for an argument that is no concrete closed aggregate, which meets none.
    /// </summary>
    public (TypeParameterSyntax Parameter, ResolvedType Argument, IReadOnlyList<InterfaceSyntax>? Unmet) Constraint { get; init; }

    /// <summary>For <see cref="RefusalKind.Argument"/>, each argument whose parameter does not take it, in parameter order.</summary>
    public IReadOnlyList<RefusedArgument> Arguments { get; init; } = [];
}

internal enum RefusalKind
{
    /// <summary>The call's values do not bind to its parameters, or its type arguments do not complete.</summary>
    Unnamed,

    /// <summary>A type argument breaks a constraint of its type parameter.</summary>
    Constraint,

    /// <summary>The values bind, but the rule of a call's shape refuses them: one is missing, or passed by ref or not against its parameter.</summary>
    Shape,

    /// <summary>A parameter does not take its argument.</summary>
    Argument,
}

/// <summary>An argument a candidate's parameter does not take, with its type and the parameter's under the call's type arguments.</summary>
internal sealed record RefusedArgument(ParameterSyntax Parameter, ExpressionSyntax Value, ResolvedType Type, ResolvedType ParameterType, bool WholeArrayOfElement = false);

/// <summary>The result of matching an interpolated text hole against a text sink's <c>Value</c> methods.</summary>
internal readonly record struct TextSinkValueMatch(FunctionSyntax? Method, IReadOnlyList<ResolvedType> TypeArguments, bool IsAmbiguous, Refusal? ConstraintFailure)
{
    public static TextSinkValueMatch None => new(null, [], false, null);

    public static TextSinkValueMatch Ambiguous => new(null, [], true, null);

    public static TextSinkValueMatch Rejected(Refusal constraintFailure) => new(null, [], false, constraintFailure);

    public static TextSinkValueMatch Matched(FunctionSyntax method, IReadOnlyList<ResolvedType> typeArguments) => new(method, typeArguments, false, null);

    public bool HasMatch => Method is not null;

    public bool IsHandled => HasMatch || IsAmbiguous || ConstraintFailure is not null;
}
