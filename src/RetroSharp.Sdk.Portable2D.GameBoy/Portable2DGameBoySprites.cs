namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

/// <summary>
/// Portable2D's logical sprites on the Game Boy (#4838): the draws, Sprite.Width and the animation clips, over the
/// shared placement and clipping of pieces (#1725) and the sprite table's period (#4516), which the draws fill in the
/// <c>$C200</c> shadow the frame wait's vertical blank copies to OAM.
/// </summary>
/// <remarks>
/// OAM keeps a piece at its screen x + 8 and y + 16, and hides an OAM X of 0 or from 168 and an OAM Y of 0 or from the
/// playfield's bottom (Viewport.Height + 16, #3394; 160 without a HUD): an 8x16 piece shows while its OAM X lies from 1
/// to 167 and its OAM Y from 1 to Viewport.Height + 15. Each OAM entry is Y, X, tile and attributes, four bytes apart in
/// the shadow, and a Y of 0 hides it. The table ends its period before each frame wait's vertical blank, whose
/// publication then shows only the sprites drawn since the last one; at boot, which starts the first period; and at a
/// scene's commit, which drops the draws made before it.
/// </remarks>
internal sealed class Portable2DGameBoySprites(
    GameBoyLoweringContext context,
    Portable2DGameBoyRam ram,
    Portable2DGameBoySpriteEffects effects,
    Sdk2DCallReader calls,
    bool drawsSprites) : IZ80FamilySpritePiecePrimitives, ISdkSpriteEmitter
{
    // The OAM attribute bits of each flip.
    private const byte FlipXAttribute = 0x20;
    private const byte FlipYAttribute = 0x40;

    private Z80FamilySpritePieces? pieces;
    private Portable2DGameBoyPagedSprites? paged;

    private GameBoySpriteDrawBridge Bridge => context.Video.Sprites;

    private Portable2DGameBoySpritePatterns Patterns => Portable2DGameBoySpritePatterns.Of(Bridge.Patterns);

    private Portable2DGameBoyRam.SpriteTableBlock TableRam => ram.SpriteTable.Required();

    private Portable2DGameBoyRam.SpriteDrawBlock Draw => ram.SpriteDraw.Required();

    private Portable2DGameBoyRam.SpritePassesBlock Passes => ram.SpritePasses.Required();

    // The frames of every sprite the program draws, in each orientation it draws them.
    private Z80FamilySpritePieces Pieces => pieces ??= new(
        this,
        SpriteDrawPlan.DrawnOrientations(Patterns.Operations)
            .Select(drawn => PieceSprite(drawn.Key, Patterns.Assets[drawn.Key], drawn.Value))
            .ToArray());

    /// <summary>The paged sprites, whose draws select a frame of their double buffer.</summary>
    internal Portable2DGameBoyPagedSprites Paged => paged ??= new(context, ram);

    /// <summary>The program draws logical sprites, whose table's period the frame waits, boot and commits end.</summary>
    internal bool DrawsSprites => drawsSprites;

    public void EmitDraw(FunctionCall call)
    {
        if (Bridge.IsStoragePlanning)
        {
            return; // Planning emits no draw.
        }

        var draw = calls.ReadDraw(call);
        Pieces.EmitDraw(draw, Patterns.Placement.ForDraw(draw.Site), Patterns.Residency.GuardFor(draw.Site));
    }

    public void EmitWidth(string assetSymbol) =>
        Z80FamilySpritePieces.EmitWidth(this, Portable2DGameBoySpritePatterns.SpriteTarget.Asset(Patterns.LogicalWidths, assetSymbol));

    public void EmitAnimationFrame(string clipSymbol, ExpressionSyntax tick) =>
        Z80FamilySpriteAnimation.EmitFrame(this, SpriteAnimationClip.Find(Patterns.AnimationClips, clipSymbol), tick);

    public void EmitAnimationAdvance(string clipSymbol, ExpressionSyntax tick) =>
        Z80FamilySpriteAnimation.EmitAdvance(this, SpriteAnimationClip.Find(Patterns.AnimationClips, clipSymbol), tick);

    /// <summary>The end of the sprites' period, in a program that draws sprites.</summary>
    internal void EmitPeriodEnd()
    {
        if (DrawsSprites)
        {
            context.Builder.Call(Z80FamilySpriteTable.PeriodEndLabel);
        }
    }

    /// <summary>The period's end and the draw routines, with the frames they read, in the fixed bank.</summary>
    internal void EmitRoutines()
    {
        new Z80FamilySpriteTable(this).EmitPeriodEndRoutine();
        Pieces.EmitRoutinesAndData();
    }

    // A piece carries its tile and its flip bits: OAM flips each 8x16 piece in place, so a flipped frame also mirrors
    // the offsets inside the logical box. Paged regular strips emit only 2 buffer frames per orientation (buffer 0 and
    // buffer 1); paged frame-local assets emit FrameCount buffer-0 frames followed by FrameCount buffer-1 frames (#4586).
    private static Z80FamilySprite PieceSprite(
        string symbol,
        GameBoyCompiledSpriteAsset asset,
        SpriteOrientations orientations)
    {
        byte FlipAttributes(SpriteTransform flip) =>
            (byte)SpriteDrawPlan.FlipBits(flip, FlipXAttribute, FlipYAttribute);

        Z80FamilySpriteFrame BuildFrame(IReadOnlyList<GameBoyMetaspritePiece> framePieces, SpriteTransform flip, int bufferBase, int sliceFirstTile) =>
            new(
                framePieces.Select(piece => new Z80FamilySpritePiece(
                    SpriteDrawPlan.Offset(flip, SpriteTransform.FlipX, asset.LogicalWidth, 8, piece.XOffset),
                    SpriteDrawPlan.Offset(flip, SpriteTransform.FlipY, asset.LogicalHeight, 16, piece.YOffset),
                    [
                        checked((byte)(bufferBase + (piece.TileOffset - sliceFirstTile))),
                        FlipAttributes(flip),
                    ])).ToArray());

        var framePieces = asset.Frames.Select(frame => frame.Pieces).ToArray();
        if (asset.PagedSlotTiles is not { } pagedSlotTiles)
        {
            return new Z80FamilySprite(
                symbol,
                asset.Name,
                orientations,
                orientations.Flips.ToDictionary(
                    flip => flip,
                    flip => (IReadOnlyList<Z80FamilySpriteFrame>)framePieces
                        .Select(frame => BuildFrame(frame, flip, asset.FirstTile, sliceFirstTile: 0))
                        .ToArray()));
        }

        var buf0 = asset.FirstTile;
        var buf1 = asset.FirstTile + pagedSlotTiles;
        if (!asset.HasFrameLocalComposition)
        {
            return new Z80FamilySprite(
                symbol,
                asset.Name,
                orientations,
                orientations.Flips.ToDictionary(
                    flip => flip,
                    flip => (IReadOnlyList<Z80FamilySpriteFrame>)
                    [
                        BuildFrame(asset.Pieces, flip, buf0, sliceFirstTile: 0),
                        BuildFrame(asset.Pieces, flip, buf1, sliceFirstTile: 0),
                    ]));
        }

        var slices = asset.FrameTileSlices();
        return new Z80FamilySprite(
            symbol,
            asset.Name,
            orientations,
            orientations.Flips.ToDictionary(
                flip => flip,
                flip =>
                {
                    var bufferFrames = new Z80FamilySpriteFrame[asset.FrameCount * 2];
                    for (var f = 0; f < asset.FrameCount; f++)
                    {
                        var sliceFirst = slices[f].FirstTile;
                        bufferFrames[f] = BuildFrame(framePieces[f], flip, buf0, sliceFirst);
                        bufferFrames[asset.FrameCount + f] = BuildFrame(framePieces[f], flip, buf1, sliceFirst);
                    }

                    return (IReadOnlyList<Z80FamilySpriteFrame>)bufferFrames;
                }));
    }

    public IZ80FamilyCodeBuilder Builder => context.Builder;

    public ushort FirstY => GameBoyLoweringMemory.Sprites.OamShadowStart;

    public int YStride => 4;

    public byte HiddenY => 0;

    public int HardwareSprites => GameBoyLoweringMemory.Sprites.HardwareSpriteCount;

    public int FirstEntry => 0;

    public Z80FamilySpriteTableLayout Table => new(
        TableRam.Cursor,
        TableRam.Mark,
        Passes.PassMarks,
        Passes.PassEntries,
        TableRam.PublishedEnd);

    public Z80FamilySpriteDrawLayout Layout => new(Draw.DrawXLow, Draw.DrawYLow, Draw.DrawPieceX);

    public Z80FamilySpriteAxis X => new(8, 1, 167);

    public Z80FamilySpriteAxis Y => new(16, 1, (Bridge.PlayfieldRows * 8) + 15);

    // The tile, then the flip bits of the frame's orientation.
    public int PayloadBytes => 2;

    public ushort? ActiveWorldAddress => context.Video.MultiMap is not null
        ? ram.WorldActivation?.ActiveWorld
            ?? throw new InternalCompilerError("Game Boy multi-scene sprite lowering requires the reserved active map index address.")
        : null;

    public byte WorldRuntimeId(string sceneSymbol) =>
        Portable2DGameBoyWorldActivationEmitter.ResolveMap(
            context.Video.MultiMap ?? throw new InternalCompilerError("Game Boy sprite lowering asked for a scene's runtime id without compiled scenes."),
            sceneSymbol).RuntimeId;

    public void EmitByteExpressionToA(SdkByteExpression expression) => context.Expressions.EmitByteExpressionToA(expression);

    public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) => context.Expressions.EmitWordExpressionToA(expression, highByte);

    public bool TrySourceConstant(ExpressionSyntax expression, out int value) => context.Expressions.TrySourceConstant(expression, out value);

    public void EmitSourceExpressionToA(ExpressionSyntax expression) => context.Expressions.EmitSourceExpressionToA(expression);

    public void EmitWithIndexedAddressReuse(string baseName, string indexName, Action emit) =>
        context.Expressions.EmitWithIndexedAddressReuse(baseName, indexName, emit);

    public void PushTemporaryDe() => context.Expressions.PushTemporaryDe();

    public void PopTemporaryDe() => context.Expressions.PopTemporaryDe();

    public void EmitBeforeOperands(SpriteDraw draw) => effects.EmitAskedPalette(draw);

    public void EmitBeforeDraw(SpriteDraw draw, int firstSprite, int stride) => effects.EmitOwnPalette(draw);

    public bool TryEmitPagedFrame(
        SpriteDraw draw,
        Z80FamilySprite sprite,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch,
        Func<Z80FamilySprite, SpriteTransform, string> frameTableLabel) =>
        Paged.TryEmitFrame(draw, sprite, emitFlipBranch, frameTableLabel);

    public void EmitStoreEntry()
    {
        var builder = context.Builder;
        builder.LoadHFromA();     // the Y waits in H
        builder.LoadAFromB();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadLFromA();     // the shadow starts a page, so L = entry * 4
        builder.LoadAFromH();
        builder.LoadHImmediate(GameBoyLoweringMemory.Sprites.OamShadowPage);
        builder.StoreAToHlIncrement(); // Y
        builder.LoadA(Draw.DrawPieceX);
        builder.StoreAToHlIncrement(); // X
        builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: the tile
        builder.StoreAToHlIncrement();
        builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: the flip bits
        builder.StoreAToHl();
        builder.LoadA(Draw.DrawPalette);
        builder.OrAFromHl();
        builder.StoreAToHl();     // attributes
    }
}
