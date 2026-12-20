namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The lists of one axis of the edges a Z80-family camera queues (ADR 0016 D3.2), as the routines both axes share read
/// them: where its lists live, how wide the source edge each list's header starts with is, and where its count sits.
/// </summary>
/// <param name="List0">The first list.</param>
/// <param name="List1">The second list; the first again for an axis that keeps one list.</param>
/// <param name="OneList">Whether the axis keeps one list, the first: a camera that queues one edge at a time and
/// commits it before the next.</param>
/// <param name="WordSource">Whether a list's source edge is a word, else a byte.</param>
/// <param name="CountOffset">The byte of a list's count, from its first; its writes follow the count.</param>
/// <param name="Free">The count of a free list.</param>
public sealed record Z80FamilyEdgeListAxis(ushort List0, ushort List1, bool OneList, bool WordSource, int CountOffset, byte Free)
{
    /// <summary>The lists, each once.</summary>
    public IReadOnlyList<ushort> Lists => OneList ? [List0] : [List0, List1];
}

/// <summary>
/// The pieces the edge lists of columns (<see cref="Z80FamilyColumnLists"/>) and of rows (<see cref="Z80FamilyRowLists"/>)
/// share, over an axis's <see cref="Z80FamilyEdgeListAxis"/>: freeing, taking, writing to the tilemap and copying into
/// a camera's staged edge.
/// </summary>
public static class Z80FamilyEdgeLists
{
    /// <summary>A world activation, a camera's reset, and boot free the axis's lists.</summary>
    public static void EmitClear(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis)
    {
        builder.LoadAImmediate(axis.Free);
        foreach (var list in axis.Lists)
        {
            builder.StoreA((ushort)(list + axis.CountOffset));
        }
    }

    /// <summary>HL = a list: HL = its count. May clobber DE.</summary>
    public static void EmitListToCount(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis)
    {
        if (axis.CountOffset <= 3)
        {
            for (var step = 0; step < axis.CountOffset; step++)
            {
                builder.IncrementHl();
            }

            return;
        }

        builder.LoadDe((ushort)axis.CountOffset);
        builder.AddHlDe();
    }

    /// <summary>HL = a local column, a word: HL = its source column, the active world's first source column at
    /// <paramref name="origin"/> added; nothing when the program's only world starts at source column 0.</summary>
    public static void EmitAddOriginToHl(IZ80FamilyCodeBuilder builder, ushort? origin)
    {
        if (origin is not { } low)
        {
            return;
        }

        builder.LoadA(low);
        builder.Emit(0x85); // ADD A,L
        builder.LoadLFromA();
        builder.LoadA((ushort)(low + 1));
        builder.Emit(0x8C); // ADC A,H
        builder.LoadHFromA();
    }

    /// <summary>
    /// A list whose edge the camera no longer queues goes free: the queued edges are the only ones a commit can still
    /// write.
    /// </summary>
    public static void EmitFreeStaleList(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis, Z80FamilyQueuedEdges queued, ushort list)
    {
        var free = builder.CreateLabel("collect_list_stale");
        var kept = builder.CreateLabel("collect_list_kept");
        var checkSecond = builder.CreateLabel("collect_list_check_second");
        builder.LoadA(queued.Kind);
        builder.CompareImmediate(queued.EdgeKind);
        builder.JumpRelative(0x20, free); // JR NZ: no edge of the axis queued
        EmitJumpWhenListHolds(builder, axis, list, queued.Source, queued.SourceHigh, kept, checkSecond);
        builder.Label(checkSecond);
        builder.LoadA(queued.Count);
        builder.CompareImmediate(queued.Double);
        builder.JumpRelative(0x20, free); // JR NZ
        EmitJumpWhenListHolds(builder, axis, list, queued.SecondSource, queued.SecondSourceHigh, kept, free);
        builder.Label(free);
        builder.LoadAImmediate(axis.Free);
        builder.StoreA((ushort)(list + axis.CountOffset));
        builder.Label(kept);
    }

    /// <summary>
    /// After a list's source edge was stored: HL = the list that holds the edge, found through
    /// <paramref name="findLabel"/>, else the first free one; returns when none is, which two queued edges never leave.
    /// Then, at <paramref name="take"/>, the word at <paramref name="listLow"/> = HL.
    /// </summary>
    public static void EmitTakeList(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis, string findLabel, string take, ushort listLow)
    {
        builder.JumpAbsolute(0xCD, findLabel); // CALL
        builder.JumpRelative(0x30, take); // JR NC: reuse its list
        builder.LoadHl(axis.List0);
        builder.LoadA((ushort)(axis.List0 + axis.CountOffset));
        builder.CompareImmediate(axis.Free);
        builder.JumpRelative(0x28, take); // JR Z
        builder.LoadHl(axis.List1);
        builder.LoadA((ushort)(axis.List1 + axis.CountOffset));
        builder.CompareImmediate(axis.Free);
        builder.Emit(0xC0); // RET NZ: no list free
        builder.Label(take);
        builder.LoadAFromL();
        builder.StoreA(listLow);
        builder.LoadAFromH();
        builder.StoreA((ushort)(listLow + 1));
    }

