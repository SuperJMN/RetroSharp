using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Holds the value of a statement-bodied value helper in a compiler-owned local wherever a statement uses it other
/// than as the whole initialiser of a local of its type, the whole value assigned to such a local or a statement of
/// its own (#1366). The lowering (<see cref="InlineValueStatementLowerer"/>) then fills that local in place or calls
/// the helper's result form. In a loop position evaluated on each pass after its body (a <c>do</c>-<c>while</c>
/// condition, a <c>for</c> increment or a range end, #2987), the local is declared inside a
/// <see cref="BoundArgumentsExpressionSyntax"/> where the call stands, so each pass runs it with no injection.
/// </summary>
internal sealed class ArgumentEvaluation(ProgramSyntax program, NameBinding binding) : ArgumentCapture(program, LocalPrefix, binding)
{
    private const string LocalPrefix = "$argument_";

    // The calls of the program that a pass expands by name before this one runs, kept by reference, when it judges
    // only those and the calls inside their arguments.
    private readonly HashSet<FunctionCall>? judged;

    private ArgumentEvaluation(ProgramSyntax program, NameBinding binding, IReadOnlySet<FunctionCall> expanded) : this(program, binding)
    {
        judged = new HashSet<FunctionCall>(expanded, ReferenceEqualityComparer.Instance);
        foreach (var call in expanded)
        {
            judged.UnionWith(call.Parameters.SelectMany(CallCollector.Collect));
        }
    }

    public static ProgramSyntax Evaluate(ProgramSyntax program, NameBinding binding) => new ArgumentEvaluation(program, binding).Run();

    public static ProgramSyntax Evaluate(ProgramSyntax program, NameBinding binding, IReadOnlySet<FunctionCall> expanded) =>
        new ArgumentEvaluation(program, binding, expanded).Run();

    // The calls the union lowering judges are in every function it lowers, called or not.
    protected override bool EveryFunction => judged is not null;

    protected override void Arguments(Site site, FunctionCall call, FunctionSyntax? callee, IReadOnlyList<ExpressionSyntax> arguments)
    {
        if (judged?.Contains(call) == false || callee is null || callee.IsExtern)
        {
            return;
        }

        var supplied = BoundArguments(callee, arguments).Select(b => b.Slot).ToHashSet();
        var omitted = callee.Parameters
            .Select((parameter, slot) => (Parameter: parameter, Slot: slot))
            .Where(item => !supplied.Contains(item.Slot) && item.Parameter.DefaultValue.HasValue)
            .ToList();
        if (omitted.Count == 0)
        {
            return;
        }

        // A default can mutate another parameter. Give each value in this
        // invocation its own location before substituting names in defaults.
        // The call consumes the final values, including those writes.
        var defaults = omitted.Select(item => Effects.AccessOf(item.Parameter.DefaultValue.Value)).ToList();
        var mutable = omitted.Zip(defaults).Any(pair => callee.Parameters.Take(pair.First.Slot)
            .Any(p => !p.IsRef && IsScalar(p.Type) && pair.Second.MayWrite(p.Name)));
        if (!mutable && !omitted.Any(item => NeedsEvaluation(item.Parameter.DefaultValue.Value)))
        {
            return;
        }

        // Supply defaults containing a range or a statement-bodied value helper (and any earlier omitted
        // defaults so source-order spilling in Site.Order keeps them before later defaults' effects).
        var current = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var used = defaults.SelectMany(access => access.Reads.Concat(access.Writes)).ToHashSet(StringComparer.Ordinal);
        foreach (var (slot, position, _) in BoundArguments(callee, arguments))
        {
            Bind(callee.Parameters[slot], position, defaults);
        }

        for (var index = 0; index < omitted.Count; index++)
        {
            var parameter = omitted[index].Parameter;
            var value = ParameterSubstitution.Substitute(parameter.DefaultValue.Value, current, origins: null, Names);
            site.Supply(parameter, value);
            Bind(parameter, arguments.Count + index, defaults.Skip(index + 1));
        }

        void Bind(ParameterSyntax parameter, int position, IEnumerable<Access> later) =>
            current[parameter.Name] = site.DefaultInput(parameter, position, mutable, used.Contains(parameter.Name),
                later.Any(access => access.WritesAnything));
    }

    private bool NeedsEvaluation(ExpressionSyntax expression)
    {
        var scan = new DefaultEvaluation(this);
        scan.Visit(expression);
        return scan.Required;
    }

    private sealed class DefaultEvaluation(ArgumentEvaluation owner) : SyntaxWalker
    {
        public bool Required { get; private set; }

        protected override void Enter(ISyntax syntax) =>
            Required |= syntax is BinaryExpressionSyntax { IsRangeMembership: true }
                || syntax is FunctionCall call && owner.Functions.TryGetValue(call.Name, out var target)
                    && InlineValueStatementContract.IsStatementBodiedValueHelper(target, owner.Names);
    }

    protected override ExpressionSyntax Value(Site site, FunctionCall written, FunctionCall call, FunctionSyntax? callee)
    {
        // A missing aggregate result still needs a place when nested, just like a value helper
        // that would build it there. The lowerer keeps the call at the point that would fill it.
        var type = call.MissingVariant?.ResultType is { } missing && Types.IsAggregate(missing)
            ? missing
            : callee is not null && InlineValueStatementContract.IsStatementBodiedValueHelper(callee, Names) ? callee.Type : null;
        if (judged?.Contains(written) == false
            || type is null
            || InlineValueStatementContract.FillsInPlace(
                site.Statement,
                written,
                call,
                type,
                name => IsLocal(site, name) && site.Scope.TryGet(name, out var local) ? local : null,
                IsScalar))
        {
            return call;
        }

        if (call.MissingVariant is { } unavailable)
        {
            return site.Store(call, type, $"'{unavailable.Name}' returns an aggregate", written, $"result of {unavailable.Name}");
        }

        var held = callee!.Block.Statements.OfType<DeclarationSyntax>().FirstOrDefault(declaration => declaration.CompilerStorage is not null)?.CompilerStorage;
        var holding = held is null ? "" : $", which holds '{held.Construct}' in a local the compiler declares ({held.Reason})";
        return site.Store(
            call,
            callee.Type,
            $"'{Quote(written)}' in function '{FunctionSpelling}' computes its value with the statements of helper '{Spelling(callee)}'{holding}, which run before the statement that uses it",
            written,
            $"value of {Spelling(callee)}, computed by its statements before the statement that uses it");
    }
}
