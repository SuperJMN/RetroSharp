namespace RetroSharp.Language.Frontend;

/// <summary>
/// How an argument of a known type applies to its parameter, the one rule every candidate of a call binds by: as it is
/// when it has the parameter's type or implements the parameter's interface, by a
/// conversion at the store when both are scalar or enum types (<see cref="LetTypeInference.IsScalarOrEnumType"/>), unless
/// the argument's is an opaque enum (<see cref="EnumSyntax.IsOpaque"/>), or when
/// it is a case of the parameter's union, and not at all otherwise. The rule judges only types the language knows: a
/// type it does not, such as the resource handle an SDK plugin binds after the language's stages, gets no verdict and
/// applies as it is, as an argument whose type is unknown does. It asks its questions of the types through
/// <typeparamref name="T"/>, which each side answers its own way: the stages that read types by name
/// (<see cref="ArgumentApplicability"/>), the bind by the types it resolved (<see cref="BoundTypes"/>).
/// </summary>
internal abstract class ArgumentTypes<T>
{
    /// <summary>Whether two types are one.</summary>
    protected abstract bool Same(T one, T other);

    /// <summary>Whether the language knows a type: a built-in one, or one the program declares.</summary>
    protected abstract bool Known(T type);

    /// <summary>Whether the parameter's type is an interface that the argument's type (a concrete aggregate, or an interface that composes it) implements.</summary>
    protected abstract bool Implements(T argument, T parameter);

    /// <summary>Whether a type is a built-in scalar or an enum, which a value converts between where it is stored.</summary>
    protected abstract bool IsScalarOrEnum(T type);

    /// <summary>Whether a type is an opaque enum, whose values convert to no other type.</summary>
    protected abstract bool IsOpaque(T type);

    /// <summary>Whether a type is an integer type whose range holds the values.</summary>
    protected abstract bool Holds(T type, long min, long max);

    /// <summary>The case types of a union type; none for any other type.</summary>
    protected abstract IEnumerable<T> CasesOf(T union);

    /// <summary>Whether the argument is a string and the parameter's type a text sink, which takes text (<c>[text_sink]</c>).</summary>
    protected abstract bool TakesText(T argument, T parameter);

    /// <summary>
    /// How an argument of the type applies, when the rule types it from constants whose values it knows
    /// (<paramref name="constant"/>): as it is to every integer parameter whose range holds them (unlike C#, which
    /// prefers the narrower type), so two such candidates tie, and by a conversion to a union one of whose integer cases
    /// holds them, as the union lowering converts it; any other as its type does.
    /// </summary>
    public ArgumentMatch Match(T argument, (long Min, long Max)? constant, T parameter) =>
        constant is (var min, var max) && Holds(parameter, min, max) ? ArgumentMatch.Exact
        : constant is not null && !Same(argument, parameter) && CasesTaking(CasesOf(parameter), argument, constant).Count != 0
            ? ArgumentMatch.Conversion
            : Match(argument, parameter);

    public ArgumentMatch Match(T argument, T parameter) =>
        Same(argument, parameter) || Implements(argument, parameter)
            ? ArgumentMatch.Exact
            : !Known(argument) || !Known(parameter) || IsScalarOrEnum(argument) && IsScalarOrEnum(parameter) && !IsOpaque(argument) || CasesOf(parameter).Any(@case => Same(@case, argument)) || TakesText(argument, parameter)
                ? ArgumentMatch.Conversion
                : ArgumentMatch.None;

    /// <summary>
    /// The cases of a union a value converts to: the one of its type (cases are distinct), or, for a constant whose type
    /// no case has, each integer case whose type holds its values. The union lowering converts by it, and a call binds
    /// by it.
    /// </summary>
    public IReadOnlyList<T> CasesTaking(IEnumerable<T> caseTypes, T value, (long Min, long Max)? constant)
    {
        var types = caseTypes.ToList();
        return types.Any(type => Same(type, value)) || constant is not (var min, var max)
            ? types.Where(type => Same(type, value)).ToList()
            : types.Where(type => Holds(type, min, max)).ToList();
    }

    /// <summary>The values of a value the rule types from constants, null for any other.</summary>
    public static (long Min, long Max)? Constant(ExpressionTypes.TypeResult value) =>
        value is { Min: { } min, Max: { } max } ? (min, max) : null;
}

