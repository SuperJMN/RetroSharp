using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// A type name is declared once in the merged program, whatever its kind: two structs, a struct and an enum, an
/// alias and a union. Libraries in a physical namespace are renamed apart before this runs, so a repeated name
/// is a collision in one namespace. The message quotes both declarations as written, keyword and name, so it
/// lands on a declaration of the game and not on a use of the name. A physical namespace is checked by the
/// composer instead, before the rename, so the message keeps the authored name.
/// </summary>
internal static class DuplicateTypeNameValidator
{
    public static void ValidateOrThrow(ProgramSyntax program)
    {
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        var declarations = program.TypeAliases.Select(item => (item.Name, Keyword: "type", Node: (Syntax)item))
            .Concat(program.Enums.Select(item => (item.Name, Keyword: "enum", Node: (Syntax)item)))
            .Concat(program.Interfaces.Select(item => (item.Name, Keyword: "interface", Node: (Syntax)item)))
            .Concat(program.Unions.Select(item => (item.Name, Keyword: "union", Node: (Syntax)item)))
            .Concat(program.Structs.Select(item => (item.Name, Keyword: item.DeclarationKind switch
            {
                AggregateDeclarationKind.Struct => "struct",
                AggregateDeclarationKind.Class => "class",
                _ => "static class",
            }, Node: (Syntax)item)));
        foreach (var (name, keyword, node) in declarations.OrderBy(declaration => declaration.Node.Span.Start))
        {
            if (!declared.TryAdd(name, keyword))
            {
                throw Diagnostics.Error(
                    node.Span,
                    DiagnosticCodes.DuplicateTypeDeclaration,
                    LanguageFrontend.DuplicateTypeNameMessage($"{keyword} {name}", $"{declared[name]} {name}"));
            }
        }
    }
}
