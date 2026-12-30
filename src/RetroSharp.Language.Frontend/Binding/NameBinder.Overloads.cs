using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

// The error of a call whose build chooses no function among its candidates (#3093), which the bind gives with the
// message and at the node that generic specialization and the static interfaces' lowering give a call that depends on
// a type parameter, which they judge per instantiation (CallMessages).
internal sealed partial class NameBinder
{
    // The walk looked up method groups by name. With parameter types bound, each overload can now be declared
    // once, including all its [target] variants. A call to a group of several leaves the choice to BoundTypes.
    private void BindOverloads(ProgramSyntax program, NameBinding binding)
    {
        var signatures = EqualityComparer<FunctionSyntax>.Create(
            (one, other) => ReferenceEquals(one, other) || one is not null && other is not null
                && one.VariantTarget() is not null && other.VariantTarget() is not null && SameSignature(one, other),
            function => function.Parameters.Count);

        foreach (var group in program.Functions.GroupBy(function => function.Name))
        {
            Bind(group, declarations => new TopLevelSymbol(declarations, NameSymbolKind.Function));
        }

        foreach (var group in program.Aggregates.SelectMany(source => source.InstanceMethods.GroupBy(method => method.Name)))
        {
            Bind(group, declarations => new InstanceMemberSymbol(group.Key, declarations));
        }

        foreach (var group in binding.Entries.Members.Where(member => member.Entry.Kind == DeclarationKind.StaticMethod).GroupBy(member => member.Entry))
        {
            Bind(group.Select(member => (FunctionSyntax)member.Node), declarations => new StaticMethodSymbol(group.Key, declarations));
        }

        // Even a lone method on the implicit receiver can leave another target an interface body.
        // A lone receiver function also leaves lookup through the first argument to do: its type can
        // offer another member, such as the requirement of an interface.
        foreach (var call in calls.Where(call => !call.ReceiverApart))
        {
            if (call.Group?.Symbols is [var one] && !one.Declarations.Any(declaration => binding.TakesReceiver(declaration.Node)))
            {
                symbols[call.Call] = one;
            }
            else if (call.Group is { } group)
            {
                candidates[call.Call] = group.Symbols;
            }
        }

        void Bind(IEnumerable<FunctionSyntax> methods, Func<IReadOnlyList<SymbolDeclaration>, NameSymbol> create)
        {
            foreach (var overload in methods.GroupBy(method => method, signatures))
            {
                // Two templates on the same target can even have identical parameter types and take
                // different named arguments. Only a unique declaration per target identifies variants.
                if (overload.DistinctBy(method => method.VariantTarget()).Count() == overload.Count())
                {
                    Declare(declared, overload, create(overload.Select(SymbolDeclaration.Of).ToList()));
                }
                else
                {
                    foreach (var method in overload)
                    {
                        declared[method] = create([SymbolDeclaration.Of(method)]);
                    }
                }
            }
        }

        // Compare in one declaration's type parameters by position, as Roslyn's MemberSignatureComparer does.
        // Parameter names, defaults and return types do not distinguish overloads.
        bool SameSignature(FunctionSyntax one, FunctionSyntax other)
        {
            if (one.Parameters.Count != other.Parameters.Count || one.TypeParameters.Count != other.TypeParameters.Count)
            {
                return false;
            }

            var map = binding.TypeParametersOf(other).Zip(binding.TypeParametersOf(one))
                .ToDictionary(pair => pair.First, pair => new ResolvedType(binding.TypeParameterOf(pair.Second)!.Name, pair.Second));
            return one.TypeParameters.Zip(other.TypeParameters).All(pair =>
                       pair.First.IsConst == pair.Second.IsConst
                       && pair.First.WrittenConstraints.Select(binding.TypeOf).ToHashSet().SetEquals(pair.Second.WrittenConstraints.Select(binding.TypeOf)))
                   && one.Parameters.Zip(other.Parameters).All(pair =>
                       pair.First.IsRef == pair.Second.IsRef && pair.First.IsReceiver == pair.Second.IsReceiver
                       && binding.ParameterTypeOf(pair.First).Equals(binding.ParameterTypeOf(pair.Second).Substitute(map)));
        }
    }

    // Why a build for the target chose none of a call's candidates (NameBinding.FailureOf), as an error, in the whole
    // program, which says what binds later (Reported).
    private Diagnostic? Failure(NameBinding binding, JudgedCall call) =>
        boundLater is not null && binding.FailureOf(call.Call, buildTarget) is { } failure ? Reported(binding, call, failure) : null;

