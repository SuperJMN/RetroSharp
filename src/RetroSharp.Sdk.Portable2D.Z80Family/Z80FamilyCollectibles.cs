namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Scene.Collect's cells on a Z80-family target, emitted once for the Game Boy, the Master System and the Game Gear
/// (ADR 0016 D3.2): the call's probes, the kind read's fixup, and the routines they reach up to the redraw's enqueue,
/// <c>collect_probe</c>, <c>collect_kind_fixup</c>, <c>collect_cell</c>,
/// <c>collect_lookup</c> and <c>collect_bit</c>, with each world's tables. A probe finds its cell through the shared
/// locate routine and reads the world through the shared world read (<see cref="Z80FamilyTileChanges"/>); the target
/// answers the hardware questions through <see cref="IZ80FamilyTileChangePrimitives"/>, the shared enqueue
/// (<see cref="Z80FamilyRedrawQueue.EnqueueLabel"/>) redraws a collected cell, and <see cref="Z80FamilyColumnLists"/>
/// fills the edge list of a column the camera queues on the targets that use it.
/// </summary>
/// <remarks>
/// Each world with collectibles gets ROM tables: for each authored column the index of its first collectible, the
/// authored row of each collectible, which kind each one is when it holds more than one, and the replacement tiles of
/// each kind, cell by cell, row by row. A collectible's bit lives in RAM (<see cref="Z80FamilyCollectibleLayout"/>).
/// A cell a change holds shows its change's tile, which is no collectible.
/// </remarks>
public sealed class Z80FamilyCollectibles
{
    public const string ProbeLabel = "collect_probe";
    public const string KindFixupLabel = "collect_kind_fixup";
    public const string CellLabel = "collect_cell";
    public const string LookupLabel = "collect_lookup";

    /// <summary>E = a collectible's index: HL = its bit's byte, B = its bit. Keeps C, D and E.</summary>
    public const string BitLabel = "collect_bit";

    public const string MasksLabel = "collect_masks";

