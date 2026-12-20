using System.Collections.Immutable;
using RetroSharp.Core;

namespace RetroSharp.Z80Family;

/// <summary>
/// An address HL may hold: the byte of the array whose element 0 has it at <see cref="FieldBase"/>
/// that the byte at <see cref="IndexAddress"/> selects, <c>FieldBase + (index * Stride) mod 256</c>,
/// as the language core computes it. Another field of the same element, or the same field of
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
/// The assumption that HL holds <see cref="Address"/> at the head of a loop (#1374): it holds it on
/// entry, and every jump back to the head must hold it again. It is withdrawn when no code relied on
/// it (<see cref="Used"/>), and the core puts the address back in HL before a jump back otherwise.
/// </summary>
internal sealed class Z80FamilyLoopAssumption(string head, Z80FamilyElementAddress address)
{
    public string Head { get; } = head;

    public Z80FamilyElementAddress Address { get; } = address;

    /// <summary>The core reused an address that rests on this assumption.</summary>
    public bool Used { get; internal set; }

    /// <summary>The assumption was withdrawn: the head assumes nothing.</summary>
    public bool Withdrawn { get; internal set; }
}

/// <summary>
/// Follows which element address HL holds through the code a builder emits (#1166), so the
/// language core reuses it only where every path to the reuse left it there. The core says when HL
/// holds one with <see cref="HoldHl"/>. The builder forgets it after any instruction its helper does
/// not declare as leaving HL alone, raw bytes included, after a call, and after a store to the
/// index; INC HL and DEC HL move it by one byte. A label keeps an address only when the jumps
/// already recorded to it and the code falling into it all hold it. A path that holds another
/// field of the same element, a few bytes away, first moves HL to what the earlier jumps hold
/// (<see cref="AlignmentTo"/>), and a jump the banking model takes through a transfer to another bank
/// keeps HL, since the transfer restores it (#1284). A label no jump has reached
/// yet keeps nothing, unless the core declares it forward-only, such as the return label of an
/// inline call, which then keeps what the code falling into it holds (#1374). A loop head keeps
/// what HL holds on entry only as a <see cref="Z80FamilyLoopAssumption"/> the core either withdraws,
/// when nothing relied on it, or restores before every jump back (#1374). The core's structured
/// control flow never jumps backward to a label a forward jump reached, so a later jump cannot
/// contradict what such a label assumed; one that does is an internal error, since the code after
/// the label already reuses the address. An address the core saves on the stack around a
/// computation (<see cref="SaveHl"/>) comes back with it (<see cref="RestoreHl"/>) unless the index
/// may have changed in between: a store to it, a call, raw bytes, or a store through an HL the
/// builder does not follow (#1374). The Game Boy SDK sprite lowering's DE offset
/// (<see cref="Z80FamilyIndexedAddressReuse"/>) is the SDK-scoped counterpart for one emission.
/// Both dialects track it: the Game Boy since #1272.
/// </summary>
internal sealed class Z80FamilyElementAddresses
{
    private static readonly ImmutableHashSet<Z80FamilyLoopAssumption> NoAssumptions =
        ImmutableHashSet.Create<Z80FamilyLoopAssumption>(ReferenceEqualityComparer.Instance);

    private static readonly Held Nothing = new(null, NoAssumptions);

    private readonly Dictionary<string, Held> arriving = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Z80FamilyElementAddress?> assumed = new(StringComparer.Ordinal);
    private readonly List<Held> saved = [];
    private Held hl = Nothing;
    private bool unreachable;

    /// <summary>The element address HL holds on every path to here, if any.</summary>
    public Z80FamilyElementAddress? Hl => unreachable ? null : hl.Address;

    /// <summary>The code emitted next follows an unconditional jump, and no label reached it yet.</summary>
    public bool Unreachable => unreachable;

    /// <summary>The core just left this element address in HL.</summary>
    public void HoldHl(Z80FamilyElementAddress address)
    {
        hl = new Held(address, NoAssumptions);
    }

    public void Forget() => hl = Nothing;

    /// <summary>
    /// The core is about to reuse the address HL holds: a loop assumption it rests on can no longer
    /// be withdrawn.
    /// </summary>
    public void OnReuse()
    {
        if (unreachable)
        {
            return;
        }

        foreach (var assumption in hl.Assumptions)
        {
            assumption.Used = true;
        }
    }

