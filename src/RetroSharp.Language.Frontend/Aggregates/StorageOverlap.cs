namespace RetroSharp.Language.Frontend;

/// <summary>
/// Whether a read can see what a store changes, so that a read held before the first store of a struct copy or
/// of <c>target = T { ... };</c> keeps its old value. The one rule of the struct and the union lowering:
/// a read is stable when it neither calls nor lies under the written path, and a parameter may name the same
/// storage as another parameter or as a global the function reads by name. A constant, which the bind's symbols say
/// (<see cref="NameBinding.ConstantOf"/>), is always stable.
/// </summary>
internal sealed class StorageOverlap(NameBinding binding, Func<string, bool> isParameter, Func<string, bool> isLocal)
{
    /// <summary>A value the stores of the written path cannot change, which neither writes nor calls.</summary>
    public bool IsStable(ExpressionSyntax value, IReadOnlyList<string> written) => value switch
    {
        _ when IsConstant(value) => true,
        IdentifierSyntax => true,
        MemberAccessSyntax or IndexExpressionSyntax => IsStableRead(value, written),
        CastSyntax cast => IsStable(cast.Expression, written),
        UnaryExpressionSyntax unary => IsStable(unary.Operand, written),
        BinaryExpressionSyntax binary => IsStable(binary.Left, written) && IsStable(binary.Right, written),
        ConditionalExpressionSyntax conditional => IsStable(conditional.Condition, written)
            && IsStable(conditional.WhenTrue, written)
            && IsStable(conditional.WhenFalse, written),
        _ => false,
    };

    // A field or element read is stable when it is not under the written path. A written parameter may name the
    // same storage as any other parameter or global, since a helper's aggregate parameters stand for the caller's
    // variable, so a read whose root is not a local of the function while a parameter is written is not.
    private bool IsStableRead(ExpressionSyntax read, IReadOnlyList<string> written)
    {
        if (StoragePath.Of(read) is not { } path || !NestedIndicesAreStable(read, written))
        {
            return false;
        }

        var root = path[0];
        if (root != written[0] && isParameter(written[0]) && !isLocal(root))
        {
            return false;
        }

        return !StoragePath.Under(path, written);
    }

    public bool IsConstant(ExpressionSyntax value) => binding.ConstantOf(value) is not null;

    private bool NestedIndicesAreStable(ExpressionSyntax read, IReadOnlyList<string> written) => read switch
    {
        IndexExpressionSyntax index => IsStable(index.Index, written),
        MemberAccessSyntax member => NestedIndicesAreStable(member.Target, written),
        _ => true,
    };
}
