using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The rule of a constant index (#2849): an index the bind values below 0, or at or past the length of the array it
/// indexes, variable or const, is an error at the index, naming the array as its author writes it, the index and the
/// length. Every arm is judged, as the language's other checks are. As clang does with a template, the bind judges what
/// it values in the whole program, a generic's body included, and each instantiation judges its generic's body again
/// under its substitution (<see cref="Judge(Syntax, NameBinding)"/>), where an index or a length over its <c>const</c>
/// parameters has a value. An index only the fold makes constant, such as a call's value, is judged by the same rule
/// once the fold gives it (<see cref="OutsideFolded"/>, through <see cref="ConstantOperandValidator"/>), and one a call's
/// expansion makes constant, in the code a target compiles for that call (<see cref="ExpandedIndexRange"/>, #3154).
/// </summary>
internal sealed class ArrayIndexRange(NameBinding binding) : SyntaxWalker
{
    private readonly List<Diagnostic> errors = [];

    /// <summary>The errors of the rule in the bound program.</summary>
    public static IReadOnlyList<Diagnostic> Judge(NameBinding binding) => Judge(binding.Program, binding);

    /// <summary>The errors of the rule in a node of the bound program, such as a generic's declaration, under a bind.</summary>
    public static IReadOnlyList<Diagnostic> Judge(Syntax node, NameBinding binding)
    {
        var judge = new ArrayIndexRange(binding);
        judge.Visit(node);
        return judge.errors;
    }

    /// <summary>The error for a constant index outside an array of <paramref name="length"/> elements, at the index.</summary>
    public static Diagnostic OutOfRange(SourceSpan index, string array, bool constant, int value, int length) => Diagnostics.At(
        index,
        DiagnosticCodes.ArrayIndexOutOfRange,
        $"Index {value} is outside {(constant ? "const array" : "array")} '{array}', "
        + (length == 1 ? "whose one element is 0." : $"whose {length} elements are 0..{length - 1}."));

    // A variant of another target is not in the build; a bind with no target keeps no variant.
    protected override void VisitFunction(FunctionSyntax node)
    {
        if (node.IsKeptFor(binding.Target))
        {
            base.VisitFunction(node);
        }
    }

    protected override void VisitIndexExpression(IndexExpressionSyntax node)
    {
        Check(node.Base, node.Index);
        base.VisitIndexExpression(node);
    }

    protected override void VisitIndexLValue(IndexLValue node)
    {
        Check(node.Base, node.Index);
        base.VisitIndexLValue(node);
    }

    private void Check(ExpressionSyntax array, ExpressionSyntax index)
    {
        if (binding.ValueOf(index) is int value && Outside(array, index, value, binding) is { } error)
        {
            errors.Add(error);
        }
    }

    /// <summary>
    /// The error for an index a pass made a literal, the fold (<see cref="ConstantOperandValidator"/>) or a call's
    /// expansion (<see cref="ExpandedIndexRange"/>), at the element of the bound program the author wrote, under the
    /// instance a closed generic body answers, so the error is the bind's, at the index as written. An element the bind
    /// valued was judged there already, and one no rebuild links is the compiler's: null for both, and for an index that
    /// is no literal.
    /// </summary>
    public static Diagnostic? OutsideFolded(Syntax element, ExpressionSyntax index, NameBinding binding)
    {
        if (!SourceConstants.TryReadLiteral(index, out var value))
        {
            return null;
        }

        (ExpressionSyntax Base, ExpressionSyntax Index)? written = binding.BoundNodeOf(element) switch
        {
            IndexExpressionSyntax read => (read.Base, read.Index),
            IndexLValue write => (write.Base, write.Index),
            _ => null,
        };
        return written is { } bound ? Outside(bound.Base, bound.Index, value, binding.InstanceOf(element) ?? binding) : null;
    }

    /// <summary>
    /// The error for <paramref name="value"/> as the index of an element of the bound program, under a bind whose length of
    /// its array is known: the bind's own value of the index, or the one the fold gives it later
    /// (<see cref="ConstantOperandValidator"/>). Null when the value is inside the array or its length is unknown.
    /// </summary>
    public static Diagnostic? Outside(ExpressionSyntax array, ExpressionSyntax index, int value, NameBinding binding)
    {
        if (binding.LengthOf(array) is not { } length || (value >= 0 && value < length))
        {
            return null;
        }

        var constant = binding.SymbolOf(array)?.Declarations.FirstOrDefault()?.Node is DeclarationSyntax { IsConstArray: true };
        return OutOfRange(index.Span, ExpressionSourceText.Write(array), constant, value, length);
    }
}
