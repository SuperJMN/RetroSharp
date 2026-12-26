namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Finds the plugin operation a value expression returns, through casts and value helpers.</summary>
public static class SdkPluginValueCalls
{
    /// <summary>
    /// Whether the expression's value is a world hit top (<see cref="Portable2DOperationContracts.AnswersWorldHitTop"/>),
    /// which a byte destination holds only while the world is short enough.
    /// </summary>
    public static bool ReturnsWorldHitTop(
        ExpressionSyntax expression,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog) =>
        ReturnsOperation(expression, functions, catalog, Portable2DOperationContracts.AnswersWorldHitTop);

    /// <summary>
    /// Refuses a byte destination for a world hit top when the tallest world is above
    /// <see cref="SdkWorldSetShape.ByteMapRows"/>; a null <paramref name="worldHeight"/> (no world) leaves the
    /// query's own lowering to report what it needs.
    /// </summary>
    public static void RequireByteHitTop(
        ExpressionSyntax expression,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog,
        int? worldHeight,
        string destinationType)
    {
        if (worldHeight is > SdkWorldSetShape.ByteMapRows and var height && ReturnsWorldHitTop(expression, functions, catalog))
        {
            throw new InvalidOperationException(
                $"Scene hit-top cannot be stored in byte destination type '{destinationType}' because the active scene is {height} rows tall; use an i16 local and compare it with -1.");
        }
    }

    private static bool ReturnsOperation(
        ExpressionSyntax expression,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog,
        Func<string, bool> isOperation)
    {
        if (expression is CastSyntax cast)
        {
            return ReturnsOperation(cast.Expression, functions, catalog, isOperation);
        }

        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            return ReturnsOperation(bound.Expression, functions, catalog, isOperation);
        }

        if (expression is IdentifierSyntax { CompilerStorage.StoredCall: { } source })
        {
            expression = source;
        }

        if (expression is not FunctionCall call || !functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        if (function.IsExtern)
        {
            var intrinsic = TargetIntrinsicResolver.Resolve(function, catalog);
            return intrinsic.IsPluginOperation && isOperation(intrinsic.PluginOperation.OperationId);
        }

        if (function.Block.Statements is [ReturnSyntax { Expression.HasValue: true }])
        {
            return ReturnsOperation(LanguageFrontend.ExpandValueHelper(function, call, functions), functions, catalog, isOperation);
        }

        // Substitute arguments before pruning branches. A discarded return cannot narrow a hit top.
        var walk = new ReturnedValues();
        walk.Visit(LanguageFrontend.ExpandStatementHelper(function, call, functions));
        return walk.Values.Any(value => ReturnsOperation(value, functions, catalog, isOperation));
    }

    private sealed class ReturnedValues() : CompiledCodeWalker(pruneConstantArms: true)
    {
        public List<ExpressionSyntax> Values { get; } = [];

        protected override void VisitReturn(ReturnSyntax node)
        {
            if (node.Expression.HasValue) Values.Add(node.Expression.Value);
        }
    }
}
