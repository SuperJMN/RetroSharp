using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static partial class ConstantFolder
{
    // A call whose value is a constant is that constant, at the type the call has (#2879). The call the fold rebuilds from
    // the one written keeps its origin (ParameterSubstitution.RecordOrigin).
    private static ExpressionSyntax FoldCall(FunctionCall call, FunctionCall written, FoldCalls calls)
    {
        ParameterSubstitution.RecordOrigin(calls.Origins, written, call);
        return calls.Values?.ValueOf(call) ?? call;
    }

    // What the fold does with the calls it meets: their values, when it folds calls to constants, and their origins, when a
    // copy of a body hands them back. Either is optional.
    private readonly record struct FoldCalls(CallFolding? Values, IDictionary<FunctionCall, FunctionCall>? Origins);

    /// <summary>
    /// The value of a call whose callee returns one expression, when that expression, with the call's constant arguments
    /// in place of their parameters, folds to a constant in the callee's own scope, as SCCP gives after inlining. Each
    /// argument it no longer evaluates must be free of effects. A call does not become a constant expression: a
    /// <c>const</c> initializer, a static field's start value and an array length fold without this context.
    /// </summary>
    private sealed class CallFolding(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        IReadOnlySet<string> enums,
        Func<string, string?> enumStorage,
        FoldLeaves constants)
    {
        // The callees being folded: recursion reaches the fold, and the language rules reject it later.
        private readonly HashSet<string> folding = new(StringComparer.Ordinal);

        private readonly FunctionEffects effects = ProgramEffects.Of(functions, enums);

        // A specialization of the unfolded definition has no source site: only typed constants
        // are substituted. Each nonconstant, effect-free argument leaves its parameter in place.
        private sealed record Slot(string Parameter, ConstantValue Value, Slot? Previous);
        private readonly CallExpansions<(FunctionSyntax, Slot?), (string? Integer, int Value)?> returns = new();

        public ExpressionSyntax? ValueOf(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var callee)
                || InlineValueStatementContract.SingleReturnExpression(callee) is not { } returned
                || (IntegerTypeOf(callee.Type) is null && callee.Type != ConstantValue.BoolType)
                || ParameterSubstitution.TryBindParameters(callee, call, out _) is not { } bound
                // A by-value parameter assigned in the expression needs a local
                // even when its initial value happens to be a literal.
                || effects.Of(callee).Written.Count != 0)
            {
                return null;
            }

            if (!folding.Add(callee.Name))
            {
                returns.DiscardActive();
                return null;
            }

            try
            {
                var substitutions = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
                Slot? slots = null;
                foreach (var parameter in callee.Parameters)
                {
                    var argument = bound[parameter.Name];
                    // An argument outside its parameter's type is refused before the fold (RS1134).
                    if (ConstantEvaluator.ValueOf(argument, ConstantNames.None) is { Number: not null } constant)
                    {
                        substitutions[parameter.Name] = argument;
                        slots = new Slot(parameter.Name, constant, slots);
                    }
                    else if (!effects.WritesNothing(argument))
                    {
                        return null;
                    }
                }

                return Written(returns.At((callee, slots), () => Value(callee, returned, substitutions)), call);
            }
            finally
            {
                folding.Remove(callee.Name);
            }
        }

        // An integer value keeps the call's integer type, as a cast; a bool is the untyped literal its constant folds to.
        private static ExpressionSyntax? Written((string? Integer, int Value)? value, FunctionCall call) => value switch
        {
            null => null,
            { Integer: { } integer, Value: var result } => new CastSyntax(integer, new ConstantSyntax(Invariant(result))) { FoldedFrom = call },
            { Value: var result } => new ConstantSyntax(Invariant(result)) { FoldedFrom = call },
        };

        // The constant the callee's return expression folds to with the arguments in place, with the integer type it
        // has; null when it folds to none.
        private (string? Integer, int Value)? Value(FunctionSyntax callee, ExpressionSyntax returned, Dictionary<string, ExpressionSyntax> substitutions)
        {
            // The arm a ?: of the callee's constants selects is its value, as after inlining: the callee's own body
            // keeps both arms, where the validator reports an error in either.
            var folded = Selected(SelectConstantArms(FoldExpression(
                constants.Spellings?.Spell(callee.Name) ?? callee.Name,
                ParameterSubstitution.Substitute(returned, substitutions, origins: null, ConstantNames.None),
                constants.InFunction(),
                new FoldCalls(this, null))));
            // The callee's return is already converted to its type (LetTypeInference), so the value is one of it.
            var integer = IntegerTypeOf(callee.Type);
            return ConstantEvaluator.ValueOf(folded, ConstantNames.None) is { Wraps: ConstantWrap.None, Number: { } result }
                   && (integer is null || ConstantEvaluator.Fits(result, integer))
                ? (integer, result)
                : null;
        }

        // The returned ?: whose condition is a literal is the arm it selects, in the callee's type: the call's value takes
        // that type whatever the arm's, as does the conversion to it that may wrap the ?:. ConstantArmSelection keeps an
        // arm whose type the selection may not have, which only an operation over it could tell.
        private static ExpressionSyntax Selected(ExpressionSyntax value) => value switch
        {
            ConditionalExpressionSyntax conditional when TryReadLiteral(conditional.Condition, out var condition) =>
                Selected(condition != 0 ? conditional.WhenTrue : conditional.WhenFalse),
            CastSyntax cast when Selected(cast.Expression) is var operand && !ReferenceEquals(operand, cast.Expression) =>
                cast.With(operand),
            _ => value,
        };

        // The integer type a value of the type computes in: its own, or for an enum the one that stores it, as its
        // members compute in; null for a bool or any other type.
        private string? IntegerTypeOf(string type) =>
            ConstantEvaluator.IsIntegerType(type) ? type : enumStorage(type);

    }
}
