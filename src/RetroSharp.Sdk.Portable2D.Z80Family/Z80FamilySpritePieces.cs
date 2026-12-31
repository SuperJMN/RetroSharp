namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>A piece of a sprite frame: its offsets from the draw's position and the bytes it carries for the target.</summary>
public readonly record struct Z80FamilySpritePiece(int X, int Y, IReadOnlyList<byte> Payload);

/// <summary>A frame's pieces.</summary>
public sealed record Z80FamilySpriteFrame(IReadOnlyList<Z80FamilySpritePiece> Pieces);

/// <summary>
/// A sprite asset's frames in each orientation it is drawn in, <see cref="SpriteTransform.None"/> among them, and, where
/// a target shows a draw in other colors through other tiles, the same frames in those (<see cref="Recolored"/>).
/// </summary>
public sealed record Z80FamilySprite(
    string Symbol,
    string Name,
    SpriteOrientations Orientations,
    IReadOnlyDictionary<SpriteTransform, IReadOnlyList<Z80FamilySpriteFrame>> Frames,
    bool EmitFrameTable = true)
{
    /// <summary>
    /// The sprite's frames in the colors a draw shows while <see cref="IZ80FamilySpritePiecePrimitives.RecoloredFlag"/>
    /// is not 0, with the same pieces and offsets; null for a sprite no draw shows so.
    /// </summary>
    public Z80FamilySprite? Recolored { get; init; }

    /// <summary>Whether a piece lies above or left of the origin, so the draw adds its offsets as signed bytes.</summary>
    public bool SignedOffsets { get; } = Orientations.PieceOffsetsAreSigned(
        Name,
        flip => Frames[flip].SelectMany(frame => frame.Pieces).SelectMany(piece => new[] { piece.X, piece.Y }));
}

/// <summary>
/// The placement and clipping of sprite pieces on a Z80-family target, emitted once for the Master System, the Game
/// Gear (ADR 0016 D3.2, #1686) and the Game Boy (#1725): a draw stores its position as two words, points DE at its
/// frame's pieces, B at the first hardware sprite its pass reserves and C at the sprites it reserves, and calls a
/// routine that takes as many entries of the table for the pass (<see cref="Z80FamilySpriteTable"/>, #4516) and
/// writes every one of them. A piece lands at the position plus its offsets, read as words on both axes, and shows
/// only where the axis facts of <see cref="IZ80FamilySpritePiecePrimitives"/> say the table shows it; any other
/// piece, the spare sprites a smaller frame leaves and a frame past the last are written hidden, so a draw that runs
/// again before the publication leaves nothing of its earlier run (#1685). The target answers the hardware questions
/// and stores each entry.
/// </summary>
/// <remarks>
/// A frame is its piece count, then, when it has pieces, for each axis the first position A, from 0 to 255, that puts every piece on the screen
/// and the R positions from it that do, then each piece's X and Y offsets and payload, then the target's trailer. A
/// draw whose position lies from A to A + R - 1 on both axes writes its pieces with 8-bit sums of the position, the
/// offset and the axis's bias; any other moves the position by each axis's shift and clips each piece, which costs a
/// word add and a test per axis.
/// </remarks>
public sealed class Z80FamilySpritePieces
{
    /// <summary>The draw for sprites whose pieces all lie right of and below their origin.</summary>
    public const string DrawLabel = "sprite_draw";

    /// <summary>A frame without pieces: a frame past the last and a streamed draw before its first frame show it.</summary>
    public const string EmptyFrameLabel = "sprite_empty_frame";

    // The draw for sprites with pieces above or left of their origin: it adds the offsets as signed bytes, which costs a
    // test per offset, so other sprites keep the unsigned draw.
    private const string SignedDrawLabel = "sprite_draw_signed";

