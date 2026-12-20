namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Core;

/// <summary>
/// Which entries of a Z80-family target's sprite table the draws write, decided as they run and emitted once for the
/// Game Boy, the Master System and the Game Gear (ADR 0016 D3.2, #4516). A draw site reserves hardware sprites at
/// compile time, which name its passes and bound the budgets; the table's entries are taken at run time, from a
/// cursor, by the passes that run, in the order they run: a pass takes as many entries as it reserves, once for each
/// publication, and a pass that runs again before the next one writes the entries it took. So a publication deals only
/// with the entries taken since the last one, and a sprite not drawn since then is not seen (#1684). Draws that share
/// reserved sprites, the arms of an if/else, are one pass where they start at the same sprite, and reserve as many
/// there (<see cref="RetroSharp.Sdk.Portable2D.SpritePlacementPlan"/>), so a run writes the entries an earlier one
/// took; where they start apart they are passes of their own, and when several of them run before one publication
/// they may ask for more entries than the table has left: a draw that does writes nothing.
/// </summary>
/// <remarks>
/// A pass is named by its first reserved sprite, which keeps two bytes: the mark of the period in which it last took
/// entries and the first entry it took. The period's mark goes from 1 to 255 and steps when the period ends, where
/// one pass's mark is also cleared to 0, each in its turn, so a pass bears the period's mark only when it took entries
/// in it: every mark is cleared within 128 periods and a value comes back after 255. A target starts the first
/// period by ending the one the cleared memory stands for, whose mark, 0, is no period's.
/// </remarks>
public sealed class Z80FamilySpriteTable
{
    /// <summary>
    /// The end of a period, which a target calls for each publication and to drop the draws made so far: before the
    /// publication on a target that publishes the whole table, after it on one that publishes the entries taken.
    /// </summary>
    public const string PeriodEndLabel = "sprite_period_end";

    // The passes whose mark the period's end clears in turn: the mark's low bits choose one.
    private const int MarkTurns = 64;

    private readonly IZ80FamilySpriteTablePrimitives target;

    public Z80FamilySpriteTable(IZ80FamilySpriteTablePrimitives target)
    {
        var layout = target.Table;
        var sprites = target.HardwareSprites;
        if ((layout.PassMarks & 0xFF) + sprites > 0x100
            || (layout.PassMarks & 0xFF) != (layout.PassEntries & 0xFF)
            || sprites > MarkTurns
            || (target.FirstY & 0xFF) != 0
            || sprites * target.YStride > 0x100)
        {
            throw new InternalCompilerError(
                "A sprite table starts a page and fits in it, and its passes' marks and entries lie at the same place of two pages, within them.");
        }

        this.target = target;
    }

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    private Z80FamilySpriteTableLayout Layout => target.Table;

    /// <summary>
    /// The code a take jumps to, which lies outside the draw's straight path: <paramref name="again"/>, for a pass
    /// that already took entries in this period, which writes them again, as many as it took, and
    /// <paramref name="full"/>, for a table without the entries the pass asks for, which forgets the take and returns
    /// from the draw.
    /// </summary>
    public void EmitTakeBranches(string again, string taken, string full)
    {
        Builder.Label(again);
        EmitMarkToEntry();
        Builder.LoadAFromHl();
        Builder.LoadBFromA();
        Builder.JumpRelative(0x18, taken); // JR

        Builder.Label(full);
        EmitEntryToMark();
        Builder.Emit(0x36, 0x00);          // LD (HL),0: no period's mark, so a later run asks again
        Builder.Emit(0xC9);                // RET
    }

    /// <summary>
    /// B = a pass's first reserved sprite, C = the sprites it reserves: B = the first of the entries it writes and
    /// HL = the pass's byte of <see cref="Z80FamilySpriteTableLayout.PassEntries"/>, at <paramref name="taken"/>. A
    /// pass that took entries in this period writes them again (<paramref name="again"/>); any other takes the next
    /// C from the cursor, unless the table has fewer left (<paramref name="full"/>). Keeps C and DE; clobbers A and
    /// the flags.
    /// </summary>
    public void EmitTake(string again, string taken, string full)
    {
        EmitPassMarkToHl();
        Builder.LoadA(Layout.Mark);
        Builder.Emit(0xBE);                // CP (HL)
        Builder.JumpRelative(0x28, again); // JR Z
        Builder.StoreHlA();
        EmitMarkToEntry();
        Builder.LoadA(Layout.Cursor);
        Builder.StoreHlA();
        Builder.LoadBFromA();
        Builder.AddAFromC();
        Builder.CompareImmediate(target.HardwareSprites + 1);
        Builder.JumpRelative(0x30, full);  // JR NC
        Builder.StoreA(Layout.Cursor);
        Builder.Label(taken);
    }

