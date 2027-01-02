namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering : IWorldTileChangePort
{
    private WorldTileChangePlan changes = WorldTileChangePlan.Empty;
    private IReadOnlyList<WorldTileFlags> changeFlags = [];
    private bool SetsTiles => changes.Worlds.Count != 0;
    private ChangeRam change = null!;

    private sealed class ChangeRam(RamBlockFields fields) : RamBlock(fields)
    {
        public RamField Table { get; } = fields.Field(4);
        public RamField Count { get; } = fields.Field(1);
        public RamField Entries { get; } = fields.Field(WorldTileChanges.Capacity * WorldTileChanges.EntryBytes);
        public RamField Column { get; } = fields.Field(1);
        public RamField Row { get; } = fields.Field(1);
        public RamField Tile { get; } = fields.Field(1);
        public RamField Position { get; } = fields.Field(1);
        public RamField Missing { get; } = fields.Field(1);
        public RamField Scratch { get; } = fields.Field(7);
    }

    private void ReserveChanges()
    {
        var fields = new RamBlockFields("changes");
        change = new(fields);
        video.Reserve(fields);
    }

    private void ResetChanges(MegaDriveRoom scene)
    {
        rom.Instruction(0x4238, change.Count);
        if (scene.Edits == null) rom.Instruction(0x42B8, change.Table);
        else { rom.Reference(0x21FC, scene.Label("edits")); rom.Word(change.Table); }
    }

    private void ChangeData()
    {
        rom.Label("$changeFlags");
        rom.Data([.. changeFlags.Select(flag => (byte)flag)]);
        foreach (var scene in rooms.Where(scene => scene.Edits != null))
        {
            // The presence bytes precede word-aligned plane entries.
            rom.AlignWord();
            if ((changeFlags.Count & 1) != 0) rom.Data([0]);
            rom.Label(scene.Label("edits"));
            rom.Data(changes.Worlds.Single(world => world.Id == scene.Id).Table.Bytes);
        }
        rom.AlignWord();
    }

    // A refill can call the lookup through seed, row, changedWord, changeAt and
    // lookup. Allow four additional return addresses and the nine saved longs,
    // which the routines that place layers save too. The strips of bands keep
    // four longs and three words around that.
    public override int ExtraStackBytes => (SetsTiles || HasBack || HasBands ? 4 * (4 + 9) : 0) + (HasBands ? 4 * 6 : 0);

    // A list operation can run inside a span, a collect probe or a query.
    private void Routine(RuntimeRoutine routine)
    {
        rom.Instruction(0x48E7, 0xFF80); // MOVEM.L D0-D7/A0,-(SP)
        video.EmitRuntime(routine);
        rom.Instruction(0x4CDF, 0x01FF);
        rom.Word(0x4E75);
    }

    private void ChangeRoutines()
    {
        var list = new ChangeList(change.Count, change.Entries, change.Column, change.Row,
            change.Tile, change.Position, change.Missing, change.Scratch);
        rom.Label("$firstRow");
        Routine(list.FirstRow);
        rom.Label("$update");
        Routine(list.Update);
        rom.Label("$lookup");
        rom.Reference(0x4EB9, "$firstRow");
        Routine(list.Lookup);

        // D0/D1 = in-bounds 8x8 cell. Return tile + 1 in D2, zero on a miss.
        rom.Label("$changeAt");
        rom.Word(0x7400);
        rom.Instruction(0x1438, change.Count);
        var miss = rom.Branch(0x6700);
        // Scrolling can ask about 62 cells in one step. The list is row
        // sorted. Outside its two end cells no entry can replace the map.
        rom.Instruction(0xC4FC, WorldTileChanges.EntryBytes);
        rom.Instruction(0x49F8, change.Entries - 2);
        rom.Word(0xD8C2); // A4 points at the last row
        Locate(miss);
        rom.Instruction(0x4A38, change.Missing);
        rom.Branch(0x6600, miss);
        rom.Word(0x7400);
        rom.Instruction(0x1438, change.Position);
        rom.Instruction(0x49F8, change.Entries + 2);
        rom.Instruction(0x1434, 0x2000);
        rom.Word(0x5242);
        rom.Word(0x4E75);
        rom.Label(miss);
        rom.Word(0x7400);
        rom.Word(0x4E75);

        rom.Label("$changedWord");
        rom.Reference(0x4EB9, "$changeAt");
        var done = rom.Branch(0x6700);
        rom.Word(0x5342);
        rom.Instruction(0xC4FC, changes.Cells * 2);
        rom.Instruction(0x2878, change.Table);
        rom.Word(0xD8C2); // ADDA.W D2,A4
        Part(0, changes.CellWidth, 2);
        Part(1, changes.CellHeight, 2 * changes.CellWidth);
        rom.Instruction(0x342C, changeFlags.Count);
        rom.Instruction(0x4A38, change.Count); // nonzero even for pattern zero
        rom.Label(done);
        rom.Word(0x4E75);
        changes.EmitSet("$set", rom, this);

        void Part(int axis, int size, int stride)
        {
            if (size == 1) return;
            rom.Word(0x3400 | axis);
            rom.Instruction(0x0242, size - 1);
            rom.Instruction(0xC4FC, stride);
            rom.Word(0xD8C2);
        }
    }

    private void Locate(string? miss = null)
    {
        Coordinate(0, changes.ShiftX, change.Column);
        Coordinate(1, changes.ShiftY, change.Row);
        if (miss != null)
        {
            rom.Instruction(0xB438, change.Entries + 1);
            rom.Branch(0x6500, miss);
            var afterFirst = rom.Branch(0x6200);
            rom.Instruction(0x1438, change.Column);
            rom.Instruction(0xB438, change.Entries);
            rom.Branch(0x6500, miss);
            rom.Instruction(0x1438, change.Row);
            rom.Label(afterFirst);
            rom.Word(0xB414); // CMP.B (A4),D2
            rom.Branch(0x6200, miss);
            var beforeLast = rom.Branch(0x6500);
            rom.Instruction(0x1438, change.Column);
            rom.Instruction(0xB42C, -1);
            rom.Branch(0x6200, miss);
            rom.Label(beforeLast);
        }
        rom.Reference(0x4EB9, "$lookup");

        void Coordinate(int axis, int shift, int address)
        {
            rom.Word(0x3400 | axis);
            if (shift != 0) rom.Word(0xE04A | shift << 9); // LSR.W
            rom.Instruction(0x11C2, address);
        }
    }

    private void SetTile(SdkSetWorldTileCall call, M68kOperands input)
    {
        int? named = WorldTileChangePlan.NamedTile(call, changeFlags.Count);
        if (!SetsTiles) { rom.Word(0x7000); return; }
        if (named is int number) rom.Instruction(0x103C, number);
        else input.Byte(2, 0);
        rom.Instruction(0x11C0, change.Tile);
        input.Word(0, 0);
        input.Word(1, 1);
        rom.Word(0x2F02);
        rom.Reference(0x4EB9, "$set");
        rom.Word(0x241F);
        PublishChanges();
    }

    void IWorldTileChangePort.EmitJumpUnlessDrawable(string refused)
    {
        rom.Word(0xE648); rom.Word(0xE649);
        CompareWidth();
        rom.JumpUnless(0x6500, refused);
        CompareHeight();
        rom.JumpUnless(0x6500, refused);
        if (changes.RefusedWhileActivating)
        {
            rom.Instruction(0x4A78, scroll.Request);
            rom.JumpUnless(0x6700, refused);
        }
        rom.Instruction(0x2438, change.Table);
        rom.JumpUnless(0x6600, refused);
        rom.Word(0x2842);
        rom.Word(0x7400);
        rom.Instruction(0x1438, change.Tile);
        rom.Instruction(0x0C42, changeFlags.Count);
        rom.JumpUnless(0x6500, refused);
        rom.Instruction(0x4A34, 0x2000);
        rom.JumpUnless(0x6600, refused);
    }

    void IWorldTileChangePort.EmitLookup() => Locate();

    void IWorldTileChangePort.EmitJumpUnlessRedrawFits(string refused)
    {
        rom.Instruction(0x0C78, 4 * (ChangeSlots - changes.Cells)); rom.Word(scroll.Queued);
        rom.JumpUnless(0x6300, refused);
    }

    void IWorldTileChangePort.EmitUpdate(string refused)
    {
        rom.Reference(0x4EB9, "$update");
        rom.Instruction(0x4A38, change.Missing);
        rom.JumpUnless(0x6700, refused);
    }

    void IWorldTileChangePort.EmitRedraw(int x, int y) => QueueChange(x, y, changes.CellWidth, changes.CellHeight);

    void IWorldTileChangePort.EmitReturn(bool changed)
    {
        rom.Word(changed ? 0x7001 : 0x7000);
        rom.Word(0x4E75);
    }

    private void ReadChange(M68kOperands input)
    {
        if (!SetsTiles) { rom.Word(0x7000); return; }
        input.Word(0, 0);
        input.Word(1, 1);
        rom.Word(0xE648); rom.Word(0xE649);
        rom.Word(0x2F02);
        rom.Word(0x7400);
        CompareWidth();
        var miss = rom.Branch(0x6400);
        CompareHeight();
        rom.Branch(0x6400, miss);
        rom.Reference(0x4EB9, "$changeAt");
        rom.Label(miss);
        rom.Word(0x3002);
        rom.Word(0x241F);
    }

    private void ReadList(SdkReadChangeListCall call, M68kOperands input)
    {
        rom.Word(0x7000);
        if (!SetsTiles) return;
        if (call.Index == null) { rom.Instruction(0x1038, change.Count); return; }
        input.Byte(0, 0);
        if (call.Kind == SdkTileChangeOperationKind.ChangeRow)
        {
            rom.Instruction(0x11C0, change.Row);
            rom.Reference(0x4EB9, "$firstRow");
            rom.Word(0x7000);
            rom.Instruction(0x1038, change.Position);
            rom.Instruction(0x80FC, WorldTileChanges.EntryBytes); // DIVU
            return;
        }
        rom.Instruction(0xB038, change.Count);
        var valid = rom.Branch(0x6500);
        rom.Word(0x7000);
        var done = rom.Branch(0x6000);
        rom.Label(valid);
        rom.Instruction(0xC0FC, WorldTileChanges.EntryBytes);
        rom.Instruction(0x41F8, change.Entries);
        rom.Word(0xD0C0);
        if (call.Kind == SdkTileChangeOperationKind.ChangeCell)
        {
            rom.Instruction(0x1028, 1);
            rom.Word(0xE148);
            rom.Word(0x1010);
        }
        else
        {
            rom.Word(0x7000);
            rom.Instruction(0x1028, 2);
            rom.Reference(0x41F9, "$changeFlags");
            rom.Instruction(0x1030, 0);
        }
        rom.Label(done);
    }

    public override void FlushCells()
    {
        if (ChangeSlots == 0) return;
        // The SDK restores remembered cells while the display is held off.
        rom.Word(0x2F02); rom.Word(0x2F03);
        rom.Instruction(0x47F8, scroll.Edges);
        StageChanges(room!);
        rom.Word(0x4253);
        video.Runs(scroll.Edges);
        rom.Word(0x261F); rom.Word(0x241F);
    }
}
