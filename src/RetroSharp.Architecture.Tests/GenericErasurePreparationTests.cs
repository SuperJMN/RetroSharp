using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using CSharpFunctionalExtensions;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Architecture.Tests;

public sealed class GenericErasurePreparationTests
{
    [Fact]
    public void Shared_preparation_erases_generics_from_every_representable_syntax_position()
    {
        const string source = """
                              interface IValue { pure u8 Value(); }
                              struct Hero : IValue
                              {
                                  u8 value;
                                  pure u8 Value() => value;
                              }
                              struct Holder<T> where T : IValue { T field; }

                              const u8 StoredSize = sizeof(Holder<Hero>);
                              enum Sizes { HolderSize = sizeof(Holder<Hero>) }

                              [Probe(sizeof(Holder<T>))]
                              Holder<T> Echo<T>(Holder<T> input, u8 expected = sizeof(Holder<T>))
                                  where T : IValue
                                  => input;

                              void Main()
                              {
                                  Holder<Hero> holder;
                                  Holder<Hero> holders[sizeof(Holder<Hero>)];
                                  Holder<Hero> copied = Echo<Hero>(holder, 1);
                                  u8 size = sizeof(Holder<Hero>);
                                  u8 offset = offsetof(Holder<Hero>, field);
                                  for (u8 index in 0..1) { Holder<Hero> ranged = copied; }
                              }
                              """;

        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities));
        var program = prepared.LoweredProgram;

        Assert.Empty(program.TypeAliases);
        Assert.Empty(program.Interfaces);
        Assert.DoesNotContain(program.Structs, structure => structure.Name == "Holder");
        Assert.DoesNotContain(program.Functions, function => function.Name == "Echo");
        Assert.All(program.Structs, structure =>
        {
            Assert.Empty(structure.TypeParameters);
            Assert.Empty(structure.Conformances);
        });
        Assert.All(program.Functions, function => Assert.Empty(function.TypeParameters));

        var residualTypes = AllTypes(program)
            .Where(type => type.Contains('<', StringComparison.Ordinal) || type is "T" or "Holder")
            .ToList();
        Assert.Empty(residualTypes);

        var holder = Assert.Single(program.Structs, structure =>
            structure.Fields.Count == 1 && structure.Fields[0].Type == "Hero");
        var echo = Assert.Single(program.Functions, function =>
            function.Type == holder.Name && function.Parameters.FirstOrDefault()?.Type == holder.Name);
        Assert.Equal(holder.Name, echo.Type);
        Assert.Equal(holder.Name, echo.Parameters[0].Type);
        Assert.Contains(AllTypes(program.Functions.Single(function => function.Name == "Main").Block), type => type == holder.Name);
    }

    [Fact]
    public void Generic_erasure_closes_cast_and_declaration_types_even_when_later_target_rules_reject_their_shape()
    {
        var parsed = new RetroSharpParser().Parse(
            "interface IValue { } struct Hero : IValue { } struct Holder<T> where T:IValue { T field; }").Value;
        var main = new FunctionSyntax(
            "void",
            "Main",
            [],
            new BlockSyntax([new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue("Global"), new CastSyntax("Holder<Hero>", new IdentifierSyntax("Global"))))]));

        var bound = parsed.With(
            topLevelDeclarations:
            [
                new DeclarationSyntax("Holder<Hero>", "Global", Maybe<ExpressionSyntax>.None),
                new DeclarationSyntax("Holder<Hero>", "Globals", Maybe.From<ExpressionSyntax>(new ConstantSyntax("2")), Maybe<ExpressionSyntax>.None),
            ],
            functions: [main]);
        var binding = LanguageFrontend.Bind(bound);
        var lowered = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;
        var loweredMain = Assert.Single(lowered.Functions);
        var cast = Assert.IsType<CastSyntax>(Assert.IsType<AssignmentSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(loweredMain.Block.Statements)).Expression).Right);

        Assert.DoesNotContain('<', cast.Type);
        Assert.All(lowered.TopLevelDeclarations, declaration => Assert.Equal(cast.Type, declaration.Type));
    }

    private static IEnumerable<string> AllTypes(ProgramSyntax program) =>
        program.Constants.SelectMany(constant => constant.TypeAnnotation.Match(type => new[] { type }, Enumerable.Empty<string>))
            .Concat(program.Structs.SelectMany(structure => structure.Fields.Select(field => field.Type)))
            .Concat(program.TopLevelDeclarations.SelectMany(DeclarationTypes))
            .Concat(program.Functions.Select(function => function.Type))
            .Concat(program.Functions.SelectMany(function => function.Parameters.Select(parameter => parameter.Type)))
            .Concat(program.Functions.SelectMany(function => function.Parameters.SelectMany(parameter =>
                parameter.DefaultValue.Match(ExpressionTypes, Enumerable.Empty<string>))))
            .Concat(program.Functions.SelectMany(function => function.Attributes.SelectMany(attribute => attribute.Arguments.SelectMany(ExpressionTypes))))
            .Concat(program.Functions.SelectMany(function => AllTypes(function.Block)))
            .Concat(program.Constants.SelectMany(constant => ExpressionTypes(constant.Value)))
            .Concat(program.Enums.SelectMany(enumeration => enumeration.Members.SelectMany(member =>
                member.Value.Match(ExpressionTypes, Enumerable.Empty<string>))));

    private static IEnumerable<string> AllTypes(BlockSyntax block) => block.Statements.SelectMany(statement => statement switch
    {
        DeclarationSyntax declaration => DeclarationTypes(declaration),
        ConstDeclarationSyntax constant => constant.TypeAnnotation.Match(type => new[] { type }, Enumerable.Empty<string>)
            .Concat(ExpressionTypes(constant.Value)),
        ExpressionStatementSyntax expression => ExpressionTypes(expression.Expression),
        ReturnSyntax returned => returned.Expression.Match(ExpressionTypes, Enumerable.Empty<string>),
        IfElseSyntax conditional => ExpressionTypes(conditional.Condition)
            .Concat(AllTypes(conditional.ThenBlock))
            .Concat(conditional.ElseBlock.Match(AllTypes, Enumerable.Empty<string>)),
        WhileSyntax loop => ExpressionTypes(loop.Condition).Concat(AllTypes(loop.Body)),
        DoWhileSyntax loop => AllTypes(loop.Body).Concat(ExpressionTypes(loop.Condition)),
        RangeForSyntax loop => new[] { loop.Type }
            .Concat(ExpressionTypes(loop.Start))
            .Concat(ExpressionTypes(loop.End))
            .Concat(AllTypes(loop.Body)),
        ForSyntax loop => loop.Initializer.Match(StatementTypes, Enumerable.Empty<string>)
            .Concat(loop.Condition.Match(ExpressionTypes, Enumerable.Empty<string>))
            .Concat(loop.Increment.Match(ExpressionTypes, Enumerable.Empty<string>))
            .Concat(AllTypes(loop.Body)),
        SwitchSyntax @switch => ExpressionTypes(@switch.Subject)
            .Concat(@switch.Cases.SelectMany(@case => @case.Patterns.SelectMany(pattern =>
                    ExpressionTypes(pattern.Start).Concat(pattern.End.Match(ExpressionTypes, Enumerable.Empty<string>)))
                .Concat(AllTypes(@case.Block))))
            .Concat(@switch.DefaultBlock.Match(AllTypes, Enumerable.Empty<string>)),
        _ => [],
    });

    private static IEnumerable<string> StatementTypes(StatementSyntax statement) =>
        new BlockSyntax([statement]) is { } block ? AllTypes(block) : [];

    private static IEnumerable<string> DeclarationTypes(DeclarationSyntax declaration) =>
        new[] { declaration.Type }
            .Concat(declaration.ArrayLength.Match(ExpressionTypes, Enumerable.Empty<string>))
            .Concat(declaration.Initialization.Match(ExpressionTypes, Enumerable.Empty<string>));

    private static IEnumerable<string> ExpressionTypes(ExpressionSyntax expression) => SelfAndChildren(expression).SelectMany(item => item switch
    {
        CastSyntax cast => new[] { cast.Type },
        SizeOfSyntax size => new[] { size.Type },
        OffsetOfSyntax offset => new[] { offset.Type },
        _ => Enumerable.Empty<string>(),
    });

    private static IEnumerable<ExpressionSyntax> SelfAndChildren(ExpressionSyntax expression)
    {
        yield return expression;
        var children = expression switch
        {
            AssignmentSyntax assignment => new[] { assignment.Right },
            PostfixMutationSyntax => [],
            FunctionCall call => call.Parameters,
            QualifiedCallSyntax call => call.Parameters,
            NamedArgumentSyntax named => [named.Expression],
            RefArgumentSyntax reference => [reference.Target],
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            UnaryExpressionSyntax unary => [unary.Operand],
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            CastSyntax cast => [cast.Expression],
            MemberAccessSyntax member => [member.Target],
            IndexExpressionSyntax index => [index.Index],
            ArrayInitializerSyntax array => array.Elements,
            StructInitializerSyntax structure => structure.Fields.Select(field => field.Expression),
            SwitchExpressionSyntax @switch => new[] { @switch.Subject }
                .Concat(@switch.Arms.SelectMany(arm => arm.Patterns.SelectMany(pattern =>
                        new[] { pattern.Start }.Concat(pattern.End.Match(value => new[] { value }, Enumerable.Empty<ExpressionSyntax>)))
                    .Append(arm.Value)))
                .Concat(@switch.DefaultValue.Match(value => new[] { value }, Enumerable.Empty<ExpressionSyntax>)),
            _ => [],
        };
        foreach (var child in children.SelectMany(SelfAndChildren))
        {
            yield return child;
        }
    }
}
