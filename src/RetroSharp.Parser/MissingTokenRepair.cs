using Antlr4.Runtime.Misc;
using Antlr4.Runtime.Tree;
using AntlrParser = RetroSharp.Parser.Antlr.RetroSharpParser;
using static RetroSharp.Parser.Antlr.RetroSharpParser;

namespace RetroSharp.Parser;

// Reads the levels of a list owner that the recovery left unreadable as Roslyn reads an expression cut short: with the
// tokens it lacks conjured where the text stops. ANTLR conjures a missing token inside a rule, but when adaptive
// prediction fails at the start of a statement or declaration, as for `x.`, `x.M(` or `a +`, it never enters one, and
// its recovery leaves no context that holds the partial expression.
public partial class RetroSharpParser
{
    // What a repair may conjure before one token, in the order tried: the closer of the innermost open bracket (the
    // grammar's brackets are balanced, so no other closer passes), the end of a statement, then a missing operand or
    // name, which may only come first, then a block, which may come once.
    private static readonly int CloseBrace = TokenType("}");
    private static readonly int CloseBracket = TokenType("]");
    private static readonly int[] Closing = [TokenType(")"), CloseBracket, CloseBrace, TokenType(";")];
    private static readonly int OpenBrace = TokenType("{");
    private static readonly int OpenBracket = TokenType("[");

    private static int TokenType(string literal) =>
        Enumerable.Range(1, AntlrParser._ATN.maxTokenType)
            .First(type => AntlrParser.DefaultVocabulary.GetLiteralName(type) == $"'{literal}'");

    /// <summary>
    /// The levels a run of <paramref name="owner"/> reads as with what is missing put back, or null when no repair
    /// reads it. The run's tokens, through <paramref name="end"/>, follow the owner's own opening tokens, up to its
    /// <c>{</c> (none for the program), and are read with the owner's rule up to the end, under
    /// <see cref="BailErrorStrategy"/>. Where the text stops being readable, the furthest token the parser examined
    /// (adaptive prediction looks no further than some alternative is viable), what is missing is put back there, or
    /// else, with <paramref name="fromLineStart"/>, at the start of its line, and the run is read again. Before one token
    /// the conjured ones are at most one operand, first, then closers, ends of statements and one block opener: each
    /// closer closes an open bracket and two ends never pass in a row, so the repair ends. The tokens after the run's
    /// own, through <paramref name="end"/>, are the readable levels that follow it: after the run's tokens the repair
    /// puts back only at the end of the read, and no block anywhere, so that a statement of the run may go on
    /// in the levels and a declaration or block the source opens may hold them, but no bracket or block conjured for the
    /// run takes them in.
    /// </summary>
    private List<ParserRuleContext>? Repaired(ParserRuleContext owner, (IToken First, IToken Last)? run, IToken end, bool fromLineStart)
    {
        if (run is not var (first, last) || Opening(owner) is not { } opening)
        {
            return null;
        }

        var opened = opening.Count();
        var stream = opening.Concat(tokens.Skip(first.TokenIndex).Take(end.TokenIndex - first.TokenIndex + 1))
            .Select(token => (IToken)new CommonToken(token)).ToList();
        var runEnd = stream[opened + last.TokenIndex - first.TokenIndex];
        var read = ReadRun(stream, owner);
        var conjuredAt = -1;
        var conjured = new List<int>();
        while (read.Owner is null)
        {
            // Nothing is put back before the first token: a run is read from a token of its own.
            if (read.Stop is not (> 0 and var stop))
            {
                return null;
            }

            // Where the text stops, then the start of its line: a statement on the next line, as `y = 2;` after `a +`,
            // reads as part of the one cut short, up to a token such as `=` that no expression goes on with. Never before
            // the run's first token or before what an earlier repair put back; the end of the text has no line.
            var lowest = Math.Max(Math.Max(conjuredAt + 1, opened), 1);
            var lineStart = stop;
            while (stop < stream.Count && lineStart > lowest && stream[lineStart - 1].Line == stream[stop].Line)
            {
                lineStart--;
            }

            var points = fromLineStart && lineStart < stop && stream[lineStart - 1].Line < stream[stop].Line ? new[] { stop, lineStart } : [stop];
            var repair = points
                .Select(point => RepairedAt(stream, owner, point, stop, point == conjuredAt + 1 ? conjured : []))
                .FirstOrDefault(repair => repair is not null);
            if (repair is null)
            {
                return null;
            }

            (stream, read, conjuredAt, conjured) = repair.Value;
        }

        var atTheEnd = stream.Skip(stream.IndexOf(runEnd) + 1).SkipWhile(token => token is not ConjuredToken).All(token => token is ConjuredToken);
        var block = stream.Any(token => token is ConjuredToken && token.Type == OpenBrace);
        return end == last || (atTheEnd && !block)
            ? read.Owner.children.OfType<ParserRuleContext>().Where(IsLevel).ToList()
            : null;
    }

