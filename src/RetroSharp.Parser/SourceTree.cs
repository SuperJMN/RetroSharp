using Antlr4.Runtime.Tree;
using RetroSharp.Core;
using static RetroSharp.Parser.Antlr.RetroSharpParser;

namespace RetroSharp.Parser;

/// <summary>
/// A source file as the grammar reads it (<see cref="RetroSharpParser.Read"/>): its tokens without the end of file, its
/// parse tree, which error recovery builds even when the text is malformed (keeping each statement whole across the
/// <c>[</c> of an index), and every syntax error the lexer or the
/// parser found, each an <see cref="DiagnosticCodes.SyntaxError"/> diagnostic at the text it covers. It keeps the file
/// it was read in and how a range of it is placed in the file the author wrote, so its nodes can be built from it alone.
/// </summary>
public sealed record SourceTree(
    IReadOnlyList<IToken> Tokens,
    ProgramContext Program,
    IReadOnlyList<Diagnostic> SyntaxErrors,
    SourceFile File,
    Func<int, int, SourceSpan>? Locate)
{
    /// <summary>The names of the namespace the project's layout gives the file, such as <c>Game</c>, <c>Level</c>; none for a file without one.</summary>
    public IReadOnlyList<string> Namespace { get; init; } = [];

    /// <summary>The paths the file imports, as written.</summary>
    public IReadOnlyList<string> Imports => Program.importDeclaration().Select(import => import.Path()).ToArray();
}

/// <summary>The path an import declaration names, as written.</summary>
public static class ImportDeclarationContextExtensions
{
    public static string Path(this ImportDeclarationContext import) => import.qualifiedIdentifier().GetText();
}

/// <summary>The declarations of a program in the parse tree, whatever top-level rule holds them.</summary>
public static class ProgramContextExtensions
{
    public static IEnumerable<IParseTree> Declarations(this ProgramContext program) =>
        Unwrap(program.topLevelDeclaration());

    public static IEnumerable<IParseTree> Unwrap(IEnumerable<TopLevelDeclarationContext> declarations) =>
        declarations.SelectMany(declaration => declaration.children ?? []);

    public static IEnumerable<T> Declared<T>(this ProgramContext program) => program.Declarations().OfType<T>();
}
