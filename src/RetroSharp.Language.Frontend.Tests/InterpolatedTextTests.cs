using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// Interpolated text stands only as the argument of a text sink's parameter, its holes are the numbers and strings the
/// language shows with the widths and formats it takes, or the type the sink's <c>Value</c> takes, which takes neither
/// (#3376), and a text sink declares what its text needs (#1224): anything
/// else is a bind error at what is written, which says what to write instead.
/// </summary>
public sealed class InterpolatedTextTests
{
    private const string Sink = """
        [text_sink] struct Probe
        {
            void Begin(u8 x) { }
            void Text(string text) { }
            void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { }
            void Value(Shape shape) { }
        }
        enum Shape { Dot }
        static class Out { static void Print(u8 x, [text_sink_args("x")] Probe text) { } static void Note(string text) { } }
        [text_sink] struct Other { void Begin(u8 x) { } }
        enum Mode { Idle }
        const string Name = "AB";
        void Take(string text) { }
        void Put(u8 value, string text) { }
        """;

    [Theory]
    [InlineData("let t = $\"A\";", "$\"A\"", DiagnosticCodes.InterpolatedText, "Interpolated text makes no string: it is passed only to a parameter that takes text, and cannot be stored, returned, compared or passed to any other parameter.")]
    [InlineData("Take($\"A{n}\");", "$\"A{n}\"", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Out.Note($\"A\");", "$\"A\"", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Put(n, $\"A\");", "$\"A\"", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("bool same = $\"A\" == \"A\";", "$\"A\"", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Out.Print(1, $\"{n:F2}\");", "{n:F2}", DiagnosticCodes.InterpolatedText, "The format 'F2' of 'n' is none interpolated text takes: write D or X, decimal or hexadecimal, with the least number of digits after it, such as {n:D6} or {n:X2}.")]
    [InlineData("Out.Print(1, $\"{n:D123}\");", "{n:D123}", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Out.Print(1, $\"{n:D1x}\");", "{n:D1x}", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Out.Print(1, $\"{n,200}\");", "{n,200}", DiagnosticCodes.InterpolatedText, "The width '200' of 'n' is no number from -127 to 127: write {n,5} to right-align it in 5 characters, or {n,-5} to left-align it.")]
    [InlineData("Out.Print(1, $\"{on}\");", "{on}", DiagnosticCodes.InterpolatedText, "'on' is a value of type 'bool', which interpolated text does not show: a hole takes a u8, i8, u16, i16, a string or a Shape.")]
    [InlineData("Out.Print(1, $\"{Mode.Idle}\");", "{Mode.Idle}", DiagnosticCodes.InterpolatedText, null)]
    [InlineData("Out.Print(1, $\"{Name,3}\");", "{Name,3}", DiagnosticCodes.InterpolatedText, "'Name' is a string, which takes no width or format: write the text as it should show.")]
    [InlineData("Out.Print(1, $\"{Shape.Dot:D2}\");", "{Shape.Dot:D2}", DiagnosticCodes.InterpolatedText, "'Shape.Dot' is a Shape, which takes no width or format: write it as it should show.")]
    [InlineData("Out.Print(1, n);", "n", DiagnosticCodes.CallArgumentMismatch, null)]
    [InlineData("Other other; Out.Print(1, other);", "other", DiagnosticCodes.CallArgumentMismatch, null)]
    [InlineData("Out.Print(1, $\"HP {hp}\");", "{hp}", DiagnosticCodes.TextSinkDeclaration, "Text sink 'Probe' declares no 'Signed', which 'hp', an i8, needs: declare void Signed(i16 value, i8 alignment, u8 digits, u8 width).")]
    public void Text_the_language_does_not_take_is_an_error_at_it(string statement, string located, string code, string? message)
    {
        var source = $$"""
            {{Sink}}
            void Main() { u8 n = 1; i8 hp = -1; bool on = true; {{statement}} }
            """;

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), code, source, located);

        Assert.Equal(message ?? error.Message, error.Message);
    }

    // A sink with no Value that takes a value, without one or with one of no parameter, shows no other type: the error
    // names only the numbers and strings.
    [Theory]
    [InlineData("")]
    [InlineData("void Value() { }")]
    public void A_hole_of_another_type_for_a_sink_with_no_value_member_is_an_error_naming_numbers_and_strings(string value)
    {
        var source = $$"""
            [text_sink] struct Plain { void Begin() { } void Text(string text) { } {{value}} }
            void Say(Plain text) { }
            void Main() { bool on = true; Say($"{on}"); }
            """;

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.InterpolatedText, source, "{on}");

        Assert.Equal("'on' is a value of type 'bool', which interpolated text does not show: a hole takes a u8, i8, u16, i16 or a string.", error.Message);
    }

    [Theory]
    [InlineData("[text_sink] struct Plain { void Begin() { } } static class Out { static u8 Print(Plain text) { return 0; } }", "Print",
        "'Print' takes text through 'text', so it returns nothing: its call stands as a statement, after the calls that write its text. Declare it void.")]
    [InlineData("[text_sink] struct Plain { void Begin() { } } static class Out { static void Print(Plain text, [text_sink_args(\"x\")] u8 x) { } }", "[text_sink_args(\"x\")] u8 x",
        "[text_sink_args] goes on a parameter of a text sink type, which 'x' of 'Print' is not.")]
    [InlineData("[text_sink] struct Plain { void Begin(u8 x) { } } static class Out { static void Print([text_sink_args(\"x\")] Plain text, u8 x) { } }", "\"x\"",
        "[text_sink_args] names \"x\", which is no parameter of 'Print' before 'text': name, as strings, the parameters written before the text that Begin takes.")]
    [InlineData("[text_sink] struct Plain { void Begin(u8 x) { } } static class Out { static void Print(u8 x, [text_sink_args(\"x\")] Plain text) { } static void Pass(u8 x, [text_sink_args(\"y\")] Plain text) { Out.Print(x, text); } }", "\"y\"",
        "[text_sink_args] names \"y\", which is no parameter of 'Pass' before 'text': name, as strings, the parameters written before the text that Begin takes.")]
    [InlineData("[packed] struct Plain { u8 x; }", "Plain", "Type 'Plain' has the attribute [packed]. The only supported attribute is [text_sink].")]
    [InlineData("[flags] enum Plain { A }", "Plain", "Type 'Plain' has the attribute [flags]. The only supported attribute is [opaque].")]
    [InlineData("[text_sink] static class Plain { }", "Plain",
        "Text sink 'Plain' is static, but the program writes all its text through one instance of it: declare it as a struct without type parameters.")]
    [InlineData("[text_sink] struct Plain<T> { }", "Plain",
        "Text sink 'Plain' is generic, but the program writes all its text through one instance of it: declare it as a struct without type parameters.")]
    [InlineData("[text_sink] struct Plain { void Begin(Hero hero) { } } struct Hero { u8 x; } void Show(this Hero self, [text_sink_args(\"self\")] Plain text) { }", "\"self\"",
        "[text_sink_args] names \"self\", the receiver of 'Show', which Begin cannot take: take the value Begin needs as a parameter written before 'text'.")]
    [InlineData("[text_sink] struct Plain { void Begin() { } } static class Out { static void Pair(Plain left, Plain right) { } }", "Pair",
        "'Pair' takes text through 'left' and 'right', but a call writes one text: take the text through one parameter, and the other text in a call of its own.")]
    [InlineData("[text_sink] struct Plain { void Begin(u8 x) { } } static class Out { static void Print(Plain text) { } }", "Plain text",
        "Begin of text sink 'Plain' takes 1 value, but [text_sink_args] on 'text' of 'Print' names no value: name, as strings, the parameters written before 'text' whose values Begin takes, in its order.")]
    public void A_text_sink_declaration_the_language_does_not_take_is_an_error_at_it(string declarations, string located, string message)
    {
        var source = $"{declarations}\nvoid Main() {{ }}";

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.TextSinkDeclaration, source, located);

        Assert.Equal(message, Assert.Single(error.Diagnostics).Message);
    }

    private const string Placed = """
        [text_sink] struct Pair { void Begin(u8 x, u8 y) { } void Text(string text) { } }
        [text_sink] struct Wrap { Pair line; void Begin(u8 y) { line.Begin(0, y); } void Text(string text) { line.Text(text); } }
        static class Out
        {
            static void Show(u8 x, u8 y, [text_sink_args("x", "y")] Pair text) { }
            static void Put(u8 col, u8 row = 4, [text_sink_args("col", "row")] Pair text) { }
        }
        static class Kept { static Pair text; }
        """;

    // A text passed on started where the call that wrote it started it (#3419): passed with another start, or a sink no
    // call wrote text to, it could not show where the source says, so the call is an error that says what to write.
    [Theory]
    [InlineData("Out.Show(x, y + 1, text);", "Out.Show(x, y + 1, text)", "'x' and 'y'")]
    [InlineData("Out.Show(y, x, text);", "Out.Show(y, x, text)", "'x' and 'y'")]
    [InlineData("y += 1; Out.Show(x, y, text);", "Out.Show(x, y, text)", "'x' and 'y'")]
    [InlineData("Out.Put(x, text: text);", "Out.Put(x, text: text)", "'col' and 'row'")]
    public void A_text_passed_on_with_another_start_is_an_error_at_the_call(string body, string call, string receiver)
    {
        var source = $$"""
            {{Placed}}
            void Lower(u8 x, u8 y, [text_sink_args("x", "y")] Pair text) { {{body}} }
            void Main() { Lower(2, 3, "A"); }
            """;

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.TextSinkDeclaration, source, call);

        Assert.Equal(
            $"'text' is the text a call of 'Lower' wrote, which started at the 'x' and 'y' that call gave 'Lower', so it shows only there: pass them on as its {receiver}, as 'Lower' was given them and without writing them, and choose where the text shows at the call that writes it.",
            error.Message);
    }

    [Theory]
    [InlineData("void Main() { Out.Show(1, 2, Kept.text); }", "Out.Show(1, 2, Kept.text)", "Kept.text")]
    [InlineData("void Lower(u8 x, u8 y, [text_sink_args(\"x\", \"y\")] Pair text) { Pair other; Out.Show(x, y, other); } void Main() { Lower(2, 3, \"A\"); }", "Out.Show(x, y, other)", "other")]
    [InlineData("struct Holder { Pair line; } void Lower(u8 x, u8 y, Holder held) { Out.Show(x, y, held.line); } void Main() { Holder held; Lower(2, 3, held); }", "Out.Show(x, y, held.line)", "held.line")]
    public void A_sink_no_call_wrote_text_to_is_an_error_at_the_call_it_is_passed_to(string program, string call, string value)
    {
        var source = $"{Placed}\n{program}";

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.TextSinkDeclaration, source, call);

        Assert.Equal(
            $"'{value}' is no text a call wrote, so nothing started it: pass the text itself, a string or $\"...\", or, in a function that takes text, its text parameter.",
            error.Message);
    }