    // The error of a call a pass after the bind judges where it is instantiated (NameBinding.ErrorOf): the failure the
    // bind gives it in that binding's terms, in every build, whether or not the bind judges it in the whole program.
    private Diagnostic? ErrorOf(NameBinding binding, Syntax call)
    {
        walkedCalls ??= calls.DistinctBy(each => each.Call, ReferenceEqualityComparer.Instance)
            .ToDictionary<JudgedCall, Syntax>(each => each.Call, ReferenceEqualityComparer.Instance);
        return walkedCalls.GetValueOrDefault(call) is { } walked && binding.FailureToCall(call) is { } failure ? Reported(binding, walked, failure) : null;
    }

    // A failure as an error; null where the build keeps no function the call is written in, where a candidate binds its
    // arguments later, and where the build reports it: candidates that hold one declaration twice, which the build
    // reports where they are declared (NameBinding.HoldsDeclarationTwice). A call through a value that names no member of
    // its type (BoundTypes.NamesNoMember), type arguments written or not, is unknown, with the value it passes first as
    // written.
    private Diagnostic? Reported(NameBinding binding, JudgedCall call, OverloadFailure failure)
    {
        if (call.Unclosed
            || !Kept(call)
            || failure.Candidates.Any(candidate => candidate is FunctionSyntax function && boundLater?.Contains(function) == true)
            || binding.HoldsDeclarationTwice(failure))
        {
            return null;
        }

        var name = call.Call is QualifiedCallSyntax qualified && binding.StaticMethodOf(qualified) is { } method
            ? MethodSpelling(method.Owner, method.Name) : BoundTypes.Called(call.Call)!.Value.Name;
        if (failure is { Candidates.Count: 0, First: { } receiver } && binding.NamesNoMember(call.Call))
        {
            return At(call.Call, DiagnosticCodes.UnresolvedStaticCall, CallMessages.UnknownMember(ExpressionSourceText.Write(receiver), name));
        }

        return failure.Tied.Count != 0 ? Tie(binding, call, failure, name) : NoneApplies(binding, call, failure, name);
    }

    // Candidates that tie: two templates or more, which a direct call counts and a call through a value names as receiver
    // methods; a helper beside a member taking a receiver; else receiver functions that two namespaces each write for
    // the value's type. Members of one kind that are not generic tie otherwise only as one declaration held twice, which
    // Failure leaves to the build, and a type declares one member of a name (RS1011).
    private Diagnostic Tie(NameBinding binding, JudgedCall call, OverloadFailure failure, string name)
    {
        var templates = failure.Tied.Where(BoundTypes.IsTemplate).ToList();
        var helper = failure.Tied.OfType<FunctionSyntax>().FirstOrDefault(candidate => !binding.TakesReceiver(candidate));
        var member = failure.Tied.FirstOrDefault(binding.TakesReceiver);
        return templates.Count > 1 && !call.ReceiverApart ? At(call.Call, DiagnosticCodes.GenericCall, CallMessages.AmbiguousTemplates(Spelled(name), templates.Count))
            : templates.Count > 1 ? At(call.Call, DiagnosticCodes.InterfaceReceiverCall, CallMessages.AmbiguousCall(name, Namespaces(templates)))
            : helper is not null && member is not null
                ? At(call.Call, DiagnosticCodes.InterfaceReceiverCall, CallMessages.AmbiguousHelperAndReceiver(Spelled(name), Helper(binding, helper), Receiver(member, failure.Through)))
            : At(call.Call, DiagnosticCodes.InterfaceReceiverCall, CallMessages.AmbiguousCall(name, Namespaces(failure.Tied)));
    }

