namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Finds the plugin operation a value expression returns, through casts and value helpers.</summary>
public static class SdkPluginValueCalls
{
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
        if (worldHeight is > SdkWorldSetShape.ByteMapRows and var height && WorldHitTop(expression, functions, catalog) is { } hit)
        {
            throw Diagnostics.Error(hit.Span, DiagnosticCodes.SdkOperationTarget,
                $"Scene hit-top cannot be stored in byte destination type '{destinationType}' because the active scene is {height} rows tall; use an i16 local and compare it with -1.");
        }
    }

    private static FunctionCall? WorldHitTop(
        ExpressionSyntax expression,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog)
    {
        if (expression is CastSyntax cast)
        {
            return WorldHitTop(cast.Expression, functions, catalog);
        }

        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            return WorldHitTop(bound.Expression, functions, catalog);
        }

        if (expression is IdentifierSyntax { CompilerStorage.StoredCall: { } source })
        {
            expression = source;
        }

        if (expression is not FunctionCall call || !functions.TryGetValue(call.Name, out var function))
        {
            return null;
        }

        if (function.IsExtern)
        {
            var intrinsic = TargetIntrinsicResolver.Resolve(function, catalog);
            return intrinsic.IsPluginOperation && Portable2DOperationContracts.AnswersWorldHitTop(intrinsic.PluginOperation.OperationId)
                ? call
                : null;
        }

        if (function.Block.Statements is [ReturnSyntax { Expression.HasValue: true }])
        {
            return WorldHitTop(LanguageFrontend.ExpandValueHelper(function, call, functions), functions, catalog);
        }

        // Substitute arguments before pruning branches. A discarded return cannot narrow a hit top.
        var walk = new ReturnedValues();
        walk.Visit(LanguageFrontend.ExpandStatementHelper(function, call, functions));
        return walk.Values.Select(value => WorldHitTop(value, functions, catalog)).FirstOrDefault(hit => hit is not null);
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