    /// <summary>
    /// <paramref name="label"/>: in the vertical blank, the source edge just committed in DE (a word) or B (a byte):
    /// the list that holds it goes free and its writes go to the tilemap through <paramref name="emitWriteAtDe"/>. The
    /// lists are compared in place, without the find.
    /// </summary>
    public static void EmitApplyRoutine(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis, string label, Action emitWriteAtDe)
    {
        if (axis.Free != 0xFF)
        {
            throw new InternalCompilerError("An edge list's apply tells a free list by its count of 0xFF.");
        }

        builder.Label(label);
        var found = builder.CreateLabel($"{label}_found");
        var loop = builder.CreateLabel($"{label}_loop");
        var lists = axis.Lists;
        for (var index = 0; index < lists.Count; index++)
        {
            var list = lists[index];
            var last = index == lists.Count - 1;
            var next = last ? null : builder.CreateLabel($"{label}_next");
            void ReturnOrNextUnlessEqual()
            {
                if (next is null)
                {
                    builder.Emit(0xC0); // RET NZ
                }
                else
                {
                    builder.JumpRelative(0x20, next); // JR NZ
                }
            }

            builder.LoadHl(list);
            if (axis.WordSource)
            {
                builder.LoadAFromHlIncrement();
                builder.Emit(0xBB); // CP E
                ReturnOrNextUnlessEqual();
                builder.LoadAFromHlIncrement();
                builder.Emit(0xBA); // CP D
                ReturnOrNextUnlessEqual();
                for (var step = 2; step < axis.CountOffset; step++)
                {
                    builder.IncrementHl();
                }
            }
            else
            {
                builder.LoadAFromHl();
                builder.CompareB();
                ReturnOrNextUnlessEqual();
                builder.LoadHl((ushort)(list + axis.CountOffset));
            }

            builder.LoadAFromHl();
            builder.IncrementA();
            if (next is null)
            {
                builder.Emit(0xC8); // RET Z: free
            }
            else
            {
                builder.JumpRelative(0x20, found); // JR NZ: not free
                builder.Label(next);
            }
        }

        builder.Label(found);
        builder.Emit(0x36, axis.Free); // LD (HL),n
        builder.DecrementA();
        builder.Emit(0xC8); // RET Z: no write
        builder.LoadCFromA();
        builder.IncrementHl();
        EmitWriteLoop(builder, loop, emitWriteAtDe, stampBytes: 0, emitJumpWhenStale: null);
        builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// HL = the first of C writes, C at least 1, each a tilemap address (a word), a tile and
    /// <paramref name="stampBytes"/> more: each goes to the tilemap through <paramref name="emitWriteAtDe"/>, from the
    /// loop at <paramref name="loop"/>, unless <paramref name="emitJumpWhenStale"/>, given HL = the bytes past the tile,
    /// DE = the address and B = the tile, jumps to the label it takes, leaving HL at the write's last byte as it does
    /// when it falls through. Leaves HL past the last write and C = 0.
    /// </summary>
    public static void EmitWriteLoop(IZ80FamilyCodeBuilder builder, string loop, Action emitWriteAtDe, int stampBytes, Action<string>? emitJumpWhenStale)
    {
        builder.Label(loop);
        builder.LoadAFromHlIncrement();
        builder.LoadEFromA();
        builder.LoadAFromHlIncrement();
        builder.LoadDFromA();
        builder.LoadAFromHlIncrement();
        if (emitJumpWhenStale is null)
        {
            emitWriteAtDe();
            for (var step = 0; step < stampBytes; step++)
            {
                builder.IncrementHl();
            }
        }
        else
        {
            if (stampBytes < 1)
            {
                throw new InternalCompilerError("A write that may be stale carries a stamp.");
            }

            var stale = builder.CreateLabel($"{loop}_stale");
            builder.LoadBFromA();
            emitJumpWhenStale(stale);
            builder.LoadAFromB();
            emitWriteAtDe();
            builder.Label(stale);
            builder.IncrementHl();
        }

        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, loop); // JR NZ
    }