    // Both draws continue here when every piece of the frame is on the screen, and end in the hide of the spare sprites.
    private const string OnScreenLabel = "sprite_draw_on_screen";
    private const string SpareLabel = "sprite_draw_spare";
    private const string SpareHideLabel = "sprite_draw_spare_hide";

    /// <summary>The bytes before the first piece of a frame that has pieces: the count and two bytes for each axis.</summary>
    public const int FrameHeaderBytes = 5;

    // The frames one byte tells apart.
    private const int ByteFrames = byte.MaxValue + 1;

    private readonly IZ80FamilySpritePiecePrimitives target;
    private readonly Z80FamilySpriteTable table;
    private readonly IReadOnlyDictionary<string, Z80FamilySprite> sprites;

    public Z80FamilySpritePieces(IZ80FamilySpritePiecePrimitives target, IReadOnlyList<Z80FamilySprite> sprites)
    {
        // The draw finds a sprite's Y from its number alone (EmitSpriteYToHl), which the table checks.
        this.target = target;
        table = new Z80FamilySpriteTable(target);
        this.sprites = sprites.ToDictionary(sprite => sprite.Symbol, StringComparer.Ordinal);
    }

    /// <summary>The bytes of one piece in a frame: its two offsets and its payload.</summary>
    public int PieceBytes => 2 + target.PayloadBytes;

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    private Z80FamilySpriteDrawLayout Layout => target.Layout;

    /// <summary>A = the logical width of a sprite, a constant.</summary>
    public static void EmitWidth(IZ80FamilySpritePiecePrimitives target, int width) => target.Builder.LoadAImmediate(width);

    /// <summary>
    /// Lowers one draw of <paramref name="plan"/>: stores the position, points DE at the frame, B at the first sprite
    /// of the pass and C at the sprites each pass reserves, then calls the draw routine. A draw whose operands are
    /// fields of one element indexed at run time reads them through one index offset where the target's language
    /// core can share it.
    /// </summary>
    public void EmitDraw(SpriteDraw draw, SpriteDrawPlan plan, SpriteSceneDrawGuard? guard = null)
    {
        if (plan.Stride == 0)
        {
            return;
        }

        var skipGuard = guard is not null ? EmitSceneResidencyGuard(guard) : null;

        if (plan.Pieces > 0)
        {
            target.EmitBeforeOperands(draw);
        }

        if (IndexedAddressReuse(draw) is { } reuse)
        {
            target.EmitWithIndexedAddressReuse(reuse.BaseName, reuse.IndexName, () => EmitDrawCall(draw, plan));
        }
        else
        {
            EmitDrawCall(draw, plan);
        }

        if (skipGuard is not null)
        {
            Builder.Label(skipGuard);
        }
    }

    // Emits an active-world guard before a Scene-resident draw that is not already dominated by Scene.IsActive (#4569).
    private string? EmitSceneResidencyGuard(SpriteSceneDrawGuard guard)
    {
        if (guard.AllowedScenes.Count == 0 || target.ActiveWorldAddress is not { } activeWorldAddress)
        {
            return null;
        }

        var allowedIds = guard.AllowedScenes
            .Select(target.WorldRuntimeId)
            .Distinct()
            .ToArray();
        var skipLabel = Builder.CreateLabel("sprite_residency_skip");
        Builder.LoadA(activeWorldAddress);
        var drawLabel = allowedIds.Length > 1 ? Builder.CreateLabel("sprite_residency_draw") : null;
        for (var i = 0; i < allowedIds.Length - 1; i++)
        {
            Builder.CompareImmediate(allowedIds[i]);
            Builder.JumpRelative(0x28, drawLabel!); // JR Z, drawLabel
        }

        Builder.CompareImmediate(allowedIds[^1]);
        Builder.JumpAbsolute(0xC2, skipLabel); // JP NZ, skipLabel
        if (drawLabel is not null)
        {
            Builder.Label(drawLabel);
        }

        return skipLabel;
    }

