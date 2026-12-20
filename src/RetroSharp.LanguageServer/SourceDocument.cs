using System.Text.RegularExpressions;
using Antlr4.Runtime.Tree;
using RetroSharp.Parser;
using static RetroSharp.Parser.Antlr.RetroSharpParser;

namespace RetroSharp.LanguageServer;

/// <summary>
/// One RetroSharp source file parsed on its own: its tokens, its syntax errors and the declarations
/// it introduces. The tree comes straight from the grammar, so every declaration keeps its position
/// even when the file is part of a larger project.
/// </summary>
public sealed partial class SourceDocument
{
    private readonly string[] lines;
    private readonly List<Declaration> declarations = [];

    private SourceDocument(string path, string text)
    {
        Path = path;
        Text = text;
        lines = text.Split('\n');

        Tree = new RetroSharp.Parser.RetroSharpParser().Read(new SourceFile(path, text));
        Tokens = Tree.Tokens;
        SyntaxErrors = Tree.SyntaxErrors;
        WalkProgram(Tree.Program);
    }

    /// <summary>The file as the grammar read it, which the server joins with the layout's other files to bind them.</summary>
    public SourceTree Tree { get; }

    public string Path { get; }

    public string Text { get; }

    public IReadOnlyList<IToken> Tokens { get; }

    /// <summary>The syntax errors the parser found, each at the text it covers in this file.</summary>
    public IReadOnlyList<Diagnostic> SyntaxErrors { get; }

    public IReadOnlyList<Declaration> Declarations => declarations;

    public static SourceDocument Parse(string path, string text) => new(path, text);

    /// <summary>The last token that starts before <paramref name="position"/>, or -1.</summary>
    public int TokenBefore(TextPosition position)
    {
        var found = -1;
        for (var index = 0; index < Tokens.Count && TextRange.FromToken(Tokens[index]).Start < position; index++)
        {
            found = index;
        }

        return found;
    }

    /// <summary>
    /// Whether <paramref name="position"/> lies in a comment or inside a string or character literal, where
    /// nothing the program declares is typed.
    /// </summary>
    public bool IsInCommentOrLiteral(TextPosition position)
    {
        var before = TokenBefore(position);
        if (before >= 0 && Tokens[before].Type == RetroSharpLexer.LITERAL &&
            Tokens[before].Text is ['"' or '\'', ..] && TextRange.FromToken(Tokens[before]).End > position)
        {
            return true;
        }

        // The lexer skips comments, so only the text between the previous token and the position can hold one.
        var end = OffsetOf(position);
        var index = before < 0 ? 0 : Tokens[before].StopIndex + 1;
        while (index < end)
        {
            if (Text.AsSpan(index).StartsWith("//"))
            {
                var lineEnd = Text.IndexOf('\n', index);
                if (lineEnd < 0 || lineEnd >= end)
                {
                    return true;
                }

                index = lineEnd;
            }
            else if (Text.AsSpan(index).StartsWith("/*"))
            {
                var close = Text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0 || close + 2 > end)
                {
                    return true;
                }

                index = close + 2;
            }
            else
            {
                index++;
            }
        }

