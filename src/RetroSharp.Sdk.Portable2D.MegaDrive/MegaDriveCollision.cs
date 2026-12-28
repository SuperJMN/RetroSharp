namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;

public sealed partial class Portable2DMegaDriveLowering
{
    private bool readsFlags;

    // Camera boxes take a screen X and a world Y.
    private void Collision(FunctionCall call, M68kOperands operands)
    {
        var op = reader.ReadCollision(call);
        if (op is SdkWorldTileKindScanCall { IsOneCell: false } or SdkWorldAabbCall { Run: not null })
            throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkOperationTarget, "Mega Drive supports Scene.TileKindAt and fixed-size boxes only.");
        var plan = SdkAabbQueryPlan.Create(op, new(Capabilities.Name, Capabilities.ScreenPixels.Width, id => widths[id]),
            [.. rooms.Select(scene => scene.World)]);
        var query = plan.Query;
        if (plan.AlwaysMisses)
        {
            Miss();
            return;
        }

        readsFlags = true;
        var found = rom.NewLabel("hit");
        // A0/A1 first/last column, A2/A3 current/last row. Compute signed
        // inclusive ends before rounding down. Skip tiles outside the map.
        Bounds(0, plan.Coordinates.IsCameraRelative, plan.Probes.Width);
        Bounds(1, false, plan.Probes.Height);
        if (Activates) rom.Instruction(0x2878, scroll.Flags);
        else rom.Reference(0x49F9, room!.Label("flags"));
        var row = rom.Here();
        rom.Word(0x320A); // MOVE.W A2,D1
        CompareHeight();
        var next = rom.Branch(0x6400); // BHS, includes negative
        if (Activates) rom.Instruction(0xC2F8, scroll.Width);
        else rom.Instruction(0xC2FC, room!.World.Width);
        rom.Instruction(0x4BF4, 0x1800); // LEA (A4,D1.L),A5
        rom.Word(0x3008); // MOVE.W A0,D0
        var column = rom.Here();
        CompareWidth();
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
        Miss();
        var done = rom.Branch(0x6000);
        rom.Label(found);
        if (query.ReadsKind)
        {
            if (TakenBytes != 0)
            {
                rom.Word(0x3F02); // save D2
                rom.Word(0x3F01); // original flags
                rom.Word(0x320A);
                var original = rom.NewLabel("original");
                FindCollectible(original);
                rom.Word(0x0512); // BTST D2,(A2)
                rom.Branch(0x6700, original);
                rom.Word(0x7000);
                rom.Instruction(0x102C, 3); // replacement kind
                rom.Word(0x548F);
                rom.Word(0x341F);
                rom.Branch(0x6000, done);
                rom.Label(original);
                rom.Word(0x321F);
                rom.Word(0x341F);
            }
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

        void Bounds(int axis, bool relative, int pixels)
        {
            // An i16 origin plus the camera or the box extent can cross
            // either signed limit. Only narrow after dividing into tiles.
            operands.Word(axis, 0);
            rom.Word(0x48C0); // EXT.L D0
            if (relative)
            {
                rom.Instruction(0x3278, scroll.X); // MOVEA.W (camera).W,A1
                rom.Word(0xD089); // ADD.L A1,D0
            }
            rom.Word(0x2200);
            rom.Instruction(0x0681, 0); rom.Word(pixels - 1);
            rom.Word(0xE680); rom.Word(0xE681); // ASR.L #3,D0 / D1
            rom.Word(0x3040 | axis << 10);
            rom.Word(0x3241 | axis << 10);
        }
    }
}
