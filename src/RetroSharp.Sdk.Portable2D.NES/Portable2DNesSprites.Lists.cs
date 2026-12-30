namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using static RetroSharp.NES.Lowering.NesLoweringMemory.Runtime;

internal sealed partial class Portable2DNesSprites
{
    private sealed record FrameTable(
        string Low, string High, string[] Pieces, string Counts, string Rows, int Left, int Top);

    private readonly Dictionary<NesCompiledSpriteAsset, FrameTable> frameTables = [];

    // Keep offsets unsigned relative to the first occupied column and row. The validated offsets span at most
    // a byte, even when only the mirrored orientation is drawable. Restore the cut's start row after testing
    // scanline zero, just as ScanlineZeroOffsets does for a constant frame.
    private FrameTable RegisterFrames(NesCompiledSpriteAsset asset)
    {
        if (frameTables.TryGetValue(asset, out var table))
        {
            return table;
        }

        var frames = asset.Frames.Take(256).ToArray();
        var left = frames.SelectMany(f => f.Pieces).Select(p => p.XOffset).DefaultIfEmpty().Min();
        var top = frames.SelectMany(f => f.Pieces.Select(p => p.YOffset - f.StartRow)).DefaultIfEmpty().Min();
        var pieces = frames.Select(frame => RegisterSpriteByteTable([.. frame.Pieces.SelectMany(piece => new byte[]
        {
            (byte)(piece.YOffset - frame.StartRow - top),
            (byte)piece.TileOffset,
            (byte)(OamFlipBits(piece.TileFlip) | piece.PaletteSlotOffset),
            (byte)(piece.XOffset - left),
        })])).ToArray();
        table = new FrameTable(builder.CreateLabel("frame_low"), builder.CreateLabel("frame_high"), pieces,
            RegisterSpriteByteTable([.. frames.Select(frame => (byte)frame.Pieces.Count)]),
            RegisterSpriteByteTable([.. frames.Select(frame => (byte)frame.StartRow)]), left, top);
        frameTables.Add(asset, table);
        return table;
    }

    private void EmitListedFrame(SpriteDraw draw, NesCompiledSpriteAsset asset, int palette, int first, int slots)
    {
        var table = RegisterFrames(asset);
        EmitHiddenSpriteSlots(first, slots);
        EmitStageRuntimeDrawFlipMask(draw.FlipX, draw.FlipY);
        StageAxis(draw.X, Operands.X, SpriteXHigh, TransferLow, 0x40, table.Left, asset.LogicalWidth, 0);
        StageAxis(draw.Y, Operands.Y, SpriteYHigh, TransferHigh, 0x80, table.Top, asset.LogicalHeight, BottomOverscanInset());
        context.Expressions.EmitExpressionToA(draw.Frame);
        context.Expressions.ReleaseIndexInX();
        var done = EmitJumpIfFramePastLast(asset) ?? builder.CreateLabel("frame_done");
        builder.TransferAToX();
        if (patterns.BankPages(draw.SpriteId) is { } pages)
        {
            builder.LdaAbsoluteX(RegisterSpriteByteTable(pages));
            builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
        }

        builder.LdaAbsoluteX(table.Counts);
        builder.JumpIf(0xF0, done);
        builder.StoreAZeroPage(ByteScratch);
        builder.StoreAAbsolute(Operands.RowYHigh);
        builder.LdaAbsoluteX(table.Low);
        builder.StoreAZeroPage(IndexScratch);
        builder.LdaAbsoluteX(table.High);
        builder.StoreAZeroPage(ExpressionScratch);
        if (bandIndexedByY)
        {
            builder.StoreYAbsolute(Operands.Frame);
        }

        EmitListedY(table);
        if (bandIndexedByY)
        {
            builder.LoadXAbsolute(Operands.Frame);
        }
        else
        {
            builder.LoadXImmediate(0);
        }

        // Y walks the selected list, X the draw's band of the shadow. Both wrap only after piece 64.
        var oam = (ushort)(NesLoweringMemory.Sprite.OamShadow + first * 4);
        var next = builder.CreateLabel("piece_next");
        var hidden = builder.CreateLabel("piece_hidden");
        var advance = builder.CreateLabel("piece_advance");
        builder.LoadYImmediate(0);
        builder.Label(next);
        AddOffset(TransferHigh, Operands.Y);
        builder.StoreAAbsoluteX(oam);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.AddImmediate(0);
        builder.BranchRelative(0xD0, hidden);
        builder.LoadAAbsoluteX(oam);
        builder.CompareImmediate(PlayfieldOamYLimit);
        builder.BranchRelative(0x90, advance);
        builder.Label(hidden);
        builder.LoadAImmediate(255);
        builder.StoreAAbsoluteX(oam);
        builder.Label(advance);
        builder.IncrementY();
        builder.LoadAIndirectY(IndexScratch);
        builder.StoreAAbsoluteX((ushort)(oam + 1));
        builder.IncrementY();
        builder.LoadAIndirectY(IndexScratch);
        builder.XorAbsolute(Operands.FlipX);
        builder.ClearCarry();
        builder.AddImmediate(palette);
        builder.StoreAAbsoluteX((ushort)(oam + 2));
        builder.IncrementY();
        AddOffset(TransferLow, Operands.X);
        builder.StoreAAbsoluteX((ushort)(oam + 3));
        builder.LoadAAbsolute(SpriteXHigh);
        builder.AddImmediate(0);
        var visible = builder.CreateLabel("piece_x_ok");
        builder.BranchRelative(0xF0, visible);
        builder.LoadAImmediate(255);
        builder.StoreAAbsoluteX(oam);
        builder.Label(visible);
        builder.IncrementY();
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.DecrementZeroPage(ByteScratch);
        builder.BranchRelative(0xD0, next);
        if (bandIndexedByY)
        {
            builder.LoadYAbsolute(Operands.Frame);
        }

        builder.Label(done);
    }

