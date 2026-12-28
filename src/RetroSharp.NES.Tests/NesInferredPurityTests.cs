namespace RetroSharp.NES.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using Xunit;

/// <summary>
/// The target asks whether an operand writes anything before it reorders it (#3415): a helper that writes nothing is
/// pure by what its body does, so writing <c>pure</c> on it changes no byte of the ROM.
/// </summary>
public class NesInferredPurityTests
{
    private const string Source = """
                                  static class S {{
                                      static u8 table[4];
                                      static u8 at;
                                      static u8 level;
                                      static bool low;
                                  }}
                                  {0}u8 Half(u8 v) => v >> 1;

                                  void Main() {{
                                      S.table[S.at] = Half(S.level);
                                      S.low = S.level <= Half(S.level);
                                      return;
                                  }}
                                  """;

    [Fact]
    public void A_helper_that_writes_nothing_compiles_as_the_same_helper_marked_pure()
    {
        var unmarked = string.Format(Source, "");
        Assert.True(
            CallsLeftFor(unmarked).Count(name => name == "Half") == 2,
            "The frontend no longer leaves Half's calls for the target to judge, so this test no longer exercises the target's question.");

        Assert.Equal(NesRomCompiler.CompileSource(string.Format(Source, "pure ")), NesRomCompiler.CompileSource(unmarked));
    }

    // The calls of Main in the program the frontend hands the target.
    private static List<string> CallsLeftFor(string source)
    {
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(source).Value);
        var authored = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;
        var finalized = LanguageFrontend.Default.FinalizeGeneratedProgram(authored, binding).Program;
        var calls = new Calls();
        calls.Visit(finalized.Functions.Single(function => function.Name == "Main").Block);
        return calls.Names;
    }

    private sealed class Calls : SyntaxWalker
    {
        public List<string> Names { get; } = [];

        protected override void VisitFunctionCall(FunctionCall node)
        {
            Names.Add(node.Name);
            base.VisitFunctionCall(node);
        }
    }
}
