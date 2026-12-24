using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

// A method call on a runtime-indexed element (#1272). The frontend selects the element once per
// call: the index is captured in compiler-owned storage that the body only reads, and a capture of
// an index that the rest of its scope cannot write and no helper body can name reads it in place.
// An access to an element of a struct array loads X with index * stride: LDA index, the multiply
// (19 cycles and 11 bytes for a 13-byte element) and TAX. When the body of a call accesses the
// element on every path and at least twice, the call computes that offset once into a temporary
// slot, LDA, the multiply and STA, and every access then loads it with LDX (zero page when in
// user locals, tracked across accesses by NesXRegisterContents, or absolute otherwise). The byte
// belongs to the call's nesting depth, so sibling calls share it; a shared body, which a call at
// any depth may JSR to, keeps computing.
internal sealed partial class NesRuntimeCompiler
{
    private const int ElementHoldMinimumAccesses = 2;

    private readonly Dictionary<(string ScopedIndexName, int Stride), ushort> heldElementOffsets = [];
    private int sharedBodyDepth;

    bool ILocalInitializerPort.ReadsIndexInPlace(ExpressionSyntax index) => TryIndexKey(index, out _);

    // The scoped name of an index when it is a byte of fixed storage outside any array: a name or a field
    // path, which never names an array element, since only indexing reaches one. Keying held offsets by scoped
    // name rather than address ensures a dead index's reused address never matches another local (#1485).
    private bool TryIndexKey(ExpressionSyntax index, out string scopedName)
    {
        scopedName = string.Empty;
        string name;
        switch (index)
        {
            case CastSyntax cast:
                return TryIndexKey(cast.Expression, out scopedName);
            case IdentifierSyntax { Identifier: not ("true" or "false") } identifier when !transientCaptures.Contains(identifier.Identifier):
                name = identifier.Identifier;
                break;
            case MemberAccessSyntax memberAccess when !storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out _, out _) && HasIdentifierRoot(memberAccess):
                name = LocalDeclarations.StorageName(memberAccess, "NES");
                break;
            default:
                return false;
        }

        scopedName = scopes.ScopedVariableName(name);
        return variables.ContainsKey(scopedName);
    }

    // Emits a helper expansion: its index captures, then the body, with the offset of every element
    // it selects often enough held for the whole expansion.
    private void EmitHelperExpansion(BlockSyntax expansion, string returnLabelPrefix)
    {
        var statements = expansion.Statements;
        var leading = 0;
        while (leading < statements.Count && LanguageFrontend.IsElementIndexCapture(statements[leading], out var capture))
        {
            leading++;
            declarations.EmitElementIndexCapture(this, capture, statements.Skip(leading).ToList());
        }

        var body = leading == 0 ? expansion : new BlockSyntax(statements.Skip(leading).ToList());
        var held = sharedBodyDepth == 0 ? HoldSelectedElements(body.Statements) : [];
        try
        {
            statementEmitter.EmitBlockWithReturnTarget(body, returnLabelPrefix);
        }
        finally
        {
            foreach (var key in held)
            {
                heldElementOffsets.Remove(key);
            }
        }
    }

    private List<(string ScopedIndexName, int Stride)> HoldSelectedElements(IReadOnlyList<StatementSyntax> body)
    {
        var held = new List<(string ScopedIndexName, int Stride)>();
        foreach (var selected in LanguageFrontend.SelectedElements(body))
        {
            var index = new IdentifierSyntax(selected.IndexCapture);
            if (selected.Accesses < ElementHoldMinimumAccesses
                || !selected.AccessedOnEveryPath
                || !TryIndexKey(index, out var indexKey)
                || ElementStride(LocalDeclarations.StorageName(selected.ArrayBase)) is not (> 1 and var stride)
                || heldElementOffsets.ContainsKey((indexKey, stride)))
            {
                continue;
            }

            var slotName = scopes.DeclareScopedVariableName($"$element_offset_{held.Count}");
            var slot = EmitAddress(DeclareVariable(slotName, "u8", StorageOrigin.CompilerTemporary, StoragePlacement.Temporary, pinned: false));
            EmitExpressionToA(index);
            EmitMultiplyA(stride);
            builder.StoreA(slot);
            heldElementOffsets.Add((indexKey, stride), slot);
            held.Add((indexKey, stride));
        }

        return held;
    }

    private int? ElementStride(string baseIdentifier)
    {
        if (declarations.StructArrays.TryGetValue(scopes.ScopedVariableName(baseIdentifier), out var layout))
        {
            return layout.Stride;
        }

        return variableTypes.TryGetValue(scopes.ScopedVariableName(LocalDeclarations.IndexedElementName(baseIdentifier, 0)), out var type)
            ? StorageSize(type)
            : null;
    }

    private bool HoldsElementOffset(ExpressionSyntax index, int stride) =>
        heldElementOffsets.Count != 0
        && TryIndexKey(index, out var indexKey)
        && heldElementOffsets.ContainsKey((indexKey, stride));

    private bool TryLoadHeldElementOffsetToX(ExpressionSyntax index, int stride)
    {
        if (heldElementOffsets.Count == 0
            || !TryIndexKey(index, out var indexKey)
            || !heldElementOffsets.TryGetValue((indexKey, stride), out var slot))
        {
            return false;
        }

        builder.LoadXUnlessHeld(slot);
        return true;
    }

    private bool TryLoadHeldElementOffsetToX(SdkByteExpression index, int stride)
    {
        if (heldElementOffsets.Count == 0
            || index is not SdkByteExpression.Variable { Location: SdkStorageLocation.Local local }
            || transientCaptures.Contains(local.Name))
        {
            return false;
        }

        return TryLoadHeldElementOffsetToX(new IdentifierSyntax(local.Name), stride);
    }
}

