using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Judges each index a call's expansion makes constant by the rule of a constant index (#3154), in the code a target
/// compiles for that call (<see cref="CompiledCodeWalker"/>), on every target alike, whether a target then expands the
/// call, outlines it or makes it a subroutine: <c>Store.arr[i]</c> in <c>Put(u8 i)</c> called as <c>Put(5)</c> is a
/// store past the array in each. As GCC judges an array bound after inlining, the walk expands calls with the targets'
/// own expansion (<see cref="ParameterSubstitution"/>) and reads its indexes, folded, at the elements of the bound
/// program they copy (<see cref="ArrayIndexRange.OutsideFolded"/>).
/// <para>
/// It starts in each function compiled on its own, that is not <c>inline</c>: an inline one, which
/// <see cref="CompileTimeParameters"/> also makes of a function a call must decide, is compiled only where a call
/// expands it, so its calls are judged along its callers' chains. There, and in each expansion, it expands a call of a
/// function of the program, not one already on the chain, whose arguments the expansion binds (a call its rules reject,
/// such as the list a resource declaration takes, expands to nothing), when the callee is inline, as every target expands
/// it, or when the call binds a parameter to a constant, positionally, by name or by default.
/// </para>
/// <para>
/// The error of an authored helper is at its index as written, with a note at each call of each chain it is judged in,
/// as clang notes each instantiation on the way to an error. A library helper's body is not the author's to read, so
/// its error is at the outermost authored call of the chain, as the expansion places an error of a library body; a
/// chain with none keeps the helper's index.
/// </para>
/// </summary>
internal sealed class ExpandedIndexRange : CompiledCodeWalker
{
    private readonly ProgramFunctions functions;
    private readonly NameBinding binding;
    private readonly StaticMethodSpellings spellings;
    private readonly List<(FunctionCall Call, FunctionSyntax Callee)> chain = [];
    private readonly List<Diagnostic> errors = [];
    private bool expands;

    private ExpandedIndexRange(ProgramSyntax program, NameBinding binding) : base(pruneConstantArms: true)
    {
        functions = ProgramFunctions.Of(program);
        this.binding = binding;
        spellings = StaticMethodSpellings.Build(program);
    }

    public static ProgramSyntax JudgeOrThrow(ProgramSyntax program, NameBinding binding)
    {
        var walk = new ExpandedIndexRange(program, binding);
        walk.VisitReached(program.Functions);

        // Copies alike, from several calls, are one error with the notes of every chain.
        Diagnostics.ThrowIfAny(walk.errors
            .GroupBy(error => (error.Location, error.Code, error.Message))
            .Select(alike => alike.First() with { Notes = alike.SelectMany(error => error.Notes).Distinct().ToList() })
            .ToList());
        return program;
    }

    protected override void VisitFunction(FunctionSyntax node)
    {
        expands = !CompileTimeParameters.AlwaysExpanded(node);
        base.VisitFunction(node);
    }

    protected override void VisitFunctionCall(FunctionCall node)
    {
        base.VisitFunctionCall(node);
        if (expands
            && functions.TryGetValue(node.Name, out var callee)
            && !callee.IsExtern
            && chain.All(link => !ReferenceEquals(link.Callee, callee))
            && ParameterSubstitution.TryBindParameters(callee, node, out _) is { } bound
            && (CompileTimeParameters.AlwaysExpanded(callee) || bound.Values.Any(value => SourceConstants.TryRead(value, out _))))
        {
            Expand(callee, node);
        }
    }

    private void Expand(FunctionSyntax callee, FunctionCall call)
    {
        ISyntax expansion = InlineValueStatementContract.SingleReturnExpression(callee) is null
            ? CallExpansion.ExpandStatement(callee, call, functions, spell: null)
            : CallExpansion.ExpandValue(callee, call, functions);
        chain.Add((call, callee));
        Visit(expansion);
        chain.RemoveAt(chain.Count - 1);
    }

    protected override void VisitIndexExpression(IndexExpressionSyntax node)
    {
        base.VisitIndexExpression(node);
        Judge(node, node.Index);
    }

    protected override void VisitIndexLValue(IndexLValue node)
    {
        base.VisitIndexLValue(node);
        Judge(node, node.Index);
    }

    // A local a pass declared to hold an element's index, evaluated once, is that index (#3155).
    protected override void VisitDeclaration(DeclarationSyntax node)
    {
        if (node.CompilerStorage?.Element is { } element && node.Initialization.HasValue)
        {
            Judge(element, node.Initialization.Value);
        }

        base.VisitDeclaration(node);
    }

    // The code a function holds as written is the bind's and the validator's to judge; an expansion's is this walk's.
    private void Judge(Syntax element, ExpressionSyntax index)
    {
        if (chain.Count == 0 || ArrayIndexRange.OutsideFolded(element, ConstantFolder.FoldConstants(index), binding) is not { } error)
        {
            return;
        }

        var authored = chain.Select(link => link.Call).Where(call => call.Span.IsAuthored).ToList();
        errors.Add(error.Location.IsAuthored
            ? error with { Notes = authored.Select(call => new DiagnosticNote(call.Span, $"In this call of '{spellings.Spell(call.Name)}'.")).ToList() }
            : authored.Count > 0 ? error with { Location = authored[0].Span } : error);
    }
}
