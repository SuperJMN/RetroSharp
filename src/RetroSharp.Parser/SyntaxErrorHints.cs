namespace RetroSharp.Parser;

/// <summary>
/// Says what to write instead where the parser's own message does not. Every path that reports a syntax error
/// (the parser, the command line and the language server) passes it through <see cref="Describe"/>, so a
/// developer reads the same sentence wherever the source is checked.
/// </summary>
public static class SyntaxErrorHints
{
    /// <summary>
    /// A struct initializer <c>T { ... }</c> is no expression: it is only the right side of <c>target = T { ... };</c>.
    /// Where it is written elsewhere ANTLR reports the brace, and the message says what to write instead.
    /// </summary>
    public static string Describe(IToken? offending, string message, ITokenStream tokens)
    {
        if (offending is { Text: "[" } && IndexesCallResult(offending, tokens))
        {
            return $"{message}. A call's result is not indexed directly: bind it to a ref local first, as 'ref T result = ref F(); result.items[i]', when F returns ref, or store its value in a local.";
        }

        if (offending is not { Text: "{", TokenIndex: > 1 } brace)
        {
            return message;
        }

        var previous = tokens.Get(brace.TokenIndex - 1).Text;
        var beforePrevious = tokens.Get(brace.TokenIndex - 2).Text;
        if (previous is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or "<<=")
        {
            return $"{message}. A struct initializer assigned to a target names its type, and only '=' takes it: write 'target = T {{ ... }};'.";
        }

        return previous is { Length: > 0 } && (char.IsLetter(previous[0]) || previous[0] == '_')
               && beforePrevious is "(" or "," or "return" or "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or "<<=" or ">="
            ? $"{message}. 'T {{ ... }}' is not an expression, so it cannot be an argument, a return value or the right side of an operator other than '='; assign it in a statement of its own, 'target = T {{ ... }};', and use the target."
            : message;
    }

    // A '[' after a call or after members of its result, as in 'F()[i]' or 'F().items[i]' (#3039): the tokens before it
    // are '.name' links back to a ')'.
    private static bool IndexesCallResult(IToken bracket, ITokenStream tokens)
    {
        var index = bracket.TokenIndex - 1;
        while (index >= 1 && tokens.Get(index).Text is { Length: > 0 } name && (char.IsLetter(name[0]) || name[0] == '_') && tokens.Get(index - 1).Text == ".")
        {
            index -= 2;
        }

        return index >= 0 && tokens.Get(index).Text == ")";
    }
}
