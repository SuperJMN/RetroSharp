using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>The arguments of an attribute, read the one way for every attribute the compiler or a target reads.</summary>
public static class AttributeReader
{
    /// <summary>
    /// The string argument of the attribute <paramref name="name"/> among <paramref name="attributes"/>, with its
    /// escaped quotes unescaped, or null when no attribute has that name; <paramref name="span"/> is the argument's
    /// span, or <paramref name="declaration"/> when there is none. An attribute of that name without exactly one
    /// string argument is the error <paramref name="code"/>, which names the attribute on <paramref name="owner"/>,
    /// such as <c>function 'Draw'</c>, and says how to write it.
    /// </summary>
    public static string? StringArgument(
        IReadOnlyList<AttributeSyntax> attributes,
        string name,
        string owner,
        SourceSpan declaration,
        string code,
        out SourceSpan span)
    {
        span = declaration;
        var attribute = attributes.FirstOrDefault(attr => attr.Name == name);
        if (attribute is null)
        {
            return null;
        }

        if (attribute.Arguments is [ConstantSyntax { StringValue: { } value } argument])
        {
            span = argument.Span;
            return value;
        }

        throw Diagnostics.Error(
            attribute.Arguments is [ConstantSyntax written] ? written.Span : declaration,
            code,
            $"Attribute '{name}' on {owner} expects one string argument; write it as [{name}(\"...\")].");
    }
}
