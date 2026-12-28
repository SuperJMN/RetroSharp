namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using Xunit;

public sealed class TargetConstantsTests
{
    // A constant games read and one of the library's own.
    private static readonly TargetConstants Constants = new([new("Viewport", "Width", _ => 0), new("", "__rs_sprite_palette_effects", _ => 0)]);

    // The branches a library's own constants decide leave the program when the target's values are declared, before the
    // analyses of the program as written; a branch on a constant games read, such as Viewport.Width, keeps both arms
    // for them.
    [Fact]
    public void Only_the_branches_the_SDKs_own_constants_decide_leave_the_program()
    {
        var text = """
            void Main()
            {
                u8 value = 0;
                if (__rs_sprite_palette_effects != 0) { value = 1; }
                if (Viewport.Width != 0) { value = 2; }
            }
            """;
        var program = LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(
            new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value,
            targetConstants: Constants.Symbols));

        var injected = Constants.Inject(program, Constants.Symbols.ToDictionary(symbol => symbol.Lowered, _ => 0, StringComparer.Ordinal));

        var main = injected.Functions.Single(function => function.Name == "Main");
        Assert.Equal(["Viewport::Width != 0"], main.Block.Statements.OfType<IfElseSyntax>().Select(branch => LanguageFrontend.SourceText(branch.Condition)));
    }

    // A program reads a library's own constant when it names it, or a constant declared from it, outside such a
    // declaration: one that only declares a constant from it, or does not name it, builds the same with any value of it.
    [Theory]
    [InlineData("void Main() { u8 value = __rs_sprite_palette_effects; }", true)]
    [InlineData("const u8 Effects = __rs_sprite_palette_effects + 1;\nconst u8 Twice = Effects * 2;\nvoid Main() { u8 value = Twice; }", true)]
    [InlineData("const u8 Effects = __rs_sprite_palette_effects + 1;\nvoid Main() { u8 value = 0; }", false)]
    [InlineData("void Main() { u8 value = 0; }", false)]
    public void A_program_reads_a_constant_it_names_or_one_declared_from_it(string text, bool reads)
    {
        var binding = LanguageFrontend.Bind(
            new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value,
            targetConstants: Constants.Symbols);

        Assert.Equal(reads, TargetConstants.Reads(binding, Constants.Named("", "__rs_sprite_palette_effects")!));
    }
}