    /// <summary>
    /// The core pushes HL for a computation and pops it after: the address it holds now comes back
    /// with the pop unless something in between may change the index.
    /// </summary>
    public void SaveHl() => saved.Add(unreachable ? Nothing : hl);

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
            || hl.Address is not { } held
            || !arriving.TryGetValue(label, out var prior)
            || prior.Address is null
            || prior.Address.IndexAddress != held.IndexAddress
            || prior.Address.Stride != held.Stride)
        {
            return 0;
        }

        var distance = prior.Address.FieldBase - held.FieldBase;
        return Math.Abs(distance) <= MaxAlignment ? distance : 0;
    }

    private const int MaxAlignment = 3;

    internal void OnEmit(Z80FamilyHlEffect effect)
    {
        switch (effect)
        {
            case Z80FamilyHlEffect.Writes:
                hl = Nothing;
                break;
            case Z80FamilyHlEffect.Unknown:
                OnUnknownStore();
                break;
        }
    }

    /// <summary>INC HL or DEC HL: HL holds the next or previous byte.</summary>
    internal void OnHlMoved(int delta)
    {
        if (hl.Address is { } held)
        {
            hl = hl with { Address = held with { FieldBase = unchecked((ushort)(held.FieldBase + delta)) } };
        }
    }

    internal void OnLabel(string label, bool forwardOnly = false)
    {
        var joined = Nothing;
        if (arriving.Remove(label, out var arrived))
        {
            if (unreachable)
            {
                joined = arrived;
            }
            else if (Equals(arrived.Address, hl.Address))
            {
                joined = new Held(arrived.Address, arrived.Assumptions.Union(hl.Assumptions));
            }
        }
        else if (forwardOnly && !unreachable)
        {
            // No jump reached it and none will come back to it: it holds what falls into it.
            joined = hl;
        }

        unreachable = false;
        hl = joined.Address is null ? Nothing : joined;
        assumed[label] = hl.Address;
    }

    /// <summary>
    /// The head of a loop, which only the code falling into it and the loop's own jumps back reach.
    /// When HL holds an element address on entry, the head assumes it, and the core either withdraws
    /// the returned assumption (<see cref="Withdraw"/>) or holds it again before each jump back.
    /// </summary>
    internal Z80FamilyLoopAssumption? OnLoopHead(string label)
    {
        if (unreachable || hl.Address is null || arriving.ContainsKey(label))
        {
            OnLabel(label);
            return null;
        }

        var assumption = new Z80FamilyLoopAssumption(label, hl.Address);
        hl = new Held(hl.Address, hl.Assumptions.Add(assumption));
        assumed[label] = hl.Address;
        return assumption;
    }

    /// <summary>
    /// Withdraws a loop assumption no code relied on: the head assumes nothing, and every address
    /// that rested on it, at a forward label still to come or saved on the stack, is forgotten.
    /// </summary>
    internal void Withdraw(Z80FamilyLoopAssumption assumption)
    {
        if (assumption.Used)
        {
            throw new InternalCompilerError(
                $"The element address at '{assumption.Head}' was reused and cannot be withdrawn.");
        }

        assumption.Withdrawn = true;
        assumed[assumption.Head] = null;
        foreach (var label in arriving.Keys.ToList())
        {
            if (arriving[label].Assumptions.Contains(assumption))
            {
                arriving[label] = Nothing;
            }
        }

        for (var index = 0; index < saved.Count; index++)
        {
            if (saved[index].Assumptions.Contains(assumption))
            {
                saved[index] = Nothing;
            }
        }

        if (hl.Assumptions.Contains(assumption))
        {
            hl = Nothing;
        }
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
            if (expected is not null && !Equals(expected, hl.Address))
            {
                // The code after the label was emitted reusing the address, so it cannot be undone.
                throw new InternalCompilerError(
                    $"A backward jump to '{label}' does not keep the element address the code after it reuses.");
            }
        }
        else
        {
            arriving[label] = arriving.TryGetValue(label, out var prior)
                ? Equals(prior.Address, hl.Address) ? new Held(hl.Address, prior.Assumptions.Union(hl.Assumptions)) : Nothing
                : hl;
        }

        if (opcode is 0xC3 or 0x18)
        {
            unreachable = true;
        }
    }

    /// <summary>A store to a fixed address: the address is forgotten if it is the index.</summary>
    internal void OnStore(ushort address)
    {
        if (hl.Address?.IndexAddress == address)
        {
            hl = Nothing;
        }

        for (var index = 0; index < saved.Count; index++)
        {
            if (saved[index].Address?.IndexAddress == address)
            {
                saved[index] = Nothing;
            }
        }
    }

    /// <summary>
    /// A store through HL. When HL holds an element address it writes that element, never an index,
    /// which lives outside every array; otherwise it may write an index a saved address rests on.
    /// </summary>
    internal void OnStoreThroughHl()
    {
        if (unreachable || hl.Address is null)
        {
            ForgetSaved();
        }
    }

    /// <summary>A store to an address the builder does not know, or raw bytes: everything is forgotten.</summary>
    internal void OnUnknownStore()
    {
        hl = Nothing;
        ForgetSaved();
    }

    private void ForgetSaved()
    {
        for (var index = 0; index < saved.Count; index++)
        {
            saved[index] = Nothing;
        }
    }

    // CALL nn and the conditional calls.
    internal static bool IsCall(byte opcode) => opcode is 0xCD or 0xC4 or 0xCC or 0xD4 or 0xDC or 0xE4 or 0xEC or 0xF4 or 0xFC;

    // An address HL holds and the loop assumptions it rests on.
    private sealed record Held(Z80FamilyElementAddress? Address, ImmutableHashSet<Z80FamilyLoopAssumption> Assumptions);
}