    // A text passed on with the start it was written with, by position or by name, compiles, and so does a sink its sink
    // holds, which the holder's Begin started.
    [Theory]
    [InlineData("void Lower(u8 x, u8 y, [text_sink_args(\"x\", \"y\")] Pair text) { Out.Show(x, y, text); Out.Show(x, y, text); }")]
    [InlineData("void Lower(u8 x, u8 y, [text_sink_args(\"x\", \"y\")] Pair text) { Out.Show(text: text, y: y, x: x); }")]
    [InlineData("void Lower(u8 x, u8 y, [text_sink_args(\"x\", \"y\")] Pair text) { Out.Put(x, y, text); }")]
    [InlineData("void Lower(u8 x, u8 y, [text_sink_args(\"y\")] Wrap text) { Out.Show(0, y, text.line); }")]
    public void A_text_passed_on_with_its_start_compiles(string lower)
    {
        var source = $"{Placed}\n{lower}\nvoid Main() {{ Lower(2, 3, \"A\"); }}";

        Assert.Null(Record.Exception(() => Prepared.Finalized(Parse(source))));
    }

    // Text compiles wherever a sink parameter stands: first, after a value, or passed on from a function that took it.
    [Theory]
    [InlineData("void Say(Plain text) { } void Main() { Say($\"A\"); }")]
    [InlineData("void Say(u8 n, Plain text) { } void Main() { u8 n = 1; Say(n, $\"{n,-127}{n,127}\"); }")]
    [InlineData("void Inner(Plain text) { } void Say(Plain text) { Inner(text); } void Main() { Say($\"A\"); }")]
    [InlineData("void Say(Plain text) { } void Tell(u8 n) => Say($\"{n}\"); void Main() { Tell(1); }")]
    [InlineData("[text_sink] struct Bare { } void Keep(Bare text) { } void Main() { }")]
    [InlineData("void Say(Plain text) { } void Main() { Shape shape = Shape.Dot; Say($\"{Shape.Dot}{shape}\"); }")]
    public void Text_passed_to_a_sink_parameter_compiles(string program)
    {
        var source = $$"""
            [text_sink] struct Plain { void Begin() { } void Text(string text) { } void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { } void Value(Shape shape) { } }
            enum Shape { Dot }
            {{program}}
            """;

        Assert.Null(Record.Exception(() => Prepared.Finalized(Parse(source))));
    }