    // The fields of one element indexed at run time that a draw reads, which then share one index offset in DE: the
    // draw reads every operand before it loads DE.
    private static (string BaseName, string IndexName)? IndexedAddressReuse(SpriteDraw draw)
    {
        var fields = new object?[] { draw.X, draw.Y, draw.Frame, draw.FlipX, draw.FlipY }
            .Select(e => e switch {
                SdkByteExpression.Variable bv => bv.Location.RuntimeAccess,
                SdkWordExpression.Variable wv => wv.Location.RuntimeAccess,
                _ => null
            })
            .OfType<SdkStorageLocation.RuntimeIndexedField>()
            .ToArray();
        if (fields.Length < 2
            || fields[0].Index is not SdkByteExpression.Variable { Location: SdkStorageLocation.Local firstIndex })
        {
            return null;
        }

        return fields.All(field =>
                field.BaseName == fields[0].BaseName
                && field.Index is SdkByteExpression.Variable { Location: SdkStorageLocation.Local index }
                && index.Name == firstIndex.Name)
            ? (fields[0].BaseName, firstIndex.Name)
            : null;
    }

    private void EmitDrawCall(SpriteDraw draw, SpriteDrawPlan plan)
    {
        var sprite = sprites[draw.SpriteId];
        target.EmitWordExpressionToA(draw.X, highByte: false);
        Builder.StoreA(Layout.XLow);
        target.EmitWordExpressionToA(draw.X, highByte: true);
        Builder.StoreA((ushort)(Layout.XLow + 1));
        target.EmitWordExpressionToA(draw.Y, highByte: false);
        Builder.StoreA(Layout.YLow);
        target.EmitWordExpressionToA(draw.Y, highByte: true);
        Builder.StoreA((ushort)(Layout.YLow + 1));
        EmitFrame(draw, sprite);
        if (draw.Band is { } band)
        {
            target.PushTemporaryDe();
            EmitBandFirstSpriteToA(band.Index, band, plan.FirstSprite, plan.Stride);
            Builder.LoadBFromA();
            target.PopTemporaryDe();
        }
        else
        {
            Builder.Emit(0x06, (byte)plan.FirstSprite); // LD B,first sprite
        }

        if (plan.Pieces > 0)
        {
            target.EmitBeforeDraw(draw, plan.FirstSprite, plan.Stride);
        }

        Builder.Emit(0x0E, (byte)plan.Stride); // LD C,the sprites the pass reserves
        Builder.JumpAbsolute(0xCD, sprite.SignedOffsets ? SignedDrawLabel : DrawLabel); // CALL
        target.EmitAfterDraw(draw);
    }

    /// <summary>
    /// A = the first sprite of the band (<paramref name="index"/> - start) of a draw in <paramref name="band"/>'s
    /// counted loop: (index - start) * <paramref name="stride"/> + <paramref name="firstSprite"/>.
    /// Clobbers C.
    /// </summary>
    private void EmitBandFirstSpriteToA(SdkByteExpression index, DrawBand band, int firstSprite, int stride)
    {
        target.EmitByteExpressionToA(index);
        if (band.Start != 0)
        {
            Builder.SubtractAImmediate(band.Start);
        }

        Builder.MultiplyAByConstantUsingC(stride);
        Builder.AddAImmediate(firstSprite);
    }

    // DE = the frame's pieces in the orientation the draw's flips choose, from the recolored frames while the draw's
    // flag asks for them; a runtime frame past the last is the empty frame, which hides the draw's sprites.
    private void EmitFrame(SpriteDraw draw, Z80FamilySprite sprite)
    {
        if (target.TryEmitPagedFrame(draw, sprite, EmitFlipBranch, FrameTableLabel))
        {
            return;
        }

        if (sprite.Recolored is { } recolored && target.RecoloredFlag(draw) is { } flag)
        {
            var own = Builder.CreateLabel("sprite_own_colors");
            var chosen = Builder.CreateLabel("sprite_colors_chosen");
            Builder.LoadA(flag);
            Builder.OrAFromA();
            Builder.JumpAbsolute(0xCA, own); // JP Z
            EmitFrameOf(draw, recolored);
            Builder.JumpAbsolute(chosen);
            Builder.Label(own);
            EmitFrameOf(draw, sprite);
            Builder.Label(chosen);
            return;
        }

        EmitFrameOf(draw, sprite);
    }

