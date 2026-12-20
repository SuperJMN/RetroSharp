namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// The one rule of every backend for what an lvalue or an expression names in local storage: the
/// root a name is assigned through, the address and type an lvalue resolves to, the element of an
/// array of structs that a runtime index reaches, the expression that reads fixed storage directly,
/// whether reading it has side effects, and whether it may read the bytes of a word that is being
/// stored. It works in integer addresses over the backend's <see cref="ILocalDeclarationPort"/>;
/// each backend narrows an address to its own width where it emits.
/// </summary>
/// <param name="port">The backend's variable table and functions.</param>
/// <param name="scopes">The scope rule that names each local.</param>
/// <param name="declarations">The declarations, which keep the layout of each array of structs.</param>
/// <param name="operands">
/// The language's constants and operand types over the backend. The backend builds it first, from a
/// leaf-type function that calls <see cref="TryRuntimeIndexedMemberAccess"/> of this instance; that
/// function only runs after the backend has assigned this instance.
/// </param>
internal sealed class LocalStorageAccess(
    ILocalDeclarationPort port,
    LocalScopes scopes,
    LocalDeclarations declarations,
    OperandTypes operands)
{
    /// <summary>The name an assignment writes through: the variable, the array or the root of the member path.</summary>
    public static string? AssignedRoot(LValue lValue) => lValue switch
    {
        IdentifierLValue identifier => identifier.Identifier,
        IndexLValue index => LocalDeclarations.StorageName(index.Base),
        MemberAccessLValue memberAccess => MemberAccessRoot(memberAccess.MemberAccess),
        _ => null,
    };

    public static string? MemberAccessRoot(MemberAccessSyntax memberAccess) => memberAccess.Target switch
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
            && !operands.TryConstant(candidate.Index, out _)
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

    /// <summary>The address and type of the fixed storage an assignment writes: a local, a field or a constant element.</summary>
    public (int Address, string Type) ResolveLValue(LValue lValue)
    {
        var name = lValue switch
        {
            IdentifierLValue identifier => identifier.Identifier,
            MemberAccessLValue memberAccess => LocalDeclarations.StorageName(memberAccess.MemberAccess, port.TargetName),
            IndexLValue index => LocalDeclarations.ElementName(index.Base, index.Index),
            _ => throw Diagnostics.Error(lValue.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target only supports assignments to local variables, struct fields, or constant array indices."),
        };

        return (port.VariableAddress(name), scopes.VariableStorageType(name));
    }

    /// <summary>
    /// Whether the expression names fixed storage a backend reads in place, under any casts: a local, a
    /// field or a constant element. A field of an element at a runtime index is not fixed. A cast to u8
    /// or i8 narrows the value to the low byte at the same address, so its type is the cast's; a cast
    /// to any other type keeps the storage as it is.
    /// </summary>
    public bool TryDirectStorageExpression(ExpressionSyntax expression, out int address, out string type)
    {
        switch (expression)
        {
            case CastSyntax cast:
                var found = TryDirectStorageExpression(cast.Expression, out address, out type);
                if (found && cast.Type is "u8" or "i8")
                {
                    type = cast.Type;
                }

                return found;
            case IdentifierSyntax identifier:
                address = port.VariableAddress(identifier.Identifier);
                type = scopes.VariableStorageType(identifier.Identifier);
                return true;
            case MemberAccessSyntax memberAccess:
                if (TryRuntimeIndexedMemberAccess(memberAccess, out _, out _))
                {
                    address = 0;
                    type = string.Empty;
                    return false;
                }

                var memberName = LocalDeclarations.StorageName(memberAccess, port.TargetName);
                address = port.VariableAddress(memberName);
                type = scopes.VariableStorageType(memberName);
                return true;
            case IndexExpressionSyntax indexExpression when operands.TryConstant(indexExpression.Index, out _):
                var elementName = LocalDeclarations.StorageName(indexExpression);
                address = port.VariableAddress(elementName);
                type = scopes.VariableStorageType(elementName);
                return true;
            default:
                address = 0;
                type = string.Empty;
                return false;
        }
    }

    /// <summary>
    /// Whether reading the expression changes nothing, so it may be evaluated in either order: it writes nothing, by what
    /// the bodies of the functions it calls do, marked pure or not (#3415).
    /// </summary>
    public bool IsSideEffectFree(ExpressionSyntax expression) => (sideEffectFree ??= LanguageFrontend.SideEffectFree(port.Functions))(expression);

    private Func<ExpressionSyntax, bool>? sideEffectFree;

    /// <summary>
    /// Whether evaluating the expression may read a byte of the word stored at <paramref name="address"/>
    /// and <paramref name="address"/> + 1. It errs towards true: a read it cannot place, such as an unknown call, may.
    /// </summary>
    public bool ExpressionMayReadWordAt(ExpressionSyntax expression, int address) =>
        ExpressionMayReadWordAt(expression, address, []);

    private bool ExpressionMayReadWordAt(ExpressionSyntax expression, int address, HashSet<string> expandedHelpers)
    {
        if (operands.TryConstant(expression, out _))
        {
            return false;
        }

        switch (expression)
        {
            case IdentifierSyntax identifier:
                return VariableMayOverlapWord(identifier.Identifier, address);
            case MemberAccessSyntax memberAccess when TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out _):
                return ArrayMayOverlapWord(LocalDeclarations.StorageName(indexedBase.Base), address)
                    || ExpressionMayReadWordAt(indexedBase.Index, address, expandedHelpers);
            case MemberAccessSyntax memberAccess when HasConstantStorageBase(memberAccess):
                return VariableMayOverlapWord(LocalDeclarations.StorageName(memberAccess, port.TargetName), address);
            case IndexExpressionSyntax indexExpression when operands.TryConstant(indexExpression.Index, out var index):
                return VariableMayOverlapWord(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), index), address);
            case IndexExpressionSyntax indexExpression:
                return ArrayMayOverlapWord(LocalDeclarations.StorageName(indexExpression.Base), address)
                    || ExpressionMayReadWordAt(indexExpression.Index, address, expandedHelpers);
            case CastSyntax cast:
                return ExpressionMayReadWordAt(cast.Expression, address, expandedHelpers);
            case UnaryExpressionSyntax unary:
                return ExpressionMayReadWordAt(unary.Operand, address, expandedHelpers);
            case BinaryExpressionSyntax binary:
                return ExpressionMayReadWordAt(binary.Left, address, expandedHelpers)
                    || ExpressionMayReadWordAt(binary.Right, address, expandedHelpers);
            case ConditionalExpressionSyntax conditional:
                return ExpressionMayReadWordAt(conditional.Condition, address, expandedHelpers)
                    || ExpressionMayReadWordAt(conditional.WhenTrue, address, expandedHelpers)
                    || ExpressionMayReadWordAt(conditional.WhenFalse, address, expandedHelpers);
            case FunctionCall call when !port.Functions.TryGetValue(call.Name, out var function) || function.IsExtern:
                return call.Parameters.Any(parameter => ExpressionMayReadWordAt(parameter, address, expandedHelpers));
            case BoundArgumentsExpressionSyntax bound:
                return !IsSideEffectFree(bound)
                    || bound.Bindings.Any(statement => statement is not DeclarationSyntax declaration
                        || (declaration.Initialization.HasValue && ExpressionMayReadWordAt(declaration.Initialization.Value, address, expandedHelpers)))
                    || ExpressionMayReadWordAt(bound.Expression, address, expandedHelpers);
            // A value helper expands at the call site, so its body reads exactly what the expansion reads.
            case FunctionCall call when IsExpandableValueHelperCall(call) && expandedHelpers.Add(call.Name):
                try
                {
                    return ExpressionMayReadWordAt(
                        LanguageFrontend.ExpandValueHelper(
                            port.Functions[call.Name],
                            call,
                            port.Functions,
                            port.StorageRecorder.Spell),
                        address,
                        expandedHelpers);
                }
                finally
                {
                    expandedHelpers.Remove(call.Name);
                }
            default:
                return true;
        }
    }

    private bool IsExpandableValueHelperCall(FunctionCall call) =>
        port.Functions[call.Name].Block.Statements is [ReturnSyntax { Expression.HasValue: true }]
        && !call.Parameters.Any(parameter => parameter is RefArgumentSyntax or NamedArgumentSyntax { Expression: RefArgumentSyntax });

    private bool HasConstantStorageBase(MemberAccessSyntax memberAccess)
    {
        ExpressionSyntax current = memberAccess;
        while (current is MemberAccessSyntax member)
        {
            current = member.Target;
        }

        return current is IdentifierSyntax || current is IndexExpressionSyntax index && operands.TryConstant(index.Index, out _);
    }

    private bool VariableMayOverlapWord(string name, int address) =>
        ScopedVariableMayOverlapWord(scopes.ScopedVariableName(name), address);

    private bool ArrayMayOverlapWord(string baseIdentifier, int address) =>
        declarations.ArrayElementStorage(scopes.ScopedVariableName(baseIdentifier))
            .Any(element => MayOverlapWord(element.Address, element.Type, address));

    private bool ScopedVariableMayOverlapWord(string scopedName, int address) =>
        port.TryGetVariable(scopedName, out var variableAddress, out var type) && MayOverlapWord(variableAddress, type, address);

    // The storage's bytes and the word's two bytes share one: the storage starts at or before the
    // word's high byte and ends after its low byte.
    private static bool MayOverlapWord(int storageAddress, string type, int address) =>
        storageAddress <= address + 1 && address < storageAddress + LocalStorageTypes.StorageSize(type);
}
