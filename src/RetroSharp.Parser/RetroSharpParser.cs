using Antlr4.Runtime.Tree;
using RetroSharp.Core;
using Zafiro.Core.Mixins;
using AntlrParser = RetroSharp.Parser.Antlr.RetroSharpParser;
using static RetroSharp.Parser.Antlr.RetroSharpParser;

namespace RetroSharp.Parser;

public partial class RetroSharpParser
{
    private SourceFile source = new("", "");
    private IReadOnlyList<IToken> tokens = [];
    private Func<int, int, SourceSpan>? locate;
    private HashSet<SourceFile> placedIn = new(ReferenceEqualityComparer.Instance);

    /// <summary>Parses text no file holds; its spans point into a source file with an empty path.</summary>
    public Result<ProgramSyntax, CompilerDiagnosticException> Parse(string input) => Parse(new SourceFile("", input) { IsVirtual = true });

    /// <summary>
    /// Parses a source file: a syntax error is the failure, a diagnostic at the offending token; every node
    /// carries the span it is written in.
    /// </summary>
    public Result<ProgramSyntax, CompilerDiagnosticException> Parse(SourceFile file) => Parse(file, null);

    /// <summary>
    /// Parses text that other stages composed or rewrote. <paramref name="locate"/> places a range of the text in the
    /// file the author wrote: every span the parser builds is the one it returns, and a range it cannot place (a
    /// span with no document) keeps its place in <paramref name="file"/>.
    /// </summary>
    public Result<ProgramSyntax, CompilerDiagnosticException> Parse(SourceFile file, Func<int, int, SourceSpan>? locate) =>
        Parse([Read(file, locate)]);

    /// <summary>
    /// Builds one program of files already read, each node with its span in its own file: the failure is the first
    /// unsupported managed-object form, else the syntax errors of all of them. Each list of the program is the files'
    /// lists in the order given, grouped as one file's are (extern functions before functions, variables before constant
    /// arrays), so it is the program the files' texts written one after another would give.
    /// </summary>
    public Result<ProgramSyntax, CompilerDiagnosticException> Parse(IReadOnlyList<SourceTree> trees)
    {
        var failure = trees.Select(tree => Enter(tree).UnsupportedManagedObjectForm(tree.Tokens)).FirstOrDefault(form => form is not null);
        var syntaxErrors = trees.SelectMany(tree => tree.SyntaxErrors).ToArray();
        failure ??= syntaxErrors.Length == 0 ? null : new CompilerDiagnosticException(syntaxErrors);
        return failure is null
            ? ParseProgram(trees)
            : Result.Failure<ProgramSyntax, CompilerDiagnosticException>(failure);
    }

    /// <summary>
    /// Parses a source file even when it has syntax errors: what the grammar could not read stays in the program as
    /// <see cref="SkippedSyntax"/> (see <see cref="ProgramSyntax.Skipped"/> and <see cref="BlockSyntax.Statements"/>), and
    /// the syntax errors are those <see cref="Read"/> reports. A statement, declaration or member whose expression the
    /// text cuts short, as <c>x.</c>, <c>x.M(a,</c>, <c>a +</c>, <c>players[1].</c>, <c>if (x.</c> or <c>u8 F() =&gt; x.;</c>,
    /// keeps its nodes, with what is missing marked: a <see cref="MissingExpressionSyntax"/> for an operand, the empty
    /// name for a name, <see cref="FunctionCall.IsUnclosed"/> for a call's <c>)</c> and an empty block for a block. The parser makes no semantic check: a form the grammar
    /// reads and the language forbids is a node, whose error the bind reports.
    /// </summary>
    public RecoveredProgram ParseRecovering(SourceFile file, Func<int, int, SourceSpan>? locate = null) =>
        ParseRecovering([Read(file, locate)]);

    /// <summary>
    /// Builds one program of files already read, as <see cref="Parse(IReadOnlyList{SourceTree})"/> does, even when they
    /// have syntax errors, as <see cref="ParseRecovering(SourceFile, Func{int, int, SourceSpan}?)"/> reads one file.
    /// </summary>
    public RecoveredProgram ParseRecovering(IReadOnlyList<SourceTree> trees) =>
        new(ParseProgram(trees), trees.SelectMany(tree => tree.SyntaxErrors).ToArray());

    /// <summary>
    /// Reads a source file as the grammar does, without building syntax nodes: its tokens, its parse tree and its
    /// syntax errors, placed through <paramref name="locate"/> as <see cref="Parse(SourceFile, Func{int, int, SourceSpan}?)"/>
    /// places spans. Every caller that reports syntax errors reads them here, so they all see the same ones. The errors
    /// are those of ANTLR's own recovery; the tree of a text with errors is read again under one that keeps a statement
    /// whole across the <c>[</c> of an index (<see cref="IndexRecovery"/>).
    /// </summary>
    public SourceTree Read(SourceFile file, Func<int, int, SourceSpan>? locate = null)
    {
        source = file;
        this.locate = locate;
        var errors = new SyntaxErrorCollector(this);
        // A char stream counts UTF-16 code units, as SourceFile does; CharStreams.fromString counts code points.
        var lexer = new RetroSharpLexer(new AntlrInputStream(file.Text));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errors);
        var tokenStream = new CommonTokenStream(lexer);
        tokenStream.Fill();
        foreach (var token in tokenStream.GetTokens())
        {
            // Interpolated text takes the escapes a string takes.
            if ((token.Type == RetroSharpLexer.LITERAL && token.Text.StartsWith('"') || token.Type == RetroSharpLexer.INTERPOLATED_STRING)
                && ConstantSyntax.UnknownEscape(token.Text.TrimStart('$')) is { } escape)
            {
                errors.Add(SpanOf(token, token), $"String {token.Text} has the escape {escape}, which a string does not take: a string takes only \\\" and \\\\.");
            }
        }

        ScanInterpolations(tokenStream.GetTokens(), errors);

        var parser = new AntlrParser(tokenStream);
        parser.RemoveErrorListeners();
        parser.AddErrorListener(errors);
        var program = parser.program();
        if (parser.NumberOfSyntaxErrors > 0)
        {
            // The errors are the default recovery's; the tree is the one that keeps each statement whole (IndexRecovery).
            tokenStream.Seek(0);
            var recovering = new AntlrParser(tokenStream) { ErrorHandler = new IndexRecovery() };
            recovering.RemoveErrorListeners();
            program = recovering.program();
        }