    private void EmitFrameOf(SpriteDraw draw, Z80FamilySprite sprite)
    {
        var flips = SpriteDrawPlan.FlipExpressions(draw).ToArray();
        if (draw.Frame is SdkWordExpression.Constant constant)
        {
            EmitFlipBranch(flips, draw.StaticTransform, flip => Builder.LoadDe(FrameLabel(sprite, flip, constant.Value)));
            return;
        }

        if (draw.Frame.IsWord(target.IsWordStorage))
        {
            var past = Builder.CreateLabel("sprite_frame_past");
            EmitWideFrameToHl(Builder, target.EmitWordExpressionToA, draw.Frame, FrameCount(sprite), past);
            if (flips.Length == 0)
            {
                Builder.LoadDe(FrameTableLabel(sprite, draw.StaticTransform));
            }
            else
            {
                Builder.PushHl();
                EmitFlipBranch(flips, draw.StaticTransform, flip => Builder.LoadDe(FrameTableLabel(sprite, flip)));
                Builder.PopHl();
            }

            Builder.Emit(0x29); // ADD HL,HL
            EmitFrameTableRead(past);
            return;
        }

        target.EmitByteExpressionToA(draw.Frame.LowByte);
        if (flips.Length == 0)
        {
            EmitFrameTableLookup(sprite, FrameTableLabel(sprite, draw.StaticTransform));
            return;
        }

        // The frame waits in the piece X byte while the flips choose the table.
        Builder.StoreA(Layout.PieceX);
        EmitFlipBranch(flips, draw.StaticTransform, flip => Builder.LoadDe(FrameTableLabel(sprite, flip)));
        Builder.LoadA(Layout.PieceX);
        EmitFrameTableLookup(sprite, table: null);
    }

    /// <summary>HL = <paramref name="frame"/>, a word, or a jump to <paramref name="past"/> from a sprite's <paramref name="frames"/> on.</summary>
    public static void EmitWideFrameToHl(IZ80FamilyCodeBuilder builder, Action<SdkWordExpression, bool> emitByteToA, SdkWordExpression frame, int frames, string past)
    {
        emitByteToA(frame, true);
        builder.PushAf();
        emitByteToA(frame, false);
        builder.PopHl(); // H = the high byte
        builder.LoadLFromA();
        builder.SubtractAImmediate(frames & 0xFF);
        builder.LoadAFromH();
        builder.Emit(0xDE, (byte)(frames >> 8)); // SBC A,n
        builder.JumpAbsolute(0xD2, past); // JP NC
    }

    private static int FrameCount(Z80FamilySprite sprite) => sprite.Frames[SpriteTransform.None].Count;

