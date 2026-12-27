namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;

public sealed partial class Portable2DMegaDriveLowering
{
    private bool readsFlags;

    // The resident plane has a fixed left edge. Camera boxes differ from world boxes
    // only by that offset. Both read the same row-major flag bytes in ROM.
    private void Collision(FunctionCall call, M68kOperands operands)
    {
        var op = reader.ReadCollision(call);
        if (op is SdkWorldTileKindScanCall { IsOneCell: false } or SdkWorldAabbCall { Run: not null })
            throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkOperationTarget, "Mega Drive supports Scene.TileKindAt and fixed-size boxes only.");
        var plan = SdkAabbQueryPlan.Create(op, new(Capabilities.Name, Capabilities.ScreenPixels.Width, id => widths[id]),
            room == null ? [] : [room.World]);
        var query = plan.Query;
        if (plan.AlwaysMisses)
        {
            Miss();
            return;
        }

        readsFlags = true;
        var miss = rom.NewLabel("miss");
        var found = rom.NewLabel("hit");
        var world = plan.ActiveWorld;
        // A0/A1 first/last column, A2/A3 current/last row. Compute signed
        // inclusive ends before rounding down. Skip tiles outside the map.
        Bounds(0, plan.Coordinates.IsCameraRelative ? room!.X : 0, plan.Probes.Width, world.Width);
        Bounds(1, 0, plan.Probes.Height, world.Height);
        rom.Reference(0x49F9, "$flags"); // A4
        var row = rom.Here();
        rom.Word(0x320A); // MOVE.W A2,D1
        rom.Instruction(0x0C41, world.Height);
        var next = rom.Branch(0x6400); // BHS, includes negative
        rom.Instruction(0xC2FC, world.Width);
        rom.Instruction(0x4BF4, 0x1000); // LEA (A4,D1.W),A5
        rom.Word(0x3008); // MOVE.W A0,D0
        var column = rom.Here();
        rom.Instruction(0x0C40, world.Width);
        var skip = rom.Branch(0x6400);
        rom.Instruction(0x1235, 0); // MOVE.B (A5,D0.W),D1
        rom.Instruction(0x0201, (int)query.Flags);
        rom.Branch(0x6600, found);
        rom.Label(skip);
        rom.Word(0x5240);
        rom.Word(0xB2C0); // CMPA.W D0,A1
        rom.Branch(0x6C00, column);
        rom.Label(next);
        rom.Word(0x524A); // ADDQ.W #1,A2
        rom.Word(0xB6CA); // CMPA.W A2,A3
        rom.Branch(0x6C00, row);
        rom.Label(miss);
        Miss();
        var done = rom.Branch(0x6000);
        rom.Label(found);
        if (query.ReadsKind)
        {
            rom.Word(0x7000);
            rom.Word(0x1001);
            rom.Word(0xE608); // LSR.B #3,D0
        }
        else if (query.HitTop)
        {
            rom.Word(0x300A);
            rom.Word(0xE748); // LSL.W #3,D0
        }
        else rom.Word(0x7001);
        rom.Label(done);

        void Miss() => rom.Word(0x7000 | (byte)query.NoHit);

        void Bounds(int axis, int offset, int pixels, int cells)
        {
            operands.Word(axis, 0);
            if (offset != 0) rom.Instruction(0x0640, offset);
            rom.Instruction(0x0C40, SdkAabbWorldTiles.EndPixel(cells));
            rom.Branch(0x6C00, miss);
            rom.Word(0x3200);
            rom.Instruction(0x0641, pixels - 1);
            rom.Branch(0x6B00, miss); // BMI
            rom.Word(0xE640); rom.Word(0xE641); // ASR.W #3,D0 / D1
            rom.Word(0x3040 | axis << 10);
            rom.Word(0x3241 | axis << 10);
        }
    }
}