        tokens = tokenStream.GetTokens().Where(token => token.Type != TokenConstants.EOF).ToArray();
        return new SourceTree(tokens, program, errors.Diagnostics, file, locate);
    }

    // The nodes built next are the tree's: their spans are in its file.
    private RetroSharpParser Enter(SourceTree tree)
    {
        source = tree.File;
        locate = tree.Locate;
        tokens = tree.Tokens;
        placedIn = new HashSet<SourceFile>(ReferenceEqualityComparer.Instance);
        return this;
    }

    private SourceSpan SpanOf(IToken first, IToken? last) => SpanOf(first.StartIndex, last is null ? first.StartIndex : last.StopIndex + 1);

    // The text from start up to end, clamped to the source, where the author wrote it.
    private SourceSpan SpanOf(int start, int end)
    {
        start = Math.Clamp(start, 0, source.Text.Length);
        end = Math.Clamp(end, start, source.Text.Length);
        var span = new SourceSpan(source, start, end - start);
        if (locate?.Invoke(span.Start, span.Length) is { Document: { } document } placed)
        {
            if (!ReferenceEquals(document, source))
            {
                placedIn.Add(document);
            }

            return placed;
        }

        return span;
    }

    private SourceSpan SpanOf(ParserRuleContext context) => SpanOf(context.Start, context.Stop);

    // Gives the node the span of the context it is built from, unless an inner step already marked it.
    private T Mark<T>(T node, ParserRuleContext context) where T : Syntax => node.Mark<T>(SpanOf(context));

    // A node keeps where the name it declares or names is written.
    private T Named<T>(T node, ITerminalNode name) where T : Syntax => node.MarkName<T>(SpanOf(name.Symbol, name.Symbol));

    private CompilerDiagnosticException? UnsupportedManagedObjectForm(IReadOnlyList<IToken> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            var text = tokens[i].Text;
            var diagnostic = text switch
            {
                "virtual" => "Unsupported managed-object form 'virtual': virtual dispatch requires a runtime method table; RetroSharp classes lower to fixed static data and receiver helpers.",
                "override" => "Unsupported managed-object form 'override': overriding requires a runtime method table; RetroSharp classes lower to fixed static data and receiver helpers.",
                "abstract" => "Unsupported managed-object form 'abstract': abstract dispatch requires a runtime method table; RetroSharp classes lower to fixed static data and receiver helpers.",
                "new" when IsTypeConstruction(tokens, i) => "Unsupported managed-object form 'new': object construction requires heap allocation and object headers; use fixed locals or struct/class initializers instead.",
                "~" when IsDestructor(tokens, i) => "Unsupported managed-object form 'destructor': destructors require runtime lifetime tracking and finalization; RetroSharp classes have no managed object lifetime.",
                "is" when IsRuntimeTypeTest(tokens, i) => "Unsupported managed-object form 'is': runtime type tests require RTTI and object headers; RetroSharp classes have no runtime type identity.",
                "as" when IsRuntimeTypeTest(tokens, i) => "Unsupported managed-object form 'as': runtime type tests require RTTI and object headers; RetroSharp classes have no runtime type identity.",
                "typeof" when TokenText(tokens, i + 1) == "(" => "Unsupported managed-object form 'typeof': runtime type identity requires RTTI and object headers; RetroSharp classes have no runtime type identity.",
                "dynamic_cast" => "Unsupported managed-object form 'dynamic_cast': dynamic casts require RTTI and object headers; RetroSharp classes have no runtime type identity.",
                _ => null,
            };

            if (diagnostic is not null)
            {
                return Diagnostics.Error(SpanOf(tokens[i], tokens[i]), DiagnosticCodes.UnsupportedManagedObjectForm, diagnostic);
            }
        }

        return null;
    }

    private static bool IsTypeConstruction(IReadOnlyList<IToken> tokens, int index)
    {
        return IsIdentifier(tokens, index + 1) && TokenText(tokens, index + 2) == "(";
    }

    private static bool IsDestructor(IReadOnlyList<IToken> tokens, int index)
    {
        return IsIdentifier(tokens, index + 1) && TokenText(tokens, index + 2) == "(";
    }

    private static bool IsRuntimeTypeTest(IReadOnlyList<IToken> tokens, int index)
    {
        return IsIdentifier(tokens, index - 1) && IsIdentifier(tokens, index + 1);
    }

    private static string? TokenText(IReadOnlyList<IToken> tokens, int index)
    {
        return index >= 0 && index < tokens.Count ? tokens[index].Text : null;
    }

    private static bool IsIdentifier(IReadOnlyList<IToken> tokens, int index)
    {
        return index >= 0 && index < tokens.Count && tokens[index].Type == RetroSharpLexer.IDENTIFIER;
    }

    private ProgramSyntax ParseProgram(IReadOnlyList<SourceTree> trees)
    {
        skipped = [];
        // The documents each tree's nodes are placed in, besides its own, which a namespace lookup reads (NamespaceSyntax.Placed).
        var placed = new List<IReadOnlyCollection<SourceFile>>();
        var parts = trees.Select(tree =>
        {
            var part = Enter(tree).ParseParts(tree.Program);
            placed.Add(placedIn);
            return part;
        }).ToArray();
        var syntax = new ProgramSyntax(
            parts.SelectMany(part => part.Imports).ToList(),
            parts.SelectMany(part => part.Aliases).ToList(),
            parts.SelectMany(part => part.Constants).ToList(),
            parts.SelectMany(part => part.Enums).ToList(),
            parts.SelectMany(part => part.Interfaces).ToList(),
            parts.SelectMany(part => part.Unions).ToList(),
            parts.SelectMany(part => part.Structs).ToList(),
            parts.SelectMany(part => part.Variables).Concat(parts.SelectMany(part => part.ConstArrays)).ToList(),
            parts.SelectMany(part => part.Externs).Concat(parts.SelectMany(part => part.Functions)).ToList())
        {
            Classes = parts.SelectMany(part => part.Classes).ToList(),
            Skipped = skipped,
            Namespaces = trees.Select((tree, index) => new NamespaceSyntax(tree.File, tree.Namespace, parts[index].Usings) { Placed = placed[index] }).ToList(),
        };
        return trees.Count == 0 ? syntax : Enter(trees[0]).Mark(syntax, trees[0].Program);
    }

    private UsingSyntax ParseUsing(UsingDeclarationContext directive) =>
        new(directive.qualifiedIdentifier().IDENTIFIER().Select(name => name.GetText()).ToList(), SpanOf(directive.Start, directive.Stop));

    // The declarations of one file by kind, built in the order a single file's always were.
    private sealed record ProgramParts(
        IReadOnlyList<UsingSyntax> Usings,
        IReadOnlyList<ImportSyntax> Imports,
        IReadOnlyList<TypeAliasSyntax> Aliases,
        IReadOnlyList<ConstDeclarationSyntax> Constants,
        IReadOnlyList<EnumSyntax> Enums,
        IReadOnlyList<InterfaceSyntax> Interfaces,
        IReadOnlyList<UnionSyntax> Unions,
        IReadOnlyList<StructSyntax> Structs,
        IReadOnlyList<DeclarationSyntax> Variables,
        IReadOnlyList<DeclarationSyntax> ConstArrays,
        IReadOnlyList<FunctionSyntax> Externs,
        IReadOnlyList<FunctionSyntax> Functions,
        IReadOnlyList<ClassSyntax> Classes);

    private ProgramParts ParseParts(ProgramContext program)
    {
        var readable = Readable(program);
        var declared = ProgramContextExtensions.Unwrap(readable.OfType<TopLevelDeclarationContext>()).ToList();
        var classes = declared.OfType<ClassDeclarationContext>().Select(ParseClass).ToList();
        return new ProgramParts(
            readable.OfType<UsingDeclarationContext>().Select(ParseUsing).ToList(),
            readable.OfType<ImportDeclarationContext>().Select(ParseImport).ToList(),
            declared.OfType<TypeAliasDeclarationContext>().Select(ParseTypeAlias).ToList(),
            declared.OfType<ConstDeclarationContext>().Select(ParseConstDeclaration).ToList(),
            declared.OfType<EnumDeclarationContext>().Select(ParseEnum).ToList(),
            declared.OfType<InterfaceDeclarationContext>().Select(ParseInterface).ToList(),
            declared.OfType<UnionDeclarationContext>().Select(ParseUnion).ToList(),
            declared.OfType<StructDeclarationContext>().Select(ParseStruct).ToList(),
            declared.OfType<VariableDeclarationContext>().Select(declaration => ParseDeclaration(declaration.variableDeclarator(), declaration)).ToList(),
            declared.OfType<ConstArrayDeclarationContext>().Select(constArray => ParseConstArrayDeclaration(constArray)).ToList(),
            declared.OfType<ExternFunctionContext>().Select(ParseExternFunction).ToList(),
            declared.OfType<FunctionContext>().Select(f => ParseFunction(f)).ToList(),
            classes);
    }

    // The unreadable runs found among the declarations and the members of the types.
    private List<SkippedSyntax> skipped = [];

    // The levels of the grammar that error recovery resynchronizes at. A field of a class is part of its class member.
    private static bool IsLevel(IParseTree tree) =>
        tree is StatementContext or TopLevelDeclarationContext or ImportDeclarationContext or UsingDeclarationContext
            or ClassMemberContext or InterfaceMethodContext or StructFieldContext { Parent: StructDeclarationContext };

    // A level is unreadable when it, or what it holds outside the levels nested in it, has an exception or an error node.
    // The error nodes of a list owner and the exception of a block belong to the owner's own runs, so they do not
    // spoil the level around it.
    private static bool IsUnreadable(ParserRuleContext context) =>
        (context.exception is not null && context is not BlockContext)
        || (context.children ?? []).Any(child => child switch
        {
            IErrorNode => context is not (BlockContext or ClassDeclarationContext or StructDeclarationContext or InterfaceDeclarationContext),
            ParserRuleContext nested => !IsLevel(nested) && IsUnreadable(nested),
            _ => false,
        });

    // A child the recovery ended early: a block in it does not end with its own `}`.
    private static bool IsCut(IParseTree child) =>
        child is ParserRuleContext context
        && ((context is BlockContext block && !EndsWithOwnBrace(block)) || (context.children ?? []).Any(IsCut));

    // A block's own `}` is its last child, not the `}` of something the block holds, such as a struct initializer or a
    // nested block, where the recovery may end it. One the recovery conjured counts: it conjures a token only where what
    // follows reads as the text after it.
    private static bool EndsWithOwnBrace(BlockContext block) =>
        block.children?.LastOrDefault() is ITerminalNode { Symbol.Type: var type } && type == CloseBrace;

    // The tokens a child covers, or none for a token the recovery conjured and for a context with no token.
    private static (IToken First, IToken Last)? Extent(IParseTree child) => child switch
    {
        ITerminalNode { Symbol: { TokenIndex: >= 0, Type: not TokenConstants.EOF } token } => (token, token),
        ParserRuleContext { Start: { Type: not TokenConstants.EOF } start, Stop: { } stop } when stop.TokenIndex >= start.TokenIndex => (start, stop),
        _ => null,
    };

    // The children of a list owner in order: each readable level, and in place of each contiguous run of unreadable
    // levels and error nodes the levels a repair reads it as (MissingTokenRepair.cs) or else one SkippedSyntax over the
    // text it covers. Only a run the owner holds whole is repaired: it starts after the owner's first token or after a
    // child the recovery did not cut, and another child or the end of the text follows it. A run the recovery cut is not,
    // since its text goes on outside it: the statement before a token that starts a declaration and no statement, where
    // the recovery resynchronizes at a declaration, and the rest of that statement, which an enclosing block may hold
    // after the block that was cut. A run of conjured tokens covers none, at the end of the text read before it; so does a
    // block's own exception no run covers, at the end of the block.
    private List<(ParserRuleContext? Level, SkippedSyntax? Skipped)> Elements(ParserRuleContext owner)
    {
        var children = owner.children ?? [];
        var elements = new List<(ParserRuleContext?, SkippedSyntax?)>();
        var end = 0;
        IParseTree? before = null;
        bool InRun(IParseTree child) => child is IErrorNode || (child is ParserRuleContext context && IsLevel(context) && IsUnreadable(context));
        void Read(IParseTree child) => end = Extent(child) is var (_, stop) ? stop.StopIndex + 1 : end;

        for (var index = 0; index < children.Count;)
        {
            var child = children[index];
            if (!InRun(child))
            {
                before = child;
                if (child is ParserRuleContext level && IsLevel(level))
                {
                    elements.Add((level, null));
                }

                Read(child);
                index++;
                continue;
            }

            (IToken First, IToken Last)? run = null;
            for (; index < children.Count && InRun(children[index]); index++)
            {
                if (Extent(children[index]) is var (from, to))
                {
                    run = (run?.First ?? from, to);
                }

                Read(children[index]);
            }

            // The run is read through the readable levels after it, up to the next run or a level the recovery cut, as
            // `y =` goes on in `2;`. When that fails, it is read alone, putting back only where its own text stops: the
            // text goes on after it, so a statement begun on an earlier line would end where the text does not.
            var after = index;
            while (after < children.Count && children[after] is ParserRuleContext level && IsLevel(level) && !InRun(level) && !IsCut(level))
            {
                after++;
            }

            var cutBefore = before is { } previous && IsCut(previous);
            bool Whole(int next, IToken last) => (next < children.Count || last.TokenIndex == tokens.Count - 1) && !cutBefore;
            var reach = after > index && Extent(children[after - 1]) is var (_, stop) ? stop : run?.Last;
            var through = reach is not null && Whole(after, reach) ? Repaired(owner, run, reach, fromLineStart: true) : null;
            var repaired = through ?? (after > index && run is var (_, runEnd) && Whole(index, runEnd) ? Repaired(owner, run, runEnd, fromLineStart: false) : null);
            elements.AddRange(repaired?.Select(level => ((ParserRuleContext?)level, (SkippedSyntax?)null))
                ?? [(null, new SkippedSyntax().Mark<SkippedSyntax>(run is var (first, last) ? SpanOf(first, last) : SpanOf(end, end)))]);
            for (; through is not null && index < after; index++)
            {
                before = children[index];
                Read(children[index]);
            }
        }

        if (owner is BlockContext { exception: not null } && !(children.Count > 0 && InRun(children[^1])))
        {
            elements.Add((null, new SkippedSyntax().Mark<SkippedSyntax>(SpanOf(end, end))));
        }

        return elements;
    }

    // The readable levels among the children of a list owner that is not a block; its runs go to the skipped list.
    private List<ParserRuleContext> Readable(ParserRuleContext owner)
    {
        var elements = Elements(owner);
        skipped.AddRange(elements.Where(element => element.Skipped is not null).Select(element => element.Skipped!));
        return elements.Where(element => element.Level is not null).Select(element => element.Level!).ToList();
    }

    private ImportSyntax ParseImport(ImportDeclarationContext importContext)
    {
        return Mark(new ImportSyntax(importContext.Path()), importContext);
    }

    private TypeAliasSyntax ParseTypeAlias(TypeAliasDeclarationContext aliasContext)
    {
        return Mark(Named(new TypeAliasSyntax(aliasContext.IDENTIFIER().GetText(), TypeText(aliasContext.type())) { WrittenType = Written(aliasContext.type()) }, aliasContext.IDENTIFIER()), aliasContext);
    }

    private ConstDeclarationSyntax ParseConstDeclaration(ConstDeclarationContext constContext)
    {
        Maybe<string> type = constContext.type() is { } typeContext
            ? Maybe.From(typeContext.GetText())
            : Maybe<string>.None;
        var name = constContext.IDENTIFIER().GetText();
        var value = ParseExpression(constContext.expression());
        if (type.HasNoValue && TryInferLiteralSuffixType(value, out var suffixType))
        {
            type = Maybe.From(suffixType);
        }

        return Mark(Named(new ConstDeclarationSyntax(
            type,
            name,
            value) { WrittenType = WrittenOptional(constContext.type()) }, constContext.IDENTIFIER()), constContext);
    }

    // A const array is an immutable array declaration; the language frontend places its elements in ROM.
    private DeclarationSyntax ParseConstArrayDeclaration(ConstArrayDeclarationContext constArray)
    {
        var name = constArray.IDENTIFIER().GetText();
        var initialization = Maybe.From<ExpressionSyntax>(
            Mark(new ArrayInitializerSyntax(constArray.arrayInitializer().variableInitializer().Select(ParseVariableInitializer)), constArray));
        return Mark(Named(new DeclarationSyntax(
            TypeText(constArray.type()),
            name,
            Maybe.From(ParseArrayLength(constArray.arraySize(), initialization)),
            initialization,
            isImmutable: true) { WrittenType = Written(constArray.type()) }, constArray.IDENTIFIER()), constArray);
    }

    // A literal suffix is explicit source spelling, so preserve it as the optional const type
    // annotation. Inference for `let` declarations belongs to the language frontend.
    private static bool TryInferLiteralSuffixType(ExpressionSyntax expression, out string type)
    {
        switch (expression)
        {
            case ConstantSyntax constant:
                return IntegerLiteral.TryGetSuffixType(Convert.ToString(constant.Value), out type);
            case UnaryExpressionSyntax { OperatorSymbol: "-" or "+", Operand: var operand }:
                return TryInferLiteralSuffixType(operand, out type);
            default:
                type = "u8";
                return false;
        }
    }

    private EnumSyntax ParseEnum(EnumDeclarationContext enumContext)
    {
        var members = enumContext.enumMember().Select(ParseEnumMember).ToList();
        return Mark(Named(new EnumSyntax(enumContext.IDENTIFIER().GetText(), members), enumContext.IDENTIFIER()), enumContext);
    }

    private EnumMemberSyntax ParseEnumMember(EnumMemberContext enumMemberContext)
    {
        var maybeValue = enumMemberContext.expression() is { } expr
            ? Maybe.From(ParseExpression(expr))
            : Maybe<ExpressionSyntax>.None;
        return Mark(Named(new EnumMemberSyntax(enumMemberContext.IDENTIFIER().GetText(), maybeValue), enumMemberContext.IDENTIFIER()), enumMemberContext);
    }

    private InterfaceSyntax ParseInterface(InterfaceDeclarationContext interfaceContext)
    {
        return Mark(Named(new InterfaceSyntax(
            interfaceContext.IDENTIFIER().GetText(),
            ParseConformances(interfaceContext.conformanceList()),
            Readable(interfaceContext).OfType<InterfaceMethodContext>().Select(ParseInterfaceMethod).ToList())
        {
            WrittenComposedInterfaces = Written(interfaceContext.conformanceList()?.qualifiedIdentifier()),
        }, interfaceContext.IDENTIFIER()), interfaceContext);
    }

    private UnionSyntax ParseUnion(UnionDeclarationContext unionContext)
    {
        return Mark(Named(new UnionSyntax(
            unionContext.IDENTIFIER().GetText(),
            unionContext.type().Select(type => type.GetText()).ToList(),
            ParseTypeParameters(
                unionContext.typeParameterList(),
                unionContext.typeParameterConstraints()),
            ParseConformances(unionContext.conformanceList()))
        {
            WrittenCaseTypes = unionContext.type().Select(Written).ToList(),
            WrittenConformances = Written(unionContext.conformanceList()?.qualifiedIdentifier()),
        }, unionContext.IDENTIFIER()), unionContext);
    }

    private InterfaceMethodSyntax ParseInterfaceMethod(InterfaceMethodContext methodContext)
    {
        var parameters = methodContext.interfaceParameters() is { } parameterContexts
            ? parameterContexts.interfaceParameter().Select(ParseInterfaceParameter).ToList()
            : [];
        var modifiers = methodContext.functionModifier().Select(modifier => modifier.GetText()).ToHashSet(StringComparer.Ordinal);
        var isInline = modifiers.Contains("inline");
        var isPure = modifiers.Contains("pure");
        var returnsRef = methodContext.returnsRef is not null;
        var written = Written(methodContext.type());

        // A body is the method a conforming type takes: the member's own parameters, type, name and modifiers. It
        // shares the member's type as written, so a name written into it is the body's too.
        FunctionSyntax? body = null;
        if (methodContext.block() is { } block)
        {
            body = Mark(Named(new FunctionSyntax(
                TypeText(methodContext.type()),
                methodContext.IDENTIFIER().GetText(),
                parameters,
                ParseBlock(block),
                isInline: isInline,
                isPure: isPure,
                returnsRef: returnsRef) { WrittenType = written }, methodContext.IDENTIFIER()), methodContext);
        }
        else if (methodContext.expression() is { } expression)
        {
            body = Mark(Named(new FunctionSyntax(
                TypeText(methodContext.type()),
                methodContext.IDENTIFIER().GetText(),
                parameters,
                ParseExpressionBody(expression, methodContext.refBody is not null),
                true,
                isInline,
                isPure,
                returnsRef: returnsRef) { WrittenType = written }, methodContext.IDENTIFIER()), methodContext);
        }

        return Mark(Named(new InterfaceMethodSyntax(
            TypeText(methodContext.type()),
            methodContext.IDENTIFIER().GetText(),
            parameters,
            isPure,
            body,
            isInline,
            returnsRef) { WrittenType = written }, methodContext.IDENTIFIER()), methodContext);
    }

    private ParameterSyntax ParseInterfaceParameter(InterfaceParameterContext parameterContext)
    {
        var arrayLength = parameterContext.arraySize() is { } arraySize
            ? Maybe.From(ParseArrayLength(arraySize, Maybe<ExpressionSyntax>.None))
            : Maybe<ExpressionSyntax>.None;
        return Mark(Named(new ParameterSyntax(
            TypeText(parameterContext.type()),
            parameterContext.IDENTIFIER().GetText(),
            Maybe<ExpressionSyntax>.None,
            isReceiver: false,
            isRef: parameterContext.GetChild(0).GetText() == "ref")
        {
            ArrayLength = arrayLength,
            WrittenType = Written(parameterContext.type()),
        }, parameterContext.IDENTIFIER()), parameterContext);
    }

    private static List<string> ParseConformances(ConformanceListContext? conformanceContext)
    {
        return conformanceContext?.qualifiedIdentifier().Select(identifier => identifier.GetText()).ToList() ?? [];
    }

    private StructSyntax ParseStruct(StructDeclarationContext structContext)
    {
        var fields = Readable(structContext).OfType<StructFieldContext>().Select(ParseStructField).ToList();
        return Mark(Named(new StructSyntax(
            structContext.IDENTIFIER().GetText(),
            fields,
            ParseConformances(structContext.conformanceList()),
            typeParameters: ParseTypeParameters(
                structContext.typeParameterList(),
                structContext.typeParameterConstraints()))
        {
            WrittenConformances = Written(structContext.conformanceList()?.qualifiedIdentifier()),
        }, structContext.IDENTIFIER()), structContext);
    }

    private ClassSyntax ParseClass(ClassDeclarationContext classContext)
    {
        var name = classContext.IDENTIFIER().GetText();
        var typeParameters = ParseTypeParameters(
            classContext.typeParameterList(),
            classContext.typeParameterConstraints());
        var isStatic = classContext.STATIC() is not null;
        var members = Readable(classContext).OfType<ClassMemberContext>().ToList();
        var fields = members
            .Select(member => member.structField())
            .Where(field => field is not null)
            .Select(field => ParseStructField(field!))
            .ToList();
        var classConstants = members
            .Select(member => member.classConstDeclaration())
            .Where(constant => constant is not null)
            .ToList();
        var constants = classConstants
            .Where(constant => constant!.constDeclaration() is not null)
            .Select(constant => ParseClassConst(constant!))
            .ToList();
        var constArrays = classConstants
            .Where(constant => constant!.constArrayDeclaration() is not null)
            .Select(constant => ParseConstArrayDeclaration(constant!.constArrayDeclaration()))
            .ToList();
        var staticFields = members
            .Select(member => member.classStaticField())
            .OfType<ClassStaticFieldContext>()
            .Select(field => ParseDeclaration(field.variableDeclarator(), field))
            .ToList();
        var instanceMethods = members
            .Select(member => member.classFunction())
            .Where(function => function is not null)
            .Select(function => ParseClassFunction(function!, typeParameters))
            .ToList();
        var staticMethods = members
            .Select(member => member.classStaticFunction())
            .Where(function => function is not null)
            .Select(function => ParseClassStaticFunction(function!, typeParameters))
            .ToList();

        return Mark(Named(new ClassSyntax
        {
            Name = name,
            IsStatic = isStatic,
            Attributes = ParseAttributes(classContext.attrs()),
            TypeParameters = typeParameters,
            Conformances = ParseConformances(classContext.conformanceList()),
            WrittenConformances = Written(classContext.conformanceList()?.qualifiedIdentifier()),
            Fields = fields,
            Constants = constants,
            ConstArrays = constArrays,
            StaticFields = staticFields,
            InstanceMethods = instanceMethods,
            StaticMethods = staticMethods,
        }, classContext.IDENTIFIER()), classContext);
    }

    private ConstDeclarationSyntax ParseClassConst(ClassConstDeclarationContext constContext)
    {
        var constant = ParseConstDeclaration(constContext.constDeclaration());
        return Mark(new ConstDeclarationSyntax(constant.TypeAnnotation, constant.Name, constant.Value) { WrittenType = constant.WrittenType }.MarkName<ConstDeclarationSyntax>(constant.NameSpan), constContext);
    }

    private StructFieldSyntax ParseStructField(StructFieldContext fieldContext)
    {
        var arrayLength = fieldContext.arraySize() is { } arraySize
            ? Maybe.From(ParseArrayLength(arraySize, Maybe<ExpressionSyntax>.None))
            : Maybe<ExpressionSyntax>.None;
        return Mark(Named(new StructFieldSyntax(TypeText(fieldContext.type()), fieldContext.IDENTIFIER().GetText(), storageOffset: null, arrayLength) { WrittenType = Written(fieldContext.type()) }, fieldContext.IDENTIFIER()), fieldContext);
    }

    private FunctionSyntax ParseFunction(FunctionContext functionContext)
    {
        var parameters = ParseParameters(functionContext.parameters()).ToList();
        var modifiers = functionContext.functionModifier().Select(modifier => modifier.GetText()).ToHashSet(StringComparer.Ordinal);
        var isInline = modifiers.Contains("inline");
        var isPure = modifiers.Contains("pure");
        var attributes = ParseAttributes(functionContext.attrs());
        var typeParameters = ParseTypeParameters(
            functionContext.typeParameterList(),
            functionContext.typeParameterConstraints());
        if (functionContext.block() is { } block)
        {
            return Mark(Named(new FunctionSyntax(
                TypeText(functionContext.type()),
                functionContext.IDENTIFIER().ToString()!,
                parameters,
                ParseBlock(block),
                isInline: isInline,
                isPure: isPure,
                attributes: attributes,
                typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
        }

        var expressionBody = ParseExpressionBody(functionContext.expression(), functionContext.refBody is not null);
        return Mark(Named(new FunctionSyntax(
            TypeText(functionContext.type()),
            functionContext.IDENTIFIER().ToString()!,
            parameters,
            expressionBody,
            true,
            isInline,
            isPure,
            attributes: attributes,
            typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
    }

    private FunctionSyntax ParseClassFunction(
        ClassFunctionContext functionContext,
        IReadOnlyList<TypeParameterSyntax> inheritedTypeParameters)
    {
        var parameters = ParseParameters(functionContext.parameters()).ToList();
        var modifiers = functionContext.functionModifier().Select(modifier => modifier.GetText()).ToHashSet(StringComparer.Ordinal);
        var isInline = modifiers.Contains("inline");
        var isPure = modifiers.Contains("pure");
        var attributes = ParseAttributes(functionContext.attrs());
        var typeParameters = CombineTypeParameters(
            inheritedTypeParameters,
            ParseTypeParameters(functionContext.typeParameterList(), functionContext.typeParameterConstraints()));
        if (functionContext.block() is { } block)
        {
            return Mark(Named(new FunctionSyntax(
                TypeText(functionContext.type()),
                functionContext.IDENTIFIER().ToString()!,
                parameters,
                ParseBlock(block),
                isInline: isInline,
                isPure: isPure,
                attributes: attributes,
                typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
        }

        var expressionBody = ParseExpressionBody(functionContext.expression(), functionContext.refBody is not null);
        return Mark(Named(new FunctionSyntax(
            TypeText(functionContext.type()),
            functionContext.IDENTIFIER().ToString()!,
            parameters,
            expressionBody,
            true,
            isInline,
            isPure,
            attributes: attributes,
            typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
    }

    // `=> expression` is a block that returns the expression, and `=> ref expression` one that returns `ref expression`.
    private BlockSyntax ParseExpressionBody(ExpressionContext expression, bool byRef) =>
        Mark(new BlockSyntax([Mark(new ReturnSyntax(Maybe.From(Returned(expression, byRef))), expression)]), expression);

    // What a return gives back: the value, or with 'ref' the storage it names, as a ref argument names it (#3039).
    private ExpressionSyntax Returned(ExpressionContext expression, bool byRef)
    {
        var value = ParseExpression(expression);
        return byRef ? Mark(new RefArgumentSyntax(value), expression) : value;
    }

    private FunctionSyntax ParseClassStaticFunction(
        ClassStaticFunctionContext functionContext,
        IReadOnlyList<TypeParameterSyntax> inheritedTypeParameters)
    {
        var parameters = ParseParameters(functionContext.parameters()).ToList();
        var modifiers = functionContext.functionModifier().Select(modifier => modifier.GetText()).ToHashSet(StringComparer.Ordinal);
        var isInline = modifiers.Contains("inline");
        var isPure = modifiers.Contains("pure");
        var attributes = ParseAttributes(functionContext.attrs());
        var typeParameters = CombineTypeParameters(
            inheritedTypeParameters,
            ParseTypeParameters(functionContext.typeParameterList(), functionContext.typeParameterConstraints()));
        if (functionContext.block() is { } block)
        {
            return Mark(Named(new FunctionSyntax(
                TypeText(functionContext.type()),
                functionContext.IDENTIFIER().ToString()!,
                parameters,
                ParseBlock(block),
                isInline: isInline,
                isPure: isPure,
                attributes: attributes,
                typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
        }

        var expressionBody = ParseExpressionBody(functionContext.expression(), functionContext.refBody is not null);
        return Mark(Named(new FunctionSyntax(
            TypeText(functionContext.type()),
            functionContext.IDENTIFIER().ToString()!,
            parameters,
            expressionBody,
            true,
            isInline,
            isPure,
            attributes: attributes,
            typeParameters: typeParameters,
                returnsRef: functionContext.returnsRef is not null) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
    }

    private static IReadOnlyList<TypeParameterSyntax> CombineTypeParameters(
        IReadOnlyList<TypeParameterSyntax> inherited,
        IReadOnlyList<TypeParameterSyntax> declared) => inherited
        .Select(parameter => parameter with { IsInherited = true })
        .Concat(declared)
        .ToList();

    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameters(
        TypeParameterListContext? parameterList,
        IEnumerable<TypeParameterConstraintsContext> constraintClauses)
    {
        // A clause that names no parameter of the list, or that is written with no list, keeps its name as a parameter
        // that is not declared, whose error the bind and the check of generic declarations report.
        var constraints = constraintClauses
            .GroupBy(clause => clause.IDENTIFIER().GetText(), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (Clause: SpanOf(group.First()), Constraints: (IReadOnlyList<string>)group
                    .SelectMany(clause => clause.qualifiedIdentifier())
                    .Select(identifier => identifier.GetText())
                    .ToList(), Written: Written(group.SelectMany(clause => clause.qualifiedIdentifier()))),
                StringComparer.Ordinal);
        var declared = (parameterList?.typeParameter() ?? [])
            .Select(parameter => constraints.TryGetValue(parameter.IDENTIFIER().GetText(), out var clause)
                ? new TypeParameterSyntax(parameter.IDENTIFIER().GetText(), clause.Constraints, IsConst: parameter.CONST() is not null) { Clause = clause.Clause, WrittenConstraints = clause.Written, NameSpan = SpanOf(parameter.IDENTIFIER().Symbol, parameter.IDENTIFIER().Symbol) }
                : new TypeParameterSyntax(parameter.IDENTIFIER().GetText(), [], IsConst: parameter.CONST() is not null) { NameSpan = SpanOf(parameter.IDENTIFIER().Symbol, parameter.IDENTIFIER().Symbol) })
            .ToList();
        var declaredNames = declared.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        declared.AddRange(constraints
            .Where(pair => !declaredNames.Contains(pair.Key))
            .Select(pair => new TypeParameterSyntax(pair.Key, pair.Value.Constraints, IsDeclared: false) { Clause = pair.Value.Clause, WrittenConstraints = pair.Value.Written }));
        return declared;
    }

    private FunctionSyntax ParseExternFunction(ExternFunctionContext functionContext)
    {
        return Mark(Named(new FunctionSyntax(
            TypeText(functionContext.type()),
            functionContext.IDENTIFIER().ToString()!,
            ParseParameters(functionContext.parameters()).ToList(),
            Mark(new BlockSyntax([]), functionContext),
            isPure: functionContext.PURE() is not null,
            isExtern: true,
            attributes: ParseAttributes(functionContext.attrs()),
            typeParameters: ParseTypeParameters(functionContext.typeParameterList(), [])) { WrittenType = Written(functionContext.type()) }, functionContext.IDENTIFIER()), functionContext);
    }

    // A function may write attributes before and after its modifiers, as C# writes them before; they are one list.
    private IReadOnlyList<AttributeSyntax> ParseAttributes(params AttrsContext[] lists) => lists
        .SelectMany(list => list.attribute())
        .Select(attribute => new AttributeSyntax(
            attribute.IDENTIFIER().GetText(),
            ParseArguments(attribute.arguments()).ToList()))
        .ToList();

    private IEnumerable<ParameterSyntax> ParseParameters(ParametersContext parameters)
    {
        if (parameters is { } parameterContexts)
        {
            return parameterContexts.parameter().Select(ParseParameter);
        }

        return Enumerable.Empty<ParameterSyntax>();
    }

    private ParameterSyntax ParseParameter(ParameterContext parameterContext)
    {
        if (parameterContext.receiverParameter() is { } receiver)
        {
            return Mark(Named(new ParameterSyntax(
                TypeText(receiver.type()),
                receiver.IDENTIFIER().GetText(),
                Maybe<ExpressionSyntax>.None,
                true) { WrittenType = Written(receiver.type()) }, receiver.IDENTIFIER()), parameterContext);
        }

        var defaultValue = parameterContext.expression() is { } defaultExpression
            ? Maybe.From(ParseExpression(defaultExpression))
            : Maybe<ExpressionSyntax>.None;
        var arrayLength = parameterContext.arraySize() is { } arraySize
            ? Maybe.From(ParseArrayLength(arraySize, Maybe<ExpressionSyntax>.None))
            : Maybe<ExpressionSyntax>.None;
        return Mark(Named(new ParameterSyntax(
            TypeText(parameterContext.type()),
            parameterContext.IDENTIFIER().GetText(),
            defaultValue,
            isReceiver: false,
            isRef: parameterContext.children.OfType<ITerminalNode>().Any(token => token.GetText() == "ref"))
        {
            ArrayLength = arrayLength,
            Attributes = ParseAttributes(parameterContext.attrs()),
            WrittenType = Written(parameterContext.type()),
        }, parameterContext.IDENTIFIER()), parameterContext);
    }

    private BlockSyntax ParseBlock(BlockContext block)
    {
        var statements = Elements(block).Select(element => element.Level is StatementContext statement
            ? ParseStatement(statement)
            : element.Skipped!);
        return Mark(new BlockSyntax(statements.ToList()), block);
    }

    private StatementSyntax ParseStatement(StatementContext statementContext) =>
        Mark(ParseStatementKind(statementContext), statementContext);

    private StatementSyntax ParseStatementKind(StatementContext statementContext)
    {
        if (statementContext.block() is { } block)
        {
            return ParseBlock(block);
        }

        if (statementContext.expression() is { } expression)
        {
            if (expression.assignment() is { } assignment
                && assignment.assignmentOperator().GetText() is var operatorSymbol
                && CompoundAssignmentSyntax.Is(operatorSymbol))
            {
                return CompoundAssignmentSyntax.Statement(
                    ParseLValue(assignment.lvalue()), operatorSymbol, ParseExpression(assignment.expression()),
                    AuthoredText(assignment), AuthoredText(assignment.lvalue()), SpanOf(assignment));
            }

            return new ExpressionStatementSyntax(ParseExpression(expression));
        }

        if (statementContext.constDeclaration() is { } constDeclaration)
        {
            return ParseConstDeclaration(constDeclaration);
        }

        if (statementContext.constArrayDeclaration() is { } constArrayDeclaration)
        {
            return ParseConstArrayDeclaration(constArrayDeclaration);
        }

        if (statementContext.letDeclaration() is { } letDeclaration)
        {
            return ParseLetDeclaration(letDeclaration);
        }

        if (statementContext.conditional() is { } conditional)
        {
            return ParseConditional(conditional);
        }

        if (statementContext.whileLoop() is { } whileLoop)
        {
            return ParseWhileLoop(whileLoop);
        }

        if (statementContext.doWhileLoop() is { } doWhileLoop)
        {
            return ParseDoWhileLoop(doWhileLoop);
        }

        if (statementContext.rangeForLoop() is { } rangeForLoop)
        {
            return ParseRangeForLoop(rangeForLoop);
        }

        if (statementContext.forLoop() is { } forLoop)
        {
            return ParseForLoop(forLoop);
        }

        if (statementContext.switchStatement() is { } switchStatement)
        {
            return ParseSwitch(switchStatement);
        }

        if (statementContext.breakStatement() is not null)
        {
            return new BreakSyntax();
        }

        if (statementContext.continueStatement() is not null)
        {
            return new ContinueSyntax();
        }

        if (statementContext.postfixMutation() is { } postfixMutation)
        {
            return new ExpressionStatementSyntax(ParsePostfixMutation(postfixMutation));
        }

        if (statementContext.initializerAssignment() is { } initializerAssignment)
        {
            var typed = initializerAssignment.typedStructInitializer();
            return new ExpressionStatementSyntax(Mark(new AssignmentSyntax(
                ParseLValue(initializerAssignment.lvalue()),
                "=",
                ParseStructInitializer(typed.structInitializer(), typed.type())), initializerAssignment));
        }

        if (statementContext.refLocalDeclaration() is { } refLocal)
        {
            return ParseRefLocal(refLocal);
        }

        if (statementContext.variableDeclaration() is { } declaration)
        {
            return ParseDeclaration(declaration);
        }

        if (statementContext.returnStatement() is { } returnStatement)
        {
            return ParseReturn(returnStatement);
        }

        throw new InternalCompilerError("Unsupported statement form.");
    }

    private DeclarationSyntax ParseLetDeclaration(LetDeclarationContext letDeclaration)
    {
        var expression = ParseExpression(letDeclaration.expression());
        return Named(new DeclarationSyntax(
            DeclarationSyntax.InferredTypeName,
            letDeclaration.IDENTIFIER().GetText(),
            Maybe<ExpressionSyntax>.None,
            Maybe.From(expression),
            true), letDeclaration.IDENTIFIER());
    }

    private DeclarationSyntax ParseRefLocal(RefLocalDeclarationContext refLocal)
    {
        // The value is kept as written: without a 'ref' of its own it aliases nothing, which the bind reports.
        var value = ParseExpression(refLocal.expression());
        return Named(new DeclarationSyntax(
            TypeText(refLocal.type()),
            refLocal.IDENTIFIER().GetText(),
            Maybe<ExpressionSyntax>.None,
            Maybe.From(refLocal.GetChild(4).GetText() == "ref" ? Mark<ExpressionSyntax>(new RefArgumentSyntax(value), refLocal.expression()) : value))
        {
            IsRefDeclaration = true,
            WrittenType = Written(refLocal.type()),
        }, refLocal.IDENTIFIER());
    }

    private StatementSyntax ParseReturn(ReturnStatementContext returnStatement)
    {
        var maybeExpression = returnStatement.expression() is { } expr
            ? Maybe.From(Returned(expr, returnStatement.byRef() is not null))
            : Maybe<ExpressionSyntax>.None;
        return new ReturnSyntax(maybeExpression);
    }

    private StatementSyntax ParseDeclaration(VariableDeclarationContext declaration)
    {
        return ParseDeclaration(declaration.variableDeclarator(), declaration);
    }

    private DeclarationSyntax ParseDeclaration(VariableDeclaratorContext declaration, ParserRuleContext? span = null)
    {
        var maybeInitialization = declaration.variableInitializer() is { } initializer
            ? Maybe.From(ParseVariableInitializer(initializer))
            : Maybe<ExpressionSyntax>.None;
        var maybeArrayLength = declaration.arraySize() is { } arraySize
            ? Maybe.From(ParseArrayLength(arraySize, maybeInitialization))
            : Maybe<ExpressionSyntax>.None;
        return Mark(Named(new DeclarationSyntax(TypeText(declaration.type()), declaration.IDENTIFIER().GetText(), maybeArrayLength, maybeInitialization) { WrittenType = Written(declaration.type()) }, declaration.IDENTIFIER()), span ?? declaration);
    }

    private ExpressionSyntax ParseArrayLength(ArraySizeContext arraySize, Maybe<ExpressionSyntax> initialization)
    {
        if (arraySize.expression() is { } explicitLength)
        {
            return ParseExpression(explicitLength);
        }

        if (initialization.HasValue && initialization.Value is ArrayInitializerSyntax arrayInitializer)
        {
            return Mark(new ConstantSyntax(arrayInitializer.Elements.Count.ToString()), arraySize);
        }

        return Mark(new ConstantSyntax("0"), arraySize);
    }

    private ExpressionSyntax ParseVariableInitializer(VariableInitializerContext initializer)
    {
        if (initializer.arrayInitializer() is { } arrayInitializer)
        {
            return Mark(new ArrayInitializerSyntax(arrayInitializer.variableInitializer().Select(ParseVariableInitializer)), initializer);
        }

        if (initializer.typedStructInitializer() is { } typedStructInitializer)
        {
            return ParseStructInitializer(typedStructInitializer.structInitializer(), typedStructInitializer.type());
        }

        if (initializer.structInitializer() is { } structInitializer)
        {
            return ParseStructInitializer(structInitializer);
        }

        return ParseExpression(initializer.expression());
    }

    private ExpressionSyntax ParseStructInitializer(StructInitializerContext structInitializer, TypeContext? type = null)
    {
        return Mark(new StructInitializerSyntax(structInitializer.fieldInitializer().Select(ParseFieldInitializer), type?.GetText()) { WrittenType = WrittenOptional(type) }, structInitializer);
    }

    private StructFieldInitializerSyntax ParseFieldInitializer(FieldInitializerContext fieldInitializer)
    {
        var name = fieldInitializer.IDENTIFIER().GetText();
        var expression = fieldInitializer.expression() is { } explicitExpression
            ? ParseExpression(explicitExpression)
            : Mark(IdentifierExpression(fieldInitializer.IDENTIFIER()), fieldInitializer);
        return new StructFieldInitializerSyntax(name, expression);
    }

    private ExpressionSyntax ParseFunctionCall(FunctionCallContext functionCall)
    {
        var name = functionCall.IDENTIFIER().ToString()!;
        return Mark(Named(new FunctionCall(
            name,
            ParseArguments(functionCall.arguments()))
        {
            IsGlobal = functionCall.globalQualifier() is not null,
            IsUnclosed = IsUnclosed(functionCall),
            WrittenTypeArguments = WrittenArguments(functionCall.typeArgumentList()?.typeArgument()),
        }, functionCall.IDENTIFIER()), functionCall);
    }

    private IEnumerable<ExpressionSyntax> ParseArguments(ArgumentsContext? arguments)
    {
        return arguments?.argument()?.Select(ParseArgument) ?? Enumerable.Empty<ExpressionSyntax>();
    }

    private ExpressionSyntax ParseArgument(ArgumentContext argument)
    {
        var expression = argument.refArgument() is { } refArgument
            ? Mark(new RefArgumentSyntax(
                refArgument.callChain() is { } chain
                    ? ParseCallChain(chain)
                    : refArgument.indexExpression() is { } indexExpression
                        ? ParseIndexExpression(indexExpression)
                        : refArgument.memberAccess() is { } memberAccess
                            ? ParseMemberAccess(memberAccess)
                            : Mark(IdentifierExpression(refArgument.IDENTIFIER()), refArgument)), refArgument)
            : ParseExpression(argument.expression());
        return argument.IDENTIFIER() is { } identifier
            ? Mark(new NamedArgumentSyntax(identifier.GetText(), expression), argument)
            : expression;
    }

    private StatementSyntax ParseWhileLoop(WhileLoopContext whileLoop)
    {
        return new WhileSyntax(ParseExpression(whileLoop.expression()), ParseBlock(whileLoop.block()));
    }

    private StatementSyntax ParseDoWhileLoop(DoWhileLoopContext doWhileLoop)
    {
        return new DoWhileSyntax(ParseBlock(doWhileLoop.block()), ParseExpression(doWhileLoop.expression()));
    }

    private StatementSyntax ParseRangeForLoop(RangeForLoopContext rangeForLoop)
    {
        return Named(new RangeForSyntax(
            TypeText(rangeForLoop.type()),
            rangeForLoop.IDENTIFIER().GetText(),
            ParseExpression(rangeForLoop.expression()[0]),
            ParseExpression(rangeForLoop.expression()[1]),
            ParseBlock(rangeForLoop.block())) { WrittenType = Written(rangeForLoop.type()) }, rangeForLoop.IDENTIFIER());
    }

    private StatementSyntax ParseForLoop(ForLoopContext forLoop)
    {
        var initializer = forLoop.forInitializer() is { } init
            ? Maybe.From(ParseForInitializer(init))
            : Maybe<StatementSyntax>.None;
        var condition = forLoop.expression() is { } conditionContext
            ? Maybe.From(ParseExpression(conditionContext))
            : Maybe<ExpressionSyntax>.None;
        var increment = forLoop.forIncrement() is { } incrementContext
            ? Maybe.From(ParseForIncrement(incrementContext))
            : Maybe<ExpressionSyntax>.None;

        return new ForSyntax(initializer, condition, increment, ParseBlock(forLoop.block()));
    }

    private ExpressionSyntax ParseForIncrement(ForIncrementContext increment)
    {
        if (increment.assignment() is { } assignment)
        {
            return ParseAssignment(assignment);
        }

        if (increment.postfixMutation() is { } postfixMutation)
        {
            return ParsePostfixMutation(postfixMutation);
        }

        throw new InternalCompilerError("Unsupported for increment.");
    }

    private ExpressionSyntax ParsePostfixMutation(PostfixMutationContext postfixMutation)
    {
        return Mark(new PostfixMutationSyntax(ParseLValue(postfixMutation.lvalue()), postfixMutation.postfixOperator().GetText()), postfixMutation);
    }

    private StatementSyntax ParseSwitch(SwitchStatementContext switchStatement)
    {
        var subject = ParseExpression(switchStatement.expression());
        var cases = switchStatement.switchCase()
            .Select(ParseSwitchCase)
            .ToList();
        var defaultBlock = switchStatement.switchDefault() is { } switchDefault
            ? Maybe.From(ParseBlock(switchDefault.block()))
            : Maybe<BlockSyntax>.None;

        return new SwitchSyntax(subject, cases, defaultBlock);
    }

    private SwitchCaseSyntax ParseSwitchCase(SwitchCaseContext switchCase)
    {
        return Mark(new SwitchCaseSyntax(switchCase.switchCasePattern().Select(ParseSwitchCasePattern).ToList(), ParseBlock(switchCase.block())), switchCase);
    }

    private SwitchCasePatternSyntax ParseSwitchCasePattern(SwitchCasePatternContext switchCasePattern)
    {
        if (switchCasePattern.typePattern() is { } typePattern)
        {
            var pattern = new SwitchCasePatternSyntax(
                TypeText(typePattern.type()),
                typePattern.IDENTIFIER().GetText(),
                SpanOf(typePattern.IDENTIFIER().Symbol, typePattern.IDENTIFIER().Symbol),
                Written(typePattern.type()));
            Mark(pattern.Start, typePattern);
            return pattern;
        }

        var expressions = switchCasePattern.expression();
        return expressions.Length switch
        {
            1 => new SwitchCasePatternSyntax(ParseExpression(expressions[0])),
            2 => new SwitchCasePatternSyntax(ParseExpression(expressions[0]), ParseExpression(expressions[1])),
            _ => throw new InternalCompilerError("Unsupported switch case pattern."),
        };
    }

    private StatementSyntax ParseForInitializer(ForInitializerContext initializer)
    {
        if (initializer.variableDeclarator() is { } declaration)
        {
            return ParseDeclaration(declaration);
        }

        if (initializer.assignment() is { } assignment)
        {
            return Mark(new ExpressionStatementSyntax(ParseAssignment(assignment)), initializer);
        }

        throw new InternalCompilerError("Unsupported for initializer.");
    }

    private StatementSyntax ParseConditional(ConditionalContext conditional)
    {
        var condition = ParseExpression(conditional.expression());
        var thenBlock = ParseBlock(conditional.block()[0]);
        var elseBlock = ParseElseBlock(conditional);
        return Mark(new IfElseSyntax(condition, thenBlock, elseBlock), conditional);
    }

    private Maybe<BlockSyntax> ParseElseBlock(ConditionalContext conditional)
    {
        if (conditional.conditional() is { } elseIf)
        {
            return Maybe.From(Mark(new BlockSyntax([ParseConditional(elseIf)]), elseIf));
        }

        return conditional.block().Length > 1
            ? Maybe.From(ParseBlock(conditional.block()[1]))
            : Maybe<BlockSyntax>.None;
    }

    // The source of a construct with its own spacing, for messages and reports that quote it.
    private static string AuthoredText(Antlr4.Runtime.ParserRuleContext context) =>
        context.Start.InputStream.GetText(new Antlr4.Runtime.Misc.Interval(context.Start.StartIndex, context.Stop.StopIndex));

    private ExpressionSyntax ParseAssignment(AssignmentContext assignment)
    {
        var lvalue = ParseLValue(assignment.lvalue());
        var operatorSymbol = assignment.assignmentOperator().GetText();
        var value = ParseExpression(assignment.expression());
        return Mark(
            CompoundAssignmentSyntax.Is(operatorSymbol)
                ? CompoundAssignmentSyntax.Expression(lvalue, operatorSymbol, value, SpanOf(assignment))
                : new AssignmentSyntax(lvalue, operatorSymbol, value),
            assignment);
    }

    private ExpressionSyntax ParseExpression(ExpressionContext expression) =>
        Mark(ParseExpressionKind(expression), expression);

    private ExpressionSyntax ParseExpressionKind(ExpressionContext expression)
    {
        if (expression.assignment() is { } assignmentContext)
        {
            return ParseAssignment(assignmentContext);
        }

        if (expression.switchExpression() is { } switchExpression)
        {
            return ParseSwitchExpression(switchExpression);
        }

        if (expression.conditionalExpression() is { } conditionalExpression)
        {
            return ParseConditionalExpression(conditionalExpression);
        }

        throw new NotImplementedException(expression.ToString());
    }

    private ExpressionSyntax ParseSwitchExpression(SwitchExpressionContext switchExpression)
    {
        var subject = ParseConditionalExpression(switchExpression.conditionalExpression());
        var arms = new List<SwitchExpressionArmSyntax>();
        var defaultValue = Maybe<ExpressionSyntax>.None;
        var repeatedDefaults = new List<RepeatedDefaultArm>();
        foreach (var arm in switchExpression.switchExpressionArm())
        {
            if (arm.switchExpressionDefaultArm() is { } defaultArm)
            {
                var value = ParseExpression(defaultArm.expression());
                if (defaultValue.HasValue)
                {
                    repeatedDefaults.Add(new RepeatedDefaultArm(value, SpanOf(defaultArm)));
                }
                else
                {
                    defaultValue = Maybe.From(value);
                }

                continue;
            }

            var caseArm = arm.switchExpressionCaseArm();
            arms.Add(new SwitchExpressionArmSyntax(
                caseArm.switchCasePattern().Select(ParseSwitchCasePattern).ToList(),
                ParseExpression(caseArm.expression())));
        }

        return Mark(new SwitchExpressionSyntax(subject, arms, defaultValue) { RepeatedDefaults = repeatedDefaults }, switchExpression);
    }

    private ExpressionSyntax ParseConditionalExpression(ConditionalExpressionContext conditionalExpression)
    {
        var condition = ParseConditionalOr(conditionalExpression.conditionalOrExpression());
        var branches = conditionalExpression.expression();
        return branches.Length switch
        {
            0 => condition,
            2 => Mark(new ConditionalExpressionSyntax(condition, ParseExpression(branches[0]), ParseExpression(branches[1])), conditionalExpression),
            _ => throw new InternalCompilerError("Unsupported conditional expression."),
        };
    }

    private ExpressionSyntax ParseConditionalOr(ConditionalOrExpressionContext conditionalOr)
    {
        if (conditionalOr.conditionalOrExpression() is { } or)
        {
            var left = ParseConditionalOr(or);
            var right = ParseConditionalAnd(conditionalOr.conditionalAndExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get("||")), conditionalOr);
        }

        return ParseConditionalAnd(conditionalOr.conditionalAndExpression());
    }

    private ExpressionSyntax ParseConditionalAnd(ConditionalAndExpressionContext conditionalAndExpression)
    {
        if (conditionalAndExpression.conditionalAndExpression() is { } conditionalAnd)
        {
            var left = ParseConditionalAnd(conditionalAnd);
            var right = ParseBitwiseOr(conditionalAndExpression.bitwiseOrExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get("&&")), conditionalAndExpression);
        }

        return ParseBitwiseOr(conditionalAndExpression.bitwiseOrExpression());
    }

    private ExpressionSyntax ParseBitwiseOr(BitwiseOrExpressionContext bitwiseOrExpression)
    {
        if (bitwiseOrExpression.bitwiseOrExpression() is { } bitwiseOr)
        {
            var left = ParseBitwiseOr(bitwiseOr);
            var right = ParseBitwiseXor(bitwiseOrExpression.bitwiseXorExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get("|")), bitwiseOrExpression);
        }

        return ParseBitwiseXor(bitwiseOrExpression.bitwiseXorExpression());
    }

    private ExpressionSyntax ParseBitwiseXor(BitwiseXorExpressionContext bitwiseXorExpression)
    {
        if (bitwiseXorExpression.bitwiseXorExpression() is { } bitwiseXor)
        {
            var left = ParseBitwiseXor(bitwiseXor);
            var right = ParseBitwiseAnd(bitwiseXorExpression.bitwiseAndExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get("^")), bitwiseXorExpression);
        }

        return ParseBitwiseAnd(bitwiseXorExpression.bitwiseAndExpression());
    }

    private ExpressionSyntax ParseBitwiseAnd(BitwiseAndExpressionContext bitwiseAndExpression)
    {
        if (bitwiseAndExpression.bitwiseAndExpression() is { } bitwiseAnd)
        {
            var left = ParseBitwiseAnd(bitwiseAnd);
            var right = ParseConditionalEquality(bitwiseAndExpression.equalityExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get("&")), bitwiseAndExpression);
        }

        return ParseConditionalEquality(bitwiseAndExpression.equalityExpression());
    }

    private ExpressionSyntax ParseConditionalEquality(EqualityExpressionContext equalityExpression)
    {
        if (equalityExpression.equalityExpression() is { } equality)
        {
            var left = ParseConditionalEquality(equality);
            var right = ParseRangeMembership(equalityExpression.rangeMembershipExpression());
            return Mark(new BinaryExpressionSyntax(left, right, Operator.Get(equalityExpression.children[1].GetText())), equalityExpression);
        }

        return ParseRangeMembership(equalityExpression.rangeMembershipExpression());
    }

    private ExpressionSyntax ParseRangeMembership(RangeMembershipExpressionContext rangeMembership)
    {
        var subject = ParseShiftExpression(rangeMembership.shiftExpression(0));
        if (rangeMembership.shiftExpression(1) is { } first)
        {
            var start = ParseShiftExpression(first);
            var end = ParseShiftExpression(rangeMembership.shiftExpression(2));
            var lowerBound = Mark(new BinaryExpressionSyntax(subject, start, Operator.Get(">=")), rangeMembership);
            var upperBound = Mark(new BinaryExpressionSyntax(subject, end, Operator.Get("<")), rangeMembership);
            return Mark(new BinaryExpressionSyntax(lowerBound, upperBound, Operator.Get("&&")) { IsRangeMembership = true }, rangeMembership);
        }

        foreach (var comparison in rangeMembership.comparison())
        {
            var right = ParseShiftExpression(comparison.shiftExpression());
            subject = new BinaryExpressionSyntax(subject, right, Operator.Get(comparison.op.Text))
                .Mark<BinaryExpressionSyntax>(SpanOf(rangeMembership.Start, comparison.Stop));
        }

        return subject;
    }

    private LValue ParseLValue(LvalueContext ctx) => Mark(ParseLValueKind(ctx), ctx);

    private LValue ParseLValueKind(LvalueContext ctx)
    {
        // A call is storage only when its method returns ref, which the lowering of ref methods decides (#3039).
        if (ctx.callChain() is { } chain)
        {
            var value = ParseCallChain(chain);
            return value is MemberAccessSyntax member ? new MemberAccessLValue(member) : new CallLValue(value);
        }

        if (ctx.memberAccess() is { } memberAccess)
        {
            return new MemberAccessLValue(ParseMemberAccess(memberAccess));
        }

        if (ctx.indexExpression() is { } indexExpression)
        {
            return new IndexLValue(NamePath.Of(Segments(indexExpression.qualifiedIdentifier().IDENTIFIER(), indexExpression.globalQualifier())), ParseExpression(indexExpression.expression()));
        }

        if (ctx.IDENTIFIER() != null && ctx.children.Count == 1)
        {
            return new IdentifierLValue(ctx.IDENTIFIER().GetText());
        }

        if (ctx.globalQualifier() is not null)
        {
            return new IdentifierLValue(ctx.IDENTIFIER().GetText()) { IsGlobal = true };
        }
        if (ctx.children[0].GetText() == "*")
        {
            // For now, treat *expr lvalue as unsupported in semantic, but keep syntax node
            var inner = ParseExpression((ExpressionContext)ctx.children[1]);
            return new PointerDerefLValue(inner);
        }
        if (ctx.IDENTIFIER() != null && ctx.children.Count >= 4 && ctx.children[1].GetText() == "[")
        {
            var indexExpr = ParseExpression((ExpressionContext)ctx.children[2]);
            return new IndexLValue(NamePath.Of(Segments([ctx.IDENTIFIER()])), indexExpr);
        }
        throw new NotImplementedException("Unsupported lvalue form");
    }

    private ExpressionSyntax ParseAddExpression(AddExpressionContext addExpression)
    {
        if (addExpression.addExpression() is { } addExpr)
        {
            var left = ParseAddExpression(addExpr);
            var right = ParseMultExpression(addExpression.mulExpression());
            var opText = addExpression.children[1].GetText();
            var op = Operator.Get(opText);
            return Mark(new BinaryExpressionSyntax(left, right, op), addExpression);
        }

        return ParseMultExpression(addExpression.mulExpression());
    }

    private ExpressionSyntax ParseShiftExpression(ShiftExpressionContext shiftExpression)
    {
        if (shiftExpression.shiftExpression() is { } shiftExpr)
        {
            var left = ParseShiftExpression(shiftExpr);
            var right = ParseAddExpression(shiftExpression.addExpression());
            var opText = shiftExpression.children[1].GetText();
            var op = Operator.Get(opText);
            return Mark(new BinaryExpressionSyntax(left, right, op), shiftExpression);
        }

        return ParseAddExpression(shiftExpression.addExpression());
    }

    private ExpressionSyntax ParseMultExpression(MulExpressionContext mulExpression)
    {
        if (mulExpression.mulExpression() is { } multExpr)
        {
            var left = ParseMultExpression(multExpr);
            var right = ParseUnary(mulExpression.unaryExpression());
            // children[1] should be '*' or '/'
            var opText = mulExpression.children[1].GetText();
            var op = Operator.Get(opText);
            return Mark(new BinaryExpressionSyntax(left, right, op), mulExpression);
        }

        if (mulExpression.unaryExpression() is { } unary)
        {
            return ParseUnary(unary);
        }

        var l = ParseExpression((ExpressionContext)mulExpression.children[0]);
        var r = ParseExpression((ExpressionContext)mulExpression.children[1]);
        var opTail = mulExpression.children.Count > 2 ? mulExpression.children[2].GetText() : "*";
        var op2 = Operator.Get(opTail);
        return Mark(new BinaryExpressionSyntax(l, r, op2), mulExpression);
    }

    private ExpressionSyntax ParseUnary(UnaryExpressionContext unaryExpression)
    {
        if (unaryExpression.castExpression() is { } castExpression)
        {
            return ParseCast(castExpression);
        }

        if (unaryExpression.unaryExpression() is { } unaryExpr)
        {
            return Mark(new UnaryExpressionSyntax(unaryExpression.children[0].GetText(), ParseUnary(unaryExpr)), unaryExpression);
        }

        return ParsePrimary(unaryExpression.primary());
    }

    private ExpressionSyntax ParseCast(CastExpressionContext castExpression)
    {
        return Mark(new CastSyntax(TypeText(castExpression.type()), ParseUnary(castExpression.unaryExpression())) { WrittenType = Written(castExpression.type()) }, castExpression);
    }

    private ExpressionSyntax ParsePrimary(PrimaryContext primary) => Mark(ParsePrimaryKind(primary), primary);

    private ExpressionSyntax ParsePrimaryKind(PrimaryContext primary)
    {
        if (primary.LITERAL() is { } node)
        {
            return ConstantSyntax.OfToken(node.GetText());
        }

        if (primary.INTERPOLATED_STRING() is { } interpolated)
        {
            return ParseInterpolatedString(interpolated.Symbol);
        }

        if (primary.sizeofExpression() is { } sizeofExpression)
        {
            return new SizeOfSyntax(TypeText(sizeofExpression.type())) { WrittenType = Written(sizeofExpression.type()) };
        }

        if (primary.offsetofExpression() is { } offsetofExpression)
        {
            return new OffsetOfSyntax(TypeText(offsetofExpression.type()), offsetofExpression.IDENTIFIER().GetText()) { WrittenType = Written(offsetofExpression.type()) };
        }

        if (primary.countofExpression() is { } countofExpression)
        {
            return new CountOfSyntax(NamePath.Of(Segments(countofExpression.qualifiedIdentifier().IDENTIFIER(), countofExpression.globalQualifier())));
        }

        if (primary.callChain() is { } chain)
        {
            return ParseCallChain(chain);
        }

        if (primary.memberAccess() is { } memberAccess)
        {
            return ParseMemberAccess(memberAccess);
        }

        if (primary.indexExpression() is { } indexExpression)
        {
            return ParseIndexExpression(indexExpression);
        }

        if (primary.IDENTIFIER() is { } identifier)
        {
            return primary.globalQualifier() is null ? IdentifierExpression(identifier) : new IdentifierSyntax(identifier.GetText()) { IsGlobal = true };
        }

        if (primary.children[0].GetText() == "(")
        {
            return ParseExpression((ExpressionContext)primary.children[1]);
        }
        throw new NotImplementedException();
    }

    // A call, then members of its result: '.name' reads a field of it and '.Name(args)' calls a method on it, as
    // 'walkers[i].Update()' does on an element (#3039).
    private ExpressionSyntax ParseCallChain(CallChainContext chain)
    {
        var current = ParseCallHead(chain.callHead());
        foreach (var link in chain.chainLink())
        {
            var name = link.IDENTIFIER();
            var span = SpanOf(chain.Start, link.Stop);
            current = link.children.OfType<ITerminalNode>().Any(token => token.GetText() == "(")
                ? Named(new FunctionCall(
                    name.GetText(),
                    new[] { current }.Concat(ParseArguments(link.arguments())),
                    hasExplicitReceiver: true)
                {
                    IsUnclosed = IsUnclosed(link),
                    WrittenTypeArguments = WrittenArguments(link.methodTypeArgumentList()?.typeArgument()),
                }.Mark<FunctionCall>(span), name)
                : Named(new MemberAccessSyntax(current, name.GetText()).Mark<MemberAccessSyntax>(span), name);
        }

        return current;
    }

    private ExpressionSyntax ParseCallHead(CallHeadContext head) =>
        head.indexedQualifiedCall() is { } indexed ? ParseIndexedQualifiedCall(indexed)
        : head.qualifiedCall() is { } qualified ? ParseQualifiedCall(qualified)
        : ParseFunctionCall(head.functionCall());

    private ExpressionSyntax ParseIndexedQualifiedCall(IndexedQualifiedCallContext indexedCall)
    {
        // pool.slots[i].Step() calls Step on the element; pool.slots[i].motion.Step() on the
        // element's motion field, a member chain over the indexed element.
        ExpressionSyntax receiver = new IndexExpressionSyntax(
            NamePath.Of(Segments(indexedCall.qualifiedIdentifier().IDENTIFIER(), indexedCall.globalQualifier())),
            ParseExpression(indexedCall.expression()));
        receiver.Mark<ExpressionSyntax>(SpanOf(indexedCall.Start, indexedCall.GetToken(CloseBracket, 0).Symbol));
        var members = indexedCall.IDENTIFIER();
        foreach (var member in members.Take(members.Length - 1))
        {
            receiver = Named(new MemberAccessSyntax(receiver, member.GetText()).Mark<MemberAccessSyntax>(SpanOf(indexedCall.Start, member.Symbol)), member);
        }

        return Mark(Named(new FunctionCall(
            members[^1].GetText(),
            new ExpressionSyntax[] { receiver }.Concat(ParseArguments(indexedCall.arguments())),
            hasExplicitReceiver: true)
        {
            IsUnclosed = IsUnclosed(indexedCall),
            WrittenTypeArguments = WrittenArguments(indexedCall.methodTypeArgumentList()?.typeArgument()),
        }, members[^1]), indexedCall);
    }

    private ExpressionSyntax ParseQualifiedCall(QualifiedCallContext qualifiedCall)
    {
        var identifiers = qualifiedCall.IDENTIFIER();
        return Mark(Named(new QualifiedCallSyntax(
            NamePath.Of(Segments(identifiers[..^1], qualifiedCall.globalQualifier())),
            identifiers[^1].GetText(),
            ParseArguments(qualifiedCall.arguments()))
        {
            IsUnclosed = IsUnclosed(qualifiedCall),
            WrittenTypeArguments = WrittenArguments(qualifiedCall.methodTypeArgumentList()?.typeArgument()),
            WrittenOwnerTypeArguments = WrittenArguments(qualifiedCall.ownerTypeArgumentList()?.typeArgument()),
        }, identifiers[^1]), qualifiedCall);
    }

    // A type's text as the passes read it, which does not spell a 'global::' qualifier (TypeSyntax.Text).
    private string TypeText(TypeContext type) => Written(type).Text;

    // A type as written, with where each of its names is: a keyword type, 'ptr<T>' or a path with type arguments.
    private TypeSyntax Written(TypeContext type)
    {
        if (type.qualifiedIdentifier() is { } path)
        {
            return Written(path, type, WrittenArguments(type.typeArgumentList()?.typeArgument()), type.globalQualifier());
        }

        var keyword = type.Start;
        var arguments = type.type() is { } pointee ? [new TypeArgumentSyntax(Written(pointee), null)] : Array.Empty<TypeArgumentSyntax>();
        return new TypeSyntax(keyword.Text, null, arguments).Mark<TypeSyntax>(SpanOf(type)).MarkName<TypeSyntax>(SpanOf(keyword, keyword));
    }

    private TypeSyntax? WrittenOptional(TypeContext? type) => type is null ? null : Written(type);

    // A path 'A.B' is 'B' qualified by 'A', each with its own span; the arguments belong to the last name.
    // A path after 'global::' starts there, its first name looked up in the global namespace.
    private TypeSyntax Written(QualifiedIdentifierContext path, ParserRuleContext whole, IReadOnlyList<TypeArgumentSyntax> arguments, GlobalQualifierContext? global = null)
    {
        var names = path.IDENTIFIER();
        TypeSyntax? qualifier = null;
        for (var i = 0; i < names.Length; i++)
        {
            var last = i == names.Length - 1;
            qualifier = new TypeSyntax(names[i].GetText(), qualifier, last ? arguments : []) { IsGlobal = i == 0 && global is not null }
                .Mark<TypeSyntax>(last ? SpanOf(whole) : SpanOf((global ?? (ParserRuleContext)path).Start, names[i].Symbol))
                .MarkName<TypeSyntax>(SpanOf(names[i].Symbol, names[i].Symbol));
        }

        return qualifier!;
    }

    private TypeSyntax Written(QualifiedIdentifierContext path) => Written(path, path, []);

    private IReadOnlyList<TypeSyntax> Written(IEnumerable<QualifiedIdentifierContext>? paths) => paths?.Select(Written).ToList() ?? [];

    private IReadOnlyList<TypeArgumentSyntax> WrittenArguments(IEnumerable<TypeArgumentContext>? arguments) =>
        arguments?.Select(argument => argument.type() is { } type
            ? new TypeArgumentSyntax(Written(type), null)
            : new TypeArgumentSyntax(null, argument.GetText())).ToList() ?? [];

    private MemberAccessSyntax ParseMemberAccess(MemberAccessContext memberAccess)
    {
        ExpressionSyntax current;
        var childIndex = 0;
        if (memberAccess.GetChild(0) is IndexExpressionContext indexExpression)
        {
            current = ParseIndexExpression(indexExpression);
            childIndex = 1;
        }
        else if (memberAccess.globalQualifier() is { } global)
        {
            current = Segments([(ITerminalNode)memberAccess.GetChild(1)], global)[0];
            childIndex = 2;
        }
        else
        {
            var first = (ITerminalNode)memberAccess.GetChild(0);
            current = IdentifierExpression(first).Mark<ExpressionSyntax>(SpanOf(first.Symbol, first.Symbol));
            childIndex = 1;
        }

        while (childIndex < memberAccess.ChildCount)
        {
            if (memberAccess.GetChild(childIndex).GetText() != ".")
            {
                throw new InternalCompilerError("Unsupported member access syntax.");
            }

            var member = ((ITerminalNode)memberAccess.GetChild(childIndex + 1)).Symbol;
            current = new MemberAccessSyntax(current, member.Text).Mark<MemberAccessSyntax>(SpanOf(memberAccess.Start, member)).MarkName<MemberAccessSyntax>(SpanOf(member, member));
            childIndex += 2;
        }

        return (MemberAccessSyntax)current;
    }

    private ExpressionSyntax ParseIndexExpression(IndexExpressionContext indexExpression)
    {
        return Mark(new IndexExpressionSyntax(NamePath.Of(Segments(indexExpression.qualifiedIdentifier().IDENTIFIER(), indexExpression.globalQualifier())), ParseExpression(indexExpression.expression())), indexExpression);
    }

    // The names of a qualified name, each where it is written, which a scope binds.
    private IReadOnlyList<IdentifierSyntax> Segments(IEnumerable<ITerminalNode> names) => Segments(names, null);

    // After 'global::', the first name starts at it and is looked up in the global namespace.
    private IReadOnlyList<IdentifierSyntax> Segments(IEnumerable<ITerminalNode> names, GlobalQualifierContext? global) =>
        names.Select((name, index) => index == 0 && global is not null
            ? new IdentifierSyntax(name.GetText()) { IsGlobal = true }.Mark<IdentifierSyntax>(SpanOf(global.Start, name.Symbol))
            : new IdentifierSyntax(name.GetText()).Mark<IdentifierSyntax>(SpanOf(name.Symbol, name.Symbol))).ToList();

    /// <summary>
    /// Turns what the lexer and the parser report into syntax errors at the text they cover: the parser's at the token
    /// it stopped at, with <see cref="SyntaxErrorHints"/> saying what to write instead, and the lexer's at the characters
    /// no token starts with.
    /// </summary>
    private sealed class SyntaxErrorCollector(RetroSharpParser parser) : IAntlrErrorListener<IToken>, IAntlrErrorListener<int>
    {
        public List<Diagnostic> Diagnostics { get; } = [];

        public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line,
            int charPositionInLine, string msg, RecognitionException e) =>
            Add(parser.SpanOf(offendingSymbol, offendingSymbol),
                SyntaxErrorHints.Describe(offendingSymbol, msg, (ITokenStream)((AntlrParser)recognizer).InputStream));

        // The lexer reports from where the token it could not match starts up to the character it stopped at.
        public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line,
            int charPositionInLine, string msg, RecognitionException e)
        {
            var stopped = ((Lexer)recognizer).CharIndex;
            var start = ((LexerNoViableAltException)e).StartIndex;
            Add(parser.SpanOf(start, Math.Max(stopped, start) + 1), msg);
        }

        public void Add(SourceSpan span, string message) =>
            Diagnostics.Add(new Diagnostic(DiagnosticCodes.SyntaxError, DiagnosticSeverity.Error, message, span));
    }
}
