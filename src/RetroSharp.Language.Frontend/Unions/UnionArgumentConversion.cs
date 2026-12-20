namespace RetroSharp.Language.Frontend;

/// <summary>
/// Converts, before the unions are lowered, an argument for a by-value union parameter that only a union local can
/// hold: a value of a case's type, or a value of the union's type that names no storage, such as the one a helper
/// returns (#3896). It becomes a compiler-owned local of the union's type, declared with the argument as its value
/// before the statement that evaluates the call, and the call passes that local. The declaration converts as any union
/// local's does (<see cref="FixedUnionLowerer"/>), so the helper reads a union built once, whatever it writes
/// afterwards, and is then called or expanded as any call is. The local is stored where
/// every stored argument is (<see cref="ArgumentCapture"/>): in source order after what its statement evaluates before
/// it, at the top of each pass of a <c>while</c> or <c>for</c> condition, before the return of a value helper, under the
/// condition that decides whether the call runs, and in place where a loop evaluates the call after its body. A struct
/// or class value that names no storage, such as a call's, is held in a local of its own type first, since the
/// conversion reads its source once per field.
/// </summary>
internal sealed class UnionArgumentConversion(ProgramSyntax program, NameBinding binding) : ArgumentCapture(program, "$__rs_union_arg_", binding)
{
    private readonly HashSet<string> unions = program.Unions.Select(union => union.Name).ToHashSet(StringComparer.Ordinal);
    private readonly HashSet<string> aggregates = program.Structs.Select(aggregate => aggregate.Name).ToHashSet(StringComparer.Ordinal);

    public static ProgramSyntax Convert(ProgramSyntax program, NameBinding binding) => new UnionArgumentConversion(program, binding).Run();

    // The union lowering erases every function, called or not.
    protected override bool EveryFunction => true;

    protected override ExpressionSyntax Argument(Site site, FunctionCall call, FunctionSyntax? callee, int slot, int position, ExpressionSyntax argument)
    {
        var named = argument as NamedArgumentSyntax;
        var value = named?.Expression ?? argument;
        // A ref parameter takes a ref argument (the bind), which names storage of the union's type or is reported.
        if (callee?.Parameters[slot] is not { } parameter
            || !unions.Contains(parameter.Type)
            || value is RefArgumentSyntax
            || site.TypeOf(value).Type is not { } type
            || (type == parameter.Type && NamesStorage(value)))
        {
            return argument;
        }

        var union = TypeSpelling(parameter.Type);
        var need = type == parameter.Type
            ? $"'{Quote(value)}' in function '{FunctionSpelling}' is a value of the union '{union}' that names no storage, which {Spelling(callee)} parameter {Spelling(parameter)} takes from a union local built before the statement that passes it"
            : $"'{Quote(value)}' in function '{FunctionSpelling}' is converted to the union '{union}' for {Spelling(callee)} parameter {Spelling(parameter)}, which builds the union before the statement that passes it";
        var source = value;
        if (aggregates.Contains(type) && !NamesStorage(value))
        {
            source = site.Store(value, type, need, value, $"'{TypeSpelling(type)}' value held once, which the union '{union}' for {Spelling(callee)} parameter {Spelling(parameter)} is built from");
        }

        var local = site.Store(
            source,
            parameter.Type,
            need,
            value,
            type == parameter.Type
                ? $"union '{union}' for {Spelling(callee)} parameter {Spelling(parameter)}, held once before the call"
                : $"'{TypeSpelling(type)}' converted to the union '{union}' for {Spelling(callee)} parameter {Spelling(parameter)}, built once before the call");
        return named is null ? local : new NamedArgumentSyntax(named.Name, local);
    }

    private static bool NamesStorage(ExpressionSyntax value) => value is IdentifierSyntax or IndexExpressionSyntax or MemberAccessSyntax;
}
