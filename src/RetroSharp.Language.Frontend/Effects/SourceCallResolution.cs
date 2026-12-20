namespace RetroSharp.Language.Frontend;

/// <summary>
/// The functions a call of composed sources may run before they are lowered (<see cref="CallResolution"/>), where a call
/// does not yet name one function and each source is bound alone: those named like the call that its receiver's type, its
/// arity, its argument names, its <c>ref</c>s and its arguments' types bind, aliases followed, by the one applicability
/// rule (<see cref="ArgumentApplicability"/>). A receiver or <c>ref</c> argument matches as exact (same type or
/// implementing an interface parameter); a by-value argument applies by any match of the rule, and exact candidates beat
/// conversions, as the bind picks a call's function (<see cref="BoundTypes"/>).
/// </summary>
internal sealed class SourceCallResolution
{
    private readonly ILookup<string, FunctionSyntax> functions;
    private readonly IReadOnlyDictionary<string, string> aliases;
    private readonly ArgumentApplicability applicability;
    private readonly IReadOnlyDictionary<string, string> globals;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> fields;

    public SourceCallResolution(IReadOnlyList<ProgramSyntax> programs)
    {
        functions = programs.SelectMany(program => program.Functions).ToLookup(function => function.Name, StringComparer.Ordinal);
        aliases = Aliases(programs);
        applicability = ArgumentApplicability.Of(programs, type => Normalize(type, aliases));
        globals = programs
            .SelectMany(program => program.TopLevelDeclarations.Select(declaration =>
                new KeyValuePair<string, string>(declaration.Name, declaration.Type)))
            .Concat(programs.SelectMany(program => program.Constants
                .Where(constant => constant.TypeAnnotation.HasValue)
                .Select(constant => new KeyValuePair<string, string>(constant.Name, constant.TypeAnnotation.Value))))
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        fields = programs
            .SelectMany(program => program.Structs)
            .GroupBy(structure => structure.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyDictionary<string, string>)group.First().Fields
                    .ToDictionary(field => field.Name, field => field.Type, StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    /// <summary>Follows a type's aliases, built-in integer aliases and generic type arguments included, to the type it names.</summary>
    public static string Normalize(string type, IReadOnlyDictionary<string, string> aliases)
    {
        string? Target(string name, HashSet<string> ancestors)
        {
            var seen = new HashSet<string>(ancestors, StringComparer.Ordinal);
            var current = name;
            while (aliases.TryGetValue(current, out var next) && seen.Add(current))
            {
                current = next;
            }

            return current == name
                ? null
                : TypeAliasResolver.ResolveType(current, inner => seen.Contains(inner) ? null : Target(inner, seen));
        }

        return TypeAliasResolver.ResolveType(type, name => Target(name, []));
    }

    /// <summary>The type each declared alias of the sources names.</summary>
    public static IReadOnlyDictionary<string, string> Aliases(IEnumerable<ProgramSyntax> programs) =>
        programs
            .SelectMany(program => program.TypeAliases)
            .GroupBy(alias => alias.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Type, StringComparer.Ordinal);

    public IReadOnlyList<CallTarget> Of(Syntax call, Func<string, NameType?> names)
    {
        var (name, receiver, arguments, writtenTypeArguments) = call switch
        {
            FunctionCall named => (named.Name, null, named.Parameters.ToList(), named.WrittenTypeArguments),
            QualifiedCallSyntax qualified => (qualified.Method, qualified.Receiver, qualified.Parameters.ToList(), qualified.WrittenTypeArguments),
            _ => (string.Empty, (ExpressionSyntax?)null, new List<ExpressionSyntax>(), (IReadOnlyList<TypeArgumentSyntax>)[]),
        };

        var applicable = functions[name]
            .Select(callee => Bind(callee, receiver, arguments, writtenTypeArguments, names))
            .Where(bound => bound is not null)
            .Select(bound => bound!.Value)
            .ToList();
        return ArgumentApplicability.Best(
            applicable,
            target => BoundTypes.IsTemplate(target.Function),
            target => target.Function.Parameters.FirstOrDefault()?.IsReceiver == true);
    }

    // The argument each parameter of the callee takes and how well they apply, or null when the call does not bind it.
    private (CallTarget Target, ArgumentMatch Match)? Bind(
        FunctionSyntax callee,
        ExpressionSyntax? receiver,
        IReadOnlyList<ExpressionSyntax> arguments,
        IReadOnlyList<TypeArgumentSyntax> writtenTypeArguments,
        Func<string, NameType?> names)
    {
        var bound = new Dictionary<int, ExpressionSyntax>();
        var firstExplicitParameter = 0;
        if (receiver is not null)
        {
            if (callee.Parameters.FirstOrDefault()?.IsReceiver != true || ValueOf(receiver, names).Type is null)
            {
                return null;
            }

            bound.Add(0, receiver);
            firstExplicitParameter = 1;
        }

        var next = firstExplicitParameter;
        var namedSeen = false;
        foreach (var argument in arguments)
        {
            if (argument is NamedArgumentSyntax named)
            {
                namedSeen = true;
                var namedIndex = callee.Parameters
                    .Select((parameter, index) => (parameter, index))
                    .Where(pair => pair.index >= firstExplicitParameter)
                    .Where(pair => pair.parameter.Name == named.Name)
                    .Select(pair => (int?)pair.index)
                    .SingleOrDefault();
                if (namedIndex is null || !bound.TryAdd(namedIndex.Value, named.Expression))
                {
                    return null;
                }

                continue;
            }

            if (namedSeen)
            {
                return null;
            }

            while (bound.ContainsKey(next))
            {
                next++;
            }

            if (next >= callee.Parameters.Count)
            {
                return null;
            }

            bound.Add(next, argument);
            next++;
        }

        for (var index = firstExplicitParameter; index < callee.Parameters.Count; index++)
        {
            if (!bound.ContainsKey(index) && callee.Parameters[index].DefaultValue.HasNoValue)
            {
                return null;
            }
        }

        Dictionary<string, ClosedTypeReference>? substitutions = null;
        if (callee.TypeParameters.Count != 0 || writtenTypeArguments.Count != 0)
        {
            substitutions = SubstituteTypeParameters(callee, bound, writtenTypeArguments, names);
            if (substitutions is null)
            {
                return null;
            }
        }

        var match = ArgumentMatch.Exact;
        foreach (var (index, value) in bound)
        {
            var parameter = callee.Parameters[index];
            var actual = ValueOf(value, names);
            if (!parameter.IsReceiver && parameter.IsRef != actual.IsRef)
            {
                return null;
            }

            if (actual.Type is null)
            {
                continue;
            }

            var argumentType = Normalize(actual.Type, aliases);
            var parameterType = Normalize(parameter.Type, aliases);
            if (substitutions is { Count: > 0 })
            {
                parameterType = ClosedTypeReference.Parse(parameterType).Substitute(substitutions).CanonicalName;
            }

            var applies = applicability.Match(argumentType, parameterType);
            if (applies == ArgumentMatch.None || ((parameter.IsReceiver || actual.IsRef) && applies != ArgumentMatch.Exact))
            {
                return null;
            }

            if (applies < match)
            {
                match = applies;
            }
        }

        return (new CallTarget(callee, bound.Select(pair => (pair.Key, pair.Value)).ToList()), match);
    }

    // Infers the callee's type parameters from explicit own type arguments and bound arguments, checking their constraints.
    private Dictionary<string, ClosedTypeReference>? SubstituteTypeParameters(
        FunctionSyntax callee,
        IReadOnlyDictionary<int, ExpressionSyntax> bound,
        IReadOnlyList<TypeArgumentSyntax> writtenTypeArguments,
        Func<string, NameType?> names)
    {
        var substitutions = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
        if (writtenTypeArguments.Count != 0)
        {
            var own = callee.TypeParameters.Where(parameter => !parameter.IsInherited).ToList();
            if (writtenTypeArguments.Count != own.Count)
            {
                return null;
            }

            foreach (var (parameter, argument) in own.Zip(writtenTypeArguments))
            {
                if ((argument.Type?.Text ?? argument.Literal) is { } text)
                {
                    substitutions[parameter.Name] = ClosedTypeReference.Parse(Normalize(text, aliases));
                }
            }
        }

        var typeParameterNames = callee.TypeParameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (index, value) in bound)
        {
            if (ValueOf(value, names).Type is not { } type)
            {
                continue;
            }

            var pattern = ClosedTypeReference.Parse(Normalize(callee.Parameters[index].Type, aliases));
            if (!pattern.ContainsAny(typeParameterNames))
            {
                continue;
            }

            var inferred = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
            if (ClosedTypeReference.Unify(pattern, ClosedTypeReference.Parse(Normalize(type, aliases)), typeParameterNames, inferred))
            {
                foreach (var (name, argument) in inferred)
                {
                    substitutions.TryAdd(name, argument);
                }
            }
        }

        foreach (var typeParameter in callee.TypeParameters)
        {
            if (!substitutions.TryGetValue(typeParameter.Name, out var argument))
            {
                continue;
            }

            foreach (var constraint in typeParameter.Constraints)
            {
                if (applicability.Match(argument.CanonicalName, Normalize(constraint, aliases)) != ArgumentMatch.Exact)
                {
                    return null;
                }
            }
        }

        return substitutions;
    }

    // The type of an argument as the sources tell it, null when they do not, and whether it is passed by ref.
    private Value ValueOf(ExpressionSyntax expression, Func<string, NameType?> names)
    {
        switch (expression)
        {
            case NamedArgumentSyntax named:
                return ValueOf(named.Expression, names);
            case RefArgumentSyntax reference:
                return ValueOf(reference.Target, names) with { IsRef = true };
            case IdentifierSyntax identifier:
                var type = names(identifier.Identifier) is { } declared ? declared.Type : globals.GetValueOrDefault(identifier.Identifier);
                return new Value(type == DeclarationSyntax.InferredTypeName ? null : type, false);
            case MemberAccessSyntax member:
                var target = ValueOf(member.Target, names).Type;
                return new Value(
                    target is not null
                    && fields.TryGetValue(Normalize(target, aliases), out var members)
                    && members.TryGetValue(member.Member, out var fieldType)
                        ? fieldType
                        : null,
                    false);
            case IndexExpressionSyntax index:
                return ValueOf(index.Base, names);
            case CastSyntax cast:
                return new Value(cast.Type, false);
            case TransientCaptureExpressionSyntax capture:
                return ValueOf(capture.Expression, names);
            case BoundArgumentsExpressionSyntax bound:
                return ValueOf(bound.Expression, names);
            default:
                return new Value(null, false);
        }
    }

    private sealed record Value(string? Type, bool IsRef);
}
