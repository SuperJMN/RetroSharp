namespace RetroSharp.MasterSystem;

using RetroSharp.Z80Family;
using Ram = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The Master System / Game Gear hardware deferred cell-write queue primitives (<see cref="Z80FamilyCellWriteQueue"/>):
/// the queue holds <see cref="Ram.TilemapWrites.Capacity"/> writes, a share of the VBlank that leaves a scrolling
/// camera's edges and the sprites their room, and the frame wait drains it right after the frame interrupt, in the
/// VBlank, so it always has room. A cell's place is its VDP write command; a write that finds the queue full waits
/// for the next frame interrupt.
/// </summary>
internal sealed class MasterSystemCellWriteQueuePrimitives(SmsBuilder builder, string targetName) : IZ80FamilyCellWriteQueuePrimitives
{
    private const byte VdpData = 0xBE;
    private const byte VdpControl = 0xBF;

    // A VDP command that writes the name table at $3800.
    private const ushort NameTableWrite = 0x4000 | MasterSystemVram.NameTable;

    public Z80FamilyBuilder Builder => builder;

    public Z80FamilyCellWriteQueueLayout Layout { get; } = new(
        Ram.TilemapWrites.QueueStart,
        Ram.TilemapWrites.Count,
        Ram.TilemapWrites.Capacity,
        NameTableWrite,
        MasterSystemVram.NameTableRows,
        CellBytes: 2,
        targetName);

    /// <summary>
    /// The tiles whose cells show the sprite palette: the sprite assets' tiles when those show as background (ADR 0012),
    /// or the maps' tiles whose art that palette shows (#4157); null when no cell does.
    /// </summary>
    internal (int First, int End)? SpritePaletteTiles { get; set; }

    // A = tile id: leaves A = its name-table attribute byte, the sprite palette (SpritePaletteAttribute >> 8) for a tile
    // of [First, End), 0 otherwise. Keeps every register but A and the flags.
    internal static void EmitTileAttributeToA(Z80FamilyBuilder builder, (int First, int End)? spritePaletteTiles)
    {
        if (spritePaletteTiles is not var (first, end))
        {
            builder.XorA();
            return;
        }

        if (end == 256)
        {
            builder.CompareImmediate(checked((byte)first));
            builder.Emit(0x9F); // SBC A,A: $FF below the first tile, else 0
            builder.Emit(0x2F); // CPL
            builder.AndImmediate(MasterSystemVram.SpritePaletteAttribute >> 8);
            return;
        }

        var done = builder.CreateLabel("tile_attr_done");
        var zero = builder.CreateLabel("tile_attr_zero");
        builder.CompareImmediate(checked((byte)end));
        builder.JumpRelative(0x30, zero); // JR NC
        builder.CompareImmediate(checked((byte)first));
        builder.LoadAImmediate(0);
        builder.JumpRelative(0x38, done); // JR C
        builder.LoadAImmediate(MasterSystemVram.SpritePaletteAttribute >> 8);
        builder.JumpRelative(0x18, done); // JR
        builder.Label(zero);
        builder.XorA();
        builder.Label(done);
    }

    // The VDP address, then the tile and its attributes: the sprite palette for a tile of SpritePaletteTiles, else 0.
    public void EmitCellWriteAtDe()
    {
        builder.LoadBFromA();
        builder.LoadAFromE();
        builder.Emit(0xD3, VdpControl);
        builder.LoadAFromD();
        builder.Emit(0xD3, VdpControl);
        builder.LoadAFromB();
        builder.Emit(0xD3, VdpData);
        EmitTileAttributeToA(builder, SpritePaletteTiles);
        builder.Emit(0xD3, VdpData);
    }

    // The frame wait drains right after its frame interrupt, in the VBlank.
    public void EmitAdmitDrain(string noRoom)
    {
    }

    // Waits for the next frame interrupt, as the frame wait does. The loop's own frame wait then waits for the
    // interrupt after it.
    public void EmitWaitForRoom()
    {
        builder.XorA();
        builder.StoreA(Ram.Interrupts.FramePending);
        MasterSystemRomBuilder.EmitAwaitFrameInterrupt(builder);
        builder.Emit(0xFB); // EI
    }
}
