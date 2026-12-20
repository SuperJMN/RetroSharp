using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// The function a program calls to read one byte of a table the compiler places in ROM (a const array,
/// project immutable data or a plugin's table): a target reads the table where it finds the call.
/// </summary>
public static class GeneratedRomTableLookup
{
    /// <summary>
    /// Declares <c>inline pure <paramref name="type"/> <paramref name="name"/>(u8 index) => <paramref name="name"/>[index]</c>.
    /// The body reads the index from an array named after the lookup, which no storage holds: an analysis
    /// that expands the call sees what it reads, and code that emitted the body would fail instead of
    /// reading a wrong byte. A bool table compares its byte, so the body stays a bool value.
    /// </summary>
    public static FunctionSyntax Declare(string type, string name)
    {
        ExpressionSyntax element = new IndexExpressionSyntax(new IdentifierSyntax(name), new IdentifierSyntax("index")).Generated();
        if (type == "bool")
        {
            element = new BinaryExpressionSyntax(element, new ConstantSyntax("0"), Operator.NotEqual);
        }

        return new FunctionSyntax(
            type,
            name,
            [new ParameterSyntax("u8", "index")],
            new BlockSyntax([new ReturnSyntax(Maybe.From(element))]),
            isExpressionBodied: true,
            isInline: true,
            isPure: true,
            isCompilerGenerated: true);
    }
}