    /// <summary>
    /// The writes of each list of the axis go into the bytes of the resident slot that stages its source edge, at the
    /// byte of each write's place along the edge counted from the slot's first one, within its length: the axis's
    /// <paramref name="emitPlaceToB"/>, given HL = a write, leaves B = its place, the tile at
    /// <paramref name="tile"/> and HL past the write; places wrap at <paramref name="places"/>, a power of two.
    /// </summary>
    public static void EmitPatchLists(
        IZ80FamilyCodeBuilder builder,
        Z80FamilyEdgeListAxis axis,
        Z80FamilyPackedColumnSlots slots,
        byte axisKind,
        int places,
        ushort tile,
        Action emitPlaceToB,
        string labels)
    {
        var map = slots.Map;
        foreach (var list in axis.Lists)
        {
            var nextList = builder.CreateLabel($"{labels}_next_list");
            var count = (ushort)(list + axis.CountOffset);
            builder.LoadA(count);
            builder.CompareImmediate(axis.Free);
            builder.JumpAbsolute(0xCA, nextList); // JP Z: free
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, nextList); // JP Z: no writes
            for (var slot = 0; slot < slots.Metadata.Count; slot++)
            {
                var metadata = slots.Metadata[slot];
                ushort Field(PackedCameraSlotField field) => (ushort)(metadata + map.OffsetOf(field));
                var nextSlot = builder.CreateLabel($"{labels}_next_slot");
                var loop = builder.CreateLabel($"{labels}_loop");
                var skip = builder.CreateLabel($"{labels}_skip");
                builder.LoadA(Field(PackedCameraSlotField.State));
                builder.CompareImmediate(PackedCameraStateProtocol.Resident);
                builder.JumpAbsolute(0xC2, nextSlot); // JP NZ
                builder.LoadA(Field(PackedCameraSlotField.Axis));
                builder.CompareImmediate(axisKind);
                builder.JumpAbsolute(0xC2, nextSlot); // JP NZ
                if (axis.WordSource)
                {
                    EmitJumpUnlessSlotEdge(builder, Field(PackedCameraSlotField.WorldEdgeLow), list, nextSlot);
                    EmitJumpUnlessSlotEdge(builder, Field(PackedCameraSlotField.WorldEdgeHigh), (ushort)(list + 1), nextSlot);
                }
                else
                {
                    builder.LoadA(Field(PackedCameraSlotField.WorldEdgeHigh));
                    builder.Emit(0xB7); // OR A
                    builder.JumpAbsolute(0xC2, nextSlot); // JP NZ
                    EmitJumpUnlessSlotEdge(builder, Field(PackedCameraSlotField.WorldEdgeLow), list, nextSlot);
                }

                builder.LoadA(count);
                builder.LoadCFromA();
                builder.LoadHl((ushort)(count + 1));
                builder.Label(loop);
                emitPlaceToB();

                // The payload byte of that place: places from the slot's first one, within its length.
                builder.LoadA(Field(PackedCameraSlotField.TargetStart));
                builder.Emit(0x2F); // CPL
                builder.IncrementA();
                builder.AddAFromB(); // place - first place
                builder.AndImmediate(places - 1);
                builder.LoadBFromA();
                builder.LoadA(Field(PackedCameraSlotField.PayloadLength));
                builder.CompareB();
                builder.JumpRelative(0x28, skip); // JR Z: past its length
                builder.JumpRelative(0x38, skip); // JR C
                builder.PushHl();
                builder.LoadHl(slots.Payloads[slot]);
                builder.LoadAFromB();
                builder.Emit(0x85); // ADD A,L
                builder.LoadLFromA();
                builder.LoadAFromH();
                builder.AdcAImmediate(0);
                builder.LoadHFromA();
                builder.LoadA(tile);
                builder.StoreHlA();
                builder.PopHl();
                builder.Label(skip);
                builder.Emit(0x0D); // DEC C
                builder.JumpAbsolute(0xC2, loop); // JP NZ
                builder.Label(nextSlot);
            }

            builder.Label(nextList);
        }
    }

    // Jumps to `kept` when the list's source edge is the queued one at low (with high, or 0, for a word), else to
    // `mismatch`, which a byte's compare falls through to.
    private static void EmitJumpWhenListHolds(IZ80FamilyCodeBuilder builder, Z80FamilyEdgeListAxis axis, ushort list, ushort low, ushort? high, string kept, string mismatch)
    {
        builder.LoadA(low);
        builder.LoadBFromA();
        builder.LoadA(list);
        builder.CompareB();
        if (!axis.WordSource)
        {
            builder.JumpRelative(0x28, kept); // JR Z
            return;
        }

        builder.JumpRelative(0x20, mismatch); // JR NZ
        if (high is { } sourceHigh)
        {
            builder.LoadA(sourceHigh);
            builder.LoadBFromA();
            builder.LoadA((ushort)(list + 1));
            builder.CompareB();
        }
        else
        {
            builder.LoadA((ushort)(list + 1));
            builder.Emit(0xB7); // OR A
        }

        builder.JumpRelative(0x20, mismatch); // JR NZ
        builder.JumpRelative(0x18, kept);
    }

    private static void EmitJumpUnlessSlotEdge(IZ80FamilyCodeBuilder builder, ushort field, ushort listByte, string mismatch)
    {
        builder.LoadA(field);
        builder.LoadBFromA();
        builder.LoadA(listByte);
        builder.CompareB();
        builder.JumpAbsolute(0xC2, mismatch); // JP NZ
    }
}
