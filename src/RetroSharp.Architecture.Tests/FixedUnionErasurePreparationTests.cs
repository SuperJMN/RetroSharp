using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using CSharpFunctionalExtensions;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Architecture.Tests;

public sealed class FixedUnionErasurePreparationTests
{
    [Fact]
    public void Shared_preparation_preserves_transient_union_captures_through_let_and_pure_validation()
    {
        const string source = """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            struct Holder { U value; }

            void Main()
            {
                A first = { value: 7 };
                Holder holders[2] = [{ value: first }, { value: first }];
                u8 index = 0;
                bool gate = true;
                let observed = gate
                    ? holders[index].value switch { A selected => 7, B other => 8 }
                    : 0;
            }
            """;

        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities));

        var main = prepared.LoweredProgram.Functions.Single(function => function.Name == "Main");
        var observed = main.Block.Statements.OfType<DeclarationSyntax>().Single(declaration => declaration.Name == "observed");
        Assert.Equal("u8", observed.Type);
    }

    [Fact]
    public void Shared_preparation_and_sdk_collectors_descend_into_transient_union_capture_expressions()
    {
        const string source = """
            import RetroSharp.Portable2D;
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);

            void Main()
            {
                Video.Init();
                A first = { value: 1 };
                U values[1] = [first];
                u8 index = 0;
                bool gate = true;
                u8 observed = gate
                    ? values[index] switch
                    {
                        A selected => selected.value + 7,
                        B other => (u8)Input.IsDown(Button.A),
                    }
                    : 0;
            }
            """;

        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });
        var functions = LanguageFrontend.FunctionsByName(prepared.LoweredProgram);
        var main = functions["Main"];

        _ = Portable2DAnalysis.Collect(
            main.Block,
            functions,
            GameBoyTarget.Capabilities,
            new Sdk2DCollectionOptions(prepared.TargetIntrinsics, prepared.ResourceDeclarations));
    }

    [Fact]
    public void Shared_preparation_preserves_countof_with_projected_union_helpers()
    {
        const string source = """
            import RetroSharp.Portable2D;

            interface IPhase { pure bool IsPlaying(); }
            struct Playing : IPhase { }
            struct Stopped : IPhase { }
            union Phase(Playing, Stopped) : IPhase;

            inline pure bool IsPlaying(this Playing phase) => true;
            inline pure bool IsPlaying(this Stopped phase) => false;

            void Main()
            {
                u8 slots[2];
                u8 copies[countof(slots)];
            }
            """;

        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

        var main = prepared.LoweredProgram.Functions.Single(function => function.Name == "Main");
        var copies = main.Block.Statements.OfType<DeclarationSyntax>()
            .Single(declaration => declaration.Name == "copies");
        Assert.Equal("2", Assert.IsType<ConstantSyntax>(copies.ArrayLength.Value).Value);
    }

    [Fact]
    public void Shared_preparation_erases_union_declarations_patterns_generics_and_runtime_type_state()
    {
        const string source = """
            interface ICase { }
            struct None : ICase { }
            struct Some : ICase { u8 value; u16 count; }
            union Option<T>(None, T) where T : ICase;

            inline pure u8 Read(Option<Some> option) => option switch
            {
                None => 0,
                Some some => some.value,
            };

            void Main()
            {
                Some some = { value: 3, count: 500 };
                Option<Some> option = some;
                u8 observed = Read(option);
            }
            """;

        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities));
        var program = prepared.LoweredProgram;

        Assert.Empty(program.Unions);
        Assert.Empty(program.Interfaces);
        Assert.DoesNotContain(program.Structs, structure => structure.TypeParameters.Count != 0);
        Assert.DoesNotContain(program.Functions, function => function.TypeParameters.Count != 0);
        Assert.DoesNotContain(program.Functions.SelectMany(function => function.Parameters), parameter =>
            parameter.Type.Contains('<', StringComparison.Ordinal)
            || parameter.Type is "T" or "ICase" or "Option");
        Assert.DoesNotContain(program.Functions.SelectMany(function => Expressions(function.Block)), expression =>
            expression is SwitchExpressionSyntax);

        var layout = Assert.Single(program.Structs, structure => structure.ExplicitSize == 4);
        Assert.Equal(0, layout.Fields.Single(field => field.Name == "__rs_union_tag").StorageOffset);
        Assert.Equal([1, 2, 3], layout.Fields
            .Where(field => field.Name.StartsWith("__rs_union_payload_", StringComparison.Ordinal))
            .Select(field => field.StorageOffset));
    }

    private static IEnumerable<ExpressionSyntax> Expressions(BlockSyntax block) =>
        block.Statements.SelectMany(statement => statement switch
        {
            DeclarationSyntax declaration => declaration.Initialization.Match(SelfAndChildren, Enumerable.Empty<ExpressionSyntax>),
            ExpressionStatementSyntax expression => SelfAndChildren(expression.Expression),
            ReturnSyntax returned => returned.Expression.Match(SelfAndChildren, Enumerable.Empty<ExpressionSyntax>),
            IfElseSyntax conditional => SelfAndChildren(conditional.Condition)
                .Concat(Expressions(conditional.ThenBlock))
                .Concat(conditional.ElseBlock.Match(Expressions, Enumerable.Empty<ExpressionSyntax>)),
            SwitchSyntax @switch => SelfAndChildren(@switch.Subject)
                .Concat(@switch.Cases.SelectMany(@case => Expressions(@case.Block))),
            _ => [],
        });

    private static SdkLibraryRegistry Portable2DRegistry { get; } =
        SdkLibraryRegistry.FromDirectories(
        [
            Path.Combine(
                TestRepository.Root(),
                "sdk",
                "RetroSharp.Portable2D"),
        ]);

    private static IEnumerable<ExpressionSyntax> SelfAndChildren(ExpressionSyntax expression)
    {
        yield return expression;
        var children = expression switch
        {
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            TransientCaptureExpressionSyntax transient => transient.Captures
                .SelectMany(capture => capture.ArrayLength.Match(
                    length => new[] { length },
                    Array.Empty<ExpressionSyntax>)
                    .Concat(capture.Initialization.Match(
                        initialization => new[] { initialization },
                        Array.Empty<ExpressionSyntax>)))
                .Append(transient.Expression),
            MemberAccessSyntax member => [member.Target],
            FunctionCall call => call.Parameters,
            StructInitializerSyntax structure => structure.Fields.Select(field => field.Expression),
            _ => [],
        };
        foreach (var child in children.SelectMany(SelfAndChildren))
        {
            yield return child;
        }
    }
}
