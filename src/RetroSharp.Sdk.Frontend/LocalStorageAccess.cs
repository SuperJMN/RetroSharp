namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// Resolves assignment roots, indexed fields and fixed names over the backend's
/// variable table. Addresses stay full width until the target emits them.
/// </summary>
internal sealed class LocalStorageAccess(LocalBindings port)
{
    private LocalDeclarations declarations => port.Declarations;
    private LocalScopes scopes => port.Scopes;
    private OperandTypes? operands;

    internal ILocalLayout Layout => declarations;
    internal string Spell(string name) => port.StorageRecorder.Spell(name);
    internal OperandTypes Operands => operands ??= new(LeafType, declarations.RequireByteBackedCast, port.Enums.Values);

    internal string? LeafType(ExpressionSyntax leaf) => leaf switch
    {
        FunctionCall call => port.Program.Functions.TryGetValue(call.Name, out var function) ? function.Type : null,
        IdentifierSyntax identifier => scopes.VariableStorageType(identifier.Identifier),
        MemberAccessSyntax memberAccess when TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName) =>
            scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName)),
        MemberAccessSyntax memberAccess => scopes.VariableStorageType(LocalDeclarations.StorageName(memberAccess, port.TargetName)),
        IndexExpressionSyntax indexExpression when Operands.TryConstant(indexExpression.Index, out _) =>
            scopes.VariableStorageType(LocalDeclarations.ElementName(indexExpression.Base, indexExpression.Index)),
        // Every element has the array's element type, so one read at a runtime index is as wide as it.
        IndexExpressionSyntax indexExpression => scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0)),
        _ => null,
    };

    /// <summary>The name an assignment writes through: the variable, the array or the root of the member path.</summary>
    public static string? AssignedRoot(LValue lValue) => lValue switch
    {
        IdentifierLValue identifier => identifier.Identifier,
        IndexLValue index => LocalDeclarations.StorageName(index.Base),
        MemberAccessLValue memberAccess => MemberAccessRoot(memberAccess.MemberAccess),
        _ => null,
    };

    private static string? MemberAccessRoot(MemberAccessSyntax memberAccess) => memberAccess.Target switch
    {
        IdentifierSyntax identifier => identifier.Identifier,
        IndexExpressionSyntax indexExpression => LocalDeclarations.StorageName(indexExpression.Base),
        MemberAccessSyntax nested => MemberAccessRoot(nested),
        _ => null,
    };

    /// <summary>Splits a member path that starts at an indexed element into that element and the dotted field path.</summary>
    public static bool TryFlattenIndexedMember(
        MemberAccessSyntax memberAccess,
        out IndexExpressionSyntax indexExpression,
        out string fieldName)
    {
        if (memberAccess.Target is IndexExpressionSyntax index)
        {
            indexExpression = index;
            fieldName = memberAccess.Member;
            return true;
        }

        if (memberAccess.Target is MemberAccessSyntax parent
            && TryFlattenIndexedMember(parent, out indexExpression, out var parentField))
        {
            fieldName = $"{parentField}.{memberAccess.Member}";
            return true;
        }

        indexExpression = null!;
        fieldName = string.Empty;
        return false;
    }

    /// <summary>The stride and field offsets of the array of structs a name holds in the scope open now.</summary>
    public StructArrayLayout StructArrayLayoutFor(string baseIdentifier)
    {
        var scopedBaseIdentifier = scopes.ScopedVariableName(baseIdentifier);
        return declarations.StructArrays.TryGetValue(scopedBaseIdentifier, out var layout)
            ? layout
            : throw new InternalCompilerError($"{port.TargetName} target has no struct array layout for '{baseIdentifier}'.");
    }

    /// <summary>
    /// Whether a member access reads a field of an element of an array of structs through an index that
    /// is not constant, which the backend reaches at run time; the element and the field path come back.
    /// </summary>
    public bool TryRuntimeIndexedMemberAccess(MemberAccessSyntax memberAccess, out IndexExpressionSyntax indexExpression, out string fieldName)
    {
        if (TryFlattenIndexedMember(memberAccess, out var candidate, out var candidateField)
            && !Operands.TryConstant(candidate.Index, out _)
            && declarations.StructArrays.ContainsKey(scopes.ScopedVariableName(LocalDeclarations.StorageName(candidate.Base)))
            && StructArrayLayoutFor(LocalDeclarations.StorageName(candidate.Base)).FieldOffsets.ContainsKey(candidateField))
        {
            indexExpression = candidate;
            fieldName = candidateField;
            return true;
        }

        indexExpression = null!;
        fieldName = string.Empty;
        return false;
    }

    public ScalarLocation ResolveStorage(string name) =>
        new(port.VariableAddress(name), scopes.VariableStorageType(name));
}
