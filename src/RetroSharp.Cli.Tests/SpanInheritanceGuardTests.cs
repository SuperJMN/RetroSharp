namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Every statement, call and identifier a stage hands on is located: the passes build nodes the author
/// never wrote (a compound assignment's read, a lowered call), and each stage boundary gives them the span of
/// the node they came from, so a later diagnostic can point at the source.
/// </summary>
public sealed class SpanInheritanceGuardTests
{
    public static TheoryData<string> Benchmarks
    {
        get
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepository.Root(), "benchmarks", "manifest.json")));
            return new TheoryData<string>(manifest.RootElement.GetProperty("benchmarks").EnumerateArray().Select(entry => entry.GetProperty("path").GetString()!).ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(Benchmarks))]
    public void The_program_a_frozen_benchmark_lowers_to_locates_every_statement_call_and_identifier(string benchmark)
    {
        var project = Path.Combine(TestRepository.Root(), benchmark);
        var directory = Path.GetDirectoryName(project)!;
        var manifest = ProjectManifestReader.ReadManifest(project);
        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            ProjectManifestReader.ReadSources(directory, manifest),
            NesTarget.Intrinsics,
            NesTarget.Capabilities)
        {
            BaseDirectory = directory,
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories(
                [Path.Combine(TestRepository.Root(), "sdk/RetroSharp.Portable2D"), .. (manifest.LibraryPaths ?? []).Select(path => Path.Combine(directory, path))]),
            LibraryImports = manifest.Libraries,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

        AssertLocated(prepared.LoweredProgram);
    }

    [Fact]
    public void Each_language_stage_locates_the_nodes_it_builds()
    {
        const string text = """
                            u8 total;
                            struct Point { u8 a; u8 b; }
                            struct Playing { u8 x; }
                            struct Done { u8 bonus; }
                            union Mode(Playing, Done);
                            inline u8 Next() => 1;
                            inline u8 Bump(u8 by)
                            {
                                u8 r = 0;
                                while (r < by)
                                {
                                    r += 1;
                                    if (r == 200)
                                    {
                                        break;
                                    }
                                }
                                return r;
                            }
                            void Main()
                            {
                                u8 x = 1;
                                Point point = { a: 1, b: 2 };
                                Playing playing = { x: 4 };
                                Done done = { bonus: 5 };
                                Mode modes[2] = [playing, done];
                                switch (modes[Next()])
                                {
                                    case Playing selected { x = selected.x; }
                                    case Done complete { x = complete.bonus; }
                                }
                                Mode copied = modes[Next()];
                                x += 2;
                                if (x == 3)
                                {
                                    x = 4;
                                }
                                total = Bump(x);
                                total = Bump(total);
                                while (Bump(total) < 9)
                                {
                                    total += 1;
                                }
                            }
                            """;
        var parsed = new RetroSharpParser().Parse(new SourceFile("game.rcs", text));
        Assert.True(parsed.IsSuccess);

        var binding = LanguageFrontend.Bind(parsed.Value);
        var authored = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
        AssertLocated(authored.Program);

        var finalized = LanguageFrontend.Default.FinalizeGeneratedProgram(authored.Program, binding);
        AssertLocated(finalized.Program);
    }

    // What Portable2D's constants declare, read from TargetConstants.Inject itself.
    private static readonly HashSet<string> TargetConstantNames = Portable2DConstants.All
        .Inject(new ProgramSyntax([]), Portable2DConstants.All.Values(NesTarget.Capabilities)).Constants.Select(constant => constant.Name).ToHashSet();

    private static void AssertLocated(ProgramSyntax program)
    {
        var unlocated = Unlocated(program);
        Assert.True(unlocated.Count == 0, string.Join(", ", unlocated.GroupBy(name => name).Select(group => $"{group.Key} x{group.Count()}")));
    }

    private static List<string> Unlocated(ProgramSyntax program)
    {
        var finder = new UnlocatedFinder();
        finder.Visit(program);
        return finder.Found;
    }

    private sealed class UnlocatedFinder : SyntaxWalker
    {
        public List<string> Found { get; } = [];

        private readonly Stack<string> path = new();
        private readonly Stack<Syntax> containers = new();
        private int synthesized;

        protected override void Leave(ISyntax syntax)
        {
            path.Pop();
            if (syntax is FunctionSyntax or BlockSyntax)
            {
                containers.Pop();
            }

            if (IsUnlocatedSynthesis(syntax))
            {
                synthesized--;
            }
        }

        // What the compiler declares with no author source: the target's constants and the lookup functions of
        // the ROM tables it generates. They have no author location to point at.
        private static bool IsUnlocatedSynthesis(ISyntax syntax) => ((Syntax)syntax).Span.Document is null && syntax switch
        {
            FunctionSyntax function => function.IsCompilerGenerated,
            ConstDeclarationSyntax constant => TargetConstantNames.Contains(constant.Name),
            _ => false,
        };

        private static bool SaysNothingMore(Syntax container) => container switch
        {
            FunctionSyntax function => function.IsExtern || function.IsCompilerGenerated,
            BlockSyntax block => block.Span.Document is { } document
                                 && document.Text.Substring(block.Span.Start, block.Span.Length).Trim() is var text
                                 && (text.Length == 0 || text[0] != '{' || text.Trim('{', '}', ' ', '\r', '\n', '\t').Length == 0),
            _ => false,
        };

        protected override void Enter(ISyntax syntax)
        {
            var span = ((Syntax)syntax).Span;
            path.Push(syntax.GetType().Name + (syntax is FunctionSyntax fn ? ":" + fn.Name : "") + (span.Document is null ? "!" : ""));
            if (IsUnlocatedSynthesis(syntax))
            {
                synthesized++;
            }

            // A node located at the span of a function or block that encloses it says no more than "somewhere in
            // here", as unlocated as one with no span: a pass that rebuilt it dropped the span the author's node had.
            // The exceptions are the containers whose content the author never wrote separately:
            // - an extern declaration's empty body (the parser gives it the declaration's span);
            // - the body of a function the compiler generates (written wholly at its declaration);
            // - a block with no braces of its own, which has the span of the node it stands for: the one the parser
            //   wraps around a single node (the expression body, the `else if`), the one an expansion builds at a
            //   call (`ParameterSubstitution.AtCall`, whose copied nodes legitimately share its span) and the one a
            //   pass builds in place of a statement (`.From(statement)`);
            // - a block the author wrote empty, which a pass fills (the calls of an SDK service helper stand at the
            //   `{}` they replace).
            var guarded = syntax is StatementSyntax or FunctionSyntax or FunctionCall or QualifiedCallSyntax or IdentifierSyntax;
            var atContainer = containers.Any(container => container.Span == span && !SaysNothingMore(container));
            if (synthesized == 0 && guarded && (span.Document is null || atContainer))
            {
                Found.Add(string.Join('>', path.Reverse()) + (atContainer ? " (at its container)" : ""));
            }

            if (syntax is FunctionSyntax or BlockSyntax)
            {
                containers.Push((Syntax)syntax);
            }
        }
    }
}
