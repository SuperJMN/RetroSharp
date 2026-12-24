namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The functions a target cannot emit once as a shared body, because a parameter of theirs reaches an operand read at
/// compile time (#3760): the target names the parameters its externs read so, here the size of <c>box</c>, and the
/// language follows them back through the calls.
/// </summary>
public sealed class CompileTimeParameterTests
{
    private const string Box = """
                               [intrinsic("box")] extern void box(i16 x, i16 size);
                               void Draw(i16 x, i16 size) { box(x, size); }

                               """;

    public static TheoryData<string, string, string[]> Functions => new()
    {
        { "passed to the extern", "", ["Draw(size)"] },
        { "inside an expression handed on to a function that passes it", "void Outer(i16 a, i16 b) { Draw(a, b + 1); }", ["Draw(size)", "Outer(b)"] },
        { "passed by name", "void Named(i16 a, i16 b) { Draw(size: a, x: b); }", ["Draw(size)", "Named(a)"] },
        { "passed by a function that returns a value", "i16 Sized(i16 s) { box(0, s); return s; }", ["Draw(size)", "Sized(s)"] },
        { "a string, which no storage holds", "void Say(string text, i16 x) { box(x, 8); }", ["Draw(size)", "Say(text)"] },
        { "read only at run time", "void Move(i16 x) { box(x, 8); Draw(x, 8); }", ["Draw(size)"] },
        { "only in a call the fold makes a constant", "i16 Eight(i16 n) => 8;\nvoid Fixed(i16 t) { box(t, Eight(t)); }", ["Draw(size)"] },
    };

    [Theory]
    [MemberData(nameof(Functions))]
    public void A_function_is_decided_by_the_parameters_that_reach_an_operand_read_at_compile_time(string parameter, string function, string[] decided)
    {
        var finalized = Finalized($"{Box}{function}\nvoid Main() {{ }}");

        finalized.Functions
            .Where(declared => declared.Parameters.Any(p => p.IsCompileTime))
            .Select(declared => $"{declared.Name}({string.Join(", ", declared.Parameters.Where(p => p.IsCompileTime).Select(p => p.Name))})")
            .Should().BeEquivalentTo(decided.Append("box(size)"), parameter);
    }

    [Fact]
    public void A_function_the_language_decides_is_inline_and_one_only_the_target_decides_is_not()
    {
        var finalized = Finalized($$"""
                                    {{Box}}
                                    void Take(string layer) { }
                                    void Show(u8 k) { Take(k == 0 ? "a" : "b"); }
                                    void Outer(u8 k) { Show(k); }
                                    void Main() { }
                                    """);

        finalized.Functions.Where(declared => declared.IsInline).Select(declared => declared.Name)
            .Should().BeEquivalentTo("Take", "Show", "Outer");
    }

    private static ProgramSyntax Finalized(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        var binding = LanguageFrontend.Bind(parse.Value);
        var frontend = LanguageFrontend.WithCompileTimeParameters(declared => declared is { IsExtern: true, Name: "box" } ? ["size"] : []);
        var prepared = frontend.PrepareAuthoredProgram(parse.Value, binding).Program;
        return frontend.FinalizeGeneratedProgram(prepared, binding).Program;
    }
}
