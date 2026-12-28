namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;

public sealed partial class Portable2DMegaDriveLowering
{
    // One record per collectible 8x8, in reverse order just before $room.
    // The low three bits select a bit in memory for BTST/BSET.
    private void CollectibleData(MegaDriveRoom scene)
    {
        var items = scene.Items!;
        foreach (var (cell, original) in scene.Changes.AsEnumerable().Reverse())
        {
            var kind = items.Kinds[items.KindIndexes[cell.Index]];
            rom.Word(scroll.Taken + cell.StateByte);
            rom.Word((kind.Code << (8 + WorldTileKinds.Shift)) | (cell.Bit << 8) | kind.ReplacementCode);
            rom.Word(original);
            rom.Word(cell.ReplacementTile);
        }
    }

    // A2 map, D2 negative displacement -> A4 record, A2 state byte, D2 kind/bit.
    private void ReadCollectible()
    {
        rom.Instruction(0x49F2, 0x2000); // LEA (A2,D2.W),A4
        rom.Word(0x3454); // MOVEA.W (A4),A2
        rom.Instruction(0x142C, 2);
    }

    // D0/D1 world column and row, already in bounds.
    private void FindCollectible(string absent)
    {
        BeginPlaneRead();
        ReadPlaneWord();
        rom.JumpUnless(0x6B00, absent);
        ReadCollectible();
    }

    private void Collect(SdkCollectWorldTilesCall call, M68kOperands input)
    {
        WorldCollectiblePlan.RequireCollected(call.KindCode, plans.Setup.CollectibleCodes);
        if (collectibles.Worlds.Count == 0)
        {
            rom.Word(0x7000);
            return;
        }

        input.Word(0, 0);
        input.Word(1, 1);
        rom.Word(0x3040); rom.Word(0x3241); // origin A0/A1
        rom.Word(0x2A42); rom.Word(0x2C43); // save D2/D3
        rom.Word(0x7600); // count
        rom.Instruction(0x3F3C, call.KindBits); // kind below the return address
        foreach (var (x, y) in collectibles.Probes(call, WorldTileChangePlan.Empty))
        {
            rom.Word(0x3008); rom.Word(0x3209);
            if (x != 0) rom.Instruction(0x0640, x);
            if (y != 0) rom.Instruction(0x0641, y);
            rom.Reference(0x4EB9, "$collect");
        }
        rom.Word(0x548F);
        rom.Word(0x2003); // MOVE.L D3,D0
        rom.Word(0x240D); rom.Word(0x260E);
        if (!video.HasWait)
        {
            rom.Word(0x3F00);
            video.Publish();
            rom.Word(0x301F);
        }
    }

    private void CollectProbe()
    {
        rom.Label("$collect");
        rom.Word(0xE648); rom.Word(0xE649); // LSR.W #3,D0/D1
        CompareWidth();
        var skip = rom.NewLabel("missCoin");
        rom.JumpUnless(0x6500, skip);
        CompareHeight();
        rom.JumpUnless(0x6500, skip);
        FindCollectible(skip);
        rom.Instruction(0x0202, WorldTileKinds.Mask);
        rom.Instruction(0xB42F, 5); // CMP.B low byte of caller's kind,D2
        rom.JumpUnless(0x6700, skip);
        if (collectibles.RefusedWhileActivating)
        {
            rom.Instruction(0x4A78, scroll.Request);
            rom.JumpUnless(0x6700, skip);
        }
        ForActive(scene =>
        {
            if (scene.Items is { } items)
                rom.Instruction(0x343C, 4 * (ChangeSlots - items.CellWidth * items.CellHeight));
        });
        rom.Instruction(0xB478, scroll.Queued);
        rom.Branch(0x6500, skip);
        rom.Instruction(0x142C, 2);
        rom.Word(0x05D2); // BSET D2,(A2)
        var taken = rom.Branch(0x6700);
        rom.Label(skip);
        rom.Word(0x4E75);
        rom.Label(taken);
        rom.Word(0x5243);
        ForActive(scene =>
        {
            if (scene.Items is { } items) QueueChange(items.CellWidth, items.CellHeight);
        });
        rom.Word(0x4E75);
    }

    private void QueueChange(int width, int height)
    {
        rom.Instruction(0x0240, -width);
        rom.Instruction(0x0241, -height);
        rom.Instruction(0x47F8, scroll.Changes);
        rom.Instruction(0xD6F8, scroll.Queued);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                rom.Word(0x36C0); rom.Word(0x36C1);
                rom.Word(0x5240);
            }
            rom.Instruction(0x0440, width);
            rom.Word(0x5241);
        }
        rom.Instruction(0x0678, 4 * width * height); rom.Word(scroll.Queued);
    }

    // Only the final viewport owns its wrapped addresses. A change outside
    // it survives in the bitset and will enter through the normal edge path.
    private void StageChanges(MegaDriveRoom scene)
    {
        var loop = rom.Here();
        rom.Instruction(0x3438, scroll.Queued);
        var done = rom.Branch(0x6700);
        rom.Word(0x5942); // SUBQ.W #4,D2
        rom.Instruction(0x31C2, scroll.Queued);
        rom.Instruction(0x49F8, scroll.Changes);
        rom.Instruction(0x3034, 0x2000);
        rom.Instruction(0x3234, 0x2002);
        if (Streams)
        {
            rom.Word(0x3400);
            rom.Instruction(0x9478, scroll.Left);
            rom.Instruction(0x0C42, scene.Stream.Columns.LeadingEdge);
            rom.Branch(0x6200, loop);
            rom.Word(0x3401);
            rom.Instruction(0x9478, scroll.Top);
            rom.Instruction(0x0C42, scene.Stream.Rows.LeadingEdge);
            rom.Branch(0x6200, loop);
        }
        rom.Word(0x7600);
        rom.Reference(0x4EB9, "$span");
        rom.Branch(0x6000, loop);
        rom.Label(done);
    }
}