    // A collectible's bit within its byte, by its index's low three bits.
    private static readonly byte[] Masks = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80];

    private readonly Z80FamilyTileChanges cells;
    private readonly WorldCollectiblePlan plan;
    private readonly IReadOnlyCollection<int> codes;

    /// <param name="cells">The tile-change emitter, whose locate and world read the probes share.</param>
    /// <param name="plan">The worlds with collectibles.</param>
    /// <param name="codes">The kinds the program collects.</param>
    public Z80FamilyCollectibles(Z80FamilyTileChanges cells, WorldCollectiblePlan plan, IReadOnlyCollection<int> codes)
    {
        this.cells = cells;
        this.plan = plan;
        this.codes = codes;
    }

    /// <summary>
    /// Whether the program collects tiles some world holds, or a changed cell may show (#3710), so the collectible
    /// routines are emitted; a Scene.Collect call over worlds without collectibles answers 0.
    /// </summary>
    public bool IsUsed => codes.Count != 0 && (plan.Worlds.Count != 0 || cells.Plan.CollectsChanges);

    /// <summary>The routine a kind read of an unchanged cell jumps to, or none without collectibles.</summary>
    public string? KindFixup => IsUsed ? KindFixupLabel : null;

    /// <summary>The worlds with collectibles.</summary>
    public IReadOnlyList<WorldCollectiblePlan.World> Worlds => plan.Worlds;

    private IZ80FamilyCodeBuilder Builder => cells.Builder;

    private Z80FamilyTileChangeLayout Cells => cells.Layout;

    private Z80FamilyCollectibleLayout Layout => cells.Target.CollectibleLayout;

    /// <summary>The prefix of a world's tables and routines.</summary>
    public static string WorldPrefix(int id) => $"collect_w{id}";

    /// <summary>Scene.Collect: the box's corner, then one probe per covered cell; A = how many it took.</summary>
    public void EmitCollect(SdkCollectWorldTilesCall operation)
    {
        WorldCollectiblePlan.RequireCollected(operation.KindCode, codes);
        if (!IsUsed)
        {
            Builder.XorA();
            return;
        }

        cells.EmitWord(operation.WorldX, operation.WorldXOffset, Layout.CornerXLow);
        cells.EmitWord(operation.WorldY, operation.WorldYOffset, Layout.CornerYLow);
        Builder.LoadAImmediate(operation.KindCode << WorldTileKinds.Shift);
        Builder.StoreA(Layout.KindBits);
        Builder.XorA();
        Builder.StoreA(Layout.Count);
        var step = plan.ProbeStep(cells.Plan);
        foreach (var y in SdkCollectWorldTilesCall.ProbeOffsets(operation.Height, step.Height))
        {
            foreach (var x in SdkCollectWorldTilesCall.ProbeOffsets(operation.Width, step.Width))
            {
                Builder.LoadBc((ushort)((x << 8) | y)); // B = x offset, C = y offset
                Builder.JumpAbsolute(0xCD, ProbeLabel); // CALL
                Builder.LoadHl(Layout.Count);
                Builder.AddAFromHl();
                Builder.StoreHlA();
            }
        }

        Builder.LoadA(Layout.Count);
    }

    /// <summary>The collectible routines and tables.</summary>
    public void EmitRoutines()
    {
        if (!IsUsed)
        {
            return;
        }

        Builder.Label(MasksLabel);
        Builder.Emit(Masks);
        foreach (var world in plan.Worlds)
        {
            var prefix = WorldPrefix(world.Id);
            Builder.Label($"{prefix}_columns");
            Builder.Emit(world.Collectibles.ColumnStarts.ToArray());
            Builder.Label($"{prefix}_rows");
            Builder.Emit(world.Collectibles.Rows.Count == 0 ? [0] : world.Collectibles.Rows.ToArray());
            if (world.Collectibles.Kinds.Count > 1)
            {
                Builder.Label($"{prefix}_kinds");
                Builder.Emit(world.Collectibles.KindIndexes.ToArray());
            }

            Builder.Label($"{prefix}_tiles");
            Builder.Emit(world.Replacements.Bytes);
        }

        EmitProbeRoutine();
        EmitKindFixupRoutine();
        // A collection takes nothing while a world activation is pending, where the plan refuses it (#1694). A probe
        // that found a collectible runs the cell routines, not every probe (Z80FamilyBankingModel.EmitBankedRoutine).
        Builder.BankedRoutine(() => EmitWorldDispatch(CellLabel, "cell", carryWhenNone: false, plan.RefusedWhileActivating));
        EmitWorldDispatch(LookupLabel, "lookup", carryWhenNone: true);
        foreach (var world in plan.Worlds)
        {
            EmitLookupRoutine(world);
            Builder.BankedRoutine(() => EmitCellRoutine(world));
        }

        EmitBitRoutine();
        cells.EmitLocateRoutine();
        cells.EmitWorldFlagsRoutine();
    }

    /// <summary>
    /// The routine at <paramref name="label"/> jumps to the active world's <c>collect_w{id}_{suffix}</c>; with no
    /// world of collectibles active, or for <paramref name="refusedWhilePending"/> while a world activation is
    /// pending, it answers A = 0, with carry set for <paramref name="carryWhenNone"/>.
    /// </summary>
    public void EmitWorldDispatch(string label, string suffix, bool carryWhenNone, bool refusedWhilePending = false)
    {
        Builder.Label(label);
        if (plan.Worlds is [{ Id: 0 } only])
        {
            Builder.JumpAbsolute($"{WorldPrefix(only.Id)}_{suffix}");
            return;
        }

        var none = refusedWhilePending ? Builder.CreateLabel("collect_dispatch_none") : null;
        if (none is not null)
        {
            Builder.LoadA(Cells.PendingWorld);
            Builder.Emit(0xB7); // OR A
            Builder.JumpAbsolute(0xC2, none); // JP NZ: an activation is pending
        }

        if (plan.Worlds.Count != 0)
        {
            Builder.LoadA(Cells.ActiveWorld);
            foreach (var world in plan.Worlds)
            {
                Builder.CompareImmediate(world.Id);
                Builder.JumpAbsolute(0xCA, $"{WorldPrefix(world.Id)}_{suffix}"); // JP Z
            }
        }

        if (none is not null)
        {
            Builder.Label(none);
        }

        Builder.XorA();
        if (carryWhenNone)
        {
            Builder.Emit(0x37); // SCF
        }

        Builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// A = L = the authored column of the located 8x8 column (LocatedColumnLow) in a world of
    /// <paramref name="collectibles"/>; jumps to <paramref name="outside"/> when it lies past the world's authored
    /// columns.
    /// </summary>
    public void EmitAuthoredColumnToA(WorldCollectibles collectibles, string outside)
    {
        Builder.LoadHlAbsolute(Cells.LocatedColumnLow);
        cells.EmitShiftHlRight(collectibles.ShiftX);
        Builder.LoadAFromH();
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xC2, outside); // JP NZ
        Builder.LoadAFromL();
        Builder.CompareImmediate(collectibles.Columns);
        Builder.JumpAbsolute(0xD2, outside); // JP NC
    }

    // B, C = offsets from the box's corner: A = 1 when the probe took a collectible of the call's kind, else 0.
    private void EmitProbeRoutine()
    {
        var zero = Builder.CreateLabel("collect_probe_zero");
        var unchanged = Builder.CreateLabel("collect_probe_unchanged");
        var flags = Builder.CreateLabel("collect_probe_flags");
        Builder.Label(ProbeLabel);
        EmitCornerPlusOffset(Layout.CornerXLow, offsetInC: false, Cells.XLow);
        EmitCornerPlusOffset(Layout.CornerYLow, offsetInC: true, Cells.YLow);
        if (cells.HasChanges)
        {
            // A cell a change holds shows the change's tile, a collectible only when that tile is of a kind the game
            // collects (#3710).
            Builder.LoadA(Cells.Count);
            Builder.Emit(0xB7); // OR A
            Builder.JumpRelative(0x28, unchanged); // JR Z: no change
            Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.CellLabel); // CALL: locates the cell
            Builder.JumpRelative(0x38, zero); // JR C: outside the world
            Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.LookupLabel); // CALL
            if (cells.Plan.CollectsChanges)
            {
                Builder.JumpRelative(0x38, flags); // JR C: unchanged
                EmitChangedCellCollect(zero);
            }
            else
            {
                Builder.JumpRelative(0x30, zero); // JR NC: a changed cell
                Builder.JumpRelative(0x18, flags);
            }
        }

        Builder.Label(unchanged);
        Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.LocateLabel); // CALL
        Builder.JumpRelative(0x38, zero); // JR C: outside the world
        Builder.Label(flags);
        Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.WorldFlagsLabel); // CALL
        Builder.AndImmediate(WorldTileKinds.Mask);
        Builder.LoadBFromA();
        Builder.LoadA(Layout.KindBits);
        Builder.CompareB();
        Builder.JumpBanked(CellLabel, 0xCA); // JP Z
        Builder.Label(zero);
        Builder.XorA();
        Builder.Emit(0xC9); // RET
    }

    // HL = the change of the probe's cell, XLow, YLow = its pixel: a change whose tile is of the call's kind is a collectible
    // (#3710), which the change routine takes by changing the cell to the tile a collected cell of it shows, rewriting the
    // change in place, and answers A = 1, or 0 when the queue has no room for its redraw this frame; any other change
    // answers 0 at `zero`.
    private void EmitChangedCellCollect(string zero)
    {
        cells.EmitChangeFlags(); // DE = its tile
        Builder.AndImmediate(WorldTileKinds.Mask);
        Builder.LoadBFromA();
        Builder.LoadA(Layout.KindBits);
        Builder.CompareB();
        Builder.JumpAbsolute(0xC2, zero); // JP NZ: another kind
        // The tile it shows once collected, in the active world's table, which holds a change of it.
        Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.WorldLabel); // CALL: HL = the table, keeps DE
        Builder.LoadBc(checked((ushort)cells.Plan.CollectedOffset));
        Builder.Emit(0x09); // ADD HL,BC
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        Builder.StoreA(Cells.Tile);
        Builder.CallBanked(Z80FamilyTileChanges.SetLabel);
        Builder.Emit(0xC9); // RET
    }

    // The word at `pixel` = the word at `corner` plus B, or C for `offsetInC`.
    private void EmitCornerPlusOffset(ushort corner, bool offsetInC, ushort pixel)
    {
        Builder.LoadA(corner);
        if (offsetInC)
        {
            Builder.AddAFromC();
        }
        else
        {
            Builder.AddAFromB();
        }

        Builder.StoreA(pixel);
        Builder.LoadA((ushort)(corner + 1));
        Builder.AdcAImmediate(0);
        Builder.StoreA((ushort)(pixel + 1));
    }

    // XLow, YLow = a world pixel, A = the kind the world holds in the cell under it: A = the cell's kind, the
    // replacement's for a collected cell. The read of the kind of one cell calls it, and a changed world's
    // kind read of an unchanged cell jumps to it.
    private void EmitKindFixupRoutine()
    {
        Builder.Label(KindFixupLabel);
        var replacements = plan.Worlds.SelectMany(world => world.Collectibles.Kinds)
            .GroupBy(kind => kind.Code)
            .Select(group => (Code: group.Key, Replacement: group.First().ReplacementCode))
            .ToArray();
        foreach (var (code, replacement) in replacements)
        {
            var other = Builder.CreateLabel("collect_kind_fixup_other");
            var kept = Builder.CreateLabel("collect_kind_fixup_kept");
            Builder.CompareImmediate(code);
            Builder.JumpRelative(0x20, other); // JR NZ
            Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.LocateLabel); // CALL
            Builder.JumpRelative(0x38, kept); // JR C: outside the world
            Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
            Builder.JumpRelative(0x38, kept); // JR C: no collectible here
            Builder.LoadAFromHl();
            Builder.AndAFromB();
            Builder.JumpRelative(0x28, kept); // JR Z: still there
            Builder.LoadAImmediate(replacement);
            Builder.Emit(0xC9); // RET
            Builder.Label(kept);
            Builder.LoadAImmediate(code);
            Builder.Emit(0xC9); // RET
            Builder.Label(other);
        }

        Builder.Emit(0xC9); // RET
    }

    // LocatedColumnLow, LocatedRow = a local 8x8 cell: carry set when no collectible of the world covers it; else
    // Index = its index, HL = its bit's byte and B = its bit.
    private void EmitLookupRoutine(WorldCollectiblePlan.World world)
    {
        var prefix = WorldPrefix(world.Id);
        var loop = Builder.CreateLabel($"{prefix}_lookup_loop");
        var none = Builder.CreateLabel($"{prefix}_lookup_none");
        var found = Builder.CreateLabel($"{prefix}_lookup_found");
        Builder.Label($"{prefix}_lookup");
        EmitAuthoredColumnToA(world.Collectibles, none);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_columns");
        Builder.AddHlDe();
        Builder.LoadAFromHlIncrement();
        Builder.LoadEFromA(); // its first collectible
        Builder.LoadAFromHl();
        Builder.StoreA(Layout.End);
        Builder.LoadA(Cells.LocatedRow);
        for (var shift = 0; shift < world.Collectibles.ShiftY; shift++)
        {
            Builder.ShiftRightLogicalA();
        }

        Builder.LoadBFromA(); // its authored row
        Builder.LoadHl($"{prefix}_rows");
        Builder.AddHlDe();
        Builder.Label(loop);
        Builder.LoadA(Layout.End);
        Builder.Emit(0xBB); // CP E
        Builder.JumpRelative(0x28, none); // JR Z
        Builder.LoadAFromHlIncrement();
        Builder.CompareB();
        Builder.JumpRelative(0x28, found); // JR Z
        Builder.Emit(0x1C); // INC E
        Builder.JumpRelative(0x18, loop);
        Builder.Label(none);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
        Builder.Label(found);
        Builder.LoadAFromE();
        Builder.StoreA(Layout.Index);
        Builder.JumpAbsolute(0xCD, BitLabel); // CALL
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET
    }

    private void EmitBitRoutine()
    {
        // The bits hold one page's run, so a byte's address takes its index in the low byte alone.
        if ((Layout.Bits & 0xFF) + Layout.BitBytes > 0x100)
        {
            throw new InternalCompilerError("The collectible bits must not cross a 256-byte page.");
        }

        var noCarry = Builder.CreateLabel("collect_bit_no_carry");
        Builder.Label(BitLabel);
        Builder.LoadAFromE();
        Builder.AndImmediate(7);
        Builder.LoadHl(MasksLabel);
        Builder.Emit(0x85); // ADD A,L
        Builder.LoadLFromA();
        Builder.JumpRelative(0x30, noCarry); // JR NC
        Builder.Emit(0x24); // INC H
        Builder.Label(noCarry);
        Builder.Emit(0x46); // LD B,(HL)
        Builder.LoadAFromE();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        if ((Layout.Bits & 0xFF) != 0)
        {
            Builder.AddAImmediate(Layout.Bits & 0xFF);
        }

        Builder.LoadLFromA();
        Builder.LoadHImmediate(Layout.Bits >> 8);
        Builder.Emit(0xC9); // RET
    }

    // LocatedColumnLow, LocatedRow = a cell of a collectible of the world, still there: A = 1 after setting its bit
    // and queueing its cells' redraw through the shared enqueue, or 0, leaving it, when the queue cannot hold the
    // redraw this frame.
    private void EmitCellRoutine(WorldCollectiblePlan.World world)
    {
        var prefix = WorldPrefix(world.Id);
        var collectibles = world.Collectibles;
        var cellTiles = collectibles.CellWidth * collectibles.CellHeight;
        var zero = Builder.CreateLabel($"{prefix}_cell_zero");
        var done = Builder.CreateLabel($"{prefix}_cell_done");
        Builder.Label($"{prefix}_cell");
        Builder.JumpAbsolute(0xCD, $"{prefix}_lookup"); // CALL
        Builder.JumpAbsolute(0xDA, zero); // JP C
        Builder.LoadAFromHl();
        Builder.AndAFromB();
        Builder.JumpAbsolute(0xC2, zero); // JP NZ: already collected
        Z80FamilyRedrawQueue.EmitJumpUnlessRoom(cells.Target, cellTiles, zero);
        Builder.LoadAFromHl();
        Builder.OrAFromB();
        Builder.StoreHlA();
        var kindBlocks = Enumerable.Range(0, collectibles.Kinds.Count).Select(_ => Builder.CreateLabel($"{prefix}_cell_kind")).ToArray();
        if (collectibles.Kinds.Count > 1)
        {
            Builder.LoadA(Layout.Index);
            Builder.LoadEFromA();
            Builder.LoadDImmediate(0);
            Builder.LoadHl($"{prefix}_kinds");
            Builder.AddHlDe();
            Builder.LoadAFromHl();
            for (var kind = 0; kind < kindBlocks.Length - 1; kind++)
            {
                Builder.CompareImmediate(kind);
                Builder.JumpAbsolute(0xCA, kindBlocks[kind]); // JP Z
            }
        }

        // Each 8x8 tile of the collectible, through the shared enqueue: HL = its local column, E = its row, C = the
        // replacement tile.
        for (var kind = 0; kind < kindBlocks.Length; kind++)
        {
            Builder.Label(kindBlocks[kind]);
            for (var y = 0; y < collectibles.CellHeight; y++)
            {
                for (var x = 0; x < collectibles.CellWidth; x++)
                {
                    Builder.LoadA(Cells.LocatedRow);
                    if (collectibles.CellHeight > 1)
                    {
                        Builder.AndImmediate(0xFF ^ (collectibles.CellHeight - 1));
                        Builder.AddAImmediate(y);
                    }

                    Builder.LoadEFromA();
                    Builder.LoadHlAbsolute(Cells.LocatedColumnLow);
                    if (collectibles.CellWidth > 1)
                    {
                        // The collectible's first column leaves its low bits clear, so adding x never carries.
                        Builder.LoadAFromL();
                        Builder.AndImmediate(0xFF ^ (collectibles.CellWidth - 1));
                        Builder.AddAImmediate(x);
                        Builder.LoadLFromA();
                    }

                    Builder.Emit(0x0E, world.Replacements.Bytes[(kind * collectibles.CellHeight + y) * collectibles.CellWidth + x]); // LD C,n
                    Builder.JumpAbsolute(0xCD, Z80FamilyRedrawQueue.EnqueueLabel); // CALL
                }
            }

            if (kind != kindBlocks.Length - 1)
            {
                Builder.JumpAbsolute(done);
            }
        }

        Builder.Label(done);
        Builder.LoadAImmediate(1);
        Builder.Emit(0xC9); // RET
        Builder.Label(zero);
        Builder.XorA();
        Builder.Emit(0xC9); // RET
    }
}
