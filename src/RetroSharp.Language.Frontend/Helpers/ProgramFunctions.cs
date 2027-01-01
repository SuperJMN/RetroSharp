using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The functions of a lowered program by name, with what an expanded call's binding reads of the program (#4010): what
/// each function reads and writes, its enums, its constants (by the bind while it is not folded, #4048), its structs and
/// the types of its top-level declarations. It is built once per program, so every expansion of a call, a target's or an
/// SDK collector's, binds its arguments alike.
/// After static interface lowering a name is one function, which a call of the name calls: the receiver-method catalog
/// reports two functions of one identity and gives a receiver method a name of its own when its written one is taken,
/// and the lowering writes the name of the function it bound into each call. So a name is looked up exactly; a program
/// that still holds two functions of one name is the compiler's own failure, never resolved by taking one of them.
/// </summary>
public sealed class ProgramFunctions : ReadOnlyDictionary<string, FunctionSyntax>
{
    private static readonly ConditionalWeakTable<ProgramSyntax, ProgramFunctions> Built = new();
    private static readonly IReadOnlySet<string> EmptyRoots = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string>? freelyNamedRoots;
    private Dictionary<string, IReadOnlySet<string>>? freelyNamedRootsByFunction;

    private ProgramFunctions(ProgramSyntax program, NameBinding? binding)
        : base(ByName(program))
    {
        Binding = binding;
        spellings = new(() => StaticMethodSpellings.Build(program));
        Effects = ProgramEffects.Of(this, program.Enums.Select(e => e.Name), binding);
        Structs = program.Structs.GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Globals = program.TopLevelDeclarations.GroupBy(d => d.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);
    }

    /// <summary>
    /// The bind of a program not yet folded (#4048), which tells a named constant, an enum member or a <c>sizeof</c> by
    /// its symbol; null for a folded program, whose constants are their literals.
    /// </summary>
    internal NameBinding? Binding { get; }

    private readonly Lazy<StaticMethodSpellings> spellings;

    /// <summary>The name of a lowered function as its author writes it.</summary>
    public string Spell(string name) => spellings.Value.Spell(name);

    /// <summary>The leaves of a constant expression an expansion evaluates: the bind's, or none once the program is folded.</summary>
    internal ConstantNames Names => Binding?.Names ?? ConstantNames.None;

    /// <summary>What each function of the program reads and writes, and so what any piece of its code does.</summary>
    public FunctionEffects Effects { get; }

    // A site includes its actual arguments and its source location. Sharing the resulting syntax also
    // shares the sites inside it. A new program (including a new bind) owns a different set of sites.
    private readonly CallExpansions<FunctionCall, BlockSyntax> statements = new(ReferenceEqualityComparer.Instance);
    private readonly CallExpansions<FunctionCall, ExpressionSyntax> values = new(ReferenceEqualityComparer.Instance);

    /// <summary>The expanded statement at this site, with its captures and fresh locals.</summary>
    public BlockSyntax StatementAt(FunctionCall call) => statements.At(call, () =>
        ParameterSubstitution.RequireStringsDecided(CallExpansion.ExpandStatement(this[call.Name], call, this, Spell)));

    /// <summary>The expanded return expression at this site, including any argument bindings.</summary>
    public ExpressionSyntax ValueAt(FunctionCall call) => values.At(call, () =>
        ParameterSubstitution.RequireStringsDecided(CallExpansion.ExpandValue(this[call.Name], call, this, Spell)));

    /// <summary>Whether a call can reach an extern, including through its arguments or omitted defaults.</summary>
    public bool ReachesTarget(FunctionCall call) => Effects.AccessOf(call).ReadsTarget;

    /// <summary>Whether a call frame belongs to the author, including entries without a generated function.</summary>
    public bool IsAuthored(string name) => !TryGetValue(name, out var function) || !function.IsCompilerGenerated;

    internal IReadOnlyDictionary<string, StructSyntax> Structs { get; }

    internal IReadOnlyDictionary<string, string> Globals { get; }

    /// <summary>The roots no body of the program names on its own (<see cref="ParameterSubstitution.FreelyNamedRoots"/>).</summary>
    internal IReadOnlySet<string> FreelyNamedRoots => freelyNamedRoots ??= ParameterSubstitution.FreelyNamedRoots(Values, Names);

    /// <summary>
    /// The roots freely named by <paramref name="functionName"/> or by any user function it calls transitively.
    /// Empty for extern or unknown functions.
    /// </summary>
    public IReadOnlySet<string> FreelyNamedRootsOf(string functionName)
    {
        ArgumentNullException.ThrowIfNull(functionName);
        freelyNamedRootsByFunction ??= ComputeFreelyNamedRootsByFunction();
        return freelyNamedRootsByFunction.TryGetValue(functionName, out var roots) ? roots : EmptyRoots;
    }

    private Dictionary<string, IReadOnlySet<string>> ComputeFreelyNamedRootsByFunction()
    {
        var roots = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var callees = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var function in Values)
        {
            if (function.IsExtern)
            {
                continue;
            }

            roots[function.Name] = new HashSet<string>(ParameterSubstitution.FreelyNamedRoots([function], Names), StringComparer.Ordinal);
            var collector = new DirectCallCollector();
            collector.Visit(function.Block);
            callees[function.Name] = collector.Names;
        }

        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (name, called) in callees)
            {
                var target = roots[name];
                foreach (var callee in called)
                {
                    if (roots.TryGetValue(callee, out var calleeRoots))
                    {
                        foreach (var root in calleeRoots)
                        {
                            if (target.Add(root))
                            {
                                changed = true;
                            }
                        }
                    }
                }
            }
        }

        return roots.ToDictionary(entry => entry.Key, entry => (IReadOnlySet<string>)entry.Value, StringComparer.Ordinal);
    }

    private sealed class DirectCallCollector : SyntaxWalker
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        protected override void VisitFunctionCall(FunctionCall node)
        {
            Names.Add(node.Name);
            base.VisitFunctionCall(node);
        }
    }

    /// <summary>
    /// The functions of the program, built once per program. A pass that holds the bind of a program not yet folded
    /// gives it, and the program's functions keep it, whoever asks for them later: its expansions read constants through
    /// it (#4048). A folded program, whose constants are their literals, is given none.
    /// </summary>
    internal static ProgramFunctions Of(ProgramSyntax program, NameBinding? binding = null)
    {
        if (Built.TryGetValue(program, out var known) && (binding is null || ReferenceEquals(known.Binding, binding)))
        {
            return known;
        }

        var built = new ProgramFunctions(program, binding);
        Built.AddOrUpdate(program, built);
        return built;
    }

    private static Dictionary<string, FunctionSyntax> ByName(ProgramSyntax program)
    {
        var named = new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal);
        foreach (var function in program.Functions)
        {
            if (!named.TryAdd(function.Name, function))
            {
                throw new InternalCompilerError($"Two functions are named '{function.Name}' after static interface lowering.");
            }
        }

        return named;
    }
}
