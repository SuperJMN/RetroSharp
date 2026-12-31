using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The values an integer expression is proved to stay within by what a reader sees where it stands, in its own function
/// (#3025): a constant; a name a scope narrowed, as a loop variable over a constant range or a range check in an
/// enclosing if does (<see cref="TypeScope.Narrow"/>); a mask by a constant (<see cref="ExpressionTypes.MaskRange"/>);
/// or a modulo by a positive constant, whose remainder takes the dividend's sign when the operation computes as signed.
/// Nothing else proves a range: what another function returns, or arithmetic over proved values, does not.
/// </summary>
internal sealed class ProvenRange(ExpressionTypes types, IEnumerable<EnumSyntax> enums, TypeScope globals, FunctionEffects effects)
{
    /// <summary>The proved range, or null when nothing proves one.</summary>
    public (long Min, long Max)? Of(ExpressionSyntax value, NameTypes scope) => value switch
    {
        _ when Constant(value, scope) is { } constant => (constant, constant),
        IdentifierSyntax name => scope.RangeOf(name.Identifier),
        BinaryExpressionSyntax { Operator.Symbol: "&" } mask =>
            ExpressionTypes.MaskRange(mask, operand => Constant(operand, scope), operand => Of(operand, scope) ?? TypeRange(operand, scope)),
        BinaryExpressionSyntax { Operator.Symbol: "%" } modulo when Constant(modulo.Right, scope) is { } divisor && divisor > 0 =>
            // The one type rule decides whether the operation computes as signed, as OperandTypes.IsSignedArithmetic does.
            types.Of(modulo, scope).Type switch
            {
                "i8" or "i16" => (-(divisor - 1), divisor - 1),
                "u8" or "u16" => (0, divisor - 1),
                _ => null,
            },
        _ => null,
    };

