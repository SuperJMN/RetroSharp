namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using static RetroSharp.NES.Lowering.NesLoweringMemory.Runtime;

internal sealed partial class Portable2DNesSprites
{
    // The lists of a sprite, in tables of 256 frames, which the high byte of a frame chooses among, and what they are relative to.
    private sealed record FrameTables(FrameTable[] Pages, Axis X, Axis Y);

    private sealed record FrameTable(string Low, string High, string[] Pieces, string Counts, string Rows);

    private readonly record struct Axis(int Origin, int Mask)
    {
        public static Axis Covering(IEnumerable<int> offsets)
        {
            var values = offsets.DefaultIfEmpty().ToArray();
            int min = values.Min(), span = values.Max() - min;
            return new Axis(min, (2 << int.Log2(span)) - 1);
        }
    }

    private readonly Dictionary<NesCompiledSpriteAsset, FrameTables> frameTables = [];

    // Keep offsets unsigned relative to the first occupied column and row. The validated offsets span at most
    // a byte, even when only the mirrored orientation is drawable. Restore the cut's start row after testing
    // scanline zero, just as ScanlineZeroOffsets does for a constant frame.
    private FrameTables RegisterFrames(NesCompiledSpriteAsset asset)
    {
        if (frameTables.TryGetValue(asset, out var table))
        {
            return table;
        }

        var frames = asset.Frames;
        var x = Axis.Covering(frames.SelectMany(f => f.Pieces.Select(p => p.XOffset)));
        var y = Axis.Covering(frames.SelectMany(f => f.Pieces.Select(p => p.YOffset - f.StartRow)));
        table = new FrameTables([.. frames.Chunk(NesCompiledSpriteAsset.ByteFrames).Select(Page)], x, y);
        frameTables.Add(asset, table);
        return table;

        FrameTable Page(NesCompiledSpriteFrame[] frames)
        {
            var pieces = frames.Select(frame => RegisterSpriteByteTable([.. frame.Pieces.SelectMany(piece => new byte[]
            {
                (byte)(piece.YOffset - frame.StartRow - y.Origin),
                (byte)piece.TileOffset,
                (byte)(OamFlipBits(piece.TileFlip) | piece.PaletteSlotOffset),
                (byte)(piece.XOffset - x.Origin),
            })])).ToArray();
            return new FrameTable(builder.CreateLabel("frame_low"), builder.CreateLabel("frame_high"), pieces,
                RegisterSpriteByteTable([.. frames.Select(frame => (byte)frame.Pieces.Count)]),
                RegisterSpriteByteTable([.. frames.Select(frame => (byte)frame.StartRow)]));
        }
    }

