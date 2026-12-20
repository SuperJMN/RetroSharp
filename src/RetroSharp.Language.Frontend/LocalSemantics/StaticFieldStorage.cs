using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Places each static field of a class (#2618) where a variable lives for the whole program: among Main's own
/// variables, which every function names and which start before Main's first statement. A field starts at zero or
/// at the constant it is declared with, so it runs after folding, which turns a named constant into its value.
/// Every field is placed, so every check sees it; the last step keeps only those the compiled code names (#2878).
/// </summary>
internal static class StaticFieldStorage
{
    public static ProgramSyntax Lower(ProgramSyntax program)
    {
        var fields = program.TopLevelDeclarations.Where(declaration => program.IsStaticField(declaration.Name)).ToList();
        if (fields.Count == 0)
        {
            return program;
        }

        var spellings = StaticMethodSpellings.Build(program);
        string NameOf(DeclarationSyntax field) => spellings.SpellVariable(field.Name)!;
        foreach (var field in fields.Where(field => field.Initialization.HasValue))
        {
            RequireConstant(NameOf(field), field.Initialization.Value);
        }

        var main = program.Functions.SingleOrDefault(LanguageFrontend.IsEntry) ?? throw LanguageFrontend.MissingEntry();
        // The declarations keep each field, so a later message spells the local Main holds it in as V.s.
        var locals = fields.Select(field => Local(field, NameOf(field))).ToList();
        return program.With(
            topLevelDeclarations: program.TopLevelDeclarations.Except(fields).ToList(),
            functions: program.Functions.Select(function => function == main ? WithFields(function, locals) : function).ToList());
    }

    /// <summary>The static fields <see cref="Lower"/> placed among Main's variables.</summary>
    public static IEnumerable<DeclarationSyntax> Placed(ProgramSyntax program) =>
        program.Functions.FirstOrDefault(LanguageFrontend.IsEntry)?.Block.Statements.OfType<DeclarationSyntax>().Where(declaration => program.IsStaticField(declaration.Name))
        ?? [];

    /// <summary>
    /// The program without the static fields the code a target compiles does not name (<see cref="CompiledCodeWalker"/>),
    /// so a field takes storage and start-up code only where that code names it, as LLVM drops a global once its dead
    /// code is gone. Code no target compiles may still name a dropped field: it runs last, after every pass that reads
    /// such code.
    /// </summary>
    public static ProgramSyntax DropUnnamed(ProgramSyntax program, IReadOnlySet<string>? pinned = null)
    {
        var placed = Placed(program).ToList();
        if (placed.Count == 0)
        {
            return program;
        }

        var names = new NameCollector();
        names.VisitReached(program.Functions);
        var unnamed = placed
            .Where(field => !names.Named.Contains(field.Name) && (pinned is null || !pinned.Contains(field.Name)))
            .ToHashSet(ReferenceEqualityComparer.Instance);
        if (unnamed.Count == 0)
        {
            return program;
        }

        var main = program.Functions.First(LanguageFrontend.IsEntry);
        var block = new BlockSyntax(main.Block.Statements.Where(statement => !unnamed.Contains(statement)).ToList()).From(main.Block);
        return program.With(functions: program.Functions.Select(function => function == main ? main.WithBlock(block) : function).ToList());
    }

    // The variables the compiled code names, written or read, at the root of any path.
    private sealed class NameCollector() : CompiledCodeWalker(pruneConstantArms: true)
    {
        public HashSet<string> Named { get; } = new(StringComparer.Ordinal);

        protected override void VisitIdentifier(IdentifierSyntax node) => Named.Add(node.Identifier);

        protected override void VisitIdentifierLValue(IdentifierLValue node) => Named.Add(node.Identifier);
    }

    // The local Main holds the field in, which the build report lists, and a message names, under the field's own name;
    // a field the compiler declares, such as a text sink's instance, keeps the reason it gives. Either is held for the
    // whole program.
    private static DeclarationSyntax Local(DeclarationSyntax field, string name) =>
        field.With(compilerStorage: (field.CompilerStorage ?? new CompilerStorageOrigin($"{name}", $"static field '{name}', stored for the whole program", field.Span, Variable: new AuthoredVariable("static field", $"{name}")))
            with { WholeProgram = true });

    private static FunctionSyntax WithFields(FunctionSyntax main, IReadOnlyList<DeclarationSyntax> fields) =>
        main.WithBlock(new BlockSyntax(fields.Cast<StatementSyntax>().Concat(main.Block.Statements).ToList()).From(main.Block));

    // A value the program computes has no moment to run before the field is read, so the initializer is a constant
    // or a list of them.
    private static void RequireConstant(string field, ExpressionSyntax initializer)
    {
        switch (initializer)
        {
            case ArrayInitializerSyntax array:
                array.Elements.ToList().ForEach(element => RequireConstant(field, element));
                break;
            case StructInitializerSyntax aggregate:
                aggregate.Fields.ToList().ForEach(member => RequireConstant(field, member.Expression));
                break;
            case var value when SourceConstants.TryRead(value, out _):
                break;
            default:
                throw Diagnostics.Error(
                    initializer.Span,
                    DiagnosticCodes.ConstantNotLiteral,
                    $"Static field '{field}' must start at a constant, since no code runs before it is read; assign the value in a function instead.");
        }
    }
}