        return false;
    }

    /// <summary>The offset of <paramref name="position"/> in <see cref="Text"/>, clamped to its line.</summary>
    public int OffsetOf(TextPosition position)
    {
        var offset = 0;
        for (var line = 0; line < Math.Min(position.Line, lines.Length); line++)
        {
            offset += lines[line].Length + 1;
        }

        var lineLength = position.Line < lines.Length ? lines[position.Line].Length : 0;
        return Math.Min(Text.Length, offset + Math.Clamp(position.Column, 0, lineLength));
    }

    private void WalkProgram(ProgramContext program)
    {
        foreach (var child in program.Declarations())
        {
            switch (child)
            {
                case TypeAliasDeclarationContext alias:
                    Add(alias.IDENTIFIER(), DeclarationKind.TypeAlias, alias);
                    break;
                case ConstDeclarationContext constant:
                    AddConstant(constant, container: null, scope: null);
                    break;
                case EnumDeclarationContext enumeration:
                    WalkEnum(enumeration);
                    break;
                case InterfaceDeclarationContext contract:
                    WalkInterface(contract);
                    break;
                case UnionDeclarationContext union:
                    Add(union.IDENTIFIER(), DeclarationKind.Union, union, signature: SignatureBefore(union, union.Stop));
                    break;
                case StructDeclarationContext structure:
                    WalkStruct(structure);
                    break;
                case ClassDeclarationContext type:
                    WalkClass(type);
                    break;
                case VariableDeclarationContext variable:
                    AddVariable(variable.variableDeclarator(), container: null, scope: null);
                    break;
                case ExternFunctionContext external:
                    AddFunction(external, external.IDENTIFIER(), external.parameters(), body: null, container: null);
                    break;
                case FunctionContext function:
                    AddFunction(function, function.IDENTIFIER(), function.parameters(),
                        (ParserRuleContext?)function.block() ?? function.expression(), container: null);
                    break;
            }
        }
    }

    private void WalkEnum(EnumDeclarationContext enumeration)
    {
        var declaration = Add(enumeration.IDENTIFIER(), DeclarationKind.Enum, enumeration,
            signature: SignatureBefore(enumeration, FirstToken(enumeration, "{")));
        if (declaration is null)
        {
            return;
        }

        foreach (var member in enumeration.enumMember())
        {
            Add(member.IDENTIFIER(), DeclarationKind.EnumMember, member, container: declaration.Name,
                signature: $"{declaration.Name}.{Collapse(TextOf(member))}", isStatic: true);
        }
    }

    private void WalkInterface(InterfaceDeclarationContext contract)
    {
        var declaration = Add(contract.IDENTIFIER(), DeclarationKind.Interface, contract,
            signature: SignatureBefore(contract, FirstToken(contract, "{")));
        if (declaration is null)
        {
            return;
        }

        foreach (var method in contract.interfaceMethod())
        {
            if (Add(method.IDENTIFIER(), DeclarationKind.InterfaceMethod, method, container: declaration.Name) is null)
            {
                continue;
            }

            var scope = TextRange.FromContext(method);
            foreach (var parameter in method.interfaceParameters()?.interfaceParameter() ?? [])
            {
                Add(parameter.IDENTIFIER(), DeclarationKind.Parameter, parameter, scope: scope);
            }
        }
    }

    private void WalkStruct(StructDeclarationContext structure)
    {
        var declaration = Add(structure.IDENTIFIER(), DeclarationKind.Struct, structure,
            signature: SignatureBefore(structure, FirstToken(structure, "{")));
        if (declaration is null)
        {
            return;
        }

        foreach (var field in structure.structField())
        {
            AddField(field, declaration.Name, isStatic: false);
        }
    }

    private void WalkClass(ClassDeclarationContext type)
    {
        var declaration = Add(type.IDENTIFIER(), DeclarationKind.Class, type,
            signature: SignatureBefore(type, FirstToken(type, "{")));
        if (declaration is null)
        {
            return;
        }

        var staticClass = type.STATIC() is not null;
        foreach (var member in type.classMember())
        {
            if (member.structField() is { } field)
            {
                AddField(field, declaration.Name, staticClass);
            }
            else if (member.classStaticField() is { } staticField)
            {
                var variable = staticField.variableDeclarator();
                Add(variable.IDENTIFIER(), DeclarationKind.Field, staticField, container: declaration.Name, isStatic: true);
            }
            else if (member.classConstDeclaration()?.constDeclaration() is { } constant)
            {
                AddConstant(constant, declaration.Name, scope: null);
            }
            else if (member.classStaticFunction() is { } staticFunction)
            {
                AddFunction(staticFunction, staticFunction.IDENTIFIER(), staticFunction.parameters(),
                    (ParserRuleContext?)staticFunction.block() ?? staticFunction.expression(), declaration.Name, isStatic: true);
            }
            else if (member.classFunction() is { } function)
            {
                AddFunction(function, function.IDENTIFIER(), function.parameters(),
                    (ParserRuleContext?)function.block() ?? function.expression(), declaration.Name, staticClass);
            }
        }
    }

    private void AddField(StructFieldContext field, string container, bool isStatic) =>
        Add(field.IDENTIFIER(), DeclarationKind.Field, field, container: container, isStatic: isStatic);

    private void AddConstant(ConstDeclarationContext constant, string? container, TextRange? scope) =>
        Add(constant.IDENTIFIER(), DeclarationKind.Constant, constant, container: container, scope: scope, isStatic: container is not null);

    private void AddVariable(VariableDeclaratorContext? variable, string? container, TextRange? scope)
    {
        if (variable is null)
        {
            return;
        }

        Add(variable.IDENTIFIER(), DeclarationKind.Variable, variable, container: container, scope: scope);
        if (scope is not null && variable.variableInitializer() is { } initializer)
        {
            WalkLocals(initializer, scope.Value);
        }
    }

    private void AddFunction(
        ParserRuleContext function,
        ITerminalNode? identifier,
        ParametersContext? parameters,
        ParserRuleContext? body,
        string? container,
        bool isStatic = false)
    {
        var bodyStart = body is BlockContext ? body.Start : body is null ? null : PreviousToken(body.Start);
        var parameterList = parameters?.parameter() ?? [];
        var declaration = Add(identifier, container is null ? DeclarationKind.Function : DeclarationKind.Method, function,
            container: container,
            signature: bodyStart is null ? Collapse(TextOf(function)).TrimEnd(';').TrimEnd() : SignatureBefore(function, bodyStart),
            isStatic: isStatic);
        if (declaration is null)
        {
            return;
        }

        var scope = TextRange.FromContext(function);
        foreach (var parameter in parameterList)
        {
            if (parameter.receiverParameter() is { } receiverParameter)
            {
                Add(receiverParameter.IDENTIFIER(), DeclarationKind.Parameter, receiverParameter, scope: scope);
            }
            else
            {
                Add(parameter.IDENTIFIER(), DeclarationKind.Parameter, parameter, scope: scope);
            }
        }

        if (body is not null)
        {
            WalkLocals(body, scope);
        }
    }

    private void WalkLocals(IParseTree node, TextRange scope)
    {
        switch (node)
        {
            case BlockContext block:
                WalkChildren(block, TextRange.FromContext(block));
                return;
            case LetDeclarationContext let:
                Add(let.IDENTIFIER(), DeclarationKind.Variable, let, scope: scope);
                WalkChildren(let, scope);
                return;
            case VariableDeclaratorContext variable:
                AddVariable(variable, container: null, scope);
                return;
            case ConstDeclarationContext constant:
                AddConstant(constant, container: null, scope);
                WalkChildren(constant, scope);
                return;
            case RangeForLoopContext rangeFor:
                var loopScope = TextRange.FromContext(rangeFor);
                Add(rangeFor.IDENTIFIER(), DeclarationKind.Variable, rangeFor, scope: loopScope,
                    signature: $"{Collapse(TextOf(rangeFor.type()))} {rangeFor.IDENTIFIER()?.GetText()}");
                WalkChildren(rangeFor, loopScope);
                return;
            case ForLoopContext forLoop:
                WalkChildren(forLoop, TextRange.FromContext(forLoop));
                return;
            case SwitchCaseContext switchCase:
                WalkChildren(switchCase, TextRange.FromContext(switchCase));
                return;
            case TypePatternContext pattern:
                Add(pattern.IDENTIFIER(), DeclarationKind.Variable, pattern, scope: scope);
                return;
            case ParserRuleContext context:
                WalkChildren(context, scope);
                return;
        }
    }

    private void WalkChildren(ParserRuleContext context, TextRange scope)
    {
        foreach (var child in context.children ?? [])
        {
            WalkLocals(child, scope);
        }
    }

    private Declaration? Add(
        ITerminalNode? identifier,
        DeclarationKind kind,
        ParserRuleContext context,
        string? container = null,
        TextRange? scope = null,
        string? signature = null,
        bool isStatic = false)
    {
        if (identifier?.Symbol is not { TokenIndex: >= 0 } name)
        {
            return null;
        }

        var declaration = new Declaration(
            name.Text,
            kind,
            Path,
            TextRange.FromToken(name),
            TextRange.FromContext(context),
            signature ?? Collapse(TextOf(context)).TrimEnd(';').TrimEnd(),
            container,
            scope,
            DocumentationAbove(context.Start.Line - 1),
            isStatic);
        declarations.Add(declaration);
        return declaration;
    }

    private string? DocumentationAbove(int line)
    {
        var comments = new List<string>();
        for (var index = line - 1; index >= 0; index--)
        {
            var text = lines[index].Trim();
            if (!text.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }

            comments.Insert(0, text.TrimStart('/').Trim());
        }

        return comments.Count == 0 ? null : string.Join('\n', comments);
    }

    private string SignatureBefore(ParserRuleContext context, IToken? end)
    {
        if (end is null || end.StartIndex <= context.Start.StartIndex)
        {
            return Collapse(TextOf(context));
        }

        return Collapse(Text[context.Start.StartIndex..end.StartIndex]);
    }

    private string TextOf(ParserRuleContext context)
    {
        var stop = context.Stop is null || context.Stop.StopIndex < context.Start.StartIndex ? context.Start : context.Stop;
        return Text[context.Start.StartIndex..(stop.StopIndex + 1)];
    }

    private IToken? PreviousToken(IToken token) =>
        token.TokenIndex > 0 && token.TokenIndex - 1 < Tokens.Count ? Tokens[token.TokenIndex - 1] : null;

    private static IToken? FirstToken(ParserRuleContext context, string text) =>
        context.children?.OfType<ITerminalNode>().Select(node => node.Symbol).FirstOrDefault(symbol => symbol.Text == text);

    private static string Collapse(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
