namespace RetroSharp.Parser;

/// <summary>
/// The language's one rule for which parameter each argument of a call binds: the positional arguments bind the
/// parameters in order, and a named one the parameter of its name.
/// </summary>
public static class ArgumentBinding
{
    /// <summary>
    /// Each argument a call supplies, positional or named, with the index of its parameter among
    /// <paramref name="parameters"/>, its position among the arguments and the expression it passes. A named argument
    /// that names no parameter, and a positional one past the parameters, bind none and are left out; with no
    /// parameters known (a call of an undeclared name), the positional arguments bind their positions.
    /// </summary>
    public static IEnumerable<(int Slot, int Position, ExpressionSyntax Value)> Slots(
        IReadOnlyList<string>? parameters,
        IReadOnlyList<ExpressionSyntax> arguments)
    {
        var positional = 0;
        for (var position = 0; position < arguments.Count; position++)
        {
            if (arguments[position] is NamedArgumentSyntax named)
            {
                var index = parameters is null ? -1 : IndexOf(parameters, named.Name);
                if (index >= 0)
                {
                    yield return (index, position, named.Expression);
                }

                continue;
            }

            if (parameters is null || positional < parameters.Count)
            {
                yield return (positional, position, arguments[position]);
            }

            positional++;
        }
    }

    /// <summary>The index of the parameter of a name among <paramref name="parameters"/>, or -1.</summary>
    public static int IndexOf(IReadOnlyList<string> parameters, string name)
    {
        for (var index = 0; index < parameters.Count; index++)
        {
            if (string.Equals(parameters[index], name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }
}
