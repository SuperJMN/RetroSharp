namespace RetroSharp.Sdk.Portable2D;

using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>The program with each tile name its calls write replaced by its number, and the names by number.</summary>
internal sealed record SdkTileNames(ProgramSyntax Program, IReadOnlyList<WorldSetTileName> Names);

/// <summary>
/// A parameter the SDK marks <c>[tile_name]</c>, as the tile of the call that changes a world's tile (#1502), takes
/// a tile by the string property <c>name</c> a tileset tile has in Tiled. Before type checking, this pass
/// numbers the names the program's calls write, each a compile-time constant string the bind gives the value of
/// (<see cref="LanguageFrontend.ConstantValue"/>), in the order the composed source first writes them (its documents
/// in the order the project composes them, then the offset in each), passes each call its
/// name's number, and gives the names, each with the argument that first writes it, to the world import, which finds
/// each world's tile of each name and stops the build at that argument on a name no world holds. The callee is the
/// static method or function the call names.
/// </summary>
internal static class SdkTileNameBinder
{
    private const string Attribute = "tile_name";

    public static SdkTileNames Bind(ProgramSyntax program, NameBinding binding, IReadOnlyList<SourceFile>? documents = null)
    {
        var callees = program.Functions
            .Where(function => function.Parameters.FirstOrDefault() is not { IsReceiver: true } && function.Parameters.Any(IsTileName))
            .DistinctBy(function => function.Name, StringComparer.Ordinal)
            .ToDictionary(function => function.Name, StringComparer.Ordinal);
        if (callees.Count == 0)
        {
            return new SdkTileNames(program, []);
        }

        var reader = new Reader(callees, binding, LanguageFrontend.FunctionSpelling(program.Functions, program.Structs, program.Declarations));
        reader.Rewrite(program);
        // A span knows its document, not where the composition put it: the project's documents, in composed order, say.
        // A document the project does not list (the SDK's, or none) follows them.
        var uses = SourceSpan.InSourceOrder(reader.Uses, use => use.Argument.Span, documents ?? []).ToArray();
        // The first use of each name, by its number.
        var firsts = new List<Use>();
        var numbers = new Dictionary<ExpressionSyntax, int>(ReferenceEqualityComparer.Instance);
        foreach (var use in uses)
        {
            var number = firsts.FindIndex(first => string.Equals(first.Name, use.Name, StringComparison.Ordinal));
            if (number < 0)
            {
                number = firsts.Count;
                firsts.Add(use);
            }

            numbers.Add(use.Argument, number);
        }

        if (firsts.Count > WorldTileChanges.MaxTiles)
        {
            var beyond = firsts[WorldTileChanges.MaxTiles];
            throw Diagnostics.Error(beyond.Argument.Span, DiagnosticCodes.SdkArgumentOutOfRange,
                $"{beyond.Call} draws {firsts.Count} different tiles; a program names at most {WorldTileChanges.MaxTiles}.");
        }

        return new SdkTileNames(
            (ProgramSyntax)new Numbering(numbers).Rewrite(program),
            firsts.Select(first => new WorldSetTileName(first.Name, first.Argument.Span)).ToArray());
    }

    /// <summary>The program's <c>[tile_name]</c> parameters, whose arguments this pass binds after the bind.</summary>
    public static IReadOnlyCollection<ParameterSyntax> Parameters(ProgramSyntax program) =>
        program.Functions.Concat(program.Aggregates.SelectMany(source => source.StaticMethods.Concat(source.InstanceMethods)))
            .SelectMany(function => function.Parameters).Where(IsTileName).ToList();

    private static bool IsTileName(ParameterSyntax parameter) =>
        parameter.Attributes.Any(attribute => attribute.Name == Attribute);

    // The argument of a [tile_name] parameter, the name it holds, and the callee as the source spells it.
    private sealed record Use(ExpressionSyntax Argument, string Name, string Call);

    // Reads every [tile_name] argument of the program, and stops the build at one that names no tile.
    private sealed class Reader(IReadOnlyDictionary<string, FunctionSyntax> callees, NameBinding binding, Func<string, string> spell) : SyntaxRewriter
    {
        public List<Use> Uses { get; } = [];

        protected override FunctionCall RewriteFunctionCall(FunctionCall node)
        {
            if (!node.HasExplicitReceiver && callees.TryGetValue(node.Name, out var callee))
            {
                // The language's own binding of arguments to parameters; a call it rejects stops the build with its diagnostic.
                if (!LanguageFrontend.TryBindHelperArguments(callee, node, out var bound, out var rejection))
                {
                    throw new CompilerDiagnosticException(rejection);
                }

                var supplied = node.Parameters.Select(Supplied).ToArray();
                foreach (var parameter in callee.Parameters.Where(IsTileName))
                {
                    // A default is the callee's, not an argument of this call.
                    if (supplied.FirstOrDefault(argument => ReferenceEquals(argument, bound[parameter.Name])) is { } value)
                    {
                        Uses.Add(Name(callee, parameter, value));
                    }
                }
            }

            return base.RewriteFunctionCall(node);
        }

        private Use Name(FunctionSyntax callee, ParameterSyntax parameter, ExpressionSyntax argument)
        {
            var call = spell(callee.Name);
            // Tiled's 'name' property is matched as the string's value.
            var name = SdkCallReader.StringValue(argument, $"{call} argument {callee.Parameters.ToList().IndexOf(parameter) + 1}", binding);
            var example = $"{call}({string.Join(", ", callee.Parameters.Select(each => IsTileName(each) ? "\"open-door\"" : each.Name))})";
            return string.IsNullOrWhiteSpace(name)
                ? throw Diagnostics.Error(argument.Span, DiagnosticCodes.SdkArgumentForm,
                    $"{call} names the tile it draws with an empty string; write the tile's 'name' property in Tiled, as {example}.")
                : new Use(argument, name, call);
        }
    }

    // Writes each tile name's number in place of its argument.
    private sealed class Numbering(IReadOnlyDictionary<ExpressionSyntax, int> numbers) : SyntaxRewriter
    {
        protected override FunctionCall RewriteFunctionCall(FunctionCall node)
        {
            var call = base.RewriteFunctionCall(node);
            return call.Parameters.Any(argument => numbers.ContainsKey(Supplied(argument)))
                ? call.WithParameters(call.Parameters.Select(Numbered))
                : call;
        }

        private ExpressionSyntax Numbered(ExpressionSyntax argument) => argument switch
        {
            NamedArgumentSyntax named when numbers.TryGetValue(named.Expression, out var number) => new NamedArgumentSyntax(named.Name, Number(number, named.Expression)).From(named),
            _ when numbers.TryGetValue(argument, out var number) => Number(number, argument),
            _ => argument,
        };

        private static ConstantSyntax Number(int number, ExpressionSyntax argument) =>
            new ConstantSyntax(number.ToString(CultureInfo.InvariantCulture)).From(argument);
    }

    // The expression an argument supplies, a named one's included.
    private static ExpressionSyntax Supplied(ExpressionSyntax argument) => argument is NamedArgumentSyntax named ? named.Expression : argument;
}
