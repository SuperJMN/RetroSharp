using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// A program as far as it could be read despite syntax errors, which <see cref="SkippedSyntax"/> marks where it
/// could not and <see cref="MissingExpressionSyntax"/> where an expression was cut short, and the syntax errors <see cref="RetroSharpParser.Read"/> reports for the same text.
/// </summary>
public sealed record RecoveredProgram(ProgramSyntax Program, IReadOnlyList<Diagnostic> SyntaxErrors);