    private void EmitListedFrame(SpriteDraw draw, NesCompiledSpriteAsset asset, int palette, int first, int slots)
    {
        var table = RegisterFrames(asset);
        EmitHiddenSpriteSlots(first, slots);
        EmitStageRuntimeDrawFlipMask(draw.FlipX, draw.FlipY);
        StageAxis(draw.X, Operands.X, SpriteXHigh, TransferLow, 0x40, table.X, asset.LogicalWidth, 0);
        StageAxis(draw.Y, Operands.Y, SpriteYHigh, TransferHigh, 0x80, table.Y, asset.LogicalHeight, BottomOverscanInset());
        var pages = patterns.BankPages(draw.SpriteId);
        string done;
        if (table.Pages is [var only])
        {
            context.Expressions.EmitExpressionToA(draw.Frame.LowByte);
            context.Expressions.ReleaseIndexInX();
            done = EmitJumpIfFramePastLast(asset) ?? builder.CreateLabel("frame_done");
            builder.TransferAToX();
            StageList(only, pages);
        }
        else
        {
            done = builder.CreateLabel("frame_done");
            StagePagedList();
        }

        if (bandIndexedByY)
        {
            builder.StoreYAbsolute(Operands.Frame);
        }

        EmitListedY(table.Pages is [var one] ? one.Rows : null);
        // The list and the shadow have the same byte order. Y indexes both and X counts pieces.
        // In a counted loop Y starts at the pass's band, so subtract it from the list pointer first.
        if (bandIndexedByY)
        {
            builder.LoadAZeroPage(IndexScratch);
            builder.SetCarry();
            builder.SubtractAbsolute(Operands.Frame);
            builder.StoreAZeroPage(IndexScratch);
            builder.LoadAZeroPage(ExpressionScratch);
            builder.SubtractImmediate(0);
            builder.StoreAZeroPage(ExpressionScratch);
            builder.LoadYAbsolute(Operands.Frame);
        }
        else
        {
            builder.LoadYImmediate(0);
        }

        builder.LoadXZeroPage(ByteScratch);
        // Fully visible frames need no per-piece clipping (runner's player takes up to 17 pieces).
        var oam = (ushort)(NesLoweringMemory.Sprite.OamShadow + first * 4);
        var clip = builder.CreateLabel("frame_clip");
        var end = builder.CreateLabel("frame_end");
        builder.LoadAAbsolute(SpriteXHigh);
        builder.OrAbsolute(SpriteYHigh);
        builder.BranchRelative(0xD0, clip);
        builder.LoadAAbsolute(Operands.X);
        builder.CompareImmediate(256 - table.X.Mask);
        builder.BranchRelative(0xB0, clip);
        builder.LoadAAbsolute(Operands.Y);
        builder.CompareImmediate(Math.Max(0, PlayfieldOamYLimit - table.Y.Mask));
        builder.BranchRelative(0xB0, clip);
        EmitPieceLoop(oam, palette, clip: false);
        builder.JumpAbsolute(end);
        builder.Label(clip);
        EmitPieceLoop(oam, palette, clip: true);
        builder.Label(end);
        if (bandIndexedByY)
        {
            builder.LoadYAbsolute(Operands.Frame);
        }

        builder.Label(done);

        // X = the frame in its table: stages its tiles' bank, its pieces and their count, or ends the draw without any.
        void StageList(FrameTable page, byte[]? banks)
        {
            if (banks is not null)
            {
                builder.LdaAbsoluteX(RegisterSpriteByteTable(banks));
                builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
            }

            builder.LdaAbsoluteX(page.Counts);
            builder.JumpIf(0xF0, done);
            builder.StoreAZeroPage(ByteScratch);
            builder.StoreAAbsolute(Operands.RowYHigh);
            builder.LdaAbsoluteX(page.Low);
            builder.StoreAZeroPage(IndexScratch);
            builder.LdaAbsoluteX(page.High);
            builder.StoreAZeroPage(ExpressionScratch);
        }

        // The high byte of the frame chooses its tables, and X is left with the row the frame is cut from.
        void StagePagedList()
        {
            context.Expressions.EmitWordExpressionToA(draw.Frame, highByte: true);
            builder.StoreAAbsolute(Operands.Frame);
            context.Expressions.EmitWordExpressionToA(draw.Frame, highByte: false);
            context.Expressions.ReleaseIndexInX();
            builder.TransferAToX();
            builder.LoadAAbsolute(Operands.Frame);
            var staged = builder.CreateLabel("frame_staged");
            foreach (var (index, page) in table.Pages.Index())
            {
                var next = index == table.Pages.Length - 1 ? done : builder.CreateLabel("frame_next_table");
                builder.CompareImmediate(index);
                builder.JumpIf(0xD0, next); // BNE
                if (page.Pieces.Length < NesCompiledSpriteAsset.ByteFrames)
                {
                    builder.CompareXImmediate(page.Pieces.Length);
                    builder.JumpIf(0xB0, done); // BCS
                }

                StageList(page, pages is null ? null : [.. pages.Skip(index * NesCompiledSpriteAsset.ByteFrames).Take(NesCompiledSpriteAsset.ByteFrames)]);
                builder.LdaAbsoluteX(page.Rows);
                builder.TransferAToX();
                if (next != done)
                {
                    builder.JumpAbsolute(staged);
                    builder.Label(next);
                }
            }

            builder.Label(staged);
        }
    }