    // Emits one branch per runtime flip expression, invoking emitLeaf(flip) for each reachable orientation.
    private void EmitFlipBranch(IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)> expressions, SpriteTransform flip, Action<SpriteTransform> emitLeaf)
    {
        var chosen = Builder.CreateLabel("sprite_flip_chosen");
        EmitFlipBranch(expressions, flip, emitLeaf, chosen, fallsThrough: true);
        Builder.Label(chosen);
    }

    private void EmitFlipBranch(
        IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)> expressions,
        SpriteTransform flip,
        Action<SpriteTransform> emitLeaf,
        string chosen,
        bool fallsThrough)
    {
        if (expressions.Count == 0)
        {
            emitLeaf(flip);
            if (!fallsThrough)
            {
                Builder.JumpAbsolute(chosen);
            }

            return;
        }

        var (expression, bit) = expressions[0];
        var rest = expressions.Skip(1).ToArray();
        if (expression is SdkByteExpression.Constant)
        {
            EmitFlipBranch(rest, flip | bit, emitLeaf, chosen, fallsThrough);
            return;
        }

        var flipped = Builder.CreateLabel("sprite_flip_set");
        target.EmitByteExpressionToA(expression);
        Builder.OrAFromA();
        Builder.JumpAbsolute(0xC2, flipped); // JP NZ
        EmitFlipBranch(rest, flip, emitLeaf, chosen, fallsThrough: false);
        Builder.Label(flipped);
        EmitFlipBranch(rest, flip | bit, emitLeaf, chosen, fallsThrough);
    }

    // A = the frame, and the frame table, one little-endian word per frame, named or already in DE: DE = the frame's
    // pieces, or the empty frame for a frame past the last.
    private void EmitFrameTableLookup(Z80FamilySprite sprite, string? table)
    {
        var past = Builder.CreateLabel("sprite_frame_past");
        if (FrameCount(sprite) < ByteFrames)
        {
            Builder.CompareImmediate(FrameCount(sprite));
            Builder.JumpRelative(0x30, past); // JR NC
        }

        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.Emit(0x29); // ADD HL,HL
        if (table is not null)
        {
            Builder.LoadDe(table);
        }

        EmitFrameTableRead(past);
    }

    // HL = the entry's offset, DE = the frame table: DE = the frame's pieces, or, from past, the empty frame.
    private void EmitFrameTableRead(string past)
    {
        var found = Builder.CreateLabel("sprite_frame_found");
        Builder.AddHlDe();
        Builder.LoadEFromHl();
        Builder.IncrementHl();
        Builder.LoadDFromHl();
        Builder.JumpRelative(0x18, found); // JR
        Builder.Label(past);
        Builder.LoadDe(EmptyFrameLabel);
        Builder.Label(found);
    }

    /// <summary>The draw routines, then the empty frame and every sprite's frame tables and frames.</summary>
    public void EmitRoutinesAndData()
    {
        var hasUnsigned = sprites.Values.Any(sprite => !sprite.SignedOffsets);
        var hasSigned = sprites.Values.Any(sprite => sprite.SignedOffsets);
        var customUnsignedBody = hasUnsigned && EmitDrawRoutine(DrawLabel, signedOffsets: false);
        if (hasUnsigned || hasSigned)
        {
            EmitOnScreenAndSpare(customUnsignedBody, hasSigned);
        }

        if (hasSigned)
        {
            EmitDrawRoutine(SignedDrawLabel, signedOffsets: true);
        }

        Builder.Label(EmptyFrameLabel);
        Builder.Emit(0x00); // no pieces
        foreach (var sprite in sprites.Values.SelectMany(sprite => sprite.Recolored is { } recolored ? [sprite, recolored] : new[] { sprite }))
        {
            foreach (var flip in sprite.Frames.Keys.OrderBy(flip => flip))
            {
                EmitFrames(sprite, flip);
            }
        }
    }

    // DE = the frame, B = the first sprite the pass reserves, C = the sprites reserved. Takes the pass's entries, B =
    // the first, or returns when the table has none left, and keeps the spare count, C - pieces, for the end. Then,
    // when the frame's bounds put every piece on the screen, the pieces take 8-bit sums; otherwise the position moves
    // by each axis's shift, so a shown piece's position counts from 0, and each piece adds its offsets to it as
    // words, unsigned or signed bytes, and is hidden unless both lie from 0 to the axis's span.
    private bool EmitDrawRoutine(string label, bool signedOffsets)
    {
        var clipped = $"{label}_clipped";
        var piece = $"{label}_piece";
        var next = $"{label}_next";
        var hideX = $"{label}_hide_x";
        var hideY = $"{label}_hide_y";
        var again = $"{label}_again";
        var taken = $"{label}_taken";
        var full = $"{label}_full";
        table.EmitTakeBranches(again, taken, full);
        Builder.Label(label);
        table.EmitTake(again, taken, full);
        if (!signedOffsets && target.TryEmitUnsignedDrawBody(label, SpareHideLabel))
        {
            return true;
        }

        Builder.Emit(0x1A);       // LD A,(DE): the piece count
        Builder.LoadLFromA();
        Builder.LoadAFromC();
        Builder.Emit(0x95);       // SUB L: the spare sprites
        Builder.PushAf();
        Builder.LoadAFromL();
        Builder.LoadCFromA();
        Builder.OrAFromA();
        Builder.JumpAbsolute(0xCA, SpareLabel); // JP Z: no pieces

        // Both positions within 0-255, and inside each axis's bounds.
        Builder.LoadA((ushort)(Layout.XLow + 1));
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Layout.YLow + 1));
        Builder.Emit(0xB5);       // OR L
        Builder.JumpRelative(0x20, clipped); // JR NZ
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E: the frame
        foreach (var low in new[] { Layout.XLow, Layout.YLow })
        {
            Builder.IncrementHl();
            Builder.LoadA(low);
            Builder.Emit(0x96);   // SUB (HL): the first position that shows every piece
            Builder.JumpRelative(0x38, clipped); // JR C
            Builder.IncrementHl();
            Builder.Emit(0xBE);   // CP (HL): the positions that do
            Builder.JumpRelative(0x30, clipped); // JR NC
        }

        Builder.IncrementHl();
        Builder.LoadDeFromHl();   // the first piece
        Builder.JumpAbsolute(OnScreenLabel);

        Builder.Label(clipped);
        EmitShift(Layout.XLow, target.X.Shift);
        EmitShift(Layout.YLow, target.Y.Shift);
        Builder.LoadHl((ushort)FrameHeaderBytes);
        Builder.AddHlDe();
        Builder.LoadDeFromHl();   // the first piece
        Builder.Label(piece);
        EmitClippedAxis(Layout.XLow, target.X, signedOffsets, hideX);
        Builder.StoreA(Layout.PieceX);
        EmitClippedAxis(Layout.YLow, target.Y, signedOffsets, hideY);
        target.EmitStoreEntry();
        Builder.Label(next);
        Builder.Emit(0x04);       // INC B
        Builder.Emit(0x0D);       // DEC C
        Builder.JumpRelative(0x20, piece); // JR NZ
        Builder.JumpAbsolute(SpareLabel);

        // A hidden piece is written hidden, so nothing of an earlier run of the draw stays.
        Builder.Label(hideX);
        Builder.Emit(0x13);       // INC DE: past the Y offset
        Builder.Label(hideY);
        for (var index = 0; index < target.PayloadBytes; index++)
        {
            Builder.Emit(0x13);   // INC DE: past the payload
        }

        EmitSpriteYToHl();
        Builder.Emit(0x36, target.HiddenY); // LD (HL),hidden Y
        Builder.JumpRelative(0x18, next); // JR
        return false;
    }

    // B = the first entry, C = the piece count, DE = the first piece, the stack = the spare count, with every piece on
    // the screen: each axis is the 8-bit sum of the position, the offset and the bias. Then the spare sprites are hidden.
    private void EmitOnScreenAndSpare(bool customUnsignedBody, bool hasSigned)
    {
        var loop = $"{SpareLabel}_loop";
        if (!customUnsignedBody || hasSigned)
        {
            Builder.Label(OnScreenLabel);
            var handled = hasSigned && target.TryEmitSignedOnScreenPieces(customUnsignedBody, SpareHideLabel);
            if (!handled)
            {
                EmitOnScreenAxis(Layout.XLow, target.X);
                Builder.StoreA(Layout.PieceX);
                EmitOnScreenAxis(Layout.YLow, target.Y);
                target.EmitStoreEntry();
                Builder.Emit(0x04);       // INC B
                Builder.Emit(0x0D);       // DEC C
                Builder.JumpRelative(0x20, OnScreenLabel); // JR NZ
            }

            Builder.Label(SpareLabel);
            Builder.PopAf();
            Builder.OrAFromA();
            Builder.Emit(0xC8);       // RET Z
            Builder.LoadCFromA();
            if (handled)
            {
                Builder.Label(SpareHideLabel);
            }
        }
        else
        {
            Builder.Label(SpareHideLabel);
        }

        EmitSpriteYToHl();
        if (target.YStride != 1)
        {
            Builder.LoadDe((ushort)target.YStride);
        }

        Builder.LoadAImmediate(target.HiddenY);
        Builder.Label(loop);
        Builder.StoreHlA();
        Builder.Emit(target.YStride == 1 ? (byte)0x2C : (byte)0x19); // INC L or ADD HL,DE
        Builder.Emit(0x0D);       // DEC C
        Builder.JumpRelative(0x20, loop); // JR NZ
        Builder.Emit(0xC9);       // RET
    }

    // (address) += shift as a word.
    private void EmitShift(ushort address, int shift)
    {
        if (shift == 0)
        {
            return;
        }

        Builder.LoadHl(address);
        Builder.LoadAFromHl();
        Builder.AddAImmediate(shift & 0xFF);
        Builder.StoreHlA();
        Builder.IncrementHl();
        Builder.LoadAFromHl();
        Builder.AdcAImmediate((shift >> 8) & 0xFF);
        Builder.StoreHlA();
    }

    // DE = the piece's offset on this axis: A = its table value, the 8-bit sum of the position, the offset and the
    // axis's bias; DE past the offset.
    private void EmitOnScreenAxis(ushort low, Z80FamilySpriteAxis axis)
    {
        Builder.LoadHl(low);
        Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: the offset
        Builder.AddAFromHl();
        if ((axis.Bias & 0xFF) != 0)
        {
            Builder.AddAImmediate(axis.Bias & 0xFF);
        }
    }

    // DE = the piece's offset on this axis: A = its table value and DE past the offset, or a jump to hide with DE past
    // the offset when the position plus the offset, as a word, lies outside 0 to the axis's span.
    private void EmitClippedAxis(ushort low, Z80FamilySpriteAxis axis, bool signedOffsets, string hide)
    {
        Builder.LoadHlAbsolute(low);
        Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: the offset
        if (signedOffsets)
        {
            var positive = Builder.CreateLabel("sprite_draw_offset_positive");
            var added = Builder.CreateLabel("sprite_draw_offset_added");
            Builder.Emit(0xCB, 0x7F);             // BIT 7,A
            Builder.JumpRelative(0x28, positive); // JR Z
            Builder.Emit(0x85);                   // ADD A,L
            Builder.LoadLFromA();
            Builder.LoadAFromH();
            Builder.AdcAImmediate(0xFF);          // the offset's high byte
            Builder.JumpRelative(0x18, added);    // JR
            Builder.Label(positive);
            Builder.Emit(0x85);                   // ADD A,L
            Builder.LoadLFromA();
            Builder.LoadAFromH();
            Builder.AdcAImmediate(0);
            Builder.Label(added);
        }
        else
        {
            Builder.Emit(0x85);                   // ADD A,L
            Builder.LoadLFromA();
            Builder.LoadAFromH();
            Builder.AdcAImmediate(0);
        }

        Builder.JumpRelative(0x20, hide);         // JR NZ: outside 0-255
        Builder.LoadAFromL();
        if (axis.Span < byte.MaxValue)
        {
            Builder.CompareImmediate(axis.Span + 1);
            Builder.JumpRelative(0x30, hide);     // JR NC: past the span
        }

        EmitAddLowestShown(axis);
    }

    private void EmitAddLowestShown(Z80FamilySpriteAxis axis)
    {
        if ((axis.LowestShown & 0xFF) != 0)
        {
            Builder.AddAImmediate(axis.LowestShown & 0xFF);
        }
    }

    // B = an entry of the table: HL = its Y, the entries lying YStride bytes apart from the start of a page.
    private void EmitSpriteYToHl()
    {
        if (target.YStride == 1)
        {
            Builder.Emit(0x68);   // LD L,B
        }
        else
        {
            Builder.LoadAFromB();
            for (var stride = target.YStride; stride > 1; stride /= 2)
            {
                Builder.AddAFromA();
            }

            Builder.LoadLFromA();
        }

        Builder.LoadHImmediate((byte)(target.FirstY >> 8));
    }

    private void EmitFrames(Z80FamilySprite sprite, SpriteTransform flip)
    {
        var frames = sprite.Frames[flip];
        if (sprite.EmitFrameTable)
        {
            Builder.Label(FrameTableLabel(sprite, flip));
            for (var frame = 0; frame < frames.Count; frame++)
            {
                Builder.EmitLabelLowByte(FrameLabel(sprite, flip, frame));
                Builder.EmitLabelHighByte(FrameLabel(sprite, flip, frame));
            }
        }

        // Frames that show the same tiles at the same places, such as a held pose, share one list.
        foreach (var same in Enumerable.Range(0, frames.Count).GroupBy(frame => Convert.ToHexString(PieceList(frames[frame].Pieces))))
        {
            foreach (var frame in same)
            {
                Builder.Label(FrameLabel(sprite, flip, frame));
            }

            Builder.Emit(PieceList(frames[same.First()].Pieces));
        }
    }

    // A frame's count of pieces, the positions that show them all, and each piece's offsets and payload.
    private byte[] PieceList(IReadOnlyList<Z80FamilySpritePiece> pieces) =>
        pieces.Count == 0
            ? [0]
            :
            [
                (byte)pieces.Count,
                .. Bounds(pieces.Select(piece => piece.X).ToArray(), target.X),
                .. Bounds(pieces.Select(piece => piece.Y).ToArray(), target.Y),
                .. pieces.SelectMany(piece => (byte[])[(byte)piece.X, (byte)piece.Y, .. piece.Payload]),
            ];

    // The positions of a draw, from 0 to 255, that put every piece of a frame on the screen on one axis: from the
    // first, A, the next R, at most 255; an R of 0 never fits, and any other position takes the clipped draw. Moved
    // by the axis's shift, a position counts from 0 where a piece at offset 0 first shows, and every piece shows
    // while it lies from the lowest offset below 0 to the span less the highest offset.
    private static byte[] Bounds(IReadOnlyList<int> offsets, Z80FamilySpriteAxis axis)
    {
        var first = Math.Max(Math.Max(-offsets.Min(), 0) - axis.Shift, 0);
        var last = Math.Min(axis.Span - offsets.Max() - axis.Shift, byte.MaxValue);
        return [(byte)Math.Min(first, byte.MaxValue), (byte)Math.Clamp(last - first + 1, 0, byte.MaxValue)];
    }

    private static string FrameTableLabel(Z80FamilySprite sprite, SpriteTransform flip) => $"sprite_{sprite.Symbol}{FlipSuffix(flip)}_frames";

    public static string FrameLabel(Z80FamilySprite sprite, SpriteTransform flip, int frame) => $"sprite_{sprite.Symbol}{FlipSuffix(flip)}_frame_{frame}";

    public static string FrameLabel(string symbol, SpriteTransform flip, int frame) => $"sprite_{symbol}{FlipSuffix(flip)}_frame_{frame}";

    private static string FlipSuffix(SpriteTransform flip) => flip switch
    {
        SpriteTransform.None => "",
        SpriteTransform.FlipX => "_flip_x",
        SpriteTransform.FlipY => "_flip_y",
        _ => "_flip_xy",
    };
}