/// <summary>
/// The rule (<see cref="ArgumentTypes{T}"/>) over a program's or composed sources' types by their names, which the bool
/// conversions and source call resolution (<see cref="SourceCallResolution"/>) read: the enums, union cases, interface
/// conformances and declared types by name, a generic one by its template's name, as Box for Box&lt;Hero&gt;.
/// </summary>
internal sealed class ArgumentApplicability(
    IReadOnlySet<string> enumNames,
    IReadOnlySet<string> opaqueEnums,
    IReadOnlyDictionary<string, (IReadOnlyList<string> TypeParameters, IReadOnlyList<string> CaseTypes)> unions,
    IReadOnlyDictionary<string, IReadOnlyList<string>> interfaces,
    IReadOnlyDictionary<string, IReadOnlyList<string>> conformances,
    IReadOnlySet<string> declaredTypes) : ArgumentTypes<string>
{
    public static ArgumentApplicability Of(ProgramSyntax program) => Of([program]);

    public static ArgumentApplicability Of(IEnumerable<ProgramSyntax> programs, Func<string, string>? normalize = null)
    {
        var list = programs as IReadOnlyList<ProgramSyntax> ?? programs.ToList();
        var norm = normalize ?? (type => type);
        var enums = list
            .SelectMany(program => program.Enums)
            .Select(enumeration => enumeration.Name)
            .ToHashSet(StringComparer.Ordinal);
        var opaque = list
            .SelectMany(program => program.Enums)
            .Where(enumeration => enumeration.IsOpaque)
            .Select(enumeration => enumeration.Name)
            .ToHashSet(StringComparer.Ordinal);
        var unionMap = list
            .SelectMany(program => program.Unions)
            .GroupBy(union => union.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (
                    TypeParameters: (IReadOnlyList<string>)group.First().TypeParameters.Select(parameter => parameter.Name).ToList(),
                    CaseTypes: (IReadOnlyList<string>)group.First().CaseTypes.Select(norm).ToList()),
                StringComparer.Ordinal);
        var interfaceMap = list
            .SelectMany(program => program.Interfaces)
            .GroupBy(contract => contract.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.SelectMany(contract => contract.ComposedInterfaces).Select(norm).Distinct(StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var conformanceMap = list
            .SelectMany(program => program.Structs
                .Select(structure => (structure.Name, Conformances: (IEnumerable<string>)structure.Conformances))
                .Concat(program.Unions.Select(union => (union.Name, Conformances: (IEnumerable<string>)union.Conformances))))
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.SelectMany(entry => entry.Conformances).Select(norm).Distinct(StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var declared = list
            .SelectMany(program => program.Structs.Select(structure => structure.Name)
                .Concat(program.Unions.Select(union => union.Name))
                .Concat(program.Enums.Select(enumeration => enumeration.Name))
                .Concat(program.Interfaces.Select(contract => contract.Name)))
            .ToHashSet(StringComparer.Ordinal);
        return new(enums, opaque, unionMap, interfaceMap, conformanceMap, declared);
    }

    // The rule over names alone, which is all the cases a value converts to ask of its types.
    private static readonly ArgumentApplicability Names = new(
        new HashSet<string>(),
        new HashSet<string>(),
        new Dictionary<string, (IReadOnlyList<string>, IReadOnlyList<string>)>(),
        new Dictionary<string, IReadOnlyList<string>>(),
        new Dictionary<string, IReadOnlyList<string>>(),
        new HashSet<string>());

    /// <summary>The types the language has built in, which it knows wherever they are written.</summary>
    public static readonly IReadOnlySet<string> BuiltInTypes =
        new HashSet<string>(["void", "u8", "i8", "u16", "i16", "bool", "string", "ptr"], StringComparer.Ordinal);

    /// <summary>
    /// Whether the language knows a type by its name: a built-in type, or a struct, union, enum or interface of the
    /// program; a generic one by its template's name, as Box for Box&lt;Hero&gt;.
    /// </summary>
    public bool Declares(string typeName) => BuiltInTypes.Contains(typeName) || declaredTypes.Contains(typeName);

    /// <summary>How an argument of the type the expression type rule gives applies to a parameter of the named type.</summary>
    public ArgumentMatch Match(ExpressionTypes.TypeResult argument, string parameterType) => Match(argument.Type!, Constant(argument), parameterType);

    /// <summary>The cases of a union, by their types' names, a value converts to (<see cref="ArgumentTypes{T}.CasesTaking"/>).</summary>
    public static IReadOnlyList<string> CasesTaking(IEnumerable<string> caseTypes, ExpressionTypes.TypeResult value) =>
        Names.CasesTaking(caseTypes, value.Type!, Constant(value));

    protected override bool Same(string one, string other) => one == other;

    protected override bool Known(string type) => Declares(type.Contains('<') ? ClosedTypeReference.Parse(type).Name : type);

    // An interface parameter accepts a struct, union or interface whose conformances transitively include it
    // (Conformance.Unmet); a store destination in a lowered program is never an interface.
    protected override bool Implements(string argument, string parameter)
    {
        if (!interfaces.ContainsKey(parameter))
        {
            return false;
        }

        var name = ClosedTypeReference.Parse(argument).Name;
        IEnumerable<string>? roots = interfaces.ContainsKey(name)
            ? [name]
            : conformances.GetValueOrDefault(name);
        return Conformance.Unmet(
            roots,
            [parameter],
            contract => interfaces.GetValueOrDefault(contract, []),
            StringComparer.Ordinal) is [];
    }

    protected override bool IsScalarOrEnum(string type) => LetTypeInference.IsScalarOrEnumType(type, enumNames);

    protected override bool IsOpaque(string type) => opaqueEnums.Contains(type);

    protected override bool Holds(string type, long min, long max) => IntegerRange.Holds(type, min, max);

    protected override IEnumerable<string> CasesOf(string union)
    {
        if (unions.Count == 0)
        {
            return [];
        }

        if (!union.Contains('<'))
        {
            return unions.TryGetValue(union, out var direct) && direct.TypeParameters.Count == 0
                ? direct.CaseTypes
                : [];
        }

        var parsed = ClosedTypeReference.Parse(union);
        if (!unions.TryGetValue(parsed.Name, out var declaration)
            || parsed.TypeArguments.Count != declaration.TypeParameters.Count)
        {
            return [];
        }

        var substitutions = declaration.TypeParameters
            .Zip(parsed.TypeArguments)
            .ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
        return declaration.CaseTypes.Select(caseType => ClosedTypeReference.Parse(caseType).Substitute(substitutions).CanonicalName);
    }

    // The lowered program passes a text sink its instance, never text (TextSinkLowerer); source literals have no type here.
    protected override bool TakesText(string argument, string parameter) => false;

    /// <summary>
    /// The best applicable candidates by the one applicability rule: exact matches beat conversions, and among ties of
    /// one receiver kind, a single plain candidate beats generic templates (<see cref="BoundTypes"/>).
    /// </summary>
    public static IReadOnlyList<TCandidate> Best<TCandidate>(
        IReadOnlyList<(TCandidate Candidate, ArgumentMatch Match)> applicable,
        Func<TCandidate, bool> isTemplate,
        Func<TCandidate, bool> takesReceiver)
    {
        var hasExact = false;
        for (var i = 0; i < applicable.Count; i++)
        {
            if (applicable[i].Match == ArgumentMatch.Exact)
            {
                hasExact = true;
                break;
            }
        }

        var tied = new List<TCandidate>(applicable.Count);
        TCandidate? onlyPlain = default;
        var plainCount = 0;
        for (var i = 0; i < applicable.Count; i++)
        {
            var (candidate, match) = applicable[i];
            if (hasExact && match != ArgumentMatch.Exact)
            {
                continue;
            }

            tied.Add(candidate);
            if (!isTemplate(candidate))
            {
                onlyPlain = candidate;
                plainCount++;
            }
        }

        if (plainCount == 1)
        {
            var receiver = takesReceiver(onlyPlain!);
            var sameKind = true;
            for (var i = 0; i < tied.Count; i++)
            {
                if (takesReceiver(tied[i]) != receiver)
                {
                    sameKind = false;
                    break;
                }
            }

            if (sameKind)
            {
                return [onlyPlain!];
            }
        }

        return tied;
    }

    /// <summary>A function without a receiver as a candidate of a call: a type's static method, or a global helper.</summary>
    public static string HelperCandidate(string loweredName, StaticMethodSpellings spellings) =>
        spellings.Of(loweredName) is { } method
            ? CallMessages.StaticMethod(method.ToString())
            : CallMessages.GlobalHelper(spellings.Spell(loweredName));
}

internal enum ArgumentMatch
{
    None,
    Conversion,
    Exact,
}