    /// <summary>
    /// The routine at <see cref="PeriodEndLabel"/>: on a target that publishes the whole table, hides the entries from
    /// the cursor to where the last publication's stood, which the draws since did not write; then moves the cursor
    /// back to the first entry the draws take, steps the mark and clears a pass's mark in its turn. It may clobber A,
    /// BC, DE, HL and the flags.
    /// </summary>
    public void EmitPeriodEndRoutine(Action? onPeriodEnd = null)
    {
        Builder.Label(PeriodEndLabel);
        if (Layout.PublishedEnd is { } publishedEnd)
        {
            EmitHideToPublishedEnd(publishedEnd);
        }

        Builder.LoadAConstant(target.FirstEntry);
        Builder.StoreA(Layout.Cursor);

        var store = $"{PeriodEndLabel}_mark";
        Builder.LoadA(Layout.Mark);
        Builder.Emit(0x3C);                // INC A
        Builder.JumpRelative(0x20, store); // JR NZ: 0 is no period's mark
        Builder.Emit(0x3C);                // INC A
        Builder.Label(store);
        Builder.StoreA(Layout.Mark);
        Builder.AndImmediate(MarkTurns - 1);
        if (target.HardwareSprites < MarkTurns)
        {
            var skipTurn = $"{PeriodEndLabel}_skip_turn";
            Builder.CompareImmediate(target.HardwareSprites);
            if (onPeriodEnd is null)
            {
                Builder.Emit(0xD0);        // RET NC: no pass's turn
            }
            else
            {
                Builder.JumpRelative(0x30, skipTurn); // JR NC
            }

            EmitTableAddressToHl(Layout.PassMarks);
            Builder.Emit(0x36, 0x00);      // LD (HL),0
            if (onPeriodEnd is not null)
            {
                Builder.Label(skipTurn);
                onPeriodEnd();
            }

            Builder.Emit(0xC9);            // RET
            return;
        }

        EmitTableAddressToHl(Layout.PassMarks);
        Builder.Emit(0x36, 0x00);          // LD (HL),0
        onPeriodEnd?.Invoke();
        Builder.Emit(0xC9);                // RET
    }

    // Hides the entries from the cursor to the published end, when the cursor lies below it, and keeps the cursor as
    // the end the next publication leaves.
    private void EmitHideToPublishedEnd(ushort publishedEnd)
    {
        var loop = $"{PeriodEndLabel}_hide";
        var hidden = $"{PeriodEndLabel}_hidden";
        var same = $"{PeriodEndLabel}_same";
        Builder.LoadA(publishedEnd);
        Builder.LoadCFromA();
        Builder.LoadA(Layout.Cursor);
        Builder.Emit(0xB9);                 // CP C
        Builder.JumpRelative(0x28, same);   // JR Z: as many entries as the last publication held
        Builder.LoadBFromA();
        Builder.JumpRelative(0x30, hidden); // JR NC: more entries
        Builder.LoadAFromC();
        Builder.SubtractB();
        Builder.LoadCFromA();
        Builder.LoadAFromB();
        for (var stride = target.YStride; stride > 1; stride /= 2)
        {
            Builder.AddAFromA();
        }

        Builder.LoadLFromA();
        Builder.LoadHImmediate(target.FirstY >> 8);
        if (target.YStride != 1)
        {
            Builder.LoadDe((ushort)target.YStride);
        }

        Builder.LoadAConstant(target.HiddenY);
        Builder.Label(loop);
        Builder.StoreHlA();
        Builder.Emit(target.YStride == 1 ? (byte)0x2C : (byte)0x19); // INC L or ADD HL,DE
        Builder.Emit(0x0D);               // DEC C
        Builder.JumpRelative(0x20, loop); // JR NZ
        Builder.Label(hidden);
        Builder.LoadAFromB();
        Builder.StoreA(publishedEnd);
        Builder.Label(same);
    }

    // B = a pass's first reserved sprite: HL = its mark.
    private void EmitPassMarkToHl()
    {
        Builder.LoadAFromB();
        EmitTableAddressToHl(Layout.PassMarks);
    }

    // A = a reserved sprite: HL = its byte in the table at start.
    private void EmitTableAddressToHl(ushort start)
    {
        if ((start & 0xFF) != 0)
        {
            Builder.AddAImmediate(start & 0xFF);
        }

        Builder.LoadLFromA();
        Builder.LoadHImmediate(start >> 8);
    }

    // HL = a pass's entry: HL = its mark.
    private void EmitEntryToMark() => Builder.LoadHImmediate(Layout.PassMarks >> 8);

    // HL = a pass's mark: HL = its entry.
    private void EmitMarkToEntry() => Builder.LoadHImmediate(Layout.PassEntries >> 8);
}
