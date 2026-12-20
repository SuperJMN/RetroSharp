using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal sealed record FixedAggregateParameterMutation(
    FunctionSyntax Function,
    int ParameterIndex,
    string Site,
    SourceSpan SiteSpan);

/// <summary>
/// The aggregate and array parameters each function writes, and a parameter of any type but a scalar that a call it makes
/// writes, each with the site that writes it, worded for a diagnostic: a by-value scalar is the body's own copy, which
/// any write may change (#4663). What a function writes is its fact (<see cref="FunctionEffects"/>);
/// this only chooses the parameters and words the sites.
/// </summary>
internal static class FixedAggregateMutationClassifier
{
    /// <summary>
    /// The parameters a compiled program's functions write, where every call names one function. A site names the helper
    /// it calls, its parameters and the variables it writes as their authors spell them.
    /// </summary>
    public static IReadOnlyList<FixedAggregateParameterMutation> Analyze(ProgramSyntax program, StaticMethodSpellings spellings) =>
        Mutations([program], ProgramEffects.Of(program), spellings);

    /// <summary>The parameters the functions of composed sources write before they are lowered.</summary>
    public static IReadOnlyList<FixedAggregateParameterMutation> Analyze(IReadOnlyList<ProgramSyntax> programs)
    {
        var calls = new SourceCallResolution(programs);
        var effects = ProgramEffects.Of(
            new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal),
            programs.SelectMany(program => program.Enums).Select(enumeration => enumeration.Name),
            calls: calls.Of);
        return Mutations(programs, effects, spellings: null);
    }

    private static IReadOnlyList<FixedAggregateParameterMutation> Mutations(
        IReadOnlyList<ProgramSyntax> programs,
        FunctionEffects effects,
        StaticMethodSpellings? spellings)
    {
        Func<string, string> spell = name => spellings?.Spell(name) ?? name;
        Func<string, string> variable = name => spellings?.Variable(name) ?? name;
        var aggregates = programs
            .SelectMany(program => program.Structs)
            .Select(structure => structure.Name)
            .ToHashSet(StringComparer.Ordinal);
        var aliases = SourceCallResolution.Aliases(programs);
        return programs
            .SelectMany(program => program.Functions.SelectMany(function => Sites(effects.Of(function))
                .Where(write => function.Parameters[write.Key] is var parameter
                                && SourceCallResolution.Normalize(parameter.Type, aliases) is var type
                                && (parameter.ArrayLength.HasValue
                                    || aggregates.Contains(type)
                                    || write.Value.Callee is not null && !effects.IsScalar(type)))
                .OrderBy(write => write.Key)
                .Select(write => new FixedAggregateParameterMutation(
                    function,
                    write.Key,
                    Describe(write.Value, spell, variable),
                    write.Value.Site.Span))))
            .ToArray();
    }

    // Each parameter's first write, else the first call it is passed on to by ref: a read-only parameter is no ref argument.
    private static IEnumerable<KeyValuePair<int, ParameterWrite>> Sites(FunctionAccess fact) =>
        fact.Written.Concat(fact.Forwarded.Where(forward => !fact.Written.ContainsKey(forward.Key)));

    // A site as its author spells it, each function by the name spell gives it and each variable by variable's.
    private static string Describe(ParameterWrite write, Func<string, string> spell, Func<string, string> variable) => write switch
    {
        { Callee: { } callee } when callee.Parameters[write.Slot] is var parameter => parameter.IsReceiver
            ? $"mutating receiver call '{spell(callee.Name)}'"
            : parameter.IsRef
                ? $"ref forwarding to helper '{spell(callee.Name)}' parameter '{variable(parameter.Name)}'"
                : $"call to mutating helper '{spell(callee.Name)}' parameter '{variable(parameter.Name)}'",
        { Site: AssignmentSyntax assignment } => assignment.OperatorSymbol == "="
            ? $"direct member assignment '{Describe(assignment.Left, variable)}'"
            : $"compound member assignment '{Describe(assignment.Left, variable)} {assignment.OperatorSymbol}'",
        { Site: PostfixMutationSyntax postfix } => $"postfix member mutation '{Describe(postfix.Target, variable)}{postfix.OperatorSymbol}'",
        { Site: FunctionCall call } => $"ref argument of '{spell(call.Name)}'",
        { Site: QualifiedCallSyntax call } => $"ref argument of '{call.Method}'",
        _ => throw new InternalCompilerError($"A parameter is written at a {write.Site.GetType().Name}, which writes none."),
    };

    private static string Describe(LValue value, Func<string, string> variable) => value switch
    {
        IdentifierLValue identifier => variable(identifier.Identifier),
        MemberAccessLValue member => Describe(member.MemberAccess, variable),
        IndexLValue index => $"{Describe(index.Base, variable)}[...]",
        _ => "aggregate member",
    };

    private static string Describe(ExpressionSyntax expression, Func<string, string> variable) => expression switch
    {
        IdentifierSyntax identifier => variable(identifier.Identifier),
        MemberAccessSyntax member => $"{Describe(member.Target, variable)}.{member.Member}",
        IndexExpressionSyntax index => $"{Describe(index.Base, variable)}[...]",
        _ => "aggregate",
    };
}