    // The stream with tokens put back before the token at point until the parser reads past the token at stop, where
    // the text stopped being readable, or reads the owner, or null when no candidate is read. The candidates go after
    // those already conjured at that point, and the parser must read each one.
    private static (List<IToken> Stream, (ParserRuleContext? Owner, int? Stop) Read, int ConjuredAt, List<int> Conjured)? RepairedAt(
        List<IToken> stream, ParserRuleContext owner, int point, int stop, IEnumerable<int> before)
    {
        var conjured = before.ToList();
        for (var at = point; ; at++, stop++)
        {
            var candidates = Closing
                .Append(conjured.Count == 0 ? RetroSharpLexer.IDENTIFIER : -1)
                .Append(conjured.Contains(OpenBrace) ? -1 : OpenBrace)
                .Where(type => type >= 0);
            var offset = stream[at - 1].StopIndex + 1;
            var repair = candidates
                .Select(type => (Type: type, Stream: stream.Take(at).Append(new ConjuredToken(stream[at - 1], type, offset)).Concat(stream.Skip(at)).ToList()))
                .Select(trial => (trial.Type, trial.Stream, Read: ReadRun(trial.Stream, owner)))
                .FirstOrDefault(trial => trial.Read.Owner is not null || trial.Read.Stop > at);
            if (repair.Stream is null)
            {
                return null;
            }

            conjured.Add(repair.Type);
            stream = repair.Stream;
            if (repair.Read.Owner is not null || repair.Read.Stop > stop + 1)
            {
                return (stream, repair.Read, at, conjured);
            }
        }
    }

    // The tokens of an owner that open it, from its first token through its `{`: none for the program, and no repair for
    // an owner without one.
    private IEnumerable<IToken>? Opening(ParserRuleContext owner) =>
        owner is ProgramContext
            ? []
            : owner.GetToken(OpenBrace, 0)?.Symbol is { } brace
                ? tokens.Skip(owner.Start.TokenIndex).Take(brace.TokenIndex - owner.Start.TokenIndex + 1)
                : null;

    // The owner the tokens read as, or where the text stops being readable: the furthest token the parser examined. An
    // owner that ends before the last token has a stray closer, which no conjured token puts right: it has neither.
    private static (ParserRuleContext? Owner, int? Stop) ReadRun(IReadOnlyList<IToken> stream, ParserRuleContext owner)
    {
        var input = new FurthestTokenStream(new ListTokenSource(stream.ToList()));
        var parser = new AntlrParser(input) { ErrorHandler = new BailErrorStrategy() };
        parser.RemoveErrorListeners();
        try
        {
            ParserRuleContext read = owner switch
            {
                BlockContext => parser.block(),
                ClassDeclarationContext => parser.classDeclaration(),
                StructDeclarationContext => parser.structDeclaration(),
                InterfaceDeclarationContext => parser.interfaceDeclaration(),
                _ => parser.program(),
            };
            return input.LA(1) == TokenConstants.EOF ? (read, null) : (null, null);
        }
        catch (ParseCanceledException)
        {
            return (null, input.Furthest);
        }
    }

    // A call whose `)` a repair conjured: the source stops before it.
    private static bool IsUnclosed(ParserRuleContext call) => call.Stop is ConjuredToken;

    // An identifier the grammar reads as an expression; one a repair conjured is the missing operand.
    private ExpressionSyntax IdentifierExpression(ITerminalNode identifier) =>
        identifier.Symbol is ConjuredToken
            ? new MissingExpressionSyntax().Mark<MissingExpressionSyntax>(SpanOf(identifier.Symbol, identifier.Symbol))
            : new IdentifierSyntax(identifier.GetText());

    // A token a repair put back: empty, at the end of the text read before it. A missing name reads as empty, as
    // Roslyn's missing identifier.
    private sealed class ConjuredToken : CommonToken
    {
        public ConjuredToken(IToken neighbour, int type, int at)
            : base(neighbour)
        {
            Type = type;
            Text = "";
            StartIndex = at;
            StopIndex = at - 1;
        }
    }

    private sealed class FurthestTokenStream(ITokenSource source) : CommonTokenStream(source)
    {
        public int Furthest { get; private set; }

        public override IToken LT(int k)
        {
            var token = base.LT(k);
            if (k > 0 && token is not null)
            {
                Furthest = Math.Max(Furthest, token.TokenIndex);
            }

            return token!;
        }
    }

    /// <summary>
    /// The recovery of the tree a text with syntax errors is read into (<see cref="Read"/>): ANTLR's, except that a
    /// <c>[</c> before the token the error is found at does not end the resynchronization. Adaptive prediction read that
    /// <c>[</c> as part of the text, an index, as in <c>players[1].</c>; ANTLR's resync set holds <c>[</c> because it
    /// starts the attributes of the next declaration, so it would end the block there and leave the rest of the statement
    /// outside it. A <c>[</c> at or after that token resynchronizes as ANTLR's does: the next declaration's attributes
    /// still end a body left open. It reports nothing: the syntax errors are those of ANTLR's own recovery, which reports
    /// more where this one reads further.
    /// </summary>
    private sealed class IndexRecovery : DefaultErrorStrategy
    {
        private int errorAt;

        public override void Recover(Antlr4.Runtime.Parser recognizer, RecognitionException e)
        {
            errorAt = e.OffendingToken?.TokenIndex ?? recognizer.InputStream.Index;
            base.Recover(recognizer, e);
        }

        public override void Sync(Antlr4.Runtime.Parser recognizer)
        {
            errorAt = recognizer.InputStream.Index;
            base.Sync(recognizer);
        }

        protected override void ConsumeUntil(Antlr4.Runtime.Parser recognizer, IntervalSet set)
        {
            var type = recognizer.InputStream.LA(1);
            while (type != TokenConstants.EOF && (!set.Contains(type) || (type == OpenBracket && recognizer.InputStream.Index < errorAt)))
            {
                recognizer.Consume();
                type = recognizer.InputStream.LA(1);
            }
        }
    }
}
