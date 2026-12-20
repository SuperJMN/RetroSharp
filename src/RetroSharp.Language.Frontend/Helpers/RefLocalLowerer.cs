using RetroSharp.Core;

using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// A ref local, <c>ref Bolt mine = ref bolts.slots[i];</c>, is another name for the element or field it
/// names (#1368). It has no storage and no address: every use of the name in the rest of its block is the
/// target itself, written where the use is. A target element selected at run time has its index evaluated
/// once, where the local is declared, into a byte the compiler owns, exactly as a call that passes the
/// element with <c>ref</c> does (#1272), unless the index is a constant or nothing after the alias, through
/// a later alias included, can write it: then it is read in place at no cost. Writing the index variable
/// afterwards never moves the alias, and a loop body declares the alias again on every pass. A local of the rest of the
/// block that the alias's target would be written into takes another name, recorded among the program's declarations
/// with the name its author wrote, as the bind records those it names apart, so a message names it as written (#3473).
/// </summary>
internal sealed class RefLocalLowerer : SyntaxRewriter
{
    private const string CapturePrefix = ParameterSubstitution.ElementIndexCapturePrefix + "alias_";

    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding)
    {
        var lowerer = new RefLocalLowerer(
            ParameterSubstitution.FreelyNamedRoots(program.Functions, binding.Names),
            ProgramEffects.Of(program, binding),
            binding,
            StaticMethodSpellings.AuthoredLocals(program.Declarations));
        var lowered = (ProgramSyntax)lowerer.Rewrite(program);
        return lowered.With(declarations: [.. lowered.Declarations, .. lowerer.renamedLocals]);
    }

    private readonly IReadOnlySet<string> freelyNamedRoots;

    // What the rest of a block writes: every call names one function where the ref locals are lowered.
    private readonly FunctionEffects effects;
    private readonly NameBinding binding;
    private readonly Dictionary<string, string> authoredLocals;
    private readonly List<DeclarationSymbol> renamedLocals = [];

    private RefLocalLowerer(
        IReadOnlySet<string> freelyNamedRoots, FunctionEffects effects, NameBinding binding, IReadOnlyDictionary<string, string> authoredLocals)
    {
        this.freelyNamedRoots = freelyNamedRoots;
        this.effects = effects;
        this.binding = binding;
        this.authoredLocals = new(authoredLocals, StringComparer.Ordinal);
    }

    // A local as its author wrote it: one named apart, by the bind or by an earlier alias, under its author's name.
    private string Authored(string local) => authoredLocals.GetValueOrDefault(local, local);

    protected override BlockSyntax RewriteBlock(BlockSyntax node) => base.RewriteBlock(LowerAliases(node));

    private int lowered;

    private BlockSyntax LowerAliases(BlockSyntax block)
    {
        var statements = block.Statements.ToList();
        var changed = false;
        for (var position = 0; position < statements.Count; position++)
        {
            if (statements[position] is not DeclarationSyntax { IsRefLocal: true } alias)
            {
                continue;
            }

            changed = true;
            var target = ((RefArgumentSyntax)alias.Initialization.Value).Target;
            var rest = statements.Skip(position + 1).ToList();
            var declared = DeclaredNames.In(rest).All;
            var replacement = new List<StatementSyntax>();
            if (ParameterSubstitution.TrySplitSelectedElement(target, out var indexed, out var members)
                && ParameterSubstitution.NeedsIndexCapture(indexed)
                && !IsConstant(indexed.Index)
                && !ReadsIndexInPlace(indexed, rest))
            {
                var written = ExpressionSourceText.Write(target);
                var (capture, captured) = ParameterSubstitution.CaptureElementIndex(
                    indexed,
                    members,
                    $"{CapturePrefix}{alias.Name}",
                    new(written, $"index of the alias '{Authored(alias.Name)}', fixed for its block", target.Span));
                replacement.Add(capture);
                target = captured;
            }

            // The target is written into the rest of the block for the alias's name, so a local declared there under
            // either name, which the bind allows only in a nested block, would capture it or be taken for the alias:
            // those locals take other names, so the alias keeps the storage it named.
            var used = ReadCount.RootsIn(target);
            used.Add(alias.Name);
            used.IntersectWith(declared);
            if (used.Count != 0)
            {
                declared.ExceptWith(used);
                var (renamedBlock, renamed) = ParameterSubstitution.RenameLocals(new BlockSyntax(rest), $"alias_{alias.Name}_{lowered++}", declared, binding.Names);
                rest = renamedBlock.Statements.ToList();
                foreach (var (local, replaced) in renamed)
                {
                    authoredLocals[local] = Authored(replaced);
                    renamedLocals.Add(new DeclarationSymbol(DeclarationKind.Local, local, "", authoredLocals[local]));
                }
            }

            replacement.AddRange(rest.Select(statement => ParameterSubstitution.SubstituteAlias(statement, alias.Name, target, binding.Names)));
            statements.RemoveRange(position, statements.Count - position);
            statements.AddRange(replacement);

            // Continue with the first statement after the capture: the substituted rest may declare aliases too.
            position += replacement.Count - rest.Count - 1;
        }

        return changed ? block.WithStatements(statements) : block;
    }

    // A constant is never written, so an index with a constant value stays where it is, whatever the root. Constants are
    // not folded yet where ref locals are lowered: the index's value is the one the pipeline's evaluator gives over the
    // bind's symbols, which name each constant and enum member by the declaration it reads.
    private bool IsConstant(ExpressionSyntax index) => binding.ConstantOf(index) is not null;

    // The rule of a ref argument (#1272): the index is read in place, at no cost, when nothing after the alias
    // in its block can write it and no helper body can name it on its own. Otherwise it is captured.
    private bool ReadsIndexInPlace(IndexExpressionSyntax indexed, IReadOnlyList<StatementSyntax> rest) =>
        SelectedElementAnalysis.InPlaceIndex(
            new DeclarationSyntax("u8", CapturePrefix, Maybe.From(indexed.Index)),
            rest,
            freelyNamedRoots,
            effects) is not null;
}
