using Antlr4.Runtime;
using RetroSharp.Parser.Antlr;

namespace RetroSharp.Parser;

/// <summary>
/// The words of the grammar, which the lexer never reads as names: each literal token shaped like a name, and the words of
/// its <c>LITERAL</c> rule, <c>true</c> and <c>false</c>, which share that rule's token and so have no literal of their own.
/// </summary>
public static class LanguageKeywords
{
    public static IReadOnlySet<string> All { get; } = Enumerable.Range(1, ((Vocabulary)RetroSharpLexer.DefaultVocabulary).getMaxTokenType())
        .Select(type => RetroSharpLexer.DefaultVocabulary.GetLiteralName(type)?.Trim('\''))
        .OfType<string>()
        .Concat(["true", "false"])
        .Where(word => word.Length > 0 && (word[0] == '_' || char.IsAsciiLetter(word[0])) && word.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
        .ToHashSet(StringComparer.Ordinal);
}
