namespace RetroSharp.Sdk;

using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A target fact a library publishes to source as a compile-time constant: its <paramref name="Owner"/> (<c>Viewport</c>
/// for <c>Viewport.Width</c>) or none, its <paramref name="Name"/>, the <paramref name="Value"/> the target gives it, and,
/// for one the program's analyses decide (<c>SdkPluginProgramAnalysis.DeclareConstant</c>), the words an error names it
/// by to the game's author (<paramref name="Decided"/>), who cannot name a reserved one; null for the target's alone. A
/// constant games read has an owner, which source spells; one with none is the library's own
/// (<see cref="TargetConstants.SdkOwn"/>), which its source reads by a name the compiler and the SDK reserve
/// (NameBinder.ReservedPrefix).
/// </summary>
public sealed record TargetConstant(string Owner, string Name, Func<Target2DCapabilities, int> Value, string? Decided = null)
{
    /// <summary>Whether the program's analyses may read it: false for one the preparation decides after them.</summary>
    public bool Analyzed { get; init; } = true;
}

/// <summary>
/// The constants a library publishes to source (<see cref="TargetConstant"/>). They fold to literals like any other
/// constant, so they cost nothing at runtime and can hold values the 8-bit intrinsic return channel cannot carry. The
/// target gives each a value; the program's analyses may declare another (SdkPluginProgramAnalysis.DeclareConstant,
/// <see cref="SdkConstantRounds"/>).
/// </summary>
public sealed class TargetConstants(IReadOnlyList<TargetConstant> facts)
{
    /// <summary>
    /// The constants, which the program may name before they are declared: one with an owner is <c>Viewport::Width</c>
    /// for the author's <c>Viewport.Width</c>, and one with none has its own name.
    /// </summary>
    public IReadOnlyList<DeclarationSymbol> Symbols { get; } = facts
        .Select(fact => new DeclarationSymbol(
            DeclarationKind.Constant,
            fact.Owner.Length == 0 ? fact.Name : StaticMemberName.Of(fact.Owner, fact.Name),
            fact.Owner,
            fact.Name))
        .ToArray();

    /// <summary>
    /// The owners of <see cref="Symbols"/>, such as <c>Viewport</c>: names the target provides, which no type of the program
    /// takes (<see cref="SdkProvidedTypeNames"/>), so that <c>Viewport.Width</c> names the target's constant.
    /// </summary>
    public IEnumerable<string> Owners => Symbols.Select(symbol => symbol.Owner).Where(owner => owner.Length > 0);

    /// <summary>The value the target of <paramref name="capabilities"/> gives each of <see cref="Symbols"/>, by its lowered name.</summary>
    public IReadOnlyDictionary<string, int> Values(Target2DCapabilities capabilities) =>
        facts.Zip(Symbols, (fact, symbol) => (symbol.Lowered, Value: fact.Value(capabilities)))
            .ToDictionary(fact => fact.Lowered, fact => fact.Value, StringComparer.Ordinal);

    /// <summary>The constant of <paramref name="owner"/> (empty for none) named <paramref name="name"/>; null for none.</summary>
    public DeclarationSymbol? Named(string owner, string name) =>
        Symbols.FirstOrDefault(symbol => symbol.Owner == owner && symbol.Name == name);

    /// <summary>Whether the program's analyses may read the constant <paramref name="symbol"/> of <see cref="Symbols"/> (<see cref="TargetConstant.Analyzed"/>).</summary>
    public bool Analyzed(DeclarationSymbol symbol) => Fact(symbol).Analyzed;

    /// <summary>
    /// Whether the constant <paramref name="symbol"/> of <see cref="Symbols"/> is the library's own: one with no owner, which
    /// its source reads by a reserved name, never one games read such as <c>Viewport.Width</c>.
    /// </summary>
    public static bool SdkOwn(DeclarationSymbol symbol) => symbol.Owner.Length == 0;

    /// <summary>Whether the program's analyses decide the constant <paramref name="symbol"/> of <see cref="Symbols"/>.</summary>
    public bool Decided(DeclarationSymbol symbol) => Fact(symbol).Decided is not null;

    /// <summary>
    /// Whether the program bound as <paramref name="binding"/> reads the library's own constant <paramref name="symbol"/>
    /// (<see cref="SdkOwn"/>): names it, or a constant declared from it, other than in the declaration of such a constant.
    /// A program that does not builds the same with any value of it.
    /// </summary>
    public static bool Reads(NameBinding binding, DeclarationSymbol symbol)
    {
        var references = binding.References.ToList();
        var constants = binding.Symbols.Where(named => named.Kind == NameSymbolKind.Constant && named.Declarations.Count != 0).ToList();
        var reading = binding.TargetConstant(symbol) is { } constant ? new HashSet<NameSymbol> { constant } : [];
        int read;
        do
        {
            var declaring = references.Where(reference => reading.Contains(reference.Value))
                .Select(reference => constants.FirstOrDefault(named => named.Declarations.Any(declaration => declaration.Node.Span.Contains(reference.Key.Span))))
                .ToList();
            if (declaring.Contains(null))
            {
                return true;
            }

            read = reading.Count;
            reading.UnionWith(declaring!);
        }
        while (reading.Count != read);
        return false;
    }

    /// <summary>
    /// The words an error names the constant of the lowered name <paramref name="lowered"/> by, one the program's analyses
    /// decide (<see cref="Decided"/>), such as <c>Viewport.Height</c>.
    /// </summary>
    public string Words(string lowered) =>
        facts.Zip(Symbols).Single(fact => fact.Second.Lowered == lowered).First.Decided!;

    /// <summary>The constant of <paramref name="owner"/> (empty for none) named <paramref name="name"/> as source spells it.</summary>
    public static string Spelling(string owner, string name) => owner.Length == 0 ? name : $"{owner}.{name}";

    /// <summary>The declarations of <paramref name="values"/>, by lowered name, which the bind reads.</summary>
    public static IReadOnlyList<ConstDeclarationSyntax> Definitions(IReadOnlyDictionary<string, int> values) =>
        values.Select(fact => Constant(fact.Key, fact.Value)).ToArray();

    /// <summary>Declares every constant of <see cref="Symbols"/> in <paramref name="program"/>, with <paramref name="values"/>.</summary>
    public ProgramSyntax Inject(ProgramSyntax program, IReadOnlyDictionary<string, int> values)
    {
        // No constant of the program takes a name of these: an owner's is not a name a source spells, and the others begin
        // with the prefix the compiler and the SDK reserve (NameBinder.ReservedPrefix).
        var constants = Definitions(values).ToList();

        // The branches the library's own constants decide (SdkOwn) are its code for some targets or programs only, and
        // leave the program here, before the analyses of the program as written: a program with no sprite effect carries
        // nothing of the effects' palette. Those that games read decide branches of the author's code, such as the
        // viewport's, whose both arms those analyses check, as the language checks an if (false).
        var decided = LanguageFrontend.RemoveBranchesDecidedBy(
            program,
            Symbols.Where(SdkOwn).ToDictionary(symbol => symbol.Lowered, symbol => values[symbol.Lowered], StringComparer.Ordinal));
        constants.AddRange(program.Constants);

        return decided.With(
            constants: constants,
            declarations: decided.Declarations.Concat(Symbols.Where(symbol => symbol.Owner.Length > 0).Except(decided.Declarations)).ToList());
    }

    private TargetConstant Fact(DeclarationSymbol symbol) => facts[Symbols.ToList().IndexOf(symbol)];

    private static ConstDeclarationSyntax Constant(string name, int value)
    {
        return new ConstDeclarationSyntax("i16", name, new ConstantSyntax(value.ToString(CultureInfo.InvariantCulture)));
    }
}
