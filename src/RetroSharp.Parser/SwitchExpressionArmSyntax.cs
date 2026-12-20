namespace RetroSharp.Parser;

public class SwitchExpressionArmSyntax
{
    public SwitchExpressionArmSyntax(IReadOnlyList<SwitchCasePatternSyntax> patterns, ExpressionSyntax value)
    {
        Patterns = patterns;
        Value = value;
    }

    public IReadOnlyList<SwitchCasePatternSyntax> Patterns { get; }
    public ExpressionSyntax Value { get; }

    /// <summary>
    /// Whether the arm's value converts to the type its switch computes in, as
    /// <see cref="ConditionalExpressionSyntax.WhenTrueConverts"/> says of an arm of a <c>?:</c>.
    /// </summary>
    public bool Converts { get; init; }

    /// <summary>The integer type of the arm's value, as <see cref="ConditionalExpressionSyntax.WhenTrueType"/> says of an arm of a <c>?:</c>.</summary>
    public string? Type { get; init; }

    /// <summary>The same arm over other parts, which converts as this one does and has its type.</summary>
    public SwitchExpressionArmSyntax With(IReadOnlyList<SwitchCasePatternSyntax> patterns, ExpressionSyntax value) =>
        new(patterns, value) { Converts = Converts, Type = Type };
}
