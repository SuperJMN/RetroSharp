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
        if (setup.Strip != null)
            throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkOperationTarget,
                "Mega Drive tile queries need a Tiled scene. Use Scene.Load instead of Scene.Strip.");
        var op = reader.ReadCollision(call);
        bool run = op is SdkWorldAabbCall { Run: not null };
        bool rows = op is SdkWorldTileKindScanCall { IsOneCell: false };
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
        var done = rom.NewLabel("result");
        if (!rows && query.ReadsKind && SetsTiles)
        {
            ReadChange(operands);
            rom.Word(0x4A40);
            var original = rom.Branch(0x6700);
            rom.Reference(0x41F9, "$changeFlags");
            rom.Instruction(0x1030, 0x00FF); // tile number + 1
            rom.Word(0xE608);
            rom.Reference(0x4EF9, done);
            rom.Label(original);
        }
        if (rows)
        {
            rom.Word(0x2F02); rom.Word(0x2F03);
            rom.Word(0x7400); // candidate rows, with conservative first column zero
            rom.Instruction(0x363C, 256);
        }
        if (run)
        {
            operands.Byte(3, 0);
            rom.Word(0x3F00);
        }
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
        if (run) rom.Instruction(0xC22F, 1); // AND.B 1(SP),D1
        else rom.Instruction(0x0201, (int)query.Flags);
        if (rows)
        {
            rom.Branch(0x6700, skip);
            rom.Word(0x8443); // OR.W D3,D2
            rom.Branch(0x6000, next);
        }
        else rom.Branch(0x6600, found);
        rom.Label(skip);
        rom.Word(0x5240);
        rom.Word(0xB2C0); // CMPA.W D0,A1
        rom.Branch(0x6C00, column);
        rom.Label(next);
        if (rows) rom.Word(0xD643); // ADD.W D3,D3
        rom.Word(0x524A); // ADDQ.W #1,A2
        rom.Word(0xB6CA); // CMPA.W A2,A3
        rom.Branch(0x6C00, row);
        if (rows)
        {
            rom.Word(0x3002);
            rom.Word(0x261F); rom.Word(0x241F);
            return;
        }
        Miss();
        rom.Branch(0x6000, done);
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
        if (run) rom.Word(0x548F);

        void Miss() => rom.Word(0x7000 | (byte)query.NoHit);

        void Bounds(int axis, bool relative, int pixels)
        {
            // An i16 origin plus the camera or the box extent can cross
            // either signed limit. Only narrow after dividing into tiles.
            operands.Word(axis, 0);
            if (rows)
            {
                rom.Word(0xE640); // ASR.W #3,D0
                rom.Word(0x7200);
                operands.Byte(axis + 2, 1);
                if (axis == 1)
                {
                    rom.Instruction(0x0C41, SdkWorldTileKindScanCall.RowsAnswered);
                    var fits = rom.Branch(0x6300);
                    rom.Word(0x7200 | SdkWorldTileKindScanCall.RowsAnswered);
                    rom.Label(fits);
                }
                rom.Word(0x5341);
                rom.Word(0xD240); // start + cells - 1
                rom.Word(0x3040 | axis << 10);
                rom.Word(0x3241 | axis << 10);
                return;
            }
            rom.Word(0x48C0); // EXT.L D0
            if (relative)
            {
                rom.Instruction(0x3278, scroll.X); // MOVEA.W (camera).W,A1
                rom.Word(0xD089); // ADD.L A1,D0
            }
            if (run && axis == 0)
            {
                operands.Word(2, 1);
                rom.Instruction(0x0281, 0); rom.Word(255);
                rom.Word(0xD280); // ADD.L D0,D1
            }
            else
            {
                rom.Word(0x2200);
                rom.Instruction(0x0681, 0); rom.Word(pixels - 1);
            }
            rom.Word(0xE680); rom.Word(0xE681); // ASR.L #3,D0 / D1
            rom.Word(0x3040 | axis << 10);
            rom.Word(0x3241 | axis << 10);
        }
    }
}
