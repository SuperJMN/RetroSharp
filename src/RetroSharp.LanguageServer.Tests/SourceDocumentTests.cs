using Xunit;

namespace RetroSharp.LanguageServer.Tests;

public sealed class SourceDocumentTests
{
    [Fact]
    public void A_syntax_error_covers_the_token_the_parser_stopped_at()
    {
        var document = SourceDocument.Parse("/game/main.rcs", """
            void Main()
            {
                u8 x = 1
                x = 2;
            }
            """);

        var error = Assert.Single(document.SyntaxErrors);
        Assert.Equal(new TextRange(new TextPosition(3, 4), new TextPosition(3, 5)), TextRange.Of(error.Location));
        Assert.Contains("missing ';'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Declarations_keep_their_container_type_and_the_scope_of_locals()
    {
        var document = SourceDocument.Parse("/game/main.rcs", """
            static class Level
            {
                const i16 Width = 64;
                static i16 Clamp(i16 value) => value;
            }

            enum Direction { Left, Right }

            void Main()
            {
                Direction facing = Direction.Left;
                for (u8 i in 0..4)
                {
                }
            }
            """);

        Assert.Equal(
            [
                ("Level", DeclarationKind.StaticClass, null),
                ("Width", DeclarationKind.Constant, "Level"),
                ("Clamp", DeclarationKind.Method, "Level"),
                ("value", DeclarationKind.Parameter, null),
                ("Direction", DeclarationKind.Enum, null),
                ("Left", DeclarationKind.EnumMember, "Direction"),
                ("Right", DeclarationKind.EnumMember, "Direction"),
                ("Main", DeclarationKind.Function, null),
                ("facing", DeclarationKind.Variable, null),
                ("i", DeclarationKind.Variable, null),
            ],
            document.Declarations.Select(declaration => (declaration.Name, declaration.Kind, declaration.Container)));
        var loopVariable = document.Declarations.Single(declaration => declaration.Name == "i");
        Assert.Equal(11, loopVariable.Scope!.Value.Start.Line);
        Assert.Equal(13, loopVariable.Scope!.Value.End.Line);
        Assert.Equal("static i16 Clamp(i16 value)", document.Declarations.Single(declaration => declaration.Name == "Clamp").Signature);
    }

    [Fact]
    public void Signatures_count_utf16_code_units_after_characters_outside_the_bmp()
    {
        var document = SourceDocument.Parse("/game/main.rcs", """
            const u8 Speed = 2; // 🎮
            void Main() { Draw("🎮", Speed); }
            """);
        Assert.Equal("void Main()", document.Declarations.Single(declaration => declaration.Name == "Main").Signature);
    }

    [Fact]
    public void Line_comments_above_a_declaration_become_its_documentation()
    {
        var document = SourceDocument.Parse("/game/main.rcs", """
            /// Pixels the player moves per frame.
            /// Never above 4.
            const u8 Speed = 2;
            """);

        Assert.Equal("Pixels the player moves per frame.\nNever above 4.", Assert.Single(document.Declarations).Documentation);
    }

    [Theory]
    [InlineData("void Main()\n{\n    u8 x = 1;\n}\n")]
    [InlineData("void Main()\r\n{\r\n    u8 x = 1;\r\n}\r\n")]
    [InlineData("// \U0001F3AE game\nvoid Main()\n{\n    string s = \"\U0001F3AE\U0001F3AE\"; u8 x = 1;\n}\n")]
    [InlineData("// \U0001F3AE game\r\nvoid Main()\r\n{\r\n    string s = \"\U0001F3AE\"; u8 x = 1;\r\n}")]
    public void A_source_files_offsets_give_the_same_positions_as_the_tokens(string text)
    {
        var document = SourceDocument.Parse("/game/main.rcs", text);
        var file = new SourceFile(document.Path, text);

        var fromFile = document.Tokens.Select(token => file.PositionOf(token.StartIndex)).ToArray();
        var fromTokens = document.Tokens.Select(token => TextRange.FromToken(token).Start).ToArray();

        Assert.Equal(fromTokens, fromFile);
    }
}