    // None applies. With no type argument written, a candidate that is not generic says why: the first, a helper before
    // a member taking a receiver as the candidates list them, as the static interfaces' lowering binds a call to its
    // helper first. Else the templates whose type arguments complete and meet their constraints: several by their count,
    // one by why it refuses the call. Else the first broken constraint; else, through a value, type arguments that do not
    // complete; else type arguments written where no candidate is generic, of no template's count, or that inference does
    // not complete.
    private Diagnostic? NoneApplies(NameBinding binding, JudgedCall call, OverloadFailure failure, string name)
    {
        // A static method of a generic struct takes its type's type arguments from the owner the call writes, all of them.
        if (failure.Refused.Select(refusal => refusal.Candidate).OfType<FunctionSyntax>().FirstOrDefault(candidate => !binding.TakesReceiver(candidate)
                && candidate.TypeParameters.Count(parameter => parameter.IsInherited) is > 0 and var inherited && inherited != failure.OwnerTypeArguments) is { } method)
        {
            var spelled = call.Call is QualifiedCallSyntax qualified ? $"{qualified.Qualifier}.{qualified.Method}" : Spelled(name);
            return At(call.Call, DiagnosticCodes.GenericCall, failure.OwnerTypeArguments == 0
                ? CallMessages.OpenOwner(spelled)
                : CallMessages.OwnerArity(spelled, failure.OwnerTypeArguments, method.TypeParameters.Count(parameter => parameter.IsInherited)));
        }

        var plain = failure.Refused.Where(refusal => !BoundTypes.IsTemplate(refusal.Candidate)).ToList();
        if (failure.TypeArguments == 0 && plain.Count != 0)
        {
            return Refused(binding, call, failure, plain[0], name);
        }

        var templates = failure.Refused.Where(refusal => BoundTypes.IsTemplate(refusal.Candidate)).ToList();
        var named = templates.Where(refusal => refusal.Kind is RefusalKind.Shape or RefusalKind.Argument).ToList();
        if (named.Count > 1)
        {
            return At(call.Call, DiagnosticCodes.CallArgumentMismatch, CallMessages.NoneMatches(Spelled(name), named.Count));
        }

        if (named is [var one])
        {
            return Refused(binding, call, failure, one, name);
        }

        if (templates.FirstOrDefault(refusal => refusal.Kind == RefusalKind.Constraint) is { } broken)
        {
            return Refused(binding, call, failure, broken, name);
        }

        if (call.ReceiverApart)
        {
            return At(call.Call, DiagnosticCodes.GenericCall, CallMessages.CannotInferReceiver(call.Call is QualifiedCallSyntax qualified ? $"{qualified.Qualifier}.{qualified.Method}" : Spelled(name)));
        }

        var counts = templates.Select(refusal => ((FunctionSyntax)refusal.Candidate).TypeParameters.Count(parameter => !parameter.IsInherited)).Distinct().Order().ToList();
        return At(call.Call, DiagnosticCodes.GenericCall, failure.TypeArguments == 0 ? CallMessages.CannotInfer(Spelled(name))
            : templates.Count == 0 ? CallMessages.UnknownGenericHelper(Spelled(name))
            : !counts.Contains(failure.TypeArguments) ? CallMessages.ExplicitTypeArgumentCount(Spelled(name), failure.TypeArguments, counts)
            : CallMessages.CannotInfer(Spelled(name)));
    }

    // Why one candidate refuses a call: a type argument that breaks its type parameter, at the call, whether the call
    // writes it, infers it or takes it from the owner it closes, a generic struct's for its static method; for a function
    // that is not generic, an argument of an interface parameter whose type does not implement it or is no concrete
    // aggregate, the first such; else the first argument a parameter does not take, at that argument; else the call's
    // shape, by #2822's rule.
    private Diagnostic? Refused(NameBinding binding, JudgedCall call, OverloadFailure failure, Refusal refusal, string name)
    {
        if (refusal.Candidate is not FunctionSyntax candidate)
        {
            return null;
        }

        if (refusal.Kind == RefusalKind.Constraint)
        {
            return At(call.Call, DiagnosticCodes.GenericTypeArgument, Broken(binding, refusal));
        }

        if (refusal.Kind == RefusalKind.Argument)
        {
            var refused = refusal.Arguments[0];
            if (!BoundTypes.IsTemplate(candidate) && refusal.Arguments.FirstOrDefault(argument => !argument.Type.IsArray && BoundTypes.IsInterface(argument.ParameterType.Symbol)) is { } contract)
            {
                return At(call.Call, DiagnosticCodes.StaticInterfaceSpecialization, BoundTypes.IsAggregate(contract.Type.Symbol)
                    ? CallMessages.NotImplemented(Spelled(binding, candidate), Unaliased(contract.Type), Unaliased(contract.ParameterType), contract.Parameter.Name)
                    : CallMessages.NoConcreteAggregate(Spelled(binding, candidate), contract.Parameter.Name));
            }

            var named = binding.TakesReceiver(candidate) ? Receiver(candidate, failure.Through) : Helper(binding, candidate);
            return At(refused.Value, DiagnosticCodes.CallArgumentMismatch,
                CallMessages.DoesNotApply(Spelled(name), named, refused, Unaliased));
        }

        return ShapeRejection(call.Call, candidate, call.Arguments, call.ReceiverApart);
    }

