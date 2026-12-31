using System.Globalization;
using System.Text;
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

        // The value of each call already folded, by its callee and its constant arguments as written, which every call
        // written the same shares; null for a call with no value. A library's helpers call each other with the same
        // constants many times over, and each call would fold its callees' calls again.
        private readonly Dictionary<string, (string? Integer, int Value)?> values = new(StringComparer.Ordinal);

        // Whether a fold met a callee already being folded since this was last cleared: what it gave holds only under
        // the callees being folded then, so no other call shares it.
        private bool metRecursion;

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
                metRecursion = true;
                return null;
            }

            try
            {
                var substitutions = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
                var key = new StringBuilder(callee.Name);
                var shared = true;
                foreach (var parameter in callee.Parameters)
                {
                    var argument = bound[parameter.Name];
                    key.Append('|');
                    // An argument outside its parameter's type is refused before the fold (RS1134).
                    if (ConstantEvaluator.ValueOf(argument, ConstantNames.None)?.Number is not null)
                    {
                        substitutions[parameter.Name] = argument;
                        shared = shared && Spell(argument, key);
                    }
                    else if (!effects.WritesNothing(argument))
                    {
                        return null;
                    }
                }

                if (shared && values.TryGetValue(key.ToString(), out var known))
                {
                    return Written(known, call);
                }

                var metOutside = metRecursion;
                metRecursion = false;
                var value = Value(callee, returned, substitutions);
                if (shared && !metRecursion)
                {
                    values[key.ToString()] = value;
                }

                metRecursion |= metOutside;
                return Written(value, call);
            }
            finally
            {
                folding.Remove(callee.Name);
            }
        }

        // A constant argument as the key of a shared value writes it: a literal under its casts and signs. Any other
        // constant expression is not written, and its call folds on its own.
        private static bool Spell(ExpressionSyntax argument, StringBuilder key)
        {
            switch (argument)
            {
                case ConstantSyntax { StringValue: null } constant:
                    key.Append(constant.Value is string text ? text : "#" + Convert.ToString(constant.Value, CultureInfo.InvariantCulture));
                    return true;
                case CastSyntax cast:
                    key.Append(cast.IsImplicit ? '[' : '(').Append(cast.Type).Append(')');
                    return Spell(cast.Expression, key);
                case UnaryExpressionSyntax { OperatorSymbol: "-" or "+" } unary:
                    key.Append(unary.OperatorSymbol);
                    return Spell(unary.Operand, key);
                default:
                    return false;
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
