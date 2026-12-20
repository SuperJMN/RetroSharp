namespace RetroSharp.Language.Frontend;

/// <summary>
/// A <c>for</c> loop that counts with constants: its initializer declares <see cref="Name"/> of <see cref="Type"/> with
/// the constant <see cref="Start"/>, its condition is <c>name &lt; end</c> over a constant end, and its increment is
/// <c>name++</c> (what a range for normalizes to) or <c>name += step</c> with a constant step above zero. It makes
/// <see cref="Iterations"/> passes when its body never writes the name (<see cref="Access.MayWrite(string)"/>), which the
/// caller checks where it relies on it. The constants come from the caller: the folded literals the SDK reads, or what
/// the language frontend's scope knows before folding.
/// </summary>
public sealed record CountedLoop(string Name, string Type, int Start, int Step, int Iterations)
{
    /// <summary>The last value a pass sees; meaningless when the loop makes no pass.</summary>
    public int Last => Start + (Iterations - 1) * Step;

    /// <summary>The loop's count, or null when the loop does not count with constants.</summary>
    public static CountedLoop? Of(ForSyntax loop, Func<ExpressionSyntax, int?> constant)
    {
        if (loop.Initializer is not { HasValue: true, Value: DeclarationSyntax { Initialization.HasValue: true, ArrayLength.HasValue: false } declaration }
            || constant(declaration.Initialization.Value) is not { } start
            || loop.Condition is not { HasValue: true, Value: BinaryExpressionSyntax { Operator.Symbol: "<", Left: IdentifierSyntax counted } condition }
            || counted.Identifier != declaration.Name
            || constant(condition.Right) is not { } end
            || StepOf(loop, declaration.Name, constant) is not { } step
            || step <= 0)
        {
            return null;
        }

        return new CountedLoop(declaration.Name, declaration.Type, start, step, start >= end ? 0 : (end - start + step - 1) / step);
    }

    // `i += step` once the folder has run, or the `i++` a range loop normalizes to before it.
    private static int? StepOf(ForSyntax loop, string name, Func<ExpressionSyntax, int?> constant) => loop.Increment switch
    {
        { HasValue: true, Value: AssignmentSyntax { OperatorSymbol: "+=", Left: IdentifierLValue target } increment }
            when target.Identifier == name => constant(increment.Right),
        { HasValue: true, Value: PostfixMutationSyntax { OperatorSymbol: "++", Target: IdentifierLValue target } }
            when target.Identifier == name => 1,
        _ => null,
    };
}
