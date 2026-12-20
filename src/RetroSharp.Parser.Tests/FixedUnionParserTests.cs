namespace RetroSharp.Parser.Tests;

public sealed class FixedUnionParserTests
{
    [Fact]
    public void Parses_nominal_generic_union_and_declaration_patterns()
    {
        var source = """
                     interface ICase
                     {
                         pure u8 Value();
                     }

                     struct None : ICase { }
                     struct Some : ICase { u8 value; }
                     union Option<T>(None, T) where T : ICase;

                     u8 Read(Option<Some> option) => option switch
                     {
                         None none => 0,
                         Some some => some.value,
                     };
                     """;

        var result = new RetroSharpParser().Parse(source);

        result.Should().Succeed();
        var union = Assert.Single(result.Value.Unions);
        union.Name.Should().Be("Option");
        union.CaseTypes.Should().Equal("None", "T");
        var parameter = Assert.Single(union.TypeParameters);
        parameter.Name.Should().Be("T");
        parameter.Constraints.Should().Equal("ICase");

        var expression = Assert.IsType<SwitchExpressionSyntax>(
            Assert.IsType<ReturnSyntax>(Assert.Single(result.Value.Functions.Single().Block.Statements)).Expression.Value);
        expression.DefaultValue.HasValue.Should().BeFalse();
        expression.Arms.SelectMany(arm => arm.Patterns)
            .Select(pattern => (pattern.TypePattern.Value.Type, pattern.TypePattern.Value.Designation))
            .Should().Equal(("None", "none"), ("Some", "some"));
    }

}