    [Fact]
    public void Text_sink_overloaded_and_generic_value_methods_compile_and_specialize()
    {
        const string source = """
            struct CharBuffer<const N> { u8 chars[N]; }
            enum Shape { Dot }
            [text_sink] struct Inner
            {
                u8 total;
                void Begin(u8 x) { total = x; }
                void Text(string text) { }
                void Value(Shape shape) { total += (u8)shape; }
                void Value<const N>(CharBuffer<N> buf)
                {
                    for (u8 i = 0; i < N; i += 1)
                    {
                        total += buf.chars[i];
                    }
                }
            }
            [text_sink] struct Outer
            {
                Inner inner;
                void Begin(u8 x) { inner.Begin(x); }
                void Text(string text) { inner.Text(text); }
                void Value(Shape shape) { inner.Value(shape); }
                void Value<const N>(CharBuffer<N> buf) { inner.Value(buf); }
            }
            static class Out
            {
                static void Print(u8 x, [text_sink_args("x")] Inner text) { }
                static void PrintOuter(u8 x, [text_sink_args("x")] Outer text) { }
            }
            void PrintGeneric<const M>(CharBuffer<M> b)
            {
                Out.Print(1, $"G:{b}");
            }
            void Main()
            {
                CharBuffer<4> small;
                CharBuffer<8> wide;
                Out.Print(1, $"{Shape.Dot}{small}");
                Out.PrintOuter(2, $"> {wide}");
                PrintGeneric(small);
            }
            """;

        Assert.Null(Record.Exception(() => Prepared.Finalized(Parse(source))));
    }

