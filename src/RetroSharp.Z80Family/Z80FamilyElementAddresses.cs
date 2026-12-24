using RetroSharp.Core;

namespace RetroSharp.Z80Family;

/// <summary>
/// An address HL may hold: the byte of the array whose element 0 has it at <see cref="FieldBase"/>
/// that the byte at <see cref="IndexAddress"/> selects, <c>FieldBase + index * Stride</c>,
/// as SDK storage accesses compute it. Another field of the same element, or the same field of
/// another array with the same stride and index, is a fixed distance from it.
/// </summary>
internal sealed record Z80FamilyElementAddress(ushort IndexAddress, ushort FieldBase, int Stride);

/// <summary>What an emitted instruction does to HL, as the builder helper that emits it declares.</summary>
internal enum Z80FamilyHlEffect
{
    /// <summary>
    /// Bytes the builder does not read: they may write H or L and any memory, the index included.
    /// The default for raw bytes.
    /// </summary>
    Unknown,

    /// <summary>It writes H or L, and no memory.</summary>
    Writes,

    /// <summary>It leaves H and L alone.</summary>
    Keeps,
}

/// <summary>
/// Tracks the SDK element address in HL across straight-line code, saves and
/// joins. A label with no known incoming edge may be a loop head, so forget HL.
/// A later backward jump must agree with any address already used at its target.
/// </summary>
internal sealed class Z80FamilyElementAddresses
{
    private readonly Dictionary<string, Z80FamilyElementAddress?> arriving = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Z80FamilyElementAddress?> assumed = new(StringComparer.Ordinal);
    private readonly List<Z80FamilyElementAddress?> saved = [];
    private Z80FamilyElementAddress? hl = null;
    private bool unreachable;

    /// <summary>The element address HL holds on every path to here, if any.</summary>
    public Z80FamilyElementAddress? Hl => unreachable ? null : hl;

    public void HoldHl(Z80FamilyElementAddress address) => hl = address;

    public void Forget() => hl = null;

    public void SaveHl() => saved.Add(unreachable ? null : hl);

    /// <summary>The pop that matches the last <see cref="SaveHl"/>.</summary>
    public void RestoreHl()
    {
        var last = saved[^1];
        saved.RemoveAt(saved.Count - 1);
        if (!unreachable)
        {
            hl = last;
        }
    }

    /// <summary>
    /// How far HL must move to hold what an earlier jump to this forward label left in it: another
    /// field of the same element, at most <see cref="MaxAlignment"/> bytes away, so INC HL or DEC HL,
    /// which leave the flags alone, can line the paths up before they meet (#1284). Zero when there
    /// is nothing to line up.
    /// </summary>
    internal int AlignmentTo(string label)
    {
        if (unreachable
            || hl is not { } held
            || !arriving.TryGetValue(label, out var prior)
            || prior is null
            || prior.IndexAddress != held.IndexAddress
            || prior.Stride != held.Stride)
        {
            return 0;
        }

        var distance = prior.FieldBase - held.FieldBase;
        return Math.Abs(distance) <= MaxAlignment ? distance : 0;
    }

    private const int MaxAlignment = 3;

    internal void OnEmit(Z80FamilyHlEffect effect)
    {
        switch (effect)
        {
            case Z80FamilyHlEffect.Writes:
                hl = null;
                break;
            case Z80FamilyHlEffect.Unknown:
                OnUnknownStore();
                break;
        }
    }

    /// <summary>INC HL or DEC HL: HL holds the next or previous byte.</summary>
    internal void OnHlMoved(int delta)
    {
        if (hl is { } held)
        {
            hl = held with { FieldBase = unchecked((ushort)(held.FieldBase + delta)) };
        }
    }

    internal void OnLabel(string label)
    {
        arriving.Remove(label, out var arrived);
        hl = unreachable || Equals(arrived, hl) ? arrived : null;
        unreachable = false;
        assumed[label] = hl;
    }

    internal void OnJump(byte opcode, string label)
    {
        if (unreachable)
        {
            return;
        }

        if (IsCall(opcode))
        {
            // The routine may write any byte, the index included.
            OnUnknownStore();
            return;
        }

        if (assumed.TryGetValue(label, out var expected))
        {
            if (expected is not null && !Equals(expected, hl))
            {
                // The code after the label was emitted reusing the address, so it cannot be undone.
                throw new InternalCompilerError(
                    $"A backward jump to '{label}' does not keep the element address the code after it reuses.");
            }
        }
        else
        {
            arriving[label] = arriving.TryGetValue(label, out var prior) && !Equals(prior, hl) ? null : hl;
        }

        if (opcode is 0xC3 or 0x18)
        {
            unreachable = true;
        }
    }

    /// <summary>A store to a fixed address: the address is forgotten if it is the index.</summary>
    internal void OnStore(ushort address)
    {
        if (hl?.IndexAddress == address)
        {
            hl = null;
        }

        for (var index = 0; index < saved.Count; index++)
        {
            if (saved[index]?.IndexAddress == address)
            {
                saved[index] = null;
            }
        }
    }

    /// <summary>
    /// A store through HL. When HL holds an element address it writes that element, never an index,
    /// which lives outside every array; otherwise it may write an index a saved address rests on.
    /// </summary>
    internal void OnStoreThroughHl()
    {
        if (unreachable || hl is null)
        {
            ForgetSaved();
        }
    }

    /// <summary>A store to an address the builder does not know, or raw bytes: everything is forgotten.</summary>
    internal void OnUnknownStore()
    {
        hl = null;
        ForgetSaved();
    }

    private void ForgetSaved()
    {
        for (var index = 0; index < saved.Count; index++)
        {
            saved[index] = null;
        }
    }

    // CALL nn and the conditional calls.
    internal static bool IsCall(byte opcode) => opcode is 0xCD or 0xC4 or 0xCC or 0xD4 or 0xDC or 0xE4 or 0xEC or 0xF4 or 0xFC;
}
