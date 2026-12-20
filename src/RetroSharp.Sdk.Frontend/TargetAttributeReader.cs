namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

public static class TargetAttributeReader
{
    public static string? StringArgument(FunctionSyntax function, string name) =>
        StringArgument(function, name, out _);

    /// <summary>The string argument of an attribute and the span of the argument, so a caller can place its own error.</summary>
    public static string? StringArgument(FunctionSyntax function, string name, out SourceSpan span) =>
        AttributeReader.StringArgument(function.Attributes, name, $"function '{function.Name}'", function.Span, DiagnosticCodes.ExternIntrinsicDeclaration, out span);
}