    /// <summary>
    /// The variables of <paramref name="function"/> that another name or a call may write (a <c>ref</c> parameter or a
    /// variable taken by <c>ref</c> anywhere in its body): no check narrows them. <see cref="Walk"/> also adds each
    /// <c>ref</c> local as it walks its declaration.
    /// </summary>
    public static HashSet<string> Aliases(FunctionSyntax function)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        aliases.UnionWith(function.Parameters.Where(parameter => parameter.IsRef).Select(parameter => parameter.Name));
        aliases.UnionWith(FunctionEffects.OfNoFunction.AccessOf(function.Block).Referenced);
        return aliases;
    }

    /// <summary>
    /// Walks <paramref name="function"/>'s statements in execution order with the scopes, declarations, <c>ref</c>
    /// aliases and narrowings <see cref="Of"/> reads (<c>if</c> checks, counted <c>for</c> loops and range <c>for</c>
    /// loops), calling <paramref name="visit"/> on each statement in the <paramref name="view"/> of its scope.
    /// </summary>
    public void Walk(FunctionSyntax function, Func<TypeScope, NameTypes> view, Action<StatementSyntax, NameTypes> visit)
    {
        var scope = globals.CreateChild();
        foreach (var parameter in function.Parameters)
        {
            scope.Declare(parameter.Name, parameter.Type);
        }

        WalkBlock(function.Block, scope, Aliases(function), view, visit);
    }

    /// <summary>
    /// Walks <paramref name="block"/> from an already-seeded function <paramref name="scope"/> and
    /// <paramref name="aliases"/>, calling <paramref name="visit"/> on each statement in its <see cref="TypeScope"/>.
    /// </summary>
    public void Walk(BlockSyntax block, TypeScope scope, HashSet<string> aliases, Action<StatementSyntax, TypeScope> visit) =>
        WalkBlock(block, scope, aliases, static s => s, (statement, seen) => visit(statement, (TypeScope)seen));

    private void WalkBlock(
        BlockSyntax block,
        TypeScope scope,
        HashSet<string> aliases,
        Func<TypeScope, NameTypes> view,
        Action<StatementSyntax, NameTypes> visit)
    {
        foreach (var statement in block.Statements)
        {
            WalkStatement(statement, scope, aliases, view, visit);
        }
    }

    private void WalkStatement(
        StatementSyntax statement,
        TypeScope scope,
        HashSet<string> aliases,
        Func<TypeScope, NameTypes> view,
        Action<StatementSyntax, NameTypes> visit)
    {
        var seen = view(scope);
        switch (statement)
        {
            case BlockSyntax nested:
                WalkBlock(nested, scope.CreateChild(), aliases, view, visit);
                break;
            case ConstDeclarationSyntax constant:
                visit(constant, seen);
                types.DeclareConstant(scope, constant);
                break;
            case DeclarationSyntax declaration:
                visit(declaration, seen);
                if (declaration.IsRefLocal)
                {
                    aliases.Add(declaration.Name);
                }

                var declaredType = declaration.Type == DeclarationSyntax.InferredTypeName
                    ? (declaration.Initialization.HasValue ? types.Of(declaration.Initialization.Value, seen).DeclaredType : null)
                      ?? DeclarationSyntax.InferredTypeName
                    : declaration.Type;
                scope.Declare(declaration.Name, declaredType);
                break;
            case IfElseSyntax conditional:
                {
                    visit(conditional, seen);
                    var thenScope = scope.CreateChild();
                    NarrowByChecks(conditional, seen, scope, thenScope, aliases);
                    WalkBlock(conditional.ThenBlock, thenScope, aliases, view, visit);
                    conditional.ElseBlock.Execute(block => WalkBlock(block, scope.CreateChild(), aliases, view, visit));
                    break;
                }
            case WhileSyntax loop:
                visit(loop, seen);
                WalkBlock(loop.Body, scope.CreateChild(), aliases, view, visit);
                break;
            case DoWhileSyntax loop:
                WalkBlock(loop.Body, scope.CreateChild(), aliases, view, visit);
                visit(loop, seen);
                break;
            case ForSyntax loop:
                {
                    var loopScope = scope.CreateChild();
                    loop.Initializer.Execute(value => WalkStatement(value, loopScope, aliases, view, visit));
                    visit(loop, view(loopScope));
                    var bodyScope = loopScope.CreateChild();
                    NarrowCounter(loop, loopScope, bodyScope);
                    WalkBlock(loop.Body, bodyScope, aliases, view, visit);
                    break;
                }
            case RangeForSyntax { Type: "bool" } loop:
                {
                    visit(loop, seen);
                    var loopScope = scope.CreateChild();
                    loopScope.Declare(loop.Identifier, loop.Type);
                    WalkBlock(loop.Body, loopScope, aliases, view, visit);
                    break;
                }
            case RangeForSyntax loop:
                visit(loop, seen);

                // Walked as the for it is sugar for, so its start is judged and its counter narrowed identically.
                WalkStatement(RangeForLowerer.Lower(loop), scope, aliases, view, visit);
                break;
            case SwitchSyntax switchSyntax:
                visit(switchSyntax, seen);
                foreach (var item in switchSyntax.Cases)
                {
                    WalkBlock(item.Block, scope.CreateCase(item.Patterns), aliases, view, visit);
                }

                switchSyntax.DefaultBlock.Execute(block => WalkBlock(block, scope.CreateChild(), aliases, view, visit));
                break;
            default:
                visit(statement, seen);
                break;
        }
    }

    // The then-block of an if knows each name its condition compares with a constant, alone or among the operands of
    // &&: a stable name, a parameter or a local of the function that nothing else names (not in aliases) and that
    // neither the condition nor the block writes, as Kotlin's smart casts require. A comparison counts only when the
    // constant is inside the name's type and it compares with the name's own signedness, as the targets lower it
    // (OperandTypes), or tests a signed operand's sign before it meets a u16 (SignedWordOperand), so its values are
    // exactly what it reads as.
    private void NarrowByChecks(IfElseSyntax conditional, NameTypes scope, TypeScope names, TypeScope thenScope, IReadOnlySet<string> aliases)
    {
        foreach (var comparison in Conjuncts(conditional.Condition).OfType<BinaryExpressionSyntax>())
        {
            if (Check(comparison, scope, names, aliases) is not var (name, op, constant, folded)
                || Writes(conditional.Condition, name)
                || Writes(conditional.ThenBlock, name)
                || names.TypeOf(name) is not { Error: null, Type: { } type }
                || !IntegerRange.TryGet(type, out var min, out var max)
                || constant < min
                || constant > max
                || types.Of(folded.Left, scope).Error is not null
                || types.Of(folded.Right, scope).Error is not null
                || (new OperandTypes(leaf => types.Of(leaf, scope).Type, _ => { }, enums) is var operands
                    && operands.SignedWordOperand(folded) is null
                    && operands.IsSignedComparison(folded) != min < 0))
            {
                continue;
            }

            (long From, long To) range = op switch
            {
                "<" => ((long)min, constant - 1L),
                "<=" => ((long)min, (long)constant),
                ">" => (constant + 1L, (long)max),
                ">=" => ((long)constant, (long)max),
                _ => ((long)constant, (long)constant),
            };
            thenScope.Narrow(name, range.From, range.To);
        }
    }

    // A loop that counts with constants and whose body never writes its variable sees it from its start to its last
    // value, unless a step past the last value would wrap within the variable's type and count again.
    private void NarrowCounter(ForSyntax loop, TypeScope loopScope, TypeScope bodyScope)
    {
        if (CountedLoop.Of(loop, expression => Constant(expression, loopScope)) is { Iterations: > 0 } counted
            && !Writes(loop.Body, counted.Name)
            && loopScope.TypeOf(counted.Name) is { Error: null, Type: { } type }
            && IntegerRange.TryGet(type, out var min, out var max)
            && counted.Start >= min
            && (long)counted.Last + counted.Step <= max)
        {
            bodyScope.Narrow(counted.Name, counted.Start, counted.Last);
        }
    }

    // Whether the node writes a parameter or a local of its function, by the program's fact: a call writes such a name
    // when its function writes the parameter that takes it as its receiver or by ref.
    private bool Writes(ISyntax node, string name) => effects.AccessOf(node).MayWrite(name);

    /// <summary>
    /// Whether the expression is a constant the store checks' scope reads (an enum member and a const array's element at a
    /// constant index included), or is made of named constants whose values could not be computed, literals, sizeof,
    /// offsetof, countof, and casts, operations and choices over them. The constant rules judge such a value, by its value
    /// or by the error that says why it has none.
    /// </summary>
    public static bool IsConstant(ExpressionSyntax value, ConstantNames scope) => value switch
    {
        _ when ConstantEvaluator.ValueOf(value, scope) is not null => true,
        ConstantSyntax or SizeOfSyntax or OffsetOfSyntax or CountOfSyntax => true,
        IdentifierSyntax or MemberAccessSyntax when scope.IsConstant(value) => true,
        CastSyntax cast => IsConstant(cast.Expression, scope),
        UnaryExpressionSyntax unary => IsConstant(unary.Operand, scope),
        BinaryExpressionSyntax binary => IsConstant(binary.Left, scope) && IsConstant(binary.Right, scope),
        ConditionalExpressionSyntax conditional => IsConstant(conditional.Condition, scope)
                                                   && IsConstant(conditional.WhenTrue, scope)
                                                   && IsConstant(conditional.WhenFalse, scope),
        _ => false,
    };

    /// <summary>The value of a constant that keeps its type, as the store checks read one; null for any other expression.</summary>
    public static int? Constant(ExpressionSyntax value, ConstantNames scope) =>
        ConstantEvaluator.KnownInteger(value, scope);

    // Every value of the expression's integer type; null for another type.
    private (long Min, long Max)? TypeRange(ExpressionSyntax value, NameTypes scope) =>
        types.Of(value, scope).Type is { } type && IntegerRange.TryGet(type, out var min, out var max) ? (min, max) : null;

    // The operands of a condition's &&, or the condition itself.
    private static IEnumerable<ExpressionSyntax> Conjuncts(ExpressionSyntax condition) => condition is BinaryExpressionSyntax { Operator.Symbol: "&&" } both
        ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
        : [condition];

    // A comparison of a stable name with a constant, read with the name on the left, and the comparison as the target
    // compares it, its constant folded to the literal the target reads; null for any other.
    private (string Name, string Operator, int Constant, BinaryExpressionSyntax Folded)? Check(BinaryExpressionSyntax comparison, NameTypes scope, TypeScope names, IReadOnlySet<string> aliases)
    {
        if (comparison.Operator.Symbol is not ("<" or "<=" or ">" or ">=" or "=="))
        {
            return null;
        }

        return (comparison.Left, comparison.Right) switch
        {
            (IdentifierSyntax name, var other) when IsStable(name, scope, names, aliases) && Constant(other, scope) is { } constant =>
                (name.Identifier, comparison.Operator.Symbol, constant, new BinaryExpressionSyntax(name, Folded(other), comparison.Operator)),
            (var other, IdentifierSyntax name) when IsStable(name, scope, names, aliases) && Constant(other, scope) is { } constant =>
                (name.Identifier, Mirrored(comparison.Operator.Symbol), constant, new BinaryExpressionSyntax(Folded(other), name, comparison.Operator)),
            _ => null,
        };

        ExpressionSyntax Folded(ExpressionSyntax constant) => ConstantEvaluator.ValueOf(constant, scope)!.Written(constant);

        static string Mirrored(string op) => op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };
    }

    // A parameter or a local of the function, not a global (a call may write it), a constant or another name for storage.
    private bool IsStable(IdentifierSyntax name, NameTypes scope, TypeScope names, IReadOnlySet<string> aliases) =>
        names.Owner(name.Identifier) is { } owner && owner != globals && !scope.IsConstant(name) && !aliases.Contains(name.Identifier);
}