    // The first constraint a candidate's type argument breaks (BoundTypes.Breaks), in the declaration whose type parameter
    // it fills: the function's own, or its type's, which a static method's owner closes and which the message names as a
    // type written with its arguments names it. The refusal holds the type's declaration of the parameter, which is none
    // of the method's: the method's copy of it is marked inherited.
    private string Broken(NameBinding binding, Refusal refusal)
    {
        var (parameter, argument, unmet) = refusal.Constraint;
        var function = (FunctionSyntax)refusal.Candidate;
        var owner = binding.SymbolOf(function) is StaticMethodSymbol method && !function.TypeParameters.Contains(parameter)
            ? $"generic aggregate '{SpellType(method.Entry.Owner)}'"
            : $"helper '{Spelled(binding, function)}'";
        return BrokenArgument(binding, parameter, argument, unmet, owner);
    }

    // How a type argument breaks its type parameter, its value or constant as written: a value outside 1..255 for a
    // constant parameter, a value or a constant parameter for a type parameter, a type that is no concrete closed
    // aggregate, or the constraints it does not meet.
    private string BrokenArgument(NameBinding binding, TypeParameterSyntax parameter, ResolvedType argument, IReadOnlyList<InterfaceSyntax>? unmet, string owner) =>
        parameter.IsConst ? CallMessages.ConstantOutOfRange(argument.Head, parameter.Name, owner, argument.Name)
        : argument.IsValue || binding.IsConstParameter(argument) ? CallMessages.ConstantTypeArgument(argument.Head, parameter.Name, owner)
        : unmet is null ? CallMessages.NotConcrete(Unaliased(argument), parameter.Name, owner)
        : CallMessages.UnmetConstraints(Unaliased(argument), parameter.Name, owner, unmet.Select(contract => SpellType(contract.Name)));

    private static bool IsReceiverFunction(Syntax candidate) => candidate is FunctionSyntax function && function.Parameters.FirstOrDefault() is { IsReceiver: true };

    // A candidate taking no receiver as messages name it: a type's static method; a function that is not generic and
    // takes a value of an interface type, which the static interfaces' lowering specializes; else a global helper, a
    // template included.
    private string Helper(NameBinding binding, FunctionSyntax helper) =>
        binding.SymbolOf(helper) is StaticMethodSymbol ? CallMessages.StaticMethod(Spelled(binding, helper))
        : !BoundTypes.IsTemplate(helper) && helper.Parameters.Any(parameter => parameter.WrittenType is { } written && BoundTypes.IsInterface(binding.TypeOf(written).Symbol))
            ? CallMessages.InterfaceHelper(Spelled(binding, helper))
            : CallMessages.GlobalHelper(Spelled(binding, helper));

    // A member taking a receiver as messages name it: by the value's type, through its aliases, and the member's name.
    private string Receiver(Syntax member, ResolvedType? value)
    {
        var name = member switch
        {
            FunctionSyntax function when IsReceiverFunction(function) => writtenNames.GetValueOrDefault(function.Name) ?? function.Name,
            FunctionSyntax function => function.Name,
            InterfaceMethodSyntax method => method.Name,
            _ => "",
        };
        return CallMessages.ReceiverMethod(value is null ? name : $"{Unaliased(value)}.{name}");
    }

    // The namespace each receiver function is written in, empty for the global one.
    private IReadOnlyList<string> Namespaces(IEnumerable<Syntax> functions) =>
        functions.OfType<FunctionSyntax>().Select(function => authored.GetValueOrDefault(function.Name)?.Namespace ?? "").ToList();

    // A function as its author spells it.
    private string Spelled(string name) => functions.GetValueOrDefault(name) ?? name;

    // A declared function as its author spells it: a type's static method by its type.
    private string Spelled(NameBinding binding, FunctionSyntax function) =>
        binding.SymbolOf(function) is StaticMethodSymbol method ? MethodSpelling(method.Entry.Owner, method.Entry.Name) : Spelled(function.Name);

    // A type as the build's messages spell it: through its aliases, by its name and each argument so.
    private string Unaliased(ResolvedType type) =>
        type.IsArray ? $"{Unaliased(type.Arguments[0])}[{Unaliased(type.Arguments[1])}]"
        : SpellType(type.Head) + (type.Arguments.Count == 0 ? "" : $"<{string.Join(", ", type.Arguments.Select(Unaliased))}>");

    private static Diagnostic At(Syntax node, string code, string message) => Diagnostics.At(node.Span, code, message);
}