    // Mirror(origin + d) = Mirror(origin + 255) + (d XOR 255). Choose the base and mask once per axis.
    private void StageAxis(SdkWordExpression value, ushort low, ushort high, byte mask, int bit, int origin, int size, int inset)
    {
        context.Expressions.EmitWordExpressionToA(value, highByte: false);
        builder.StoreAAbsolute(low);
        context.Expressions.EmitWordExpressionToA(value, highByte: true);
        builder.StoreAAbsolute(high);
        var normal = builder.CreateLabel("axis_normal");
        var ready = builder.CreateLabel("axis_ready");
        builder.LoadAAbsolute(Operands.FlipX);
        builder.AndImmediate(bit);
        builder.BranchRelative(0xF0, normal);
        Adjust(SpriteDrawPlan.Mirror(size, 8, origin + 255) - inset, 255);
        builder.JumpAbsolute(ready);
        builder.Label(normal);
        Adjust(origin - inset, 0);
        builder.Label(ready);

        void Adjust(int delta, int xor)
        {
            builder.LoadAImmediate(xor);
            builder.StoreAZeroPage(mask);
            builder.LoadAAbsolute(low);
            builder.ClearCarry();
            builder.AddImmediate(delta & 255);
            builder.StoreAAbsolute(low);
            builder.LoadAAbsolute(high);
            builder.AddImmediate((delta >> 8) & 255);
            builder.StoreAAbsolute(high);
        }
    }

    private void AddOffset(byte mask, ushort coordinate)
    {
        builder.LoadAIndirectY(IndexScratch);
        builder.XorZeroPage(mask);
        builder.ClearCarry();
        builder.AddAbsolute(coordinate);
    }

    // If any uncut row hits physical line zero, move the whole frame down one. Otherwise subtract one for
    // OAM. The actual cut then moves the frame down by StartRow, or up when vertically mirrored.
    private void EmitListedY(FrameTable table)
    {
        var scan = builder.CreateLabel("row_scan");
        var next = builder.CreateLabel("row_next");
        var cut = builder.CreateLabel("row_cut");
        builder.LoadYImmediate(0);
        builder.Label(scan);
        AddOffset(TransferHigh, Operands.Y);
        builder.BranchRelative(0xD0, next);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.AddImmediate(0);
        builder.BranchRelative(0xF0, cut);
        builder.Label(next);
        builder.IncrementY();
        builder.IncrementY();
        builder.IncrementY();
        builder.IncrementY();
        builder.DecrementAbsolute(Operands.RowYHigh);
        builder.BranchRelative(0xD0, scan);
        builder.LoadAAbsolute(Operands.Y);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Operands.Y);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(SpriteYHigh);
        builder.Label(cut);
        var normal = builder.CreateLabel("cut_normal");
        var done = builder.CreateLabel("cut_done");
        builder.LoadAZeroPage(TransferHigh);
        builder.BranchRelative(0xF0, normal);
        builder.LoadAAbsolute(Operands.Y);
        builder.SetCarry();
        builder.SubtractAbsoluteX(table.Rows);
        builder.StoreAAbsolute(Operands.Y);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.SubtractImmediate(0);
        builder.JumpAbsolute(done);
        builder.Label(normal);
        builder.LoadAAbsolute(Operands.Y);
        builder.ClearCarry();
        builder.AddAbsoluteX(table.Rows);
        builder.StoreAAbsolute(Operands.Y);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.AddImmediate(0);
        builder.Label(done);
        builder.StoreAAbsolute(SpriteYHigh);
    }
}
