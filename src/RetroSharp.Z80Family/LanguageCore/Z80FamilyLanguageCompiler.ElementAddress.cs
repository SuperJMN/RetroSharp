using RetroSharp.Parser;
using RetroSharp.Sdk;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

// Element address reuse (#1166, #1272). Every access to an element an index selects at run time
// goes through HL. The builder's Z80FamilyElementAddresses follows which address HL holds,
// on both CPUs, and an access through the same index and stride, to any field of the element or the
// same field of another array, moves HL there instead: nothing when it is the same byte, INC HL or
// DEC HL (6 T-states, 8 cycles on the SM83, and a byte each) up to three bytes away,
// LD DE,d; ADD HL,DE (21 T-states, 20 cycles, 4 bytes) further. That is cheaper than computing it in
// every case, and an access HL does not hold is emitted exactly as before.
internal sealed partial class Z80FamilyLanguageCompiler
{
    // The address an access through HL reaches, when the core can follow it: the index is a byte
    // the core loads with LD A,(nn) from fixed storage outside any array, since a store into an array
    // through another index could change it unseen.
    private Z80FamilyElementAddress? ElementAddressOf(string baseIdentifier, ExpressionSyntax index, string? fieldName)
    {
        if (!TryIndexStorage(index, out var indexAddress))
        {
            return null;
        }

        string firstName;
        int stride;
        if (fieldName is null)
        {
            firstName = LocalDeclarations.IndexedElementName(baseIdentifier, 0);
            if (!variableTypes.TryGetValue(scopes.ScopedVariableName(firstName), out var type))
            {
                return null;
            }

            stride = StorageSize(type);
        }
        else
        {
            if (!declarations.StructArrays.TryGetValue(scopes.ScopedVariableName(baseIdentifier), out var layout) || !layout.FieldOffsets.ContainsKey(fieldName))
            {
                return null;
            }

            firstName = LocalDeclarations.IndexedMemberName(baseIdentifier, 0, fieldName);
            stride = layout.Stride;
        }

        return variables.TryGetValue(scopes.ScopedVariableName(firstName), out var fieldBase)
            ? new Z80FamilyElementAddress(indexAddress, EmitAddress(fieldBase), stride)
            : null;
    }

    // Where EmitExpressionToA loads the index from with LD A,(nn): a scalar variable or a field of
    // one, not a transient capture. A name or a field path never names an array element, which only
    // indexing reaches.
    private bool TryIndexStorage(ExpressionSyntax index, out ushort address)
    {
        address = 0;
        string name;
        switch (index)
        {
            case CastSyntax cast:
                return TryIndexStorage(cast.Expression, out address);
            case IdentifierSyntax { Identifier: not ("true" or "false") } identifier when !transientCaptures.Contains(identifier.Identifier):
                name = identifier.Identifier;
                break;
            case MemberAccessSyntax memberAccess when RootedAtIdentifier(memberAccess):
                name = LocalDeclarations.StorageName(memberAccess, targetName);
                break;
            default:
                return false;
        }

        if (!variables.TryGetValue(scopes.ScopedVariableName(name), out var raw))
        {
            return false;
        }

        address = EmitAddress(raw);
        return true;
    }

    private static bool RootedAtIdentifier(MemberAccessSyntax memberAccess) => memberAccess.Target switch
    {
        IdentifierSyntax => true,
        MemberAccessSyntax parent => RootedAtIdentifier(parent),
        _ => false,
    };

    // Moves HL to this access's address when HL holds an address through the same index and stride.
    // Preserves DE when keepDe is true.
    private bool TryMoveHeldElementAddress(Z80FamilyElementAddress? address, bool keepDe = false)
    {
        if (address is null
            || builder.ElementAddresses.Hl is not { } held
            || held.IndexAddress != address.IndexAddress
            || held.Stride != address.Stride)
        {
            return false;
        }

        builder.ElementAddresses.OnReuse();
        var distance = address.FieldBase - held.FieldBase;
        if (Math.Abs(distance) <= 3)
        {
            for (var step = 0; step < Math.Abs(distance); step++)
            {
                if (distance > 0)
                {
                    builder.IncrementHl();
                }
                else
                {
                    builder.DecrementHl();
                }
            }
        }
        else
        {
            if (keepDe)
            {
                PushTemporaryDe();
            }

            builder.LoadDe(unchecked((ushort)distance));
            builder.AddHlDe();
            if (keepDe)
            {
                PopTemporaryDe();
            }
        }

        HoldElementAddress(address);
        return true;
    }

    // Computes an address the builder follows from its index, as an access through it would.
    private void EmitElementAddressToHl(Z80FamilyElementAddress address)
    {
        builder.LoadA(address.IndexAddress);
        EmitElementAddressFromAToHl(address.FieldBase, address.Stride);
        builder.ElementAddresses.HoldHl(address);
    }

    // Word arrays can span more than 256 bytes. Add the zero-extended index twice in HL
    // so the ninth bit survives. Larger strides belong to struct arrays, limited to 255 bytes.
    private void EmitElementAddressFromAToHl(ushort fieldBase, int stride)
    {
        if (stride > 2)
        {
            EmitMultiplyA(stride);
        }

        builder.LoadHl(fieldBase);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        if (stride == 2)
        {
            builder.AddHlDe();
        }
    }

    private void HoldElementAddress(Z80FamilyElementAddress? address)
    {
        if (address is not null)
        {
            builder.ElementAddresses.HoldHl(address);
        }
    }
}