    private void EmitPieceLoop(ushort oam, int palette, bool clip)
    {
        var next = builder.CreateLabel("piece_next");
        builder.Label(next);
        AddOffset(TransferHigh, Operands.Y);
        builder.StoreAAbsoluteY(oam);
        if (clip)
        {
            var hidden = builder.CreateLabel("piece_hidden");
            var advance = builder.CreateLabel("piece_advance");
            builder.LoadAAbsolute(SpriteYHigh);
            builder.AddImmediate(0);
            builder.BranchRelative(0xD0, hidden);
            builder.LoadAAbsoluteY(oam);
            builder.CompareImmediate(PlayfieldOamYLimit);
            builder.BranchRelative(0x90, advance);
            builder.Label(hidden);
            builder.LoadAImmediate(255);
            builder.StoreAAbsoluteY(oam);
            builder.Label(advance);
        }

        builder.IncrementY();
        builder.LoadAIndirectY(IndexScratch);
        builder.StoreAAbsoluteY(oam);
        builder.IncrementY();
        builder.LoadAIndirectY(IndexScratch);
        builder.XorAbsolute(Operands.FlipX);
        builder.ClearCarry();
        builder.AddImmediate(palette);
        builder.StoreAAbsoluteY(oam);
        builder.IncrementY();
        AddOffset(TransferLow, Operands.X);
        builder.StoreAAbsoluteY(oam);
        if (clip)
        {
            builder.LoadAAbsolute(SpriteXHigh);
            builder.AddImmediate(0);
            var visible = builder.CreateLabel("piece_x_ok");
            builder.BranchRelative(0xF0, visible);
            builder.LoadAImmediate(255);
            builder.StoreAAbsoluteY((ushort)(oam - 3)); // Y indexes X, three bytes past the piece's Y.
            builder.Label(visible);
        }

        builder.IncrementY();
        builder.DecrementX();
        builder.BranchRelative(0xD0, next);
    }

    // Mirror(origin + d) = Mirror(origin + mask) + (d XOR mask) for a mask of low ones covering d.
    // The mask bounds both orientations, so one check per axis can rule out clipping for the entire draw.
    private void StageAxis(SdkWordExpression value, ushort low, ushort high, byte mask, int bit, Axis axis, int size, int inset)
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
        Adjust(SpriteDrawPlan.Mirror(size, 8, axis.Origin + axis.Mask) - inset, axis.Mask);
        builder.JumpAbsolute(ready);
        builder.Label(normal);
        Adjust(axis.Origin - inset, 0);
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
    // OAM. The actual cut then moves the frame down by StartRow, or up when vertically mirrored: the entry X of rows, or X
    // itself without them.
    private void EmitListedY(string? rows)
    {
        var scan = builder.CreateLabel("row_scan");
        var next = builder.CreateLabel("row_next");
        var cut = builder.CreateLabel("row_cut");
        // Every normalized offset is nonnegative. Above zero in the first page no row can trigger the bump.
        var subtract = builder.CreateLabel("row_subtract");
        builder.LoadAAbsolute(SpriteYHigh);
        builder.BranchRelative(0xD0, scan);
        builder.LoadAAbsolute(Operands.Y);
        builder.BranchRelative(0xD0, subtract);
        builder.Label(scan);
        builder.LoadYImmediate(0);
        var row = builder.CreateLabel("row");
        builder.Label(row);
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
        builder.BranchRelative(0xD0, row);
        builder.LoadAAbsolute(Operands.Y);
        builder.Label(subtract);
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
        if (rows is not null)
        {
            builder.LoadAAbsolute(Operands.Y);
            builder.SetCarry();
            builder.SubtractAbsoluteX(rows);
        }
        else
        {
            builder.TransferXToA();
            builder.XorImmediate(0xFF);
            builder.SetCarry();
            builder.AddAbsolute(Operands.Y);
        }

        builder.StoreAAbsolute(Operands.Y);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.SubtractImmediate(0);
        builder.JumpAbsolute(done);
        builder.Label(normal);
        if (rows is not null)
        {
            builder.LoadAAbsolute(Operands.Y);
            builder.ClearCarry();
            builder.AddAbsoluteX(rows);
        }
        else
        {
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddAbsolute(Operands.Y);
        }

        builder.StoreAAbsolute(Operands.Y);
        builder.LoadAAbsolute(SpriteYHigh);
        builder.AddImmediate(0);
        builder.Label(done);
        builder.StoreAAbsolute(SpriteYHigh);
    }
}