    [Fact]
    public void Text_sink_generic_value_rejects_format_and_alignment_and_matches_type_aliases()
    {
        const string valid = """
            struct CharBuffer<const N> { u8 chars[N]; }
            type Line4 = CharBuffer<4>;
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(CharBuffer<N> buf) { }
            }
            void Say(Sink text) { }
            void Main() { Line4 line; Say($"{line}"); }
            """;
        Assert.Null(Record.Exception(() => Prepared.Finalized(Parse(valid))));

        const string formatted = """
            struct CharBuffer<const N> { u8 chars[N]; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(CharBuffer<N> buf) { }
            }
            void Say(Sink text) { }
            void Main() { CharBuffer<4> line; Say($"{line:D2}"); }
            """;
        var formatError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(formatted)), DiagnosticCodes.InterpolatedText, formatted, "{line:D2}");
        Assert.Equal("'line' is a CharBuffer<4>, which takes no width or format: write it as it should show.", formatError.Message);

        const string unmatchedStruct = """
            struct CharBuffer<const N> { u8 chars[N]; }
            struct Point { u8 x; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(CharBuffer<N> buf) { }
            }
            void Say(Sink text) { }
            void Main() { Point p; Say($"{p}"); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(unmatchedStruct)), DiagnosticCodes.AggregateOperand, unmatchedStruct, "p");

        const string bareArray = """
            struct CharBuffer<const N> { u8 chars[N]; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(CharBuffer<N> buf) { }
            }
            void Say(Sink text) { }
            void Main() { u8 raw[4]; Say($"{raw}"); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(bareArray)), DiagnosticCodes.WholeArrayUse, bareArray, "raw");

        const string duplicateConcrete = """
            struct Shape { u8 id; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value(Shape a) { }
                void Value(Shape b) { }
            }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(duplicateConcrete)), DiagnosticCodes.DuplicateMember, duplicateConcrete, "void Value(Shape b) { }");

        const string duplicateGeneric = """
            struct Box<const N> { u8 chars[N]; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(Box<N> a) { }
                void Value<const M>(Box<M> b) { }
            }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(duplicateGeneric)), DiagnosticCodes.DuplicateMember, duplicateGeneric, "void Value<const M>(Box<M> b) { }");

        const string arraySinkFormatted = """
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(u8 buf[N]) { }
            }
            void Say(Sink text) { }
            void Main() { u8 line[4]; Say($"{line:D2}"); }
            """;
        var arrayFormatError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(arraySinkFormatted)), DiagnosticCodes.InterpolatedText, arraySinkFormatted, "{line:D2}");
        Assert.Equal("'line' is a u8[4], which takes no width or format: write it as it should show.", arrayFormatError.Message);

        const string arraySinkTooLong = """
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(u8 buf[N]) { }
            }
            void Say(Sink text) { }
            void Main() { u8 big[300]; Say($"{big}"); }
            """;
        var arrayTooLongError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(arraySinkTooLong)), DiagnosticCodes.InterpolatedText, arraySinkTooLong, "{big}");
        Assert.Equal("Constant argument '300' for 'N' in text sink 'Sink.Value' is 300; a constant parameter takes a value from 1 to 255.", arrayTooLongError.Message);

        // Non-const interface constraints on a generic Value<T> stay on the existing non-value diagnostic (RS1149),
        // not the const-length text-sink error path.
        const string interfaceConstraintHole = """
            interface IShow { u8 Code(); }
            struct Plain { u8 x; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<T>(T item) where T : IShow { }
            }
            void Say(Sink text) { }
            void Main() { Plain p; Say($"{p}"); }
            """;
        var plainHoleError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(interfaceConstraintHole)), DiagnosticCodes.AggregateOperand, interfaceConstraintHole, "p");
        Assert.Contains("Use one of its fields instead.", plainHoleError.Message);

        const string arraySinkWrongElem = """
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(u8 buf[N]) { }
            }
            void Say(Sink text) { }
            void Main() { u16 words[4]; Say($"{words}"); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(arraySinkWrongElem)), DiagnosticCodes.WholeArrayUse, arraySinkWrongElem, "words");

        const string duplicateArrayValue = """
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(u8 a[N]) { }
                void Value<const M>(u8 b[M]) { }
            }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(duplicateArrayValue)), DiagnosticCodes.DuplicateMember, duplicateArrayValue, "void Value<const M>(u8 b[M]) { }");

        const string duplicateAlias = """
            struct Box<const N> { u8 chars[N]; }
            type Box4 = Box<4>;
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value(Box<4> a) { }
                void Value(Box4 b) { }
            }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(duplicateAlias)), DiagnosticCodes.DuplicateMember, duplicateAlias, "void Value(Box4 b) { }");

        const string ambiguous = """
            struct Pair<const A, const B> { u8 a[A]; u8 b[B]; }
            [text_sink] struct Sink
            {
                void Begin() { }
                void Text(string text) { }
                void Value<const N>(Pair<N, 4> a) { }
                void Value<const M>(Pair<4, M> b) { }
            }
            void Say(Sink text) { }
            void Main() { Pair<4, 4> pair; Say($"{pair}"); }
            """;
        var ambError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(ambiguous)), DiagnosticCodes.InterpolatedText, ambiguous, "{pair}");
        Assert.Equal("'pair' of type 'Pair<4, 4>' matches more than one 'Value' method of text sink 'Sink'.", ambError.Message);

        const string nonSinkDuplicate = """
            struct Box<const N> { u8 chars[N]; }
            struct Regular
            {
                void Value(u8 a) { }
                void Value<const N>(Box<N> b) { }
            }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(nonSinkDuplicate)), DiagnosticCodes.DuplicateMember, nonSinkDuplicate, "void Value<const N>(Box<N> b) { }");
    }

    // A call no function answers is its own error, which a later stage names (an unknown method); the bind does not judge
    // the text it passes, which is no error of its own, as a sample bound without its library passes it (#3236).
    [Theory]
    [InlineData("Out.Prnt(1, $\"A{n}\");")]
    [InlineData("Missing($\"A{n}\");")]
    public void Text_passed_to_a_call_no_function_answers_is_no_error_of_the_bind(string statement)
    {
        var source = $$"""
            {{Sink}}
            void Main() { u8 n = 1; {{statement}} }
            """;

        Assert.Empty(LanguageFrontend.Bind(Parse(source)).Errors);
    }

    // A numeric hole whose value range is proved at the print takes that range's digit count (plus 1 for '-' when
    // negative is possible in decimal), then max(|alignment|, digits, own), falling back to the type's width when
    // nothing tighter is proved (#4036).
    [Theory]
    [InlineData("Say($\"{5}\");", new[] { 1 })]
    [InlineData("Say($\"{0}\");", new[] { 1 })]
    [InlineData("Say($\"{9}\");", new[] { 1 })]
    [InlineData("Say($\"{10}\");", new[] { 2 })]
    [InlineData("Say($\"{99}\");", new[] { 2 })]
    [InlineData("Say($\"{100}\");", new[] { 3 })]
    [InlineData("Say($\"{-5}\");", new[] { 2 })]
    [InlineData("Say($\"{15:X}\");", new[] { 1 })]
    [InlineData("Say($\"{16:X}\");", new[] { 2 })]
    [InlineData("const u8 Max = 5; Say($\"{Max}\");", new[] { 1 })]
    [InlineData("Say($\"{Limits.MaxHearts}\");", new[] { 1 })]
    [InlineData("u8 a[4]; Say($\"{countof(a)}\");", new[] { 1 })]
    [InlineData("Say($\"{Steps[1]}\");", new[] { 1 })]
    [InlineData("u8 n = 3; Say($\"{n & 7}{n & 15:X}{n & 16:X}\");", new[] { 1, 1, 2 })]
    [InlineData("u16 w = 3; Say($\"{w & 255:X}{w & 99}\");", new[] { 2, 2 })]
    [InlineData("u8 n = 3; Say($\"{n % 10}{n % 100:D2}{n % 10,4}{n % 10,-4}{n % 10:D3}\");", new[] { 1, 2, 4, 4, 3 })]
    [InlineData("i8 d = -3; Say($\"{d % 10}{d % 10:D2}{d % 10:X}\");", new[] { 2, 3, 2 })]
    [InlineData("i16 w = -3; Say($\"{w % 100}{w % 10:X}\");", new[] { 3, 4 })]
    [InlineData("u8 n = 3; if (n < 10) { Say($\"{n}\"); } else { Say($\"{n}\"); }", new[] { 1, 3 })]
    [InlineData("i8 s = 3; if (s >= 0 && s <= 9) { Say($\"{s}{s:D2}\"); }", new[] { 1, 2 })]
    [InlineData("i16 w = 3; if (w >= 0 && w <= 15) { Say($\"{w:X}\"); }", new[] { 1 })]
    [InlineData("i16 w = -3; if (w >= -9 && w <= 9) { Say($\"{w}{w:D2}\"); }", new[] { 2, 3 })]
    [InlineData("u8 n = 3; if (n == 5) { Say($\"{n}\"); }", new[] { 1 })]
    [InlineData("u8 n = 3; if (n > 10 && n < 5) { Say($\"{n}\"); }", new[] { 3 })]
    [InlineData("for (u8 i in 0..5) { Say($\"{i}\"); }", new[] { 1 })]
    [InlineData("for (u8 i = 0; i < 10; i += 1) { Say($\"{i}\"); }", new[] { 1 })]
    [InlineData("for (i8 i in 0..5) { Say($\"{i}\"); }", new[] { 1 })]
    [InlineData("for (i8 i in -3..4) { Say($\"{i}\"); }", new[] { 2 })]
    [InlineData("u8 hp = 3; let n = hp; if (n < 10) { Say($\"{n}\"); } Say($\"{n % 10}\");", new[] { 1, 1 })]
    [InlineData("Score s = 3; if (s < 10) { Say($\"{s}\"); } Say($\"{s % 100:D2}\");", new[] { 1, 2 })]
    [InlineData("Hero h; h.hp = 3; h.delta = -2; Box<Hero> box; box.item = h; let v = h.Hp(); if (v < 10) { Say($\"{v}\"); } Say($\"{h.hp % 10}{h.Delta() % 10}{box.item.Delta() % 10}\");", new[] { 1, 1, 2, 2 })]
    [InlineData("u8 n = 3; Say($\"{n % 10}{Next()}\");", new[] { 1, 3 })]
    [InlineData("u8 n = 3; if (n < 10) { { u8 n = 200; Say($\"{n}\"); } Say($\"{n}\"); }", new[] { 3, 1 })]
    [InlineData("u8 n = 3; ref u8 r = ref n; if (n < 10) { Say($\"{n}\"); } if (r < 10) { Say($\"{r}\"); }", new[] { 3, 3 })]
    [InlineData("if (State.count < 10) { Say($\"{State.count}\"); }", new[] { 3 })]
    // #4662: a call that writes the name through its receiver, however it is spelled, ends what the check proved; one
    // that only reads it keeps it.
    [InlineData("u8 n = 3; if (n < 10) { n.Grow(); Say($\"{n}\"); }", new[] { 3 })]
    [InlineData("u8 n = 3; if (n < 10) { Grow(n); Say($\"{n}\"); }", new[] { 3 })]
    [InlineData("for (u8 i = 0; i < 10; i += 1) { i.Grow(); Say($\"{i}\"); }", new[] { 3 })]
    [InlineData("for (u8 i = 0; i < 10; i += 1) { Grow(i); Say($\"{i}\"); }", new[] { 3 })]
    [InlineData("u8 n = 3; if (n < 10) { u8 d = n.Twice(); Say($\"{n}\"); }", new[] { 1 })]
    [InlineData("for (u8 i = 0; i < 10; i += 1) { u8 d = i.Twice(); Say($\"{i}\"); }", new[] { 1 })]
    public void A_numeric_hole_takes_the_width_of_its_proven_range(string body, int[] expectedWidths)
    {
        var source = $$"""
            [text_sink] struct Measure
            {
                void Begin() { }
                void Text(string text) { }
                void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { }
                void Signed(i16 value, i8 alignment, u8 digits, u8 width) { }
            }
            type Score = u16;
            static class Limits { const u8 MaxHearts = 5; }
            static class State { static u8 count; }
            const u8 Steps[2] = [1, 9];
            struct Hero
            {
                u8 hp;
                i8 delta;
                pure u8 Hp() => hp;
                pure i8 Delta() => delta;
            }
            struct Box<T> { T item; }
            u8 Next() { State.count += 1; return State.count; }
            void Grow(this u8 value) { value = 200; }
            void Grow(this i16 value) { value = 1000; }
            u8 Twice(this u8 value) => value * 2;
            void Say(Measure text) { }
            void Main() { {{body}} }
            """;

        Assert.Equal(expectedWidths, RecordedWidths(source));
    }

    [Fact]
    public void A_numeric_hole_in_an_interface_method_or_expression_body_uses_its_proven_range_safely()
    {
        const string source = """
            [text_sink] struct Measure
            {
                void Begin() { }
                void Text(string text) { }
                void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { }
                void Signed(i16 value, i8 alignment, u8 digits, u8 width) { }
            }
            interface IUnit { pure i8 Delta(); pure u8 Hp(); }
            struct Hero : IUnit
            {
                u8 hp;
                i8 delta;
                u8 bag[4];
                pure i8 Delta() => delta;
                pure u8 Hp() => hp;
                void ShowBag() { for (u8 i in 0..countof(bag)) { Say($"{i}"); } }
            }
            void Say(Measure text) { }
            void ShowUnit(IUnit unit)
            {
                let h = unit.Hp();
                if (h < 10) { Say($"{h}"); }
                Say($"{unit.Delta() % 10}");
            }
            void ShowArrow(u8 n) => Say($"{n % 10}");
            void Main()
            {
                Hero hero;
                u8 count = 3;
                hero.ShowBag();
                ShowUnit(hero);
                ShowArrow(count);
            }
            """;

        Assert.Equal(new[] { 1, 1, 2, 1 }, RecordedWidths(source));
    }

    private static int[] RecordedWidths(string source)
    {
        var finalized = Prepared.Finalized(Parse(source)).Program;
        var collector = new HoleWidthCollector();
        foreach (var function in finalized.Functions)
        {
            collector.Visit(function);
        }

        return [.. collector.Widths];
    }

    private sealed class HoleWidthCollector : SyntaxWalker
    {
        public List<int> Widths { get; } = [];

        protected override void VisitFunctionCall(FunctionCall node)
        {
            if ((node.Name.EndsWith("Unsigned", StringComparison.Ordinal) || node.Name.EndsWith("Signed", StringComparison.Ordinal))
                && node.Parameters.LastOrDefault() is { } argument
                && LanguageFrontend.ConstantValue(argument) is int width)
            {
                Widths.Add(width);
            }

            base.VisitFunctionCall(node);
        }
    }

    private static ProgramSyntax Parse(string source) => new RetroSharpParser().Parse(source).Value;
}
