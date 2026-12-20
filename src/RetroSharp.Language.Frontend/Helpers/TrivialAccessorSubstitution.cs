namespace RetroSharp.Language.Frontend;

/// <summary>
/// Replaces each call of a trivial word accessor with the operand it returns, so that the targets
/// see that operand where the call was. A trivial word accessor is a value helper, marked pure or
/// not, that returns <c>i16</c> or <c>u16</c> and whose one return expression is a field path of the
/// same type: one read through a field of one of its aggregate parameters, as <c>i16 HitLeft() => x;</c>
/// through a receiver, a closed generic or a static interface requirement, or a static field
/// (<c>Shared.word</c>) or a field of one. An accessor whose value is another's call is that one's
/// path. An accessor that returns a constant, such as <c>pure i16 HitWidth() => 8;</c>, is its
/// constant already: the fold gives every call whose value is a constant that value
/// (<see cref="ConstantFolder.Fold"/>).
/// </summary>
/// <remarks>
/// <para>
/// A target expands a value helper at its call, but it classifies a word operand before it expands
/// it, so a call it would read as a field or a constant went through the word scratch first:
/// comparing or adding <c>actor.HitLeft()</c> cost more than <c>actor.x</c>. Substituting before
/// the targets makes the two the same program.
/// </para>
/// <para>
/// The substitution keeps what the call meant. The result is the expression the targets would
/// have expanded (the helper's argument binding and substitution), and it is accepted only when it
/// is still a field path, with a constant or a named index, so nothing is evaluated more or fewer
/// times nor in another order. The call had the helper's declared word width, which the targets use
/// to choose a word or byte operation: a field path is accepted only when its declared type is the
/// helper's. Byte and bool helpers are left alone: the targets already read them where they are used.
/// </para>
/// <para>
/// A field path must start at one of the helper's parameters or at a static field, and index its
/// arrays only with constants or the helper's parameters, so that the substitution only puts the
/// caller's own arguments where the parameters were. A path that named a global from the helper's
/// body, as its root or as an index, would be written at the call site before helper locals are
/// freshened, where a local or a parameter of the same name could capture it; a static field's name,
/// <c>Class::field</c>, is one no source declaration has, so nothing captures it.
/// </para>
/// </remarks>
internal sealed class TrivialAccessorSubstitution : SyntaxRewriter
{
    private readonly IReadOnlyDictionary<string, FunctionSyntax> accessors;
    private readonly ProgramTypes types;
    private readonly ProgramFunctions functions;

    private TrivialAccessorSubstitution(IReadOnlyDictionary<string, FunctionSyntax> accessors, ProgramTypes types, ProgramFunctions functions)
    {
        this.accessors = accessors;
        this.types = types;
        this.functions = functions;
    }

