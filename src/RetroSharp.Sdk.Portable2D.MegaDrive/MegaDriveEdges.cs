namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;

public sealed partial class Portable2DMegaDriveLowering
{
    private void RoomScroll()
    {
        video.Write(Vdp.ScrollTable);
        rom.Instruction(0x3038, scroll.X);
        rom.Word(0x4440); // NEG.W D0
        rom.Word(0x3080);
        video.Register(0x4000); video.Register(0x10);
        rom.Instruction(0x30B8, scroll.Y);
    }

    // Stage both edges from the final position, so their shared corner agrees
    // even on reversal or after several Apply calls between waits.
    private void PrepareEdges(MegaDriveRoom scene)
    {
        rom.Word(0x2A42); rom.Word(0x2C43); // preserve D2/D3 in A5/A6
        rom.Instruction(0x4238, scroll.Restart);
        rom.Instruction(0x47F8, scroll.Edges);
        if (Streams) StageEdges();
        if (ChangeSlots != 0) StageChanges(scene);
        rom.Word(0x4253); // queue terminator
        rom.Word(0x240D); rom.Word(0x260E);

        void StageEdges()
        {
            rom.Instruction(0x3038, scroll.X);
            rom.Instruction(0x3238, scroll.Y);
            rom.Word(0xE640); rom.Word(0xE641); // signed tile coordinates
            rom.Word(0x3F00); rom.Word(0x3F01);
            Edge(scroll.Left, scene.Stream.Columns, scene.Step.Horizontal, 0, "$column");
            rom.Word(0x3217); rom.Instruction(0x302F, 2);
            Edge(scroll.Top, scene.Stream.Rows, scene.Step.Vertical, 1, "$row");
            rom.Instruction(0x31DF, scroll.Top);
            rom.Instruction(0x31DF, scroll.Left);
        }

        void Edge(int previous, SdkCameraCursorAxis axis, SdkCameraAxisStep step, int reg, string label)
        {
            rom.Word(0x3400 | reg); // MOVE.W Dn,D2
            rom.Instruction(0x9478, previous);
            var same = rom.Branch(0x6700);
            int edges = step.MaxPixels / SdkCameraStreamPlan.TilePixels;
            rom.Instruction(0x0C42, -edges);
            var backwards = rom.Branch(0x6700);
            rom.Instruction(0x0C42, edges);
            var forward = rom.Branch(0x6700);
            rom.Instruction(0x50F8, scroll.Restart); // ST
            rom.Branch(0x6000, same);
            rom.Label(forward);
            rom.Instruction(0x0640 | reg, axis.LeadingEdge);
            rom.Label(backwards);
            rom.Reference(0x4EB9, label);
            rom.Label(same);
        }
    }

    private void BeginPlaneRead()
    {
        rom.Instruction(0x0280, 0); rom.Word(0xFFFF); // zero extend D0
        if (Activates) rom.Instruction(0x2478, scroll.Map);
        else rom.Reference(0x45F9, room!.Label("room"));
    }

    private void ReadPlaneWord()
    {
        rom.Word(0x3401);
        if (Activates) rom.Instruction(0xC4F8, scroll.Width);
        else rom.Instruction(0xC4FC, room!.World.Width);
        rom.Word(0xD480); // ADD.L D0,D2
        rom.Word(0xD482);
        rom.Instruction(0x3432, 0x2800); // MOVE.W (A2,D2.L),D2
    }

    // The same row writer fills the view at boot and on a jump with display off.
    private void RoomRoutines(MegaDriveRoom scene)
    {
        var stream = scene.Stream;
        rom.Label("$seed");
        rom.Word(0x2A42); rom.Word(0x2C43); // preserve D2/D3 in A5/A6
        rom.Instruction(0x3238, scroll.Top);
        rom.Instruction(0x3F3C, !Streams ? stream.MapHeight - 1 - scene.Y / 8 : stream.Rows.LeadingEdge);
        var next = rom.Here();
        rom.Instruction(0x3038, scroll.Left);
        rom.Instruction(0x47F8, scroll.Edges);
        rom.Reference(0x4EB9, "$row");
        rom.Word(0x4253);
        video.Drain(scroll.Edges, Vdp.PlaneA);
        rom.Word(0x5241);
        rom.Word(0x5357); // SUBQ.W #1,(SP)
        rom.Branch(0x6A00, next);
        rom.Word(0x548F);
        rom.Instruction(0x4278, scroll.Edges);
        rom.Word(0x240D); rom.Word(0x260E);
        rom.Word(0x4E75);

        // D0/D1 are signed world column/row. A3 appends command and cell.
        // Only the destination wraps. Outside the source emit pattern zero.
        Span("$row", !Streams ? stream.MapWidth - 1 - scene.X / 8 : stream.Columns.LeadingEdge, 0);
        if (Streams) Span("$column", stream.Rows.LeadingEdge, 1);
        void Span(string label, int last, int advance)
        {
            rom.Label(label);
            rom.Word(0x7600 | last);
            if (ChangeSlots != 0 && advance == 0) rom.Label("$span");
            BeginPlaneRead();
            var loop = rom.Here();
            rom.Word(0x3401);
            rom.Instruction(0x0242, stream.Rows.RingCells - 1);
            rom.Word(0xEF4A); // LSL.W #7,D2
            rom.Instruction(0x0042, Vdp.WriteCommand(Vdp.PlaneA));
            rom.Word(0x36C2);
            rom.Word(0x3400);
            rom.Instruction(0x0242, stream.Columns.RingCells - 1);
            rom.Word(0xD442);
            rom.Instruction(0xD56B, -2); // ADD.W D2,-2(A3)
            rom.Word(0x7400);
            CompareWidth();
            var outside = rom.Branch(0x6400);
            CompareHeight();
            rom.Branch(0x6400, outside);
            if (SetsTiles)
            {
                rom.Reference(0x4EB9, "$changedWord");
                rom.Branch(0x6600, outside);
            }
            ReadPlaneWord();
            if (TakenBytes != 0)
            {
                rom.Branch(0x6A00, outside); // ordinary plane word
                rom.Word(0x2F0A); // save map base
                ReadCollectible();
                rom.Word(0x0512); // BTST D2,(A2)
                var present = rom.Branch(0x6700);
                rom.Word(0x544C); // ADDQ.W #2,A4
                rom.Label(present);
                rom.Instruction(0x342C, 4);
                rom.Word(0x245F);
            }
            rom.Label(outside);
            rom.Word(0x36C2);
            rom.Word(0x5240 | advance);
            rom.Dbcc(0x51CB, loop);
            rom.Word(0x4E75);
        }
    }
}
