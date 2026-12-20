namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

// Target-neutral readers for SDK call arguments shared by the portable operation
// collector across targets. These contain no target-specific knowledge: only
// arity, constants, identifiers, HUD modes, strings, ranges and host paths.
public static class SdkCallReader
{
    public static void RequireArity(FunctionCall call, int expected)
    {
        var count = call.Parameters.Count();
        if (count != expected)
        {
            throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkArgumentForm, $"{call.Name} expects {expected} arguments, got {count}.");
        }
    }

    public static string IdentifierArg(ExpressionSyntax expression, string context)
    {
        if (expression is not IdentifierSyntax identifier)
        {
            throw Diagnostics.Error(expression.Span, DiagnosticCodes.SdkArgumentForm, $"{context} must be an identifier.");
        }

        return identifier.Identifier;
    }

    /// <summary>
    /// The value of an argument, named by <paramref name="context"/>, that must be a compile-time constant integer: any
    /// constant expression of the language, as <see cref="LanguageFrontend.ConstantValue"/> gives it, over the bind's
    /// names when <paramref name="binding"/> is given, else in a program the fold has lowered.
    /// </summary>
    public static int ConstValue(ExpressionSyntax expression, string context, NameBinding? binding = null) =>
        IntegerValue(expression, binding) ?? throw NotConstant(expression.Span, context, "integer");

    /// <summary>The value of an expression that is a compile-time constant integer, as <see cref="ConstValue"/> reads one; null for any other.</summary>
    public static int? IntegerValue(ExpressionSyntax expression, NameBinding? binding = null) =>
        LanguageFrontend.ConstantValue(expression, binding) as int?;

    /// <summary>Whether an expression is a compile-time constant integer, as <see cref="ConstValue"/> reads one, and its value.</summary>
    public static bool TryConstValue(ExpressionSyntax expression, out int value)
    {
        var constant = IntegerValue(expression);
        value = constant ?? 0;
        return constant is not null;
    }

    /// <summary>The value of an argument, named by <paramref name="context"/>, that must be a compile-time constant string, as <see cref="ConstValue"/> reads one.</summary>
    public static string StringValue(ExpressionSyntax expression, string context, NameBinding? binding = null) =>
        LanguageFrontend.ConstantValue(expression, binding) as string ?? throw NotConstant(expression.Span, context, "string");

    /// <summary>The string argument <paramref name="index"/> of a call, as <see cref="StringValue"/> reads one.</summary>
    public static string StringArg(FunctionCall call, int index) =>
        StringValue(call.Parameters.ElementAt(index), $"{call.Name} argument {index + 1}");

    /// <summary>
    /// The one refusal of an argument, named by <paramref name="context"/>, that is not a compile-time constant of the
    /// <paramref name="kind"/> it must be (an integer or a string), at that argument.
    /// </summary>
    public static CompilerDiagnosticException NotConstant(SourceSpan argument, string context, string kind) =>
        Diagnostics.Error(argument, DiagnosticCodes.SdkArgumentNotConstant, $"{context} is not a compile-time constant {kind}.");

    public static int ConstRange(ExpressionSyntax expression, int min, int max, string context) =>
        SdkArgumentRange.Checked(ConstValue(expression, context), min, max, context, expression.Span);

    public static string ResolveHostPath(string path, string? baseDirectory)
    {
        return SdkHostPathResolver.Resolve(path, baseDirectory);
    }
}

internal static class SdkHostPathResolver
{
    internal static string Resolve(string path, string? baseDirectory)
    {
        var effectiveBaseDirectory = Path.GetFullPath(baseDirectory ?? Directory.GetCurrentDirectory());
        var resolved = Path.IsPathRooted(path) ? path : Path.Combine(effectiveBaseDirectory, path);
        return Path.GetFullPath(resolved);
    }
}