    public static ProgramSyntax Substitute(ProgramSyntax program)
    {
        // Each pass makes an accessor whose value is another's call that one's path, so the next pass finds it; a
        // chain is as long as the helpers that make it, and the pass that finds no new accessor ends it.
        var types = new ProgramTypes(program);
        var found = 0;
        while (true)
        {
            var accessors = program.Functions
                .Where(function => IsTrivialWordAccessor(function, types))
                .GroupBy(function => function.Name, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            if (accessors.Count == found)
            {
                return program;
            }

            found = accessors.Count;
            program = (ProgramSyntax)new TrivialAccessorSubstitution(accessors, types, ProgramFunctions.Of(program)).Rewrite(program);
        }
    }

    protected override ExpressionStatementSyntax RewriteExpressionStatement(ExpressionStatementSyntax node)
    {
        // A call written as a statement stays a call: only its arguments are rewritten.
        if (node.Expression is FunctionCall call)
        {
            var rewritten = RewriteFunctionCall(call);
            return ReferenceEquals(rewritten, call) ? node : new ExpressionStatementSyntax(rewritten);
        }

        return base.RewriteExpressionStatement(node);
    }

    protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
    {
        var call = RewriteFunctionCall(node);
        if (!accessors.TryGetValue(call.Name, out var accessor) ||
            call.Parameters.Any(argument => argument is RefArgumentSyntax or NamedArgumentSyntax))
        {
            return call;
        }

        var expanded = CallExpansion.ExpandValue(accessor, call, functions);
        return IsFieldPath(expanded, types.IsStaticField) ? expanded : call;
    }

    private static bool IsTrivialWordAccessor(FunctionSyntax function, ProgramTypes types)
    {
        if (function.IsExtern || function.TypeParameters.Count != 0 ||
            function.Parameters.Any(parameter => parameter.IsRef || parameter.DefaultValue.HasValue) ||
            InlineValueStatementContract.SingleReturnExpression(function) is not { } returned)
        {
            return false;
        }

        var type = function.Type;
        if (type is not ("i16" or "u16"))
        {
            return false;
        }

        return IsFieldPath(returned, types.IsStaticField) &&
               IndexNames(returned).All(name => function.Parameters.Any(parameter => parameter.Name == name)) &&
               types.TryPathType(returned, function.Parameters, out var pathType) && pathType == type;
    }

    // The names a path indexes its arrays with. In the helper's body each must be one of its
    // parameters, like the path's root, so that the call site receives only the caller's arguments:
    // a free name such as a global would be captured there by a local or parameter of the same name.
    private static IEnumerable<string> IndexNames(ExpressionSyntax path) => path switch
    {
        MemberAccessSyntax member => IndexNames(member.Target),
        IndexExpressionSyntax { Index: IdentifierSyntax index } => [index.Identifier],
        _ => [],
    };

    // A storage path that a target reads in place: a field of a path, an element of an array path at a
    // constant or named index, or a static field. Another bare name is not one: a parameter's root would
    // be the whole path.
    private static bool IsFieldPath(ExpressionSyntax expression, Func<string, bool> isStaticField) => expression switch
    {
        MemberAccessSyntax member => IsPathTarget(member.Target, isStaticField),
        IndexExpressionSyntax index => IsElementIndex(index.Index),
        IdentifierSyntax identifier => isStaticField(identifier.Identifier),
        _ => false,
    };

    private static bool IsPathTarget(ExpressionSyntax expression, Func<string, bool> isStaticField) =>
        expression is IdentifierSyntax { Identifier: not ("true" or "false") } || IsFieldPath(expression, isStaticField);

    private static bool IsElementIndex(ExpressionSyntax index) =>
        index is ConstantSyntax or IdentifierSyntax { Identifier: not ("true" or "false") };

    /// <summary>
    /// The declared types a helper's field path reads, from its parameters and the aggregates, of a program whose aliases
    /// are resolved already (<see cref="TypeAliasResolver"/>), so each is the type it names.
    /// </summary>
    private sealed class ProgramTypes
    {
        private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> fields;
        private readonly IReadOnlyDictionary<string, string> statics;

        public ProgramTypes(ProgramSyntax program)
        {
            statics = StaticFieldStorage.Placed(program).ToDictionary(field => field.Name, field => field.Type, StringComparer.Ordinal);
            fields = program.Structs
                .GroupBy(aggregate => aggregate.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyDictionary<string, string>)group.First().Fields
                        .GroupBy(field => field.Name, StringComparer.Ordinal)
                        .ToDictionary(field => field.Key, field => field.First().Type, StringComparer.Ordinal),
                    StringComparer.Ordinal);
        }

        public bool IsStaticField(string name) => statics.ContainsKey(name);

        // The type of a field path read through at least one field of an aggregate parameter, or from a
        // static field. A path rooted anywhere else is not one, and a bare parameter takes its argument's
        // type, which is unknown here.
        public bool TryPathType(ExpressionSyntax path, IEnumerable<ParameterSyntax> parameters, out string type)
        {
            type = string.Empty;
            var segments = new List<string>();
            if (!TrySegments(path, segments))
            {
                return false;
            }

            var root = segments[0];
            string current;
            if (statics.TryGetValue(root, out var declared))
            {
                current = declared;
            }
            else if (parameters.FirstOrDefault(candidate => candidate.Name == root) is { } parameter && segments.Count >= 2)
            {
                current = parameter.Type;
            }
            else
            {
                return false;
            }

            foreach (var segment in segments.Skip(1))
            {
                if (!fields.TryGetValue(current, out var members) || !members.TryGetValue(segment, out var member))
                {
                    return false;
                }

                current = member;
            }

            type = current;
            return true;
        }

        // The names along a path, with an array element standing for its array's element type.
        private static bool TrySegments(ExpressionSyntax path, List<string> segments)
        {
            switch (path)
            {
                case IdentifierSyntax identifier:
                    segments.Add(identifier.Identifier);
                    return true;
                case MemberAccessSyntax member when TrySegments(member.Target, segments):
                    segments.Add(member.Member);
                    return true;
                case IndexExpressionSyntax index:
                    return TrySegments(index.Base, segments);
                default:
                    return false;
            }
        }
    }
}
