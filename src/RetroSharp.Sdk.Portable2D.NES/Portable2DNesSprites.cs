namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's NES sprites: <c>Sprite.Draw</c> and its variants into the OAM shadow, <c>Sprite.Width</c>, and
/// <c>Animation.Frame</c> / <c>Animation.Advance</c>, with the subroutines repeated draws of one shape share and the
/// tile and flip tables runtime frames read. The target plans where each draw's pieces go
/// (<see cref="NesSpriteDrawBridge.Placement"/>) and publishes the shadow at the frame boundary.
/// </summary>
internal sealed class Portable2DNesSprites : ISdkSpriteEmitter
{
    private const string SharedDrawLogicalSpriteSubroutinePrefix = "nes_sdk_shared_draw_logical_sprite";

    private readonly NesLoweringContext context;
    private readonly NesSpriteDrawBridge sprites;
    private readonly Portable2DNesCamera camera;
    private readonly Portable2DNesRam ram;
    private readonly Portable2DNesSpriteEffects effects;
    private readonly INesCodeBuilder builder;
    private readonly IReadOnlyDictionary<SharedDrawLogicalSpriteShape, string> sharedDrawLogicalSpriteSubroutines;
    private readonly HashSet<SharedDrawLogicalSpriteShape> referencedSharedDrawLogicalSpriteSubroutines = [];

    // The draw's operands, whose high bytes the shared box queries' operands reuse (DrawOperandsBlock).
    private Portable2DNesRam.DrawOperandsBlock Operands => ram.DrawOperands.Required();
    private ushort SpriteXHigh => Operands.XHigh;
    private ushort SpriteYHigh => Operands.YHigh;
    // Per axis: whether the draw reads the coordinate's high byte. A byte coordinate, 0..255, needs
    // only its low byte: the carry of a piece's offset tells when the piece leaves the screen.
    private bool fullWordSpriteX;
    private bool fullWordSpriteY;
    // Whether the draw being emitted stores its pieces indexed by Y, the offset of its pass's band.
    private bool bandIndexedByY;
    // The sprites the program draws, each in every orientation its draws may show (SpriteDrawPlan.DrawnOrientations).
    private IReadOnlyDictionary<string, IReadOnlyList<SpriteTransform>>? drawnOrientations;
    // Deduplicated fixed-PRG lookup tables for runtime-frame sprite tiles and piece flip masks (#4568).
    private readonly List<(string Label, byte[] Bytes)> spriteByteTables = [];
    private readonly Portable2DNesSpritePatterns patterns;

    private readonly Sdk2DCallReader calls;
    private readonly IReadOnlyList<SpriteDraw> draws;

    internal Portable2DNesSprites(
        NesLoweringContext context,
        Sdk2DCallReader calls,
        IReadOnlyList<SpriteDraw> draws,
        Portable2DNesCamera camera,
        Portable2DNesRam ram,
        Portable2DNesSpriteEffects effects)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        this.effects = effects ?? throw new ArgumentNullException(nameof(effects));
        this.calls = calls;
        this.draws = draws;
        sprites = context.Video.Sprites;
        patterns = Portable2DNesSpritePatterns.Of(sprites.Patterns);
        builder = context.Builder;
        sharedDrawLogicalSpriteSubroutines = sprites.SharesRepeatedOperations
            ? CreateSharedDrawLogicalSpriteSubroutines()
            : new Dictionary<SharedDrawLogicalSpriteShape, string>();
    }

    private static SpriteDrawTarget SpriteTarget => Portable2DNesSpritePatterns.SpriteTarget;

    private Portable2DNesRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    // The camera's bottom overscan rows, which a sprite's OAM Y leaves out.
    private int BottomOverscanInset() => camera.BottomOverscanInset();

    public void EmitDraw(FunctionCall call) => EmitDrawLogicalSprite(calls.ReadDraw(call));

    // While a scene activation is pending, rendering is blank and the activation owns the OAM shadow: the draw waits.
    private void EmitUnlessWorldActivationPending(Action emitOamWork)
    {
        var done = context.Video.HasCompiledWorlds ? builder.CreateLabel("nes_world_activation_suppress_oam") : null;
        if (done is not null)
        {
            camera.EmitJumpWhileActivating(done);
        }

        emitOamWork();
        if (done is not null)
        {
            builder.Label(done);
        }
    }

    public void EmitWidth(string assetSymbol) => builder.LoadAImmediate(SpriteTarget.Asset(patterns.LogicalWidths, assetSymbol));

    // The first OAM Y at or past the playfield's bottom: the PPU draws a sprite on scanline OAM Y + 1, so a piece
    // starting at screen Y = Viewport.Height has OAM Y = Viewport.Height - 1 (#3394). Under a HUD, BottomOverscanInset()
    // is always 0 (NesCameraConfig.InsetsBottomOverscan), so OAM Y >= PlayfieldOamYLimit starts in the HUD's rows.
    private int PlayfieldOamYLimit => (sprites.PlayfieldRows * NesTarget.Capabilities.TileSize.Height) - 1;

    public void EmitAnimationFrame(string clipSymbol, ExpressionSyntax tickExpression)
    {
        var clip = SpriteAnimationClip.Find(patterns.AnimationClips, clipSymbol);
        if (context.Expressions.TrySourceConstant(tickExpression, out var tick)) builder.LoadAImmediate(clip.FrameAtTick(tick));
        else { context.Expressions.EmitExpressionToA(tickExpression); EmitAnimationFrameFromTickInA(clip); }
    }

    // Animation.Advance: the tick after the tick, which a tick before the clip's last increments and the last
    // sends back to the first (a looping clip) or keeps (a one-pass clip).
    public void EmitAnimationAdvance(string clipSymbol, ExpressionSyntax tickExpression)
    {
        var clip = SpriteAnimationClip.Find(patterns.AnimationClips, clipSymbol);
        if (context.Expressions.TrySourceConstant(tickExpression, out var tick))
        {
            builder.LoadAImmediate(clip.NextTick(tick));
            return;
        }

        var incrementLabel = builder.CreateLabel("animation_advance_increment");
        var endLabel = builder.CreateLabel("animation_advance_end");
        context.Expressions.EmitExpressionToA(tickExpression);
        builder.CompareImmediate(clip.DurationTicks - 1);
        builder.BranchRelative(0x90, incrementLabel); // BCC incrementLabel
        builder.LoadAImmediate(clip.NextTick(clip.DurationTicks - 1));
        builder.JumpAbsolute(endLabel);
        builder.Label(incrementLabel);
        builder.AddImmediate(1); // the carry is clear after the branch
        builder.Label(endLabel);
    }

    private void EmitAnimationFrameFromTickInA(SpriteAnimationClip clip)
    {
        var moduloLabel = builder.CreateLabel("animation_frame_modulo");
        var afterModuloLabel = builder.CreateLabel("animation_frame_after_modulo");
        var endLabel = builder.CreateLabel("animation_frame_end");

        builder.Label(moduloLabel);
        if (clip.Loops)
        {
            builder.CompareImmediate(clip.DurationTicks);
            builder.BranchRelative(0x90, afterModuloLabel); // BCC afterModuloLabel
            builder.SetCarry();
            builder.SubtractImmediate(clip.DurationTicks);
            builder.JumpAbsolute(moduloLabel);
        }

        builder.Label(afterModuloLabel);
        for (var i = 0; i < clip.FrameCount - 1; i++)
        {
            var nextFrameLabel = builder.CreateLabel("animation_frame_next");
            builder.CompareImmediate(clip.FrameStartTicks[i + 1]);
            builder.BranchRelative(0xB0, nextFrameLabel); // BCS nextFrameLabel
            builder.LoadAImmediate(clip.FrameIndices[i]);
            builder.JumpAbsolute(endLabel);
            builder.Label(nextFrameLabel);
        }

        builder.LoadAImmediate(clip.FrameIndices[^1]);
        builder.Label(endLabel);
    }

    private void EmitDrawLogicalSprite(SpriteDraw operation)
    {
        var asset = SpriteTarget.Asset(patterns.Assets, operation.SpriteId);
        // Every piece offset, flipped as any draw of the sprite may show it, fits the byte it is added as
        // (EmitAddSignedImmediate).
        drawnOrientations ??= SpriteDrawPlan.DrawnOrientations(draws);
        _ = SpriteDrawPlan.PieceOffsetsAreSigned(
            asset.Name,
            drawnOrientations[operation.SpriteId].SelectMany(flip => asset.Pieces
                .Concat(asset.Frames.SelectMany(frame => frame.Pieces))
                .SelectMany(piece => new[]
                {
                    flip.HasFlag(SpriteTransform.FlipX) ? asset.LogicalWidth - 8 - piece.XOffset : piece.XOffset,
                    flip.HasFlag(SpriteTransform.FlipY) ? asset.LogicalHeight - 8 - piece.YOffset : piece.YOffset,
                })));
        // NesPalettes placed every draw's palette slots and refused an overlay past the last (#1687).
        var physicalPaletteSlot = sprites.PaletteSlots(operation.SpriteId, operation.PaletteSlot)[0];

        var plan = patterns.Placement.ForDraw(operation.Site);

        // Every coordinate is a word (#1685); a byte one is read as one byte, which places its pieces alike.
        var clipsX = operation.FullWordCoordinates || operation.X.IsWord(context.Expressions.IsWordStorage);
        var clipsY = operation.FullWordCoordinates || operation.Y.IsWord(context.Expressions.IsWordStorage);
        var residencyGuard = patterns.Residency.GuardFor(operation.Site);
        var skipGuard = residencyGuard is not null ? EmitSceneResidencyGuard(residencyGuard) : null;

        EmitUnlessWorldActivationPending(() =>
        {
            effects.EmitBeforeDraw(operation);
            if (operation.Band is { } band)
            {
                EmitBandedDraw(operation, asset, band, physicalPaletteSlot, plan.FirstSprite, plan.Stride, plan.Pieces, clipsX, clipsY);
            }
            else
            {
                EmitDrawLogicalSpriteBody(operation, asset, physicalPaletteSlot, plan.FirstSprite, plan.Stride, clipsX, clipsY);
            }

            effects.EmitAfterDraw(operation, plan, physicalPaletteSlot);
        });
        if (skipGuard is not null)
        {
            builder.Label(skipGuard);
        }
    }

    // Emits an ActiveWorld guard before a Scene-resident draw not statically dominated by Scene.IsActive (#4569).
    private string? EmitSceneResidencyGuard(SpriteSceneDrawGuard guard)
    {
        if (guard.AllowedScenes.Count == 0 || !context.Video.HasCompiledWorlds)
        {
            return null;
        }

        var allowedIds = guard.AllowedScenes
            .Select(symbol => Portable2DNesWorldActivationEmitter.ResolveScene(context.Video, symbol).Index)
            .Distinct()
            .ToArray();
        var skipLabel = builder.CreateLabel("nes_sprite_residency_skip");
        builder.LoadAAbsolute(Activation.ActiveWorld);
        var drawLabel = allowedIds.Length > 1 ? builder.CreateLabel("nes_sprite_residency_draw") : null;
        for (var i = 0; i < allowedIds.Length - 1; i++)
        {
            builder.CompareImmediate(allowedIds[i]);
            builder.BranchRelative(0xF0, drawLabel!); // BEQ
        }

        builder.CompareImmediate(allowedIds[^1]);
        builder.JumpIf(0xD0, skipLabel); // BNE
        if (drawLabel is not null)
        {
            builder.Label(drawLabel);
        }

        return skipLabel;
    }

    // A draw in a counted loop owns one band of its pieces per pass. Y holds the offset of the
    // pass's band from the first, and every piece is stored at its address in the first band
    // indexed by Y, straight into the pass's band; the publication resets every band of the
    // shadow, so a band no pass drew stays hidden.
    private void EmitBandedDraw(
        SpriteDraw operation,
        NesCompiledSpriteAsset asset,
        DrawBand band,
        int physicalPaletteSlot,
        int firstHardwareSprite,
        int reservationPieceCount,
        int drawnPieceCount,
        bool clipsX,
        bool clipsY)
    {
        if (reservationPieceCount == 0)
        {
            return;
        }

        // Y = (index - start) * band bytes; the reservation keeps every band in the shadow's page.
        if (band.Count == 1)
        {
            builder.LoadYImmediate(0);
        }
        else
        {
            context.Expressions.EmitExpressionToA(band.Index);
            if (band.Start != 0)
            {
                builder.SetCarry();
                builder.SubtractImmediate(band.Start);
            }

            EmitShiftAddMultiplyAByConstant(reservationPieceCount * 4);
            builder.TransferAToY();
        }

        bandIndexedByY = true;
        using (builder.KeepY($"the banded draw of NES sprite '{asset.Name}'"))
        {
            try
            {
                EmitDrawLogicalSpriteBody(operation, asset, physicalPaletteSlot, firstHardwareSprite, drawnPieceCount, clipsX, clipsY, allowShared: false);

                // A band shared with a larger arm's draw hides the pieces this draw leaves.
                for (var piece = drawnPieceCount; piece < reservationPieceCount; piece++)
                {
                    builder.LoadAImmediate(0xFF);
                    EmitStoreOamByte((ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + piece) * 4));
                }
            }
            finally
            {
                bandIndexedByY = false;
            }
        }
    }

    private void EmitDrawLogicalSpriteBody(
        SpriteDraw operation,
        NesCompiledSpriteAsset asset,
        int physicalPaletteSlot,
        int firstHardwareSprite,
        int reservationPieceCount,
        bool fullWordX,
        bool fullWordY,
        bool allowShared = true)
    {
        var sharedShape = SharedDrawLogicalSpriteShapeFor(operation);

        // Shared bodies are planned before local scopes resolve, from the operation alone, so a
        // draw whose own variables are words keeps its inline body.
        if (allowShared
            && !asset.HasFrameLocalComposition
            && operation.FlipY is null
            && fullWordX == sharedShape.FullWordCoordinates
            && fullWordY == sharedShape.FullWordCoordinates
            && sharedDrawLogicalSpriteSubroutines.TryGetValue(sharedShape, out var sharedSubroutine))
        {
            EmitSharedDrawLogicalSpriteCall(operation, firstHardwareSprite, sharedShape, sharedSubroutine);
            return;
        }

        var useDeduplicatedPath = !asset.UsesContiguousArithmeticTiles;
        var runtimeFrame = operation.Frame is not SdkByteExpression.Constant;

        var cursor = SharedRuntimeIndexedFieldCursor(operation.X, operation.Y, operation.Frame, operation.FlipX, operation.FlipY);
        if (cursor is { } sharedCursor)
        {
            context.Expressions.EmitRuntimeMemberIndexToX(sharedCursor.BaseName, sharedCursor.Index);
            context.Expressions.HoldIndexInX(sharedCursor.BaseName, sharedCursor.Index);
        }

        fullWordSpriteX = fullWordX;
        fullWordSpriteY = fullWordY;
        try
        {
            if (asset.HasFrameLocalComposition)
            {
                EmitFrameLocalSpriteDraw(
                    operation,
                    asset,
                    physicalPaletteSlot,
                    firstHardwareSprite,
                    reservationPieceCount);
                return;
            }

            // A runtime frame past the last writes the draw's sprites hidden, as a frame-local draw and the
            // Z80-family draw do (#2005); a constant one was refused by its plan. The sprite's tiles follow the
            // reserved ones (NesVideoProgram.FirstSpriteTile), so it has fewer than 256 frames.
            string? pastLastLabel = null;
            if (runtimeFrame)
            {
                context.Expressions.EmitExpressionToA(operation.Frame);
                pastLastLabel = EmitJumpIfFramePastLast(asset);
            }

            if (useDeduplicatedPath)
            {
                var pagedChrPages = patterns.BankPages(operation.SpriteId);
                var pagedChrTableNeeded = pagedChrPages is not null && !AllEqual(pagedChrPages);
                var staticFrameIndex = operation.Frame is SdkByteExpression.Constant constantFrame
                    ? constantFrame.Value
                    : asset.FrameCount == 1 ? 0 : (int?)null;
                var needsRuntimeTable = staticFrameIndex is null && (AssetNeedsAnyRuntimeTable(asset) || pagedChrTableNeeded);
                if (needsRuntimeTable)
                {
                    builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
                }

                var staticFlipX = StaticFlip(operation.FlipX);
                var staticFlipY = StaticFlip(operation.FlipY);
                var hasRuntimeDrawFlip = staticFlipX is null || staticFlipY is null;
                var stagedFlipMask = false;
                if (needsRuntimeTable && hasRuntimeDrawFlip && AssetNeedsAnyFlipTable(asset))
                {
                    EmitStageRuntimeDrawFlipMask(operation.FlipX, operation.FlipY);
                    stagedFlipMask = true;
                }

                var constantY = EmitPrepareSpriteY(operation.Y, operation.FlipY, asset, asset.Pieces);

                if (staticFrameIndex is { } frameIndex)
                {
                    if (pagedChrPages is not null)
                    {
                        builder.LoadAImmediate(pagedChrPages[frameIndex]);
                        builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
                    }

                    for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
                    {
                        var piece = asset.Pieces[pieceIndex];
                        var framePiece = asset.Frames[frameIndex].Pieces[pieceIndex];
                        var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + pieceIndex) * 4);
                        EmitSpriteDrawY(constantY, operation.FlipY, asset, piece, oamAddress);
                        builder.LoadAImmediate(framePiece.TileOffset);
                        EmitStoreOamByte((ushort)(oamAddress + 1));
                        EmitSpriteDrawAttributes(
                            operation.FlipX,
                            operation.FlipY,
                            physicalPaletteSlot + framePiece.PaletteSlotOffset,
                            (ushort)(oamAddress + 2),
                            framePiece.TileFlip);
                        EmitSpriteDrawX(operation.X, operation.FlipX, asset, piece, (ushort)(oamAddress + 3));
                    }
                }
                else
                {
                    // Pass 1: emit positions and constant-across-frames tiles/flips while the index HoldIndexInX
                    // holds stays live in X across every piece.
                    var pieceTables = new (string? TileTable, string? FlipTable)[asset.Pieces.Count];
                    for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
                    {
                        var piece = asset.Pieces[pieceIndex];
                        var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + pieceIndex) * 4);
                        EmitSpriteDrawY(constantY, operation.FlipY, asset, piece, oamAddress);

                        var tiles = PieceTileBytes(asset, pieceIndex);
                        string? tileTable = null;
                        if (AllEqual(tiles))
                        {
                            builder.LoadAImmediate(tiles[0]);
                            EmitStoreOamByte((ushort)(oamAddress + 1));
                        }
                        else
                        {
                            tileTable = RegisterSpriteByteTable(tiles);
                        }

                        var flips = PieceFlipBytes(asset, pieceIndex);
                        string? flipTable = null;
                        if (AllEqual(flips))
                        {
                            EmitSpriteDrawAttributes(
                                operation.FlipX,
                                operation.FlipY,
                                physicalPaletteSlot + piece.PaletteSlotOffset,
                                (ushort)(oamAddress + 2),
                                asset.Frames[0].Pieces[pieceIndex].TileFlip);
                        }
                        else
                        {
                            flipTable = RegisterSpriteByteTable(flips);
                        }

                        pieceTables[pieceIndex] = (tileTable, flipTable);
                        EmitSpriteDrawX(operation.X, operation.FlipX, asset, piece, (ushort)(oamAddress + 3));
                    }

                    if (pagedChrPages is not null && !pagedChrTableNeeded)
                    {
                        builder.LoadAImmediate(pagedChrPages[0]);
                        builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
                    }

                    // Pass 2: load ByteScratch into X (banded) or Y (non-banded) once for the whole sprite
                    // and emit all table-driven tile and flip writes without per-piece register reloads or branches.
                    if (needsRuntimeTable)
                    {
                        if (bandIndexedByY)
                        {
                            context.Expressions.ReleaseIndexInX();
                            builder.LoadXZeroPage(NesLoweringMemory.Runtime.ByteScratch);
                        }
                        else
                        {
                            builder.LoadYZeroPage(NesLoweringMemory.Runtime.ByteScratch);
                        }

                        if (pagedChrTableNeeded)
                        {
                            EmitLoadPreloadedSpriteByteTable(RegisterSpriteByteTable(pagedChrPages!));
                            builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
                        }

                        var constFlipBits = (staticFlipX == true ? 0x40 : 0) | (staticFlipY == true ? 0x80 : 0);
                        for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
                        {
                            var (tileTable, flipTable) = pieceTables[pieceIndex];
                            if (tileTable is null && flipTable is null)
                            {
                                continue;
                            }

                            var piece = asset.Pieces[pieceIndex];
                            var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + pieceIndex) * 4);
                            if (tileTable is not null)
                            {
                                EmitLoadPreloadedSpriteByteTable(tileTable);
                                EmitStoreOamByte((ushort)(oamAddress + 1));
                            }

                            if (flipTable is not null)
                            {
                                EmitLoadPreloadedSpriteByteTable(flipTable);
                                var piecePalette = physicalPaletteSlot + piece.PaletteSlotOffset;
                                if (stagedFlipMask)
                                {
                                    builder.XorAbsolute(Operands.FlipX);
                                    if (piecePalette != 0)
                                    {
                                        builder.OrImmediate(piecePalette);
                                    }
                                }
                                else
                                {
                                    var attrs = piecePalette | constFlipBits;
                                    if (attrs != 0)
                                    {
                                        builder.XorImmediate(attrs);
                                    }
                                }

                                EmitStoreOamByte((ushort)(oamAddress + 2));
                            }
                        }
                    }
                }
            }
            else
            {
                var cacheDynamicTileBase = runtimeFrame && asset.Pieces.Count > 1;
                if (cacheDynamicTileBase)
                {
                    EmitSpriteTileBaseFromA(asset);
                }

                var constantY = EmitPrepareSpriteY(operation.Y, operation.FlipY, asset, asset.Pieces);

                for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
                {
                    var piece = asset.Pieces[pieceIndex];
                    var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + pieceIndex) * 4);

                    EmitSpriteDrawY(constantY, operation.FlipY, asset, piece, oamAddress);

                    EmitSpriteTile(operation.Frame, asset, piece.TileOffset, cacheDynamicTileBase);
                    EmitStoreOamByte((ushort)(oamAddress + 1));

                    EmitSpriteDrawAttributes(
                        operation.FlipX,
                        operation.FlipY,
                        physicalPaletteSlot + piece.PaletteSlotOffset,
                        (ushort)(oamAddress + 2));

                    EmitSpriteDrawX(operation.X, operation.FlipX, asset, piece, (ushort)(oamAddress + 3));
                }
            }

            if (pastLastLabel is not null)
            {
                var endLabel = builder.CreateLabel("sprite_frame_end");
                builder.JumpAbsolute(endLabel);
                builder.Label(pastLastLabel);
                EmitHiddenSpriteSlots(firstHardwareSprite, reservationPieceCount);
                builder.Label(endLabel);
            }
        }
        finally
        {
            fullWordSpriteX = false;
            fullWordSpriteY = false;
            context.Expressions.ReleaseIndexInX();
        }

        // Shadow OAM is published once by the next frame boundary. Keeping draw calls as
        // RAM-only updates preserves complete logical ordering without visible-scanline DMA.
    }

    private void EmitFrameLocalSpriteDraw(
        SpriteDraw operation,
        NesCompiledSpriteAsset asset,
        int physicalPaletteSlot,
        int firstHardwareSprite,
        int reservationPieceCount)
    {
        if (operation.Frame is SdkByteExpression.Constant constantFrame)
        {
            EmitFrameLocalSpriteFrame(
                operation,
                asset,
                constantFrame.Value,
                asset.Frames[constantFrame.Value].Pieces,
                physicalPaletteSlot,
                firstHardwareSprite,
                reservationPieceCount);
            return;
        }

        var yStaged = operation.Y is not SdkWordExpression.Constant;
        if (yStaged)
        {
            EmitStageSpriteY(operation.Y);
        }

        var endLabel = builder.CreateLabel("sprite_frame_end");
        for (var frameIndex = 0; frameIndex < asset.Frames.Count; frameIndex++)
        {
            var drawFrameLabel = builder.CreateLabel("sprite_frame_draw");
            var nextFrameLabel = builder.CreateLabel("sprite_frame_next");
            context.Expressions.EmitExpressionToA(operation.Frame);
            builder.CompareImmediate(frameIndex);
            builder.BranchRelative(0xF0, drawFrameLabel);
            builder.JumpAbsolute(nextFrameLabel);
            builder.Label(drawFrameLabel);
            EmitFrameLocalSpriteFrame(
                operation,
                asset,
                frameIndex,
                asset.Frames[frameIndex].Pieces,
                physicalPaletteSlot,
                firstHardwareSprite,
                reservationPieceCount,
                yStaged);
            builder.JumpAbsolute(endLabel);
            builder.Label(nextFrameLabel);
        }

        EmitHiddenSpriteSlots(firstHardwareSprite, reservationPieceCount);
        builder.Label(endLabel);
    }

    private void EmitFrameLocalSpriteFrame(
        SpriteDraw operation,
        NesCompiledSpriteAsset asset,
        int frameIndex,
        IReadOnlyList<NesMetaspritePiece> pieces,
        int physicalPaletteSlot,
        int firstHardwareSprite,
        int reservationPieceCount,
        bool yStaged = false)
    {
        if (patterns.BankPages(operation.SpriteId) is { } pagedChrPages)
        {
            builder.LoadAImmediate(pagedChrPages[frameIndex]);
            builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
        }

        var constantY = EmitPrepareSpriteY(operation.Y, operation.FlipY, asset, pieces, yStaged);
        for (var pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
        {
            var piece = pieces[pieceIndex];
            var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + pieceIndex) * 4);
            EmitSpriteDrawY(constantY, operation.FlipY, asset, piece, oamAddress);
            builder.LoadAImmediate(piece.TileOffset);
            EmitStoreOamByte((ushort)(oamAddress + 1));
            EmitSpriteDrawAttributes(
                operation.FlipX,
                operation.FlipY,
                physicalPaletteSlot + piece.PaletteSlotOffset,
                (ushort)(oamAddress + 2),
                piece.TileFlip);
            EmitSpriteDrawX(operation.X, operation.FlipX, asset, piece, (ushort)(oamAddress + 3));
        }

        EmitHiddenSpriteSlots(firstHardwareSprite + pieces.Count, reservationPieceCount - pieces.Count);
    }

    private void EmitHiddenSpriteSlots(int firstHardwareSprite, int count)
    {
        for (var slot = 0; slot < count; slot++)
        {
            var oamAddress = (ushort)(NesLoweringMemory.Sprite.OamShadow + (firstHardwareSprite + slot) * 4);
            builder.LoadAImmediate(0xFF);
            EmitStoreOamByte(oamAddress);
        }
    }

    private void EmitSharedDrawLogicalSpriteCall(
        SpriteDraw operation,
        int firstHardwareSprite,
        SharedDrawLogicalSpriteShape shape,
        string subroutine)
    {
        var cursor = SharedRuntimeIndexedFieldCursor(operation.X, operation.Y, operation.Frame, operation.FlipX);
        if (cursor is { } sharedCursor)
        {
            context.Expressions.EmitRuntimeMemberIndexToX(sharedCursor.BaseName, sharedCursor.Index);
            context.Expressions.HoldIndexInX(sharedCursor.BaseName, sharedCursor.Index);
        }

        try
        {
            context.Expressions.EmitWordExpressionToA(operation.X, highByte: false);
            builder.StoreAAbsolute(Operands.X);
            if (shape.FullWordCoordinates)
            {
                context.Expressions.EmitWordExpressionToA(operation.X, highByte: true);
                builder.StoreAAbsolute(SpriteXHigh);
            }
            context.Expressions.EmitWordExpressionToA(operation.Y, highByte: false);
            builder.StoreAAbsolute(Operands.Y);
            if (shape.FullWordCoordinates)
            {
                context.Expressions.EmitWordExpressionToA(operation.Y, highByte: true);
                builder.StoreAAbsolute(SpriteYHigh);
            }
            if (shape.Frame.Kind is SharedByteOperandKind.Runtime)
            {
                context.Expressions.EmitExpressionToA(operation.Frame);
                builder.StoreAAbsolute(Operands.Frame);
            }

            if (shape.FlipX.Kind is SharedByteOperandKind.Runtime && operation.FlipX is { } flipX)
            {
                context.Expressions.EmitExpressionToA(flipX);
                builder.StoreAAbsolute(Operands.FlipX);
            }
        }
        finally
        {
            context.Expressions.ReleaseIndexInX();
        }

        builder.LoadXImmediate(firstHardwareSprite * 4);
        builder.CallSubroutine(subroutine);
        referencedSharedDrawLogicalSpriteSubroutines.Add(shape);
    }

    internal void EmitRoutines()
    {
        foreach (var pair in sharedDrawLogicalSpriteSubroutines.OrderBy(pair => pair.Value, StringComparer.Ordinal))
        {
            if (referencedSharedDrawLogicalSpriteSubroutines.Contains(pair.Key))
            {
                EmitSharedDrawLogicalSpriteSubroutine(pair.Key, pair.Value);
            }
        }

        if (spriteByteTables.Count > 0)
        {
            builder.BeginOwner("nes_sprite_tile_tables");
            foreach (var (label, bytes) in spriteByteTables)
            {
                builder.Label(label);
                foreach (var b in bytes)
                {
                    builder.Emit(b);
                }
            }

            builder.BeginOwner(BuildReportOwners.Runtime);
        }
    }

    private void EmitSharedDrawLogicalSpriteSubroutine(SharedDrawLogicalSpriteShape shape, string subroutine)
    {
        var asset = patterns.Assets[shape.SpriteId];
        var useDeduplicatedPath = !asset.UsesContiguousArithmeticTiles;
        var cacheDynamicTileBase = !useDeduplicatedPath && shape.Frame.Kind is SharedByteOperandKind.Runtime && asset.Pieces.Count > 1;
        builder.Label(subroutine);
        context.Video.RecordSharedSubroutineLabel(subroutine);

        // A runtime frame past the last writes the draw's sprites hidden (#2005).
        string? pastLastLabel = null;
        if (shape.Frame.Kind is SharedByteOperandKind.Runtime)
        {
            builder.LoadAAbsolute(Operands.Frame);
            pastLastLabel = EmitJumpIfFramePastLast(asset);
        }

        if (useDeduplicatedPath)
        {
            var pagedChrPages = patterns.BankPages(shape.SpriteId);
            var pagedChrTableNeeded = pagedChrPages is not null && !AllEqual(pagedChrPages);
            var staticFrameIndex = shape.Frame.Kind is SharedByteOperandKind.Constant
                ? shape.Frame.Constant
                : asset.FrameCount == 1 ? 0 : (int?)null;
            var keepFrameInY = staticFrameIndex is null && (AssetNeedsAnyRuntimeTable(asset) || pagedChrTableNeeded);
            if (keepFrameInY)
            {
                builder.TransferAToY();
            }

            using (keepFrameInY ? builder.KeepY($"the shared draw of NES sprite '{asset.Name}'") : null)
            {
                if (pagedChrPages is not null)
                {
                    if (staticFrameIndex is { } fixedFrame)
                    {
                        builder.LoadAImmediate(pagedChrPages[fixedFrame]);
                    }
                    else if (!pagedChrTableNeeded)
                    {
                        builder.LoadAImmediate(pagedChrPages[0]);
                    }
                    else
                    {
                        builder.LdaAbsoluteY(RegisterSpriteByteTable(pagedChrPages));
                    }

                    builder.StoreAAbsolute(NesLoweringMemory.Banking.Mmc3R0Shadow);
                }

                EmitBumpSpriteYOffScanlineZero(DistinctYOffsets(asset.Pieces), shape.FullWordCoordinates);

                for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
                {
                    var piece = asset.Pieces[pieceIndex];
                    var oamOffset = pieceIndex * 4;
                    EmitStagedSpriteDrawY(
                        piece.YOffset,
                        shape.FullWordCoordinates,
                        () => EmitSharedStoreOamByte(oamOffset),
                        () => builder.LoadAAbsoluteX(checked((ushort)(NesLoweringMemory.Sprite.OamShadow + oamOffset))));

                    if (staticFrameIndex is { } frameIndex)
                    {
                        var framePiece = asset.Frames[frameIndex].Pieces[pieceIndex];
                        builder.LoadAImmediate(framePiece.TileOffset);
                        EmitSharedStoreOamByte(oamOffset + 1);
                        EmitSharedSpriteDrawAttributes(
                            shape.FlipX,
                            shape.PhysicalPaletteSlot + framePiece.PaletteSlotOffset,
                            oamOffset + 2,
                            framePiece.TileFlip);
                    }
                    else
                    {
                        var tiles = PieceTileBytes(asset, pieceIndex);
                        if (AllEqual(tiles))
                        {
                            builder.LoadAImmediate(tiles[0]);
                        }
                        else
                        {
                            builder.LdaAbsoluteY(RegisterSpriteByteTable(tiles));
                        }

                        EmitSharedStoreOamByte(oamOffset + 1);

                        var flips = PieceFlipBytes(asset, pieceIndex);
                        if (AllEqual(flips))
                        {
                            EmitSharedSpriteDrawAttributes(
                                shape.FlipX,
                                shape.PhysicalPaletteSlot + piece.PaletteSlotOffset,
                                oamOffset + 2,
                                asset.Frames[0].Pieces[pieceIndex].TileFlip);
                        }
                        else
                        {
                            EmitSharedSpriteDrawAttributesWithTable(
                                shape.FlipX,
                                shape.PhysicalPaletteSlot + piece.PaletteSlotOffset,
                                oamOffset + 2,
                                RegisterSpriteByteTable(flips));
                        }
                    }

                    EmitSharedSpriteDrawX(shape.FlipX, asset, piece, oamOffset + 3, shape.FullWordCoordinates);
                }
            }
        }
        else
        {
            if (cacheDynamicTileBase)
            {
                EmitSharedSpriteTileBaseFromA(asset);
            }

            EmitBumpSpriteYOffScanlineZero(DistinctYOffsets(asset.Pieces), shape.FullWordCoordinates);

            for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
            {
                var piece = asset.Pieces[pieceIndex];
                var oamOffset = pieceIndex * 4;
                EmitStagedSpriteDrawY(
                    piece.YOffset,
                    shape.FullWordCoordinates,
                    () => EmitSharedStoreOamByte(oamOffset),
                    () => builder.LoadAAbsoluteX(checked((ushort)(NesLoweringMemory.Sprite.OamShadow + oamOffset))));
                EmitSharedSpriteTile(shape.Frame, asset, piece.TileOffset, cacheDynamicTileBase);
                EmitSharedStoreOamByte(oamOffset + 1);
                EmitSharedSpriteDrawAttributes(
                    shape.FlipX,
                    shape.PhysicalPaletteSlot + piece.PaletteSlotOffset,
                    oamOffset + 2);
                EmitSharedSpriteDrawX(shape.FlipX, asset, piece, oamOffset + 3, shape.FullWordCoordinates);
            }
        }

        builder.Return();
        if (pastLastLabel is not null)
        {
            builder.Label(pastLastLabel);
            builder.LoadAImmediate(0xFF);
            for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
            {
                EmitSharedStoreOamByte(pieceIndex * 4);
            }

            builder.Return();
        }
    }

    // Staged Y in the draw operands' Y (and SpriteYHigh when fullWordCoordinates), already shifted off physical
    // scanline 0 by EmitBumpSpriteYOffScanlineZero: adds the piece offset less 1 (the PPU renders on OAM Y + 1)
    // and less BottomOverscanInset(), and hides the piece when off-screen or in the HUD rows.
    private void EmitStagedSpriteDrawY(int offset, bool fullWordCoordinates, Action storeOam, Action loadOam)
    {
        var totalOffset = offset - 1 - BottomOverscanInset();
        builder.LoadAAbsolute(Operands.Y);
        EmitAddSignedImmediate(totalOffset);
        storeOam();
        if (!fullWordCoordinates)
        {
            EmitHidePieceCarriedOffScreen(totalOffset, storeOam, PlayfieldOamYLimit);
            return;
        }

        var hideLabel = builder.CreateLabel("piece_y_hide");
        var endLabel = builder.CreateLabel("piece_y_end");
        builder.LoadAAbsolute(SpriteYHigh);
        if (totalOffset > 0) builder.AddImmediate(0);
        else if (totalOffset < 0) builder.SubtractImmediate(0);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xD0, hideLabel); // BNE hideLabel
        loadOam();
        builder.CompareImmediate(PlayfieldOamYLimit);
        builder.BranchRelative(0x90, endLabel); // BCC endLabel
        builder.Label(hideLabel);
        builder.LoadAImmediate(255);
        storeOam();
        builder.Label(endLabel);
    }

    private static int[] DistinctYOffsets(IReadOnlyList<NesMetaspritePiece> pieces) =>
        pieces.Select(piece => piece.YOffset).Distinct().Order().ToArray();

    private static int[] DistinctFlippedYOffsets(NesCompiledSpriteAsset asset, IReadOnlyList<NesMetaspritePiece> pieces) =>
        pieces.Select(piece => asset.LogicalHeight - 8 - piece.YOffset).Distinct().Order().ToArray();

    // Y coordinates that place at least one piece of the drawn frame on physical scanline 0
    // (y + offset - BottomOverscanInset() == 0), where the NES PPU cannot render sprites (OAM Y would be -1).
    private int[] ScanlineZeroTriggerYs(IReadOnlyList<int> distinctOffsets, bool fullWord)
    {
        var inset = BottomOverscanInset();
        return distinctOffsets
            .Select(offset => inset - offset)
            .Where(trigger => fullWord || trigger is >= 0 and <= byte.MaxValue)
            .Distinct()
            .Order()
            .ToArray();
    }

    // Because SpriteCellGrid slices every frame on an 8-pixel grid, distinct piece offsets differ by multiples of 8
    // (and PlayfieldRows * 8 and BottomOverscanInset() are multiples of 8), so shifting the draw by +1 when a piece
    // lands on physical scanline 0 places that piece at OAM Y = 0 (scanlines 1..8) and keeps all lower pieces
    // contiguous without overlapping scanline 8 or resurrecting hidden pieces above the screen (#2364).
    private void EmitBumpSpriteYOffScanlineZero(IReadOnlyList<int> distinctOffsets, bool fullWord)
    {
        var triggers = ScanlineZeroTriggerYs(distinctOffsets, fullWord);
        if (triggers.Length == 0)
        {
            return;
        }

        var doneLabel = builder.CreateLabel("sprite_y_top_done");
        if (!fullWord)
        {
            EmitBumpByteSpriteYForTriggers(triggers, doneLabel);
            builder.Label(doneLabel);
            return;
        }

        var groups = triggers
            .GroupBy(trigger => (trigger >> 8) & 0xFF)
            .OrderBy(group => group.Key)
            .Select(group => (High: group.Key, Lows: group.Select(trigger => trigger & 0xFF).Order().ToArray()))
            .ToArray();
        builder.LoadAAbsolute(SpriteYHigh);
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var (high, lows) = groups[groupIndex];
            var isLastGroup = groupIndex == groups.Length - 1;
            var nextGroupLabel = isLastGroup ? doneLabel : builder.CreateLabel("sprite_y_top_next_high");
            if (groupIndex > 0 || high != 0)
            {
                builder.CompareImmediate(high);
            }

            builder.BranchRelative(0xD0, nextGroupLabel); // BNE
            EmitBumpByteSpriteYForTriggers(lows, doneLabel);
            if (lows.Contains(0xFF))
            {
                builder.BranchRelative(0xD0, doneLabel); // BNE: no carry unless low byte wrapped 0xFF -> 0x00
                builder.IncrementAbsolute(SpriteYHigh);
            }

            if (!isLastGroup)
            {
                builder.JumpAbsolute(doneLabel);
                builder.Label(nextGroupLabel);
            }
        }

        builder.Label(doneLabel);
    }

    private void EmitBumpByteSpriteYForTriggers(int[] triggers, string doneLabel)
    {
        var bumpLabel = triggers.Length > 1 ? builder.CreateLabel("sprite_y_top_bump") : null;
        builder.LoadAAbsolute(Operands.Y);
        for (var i = 0; i < triggers.Length; i++)
        {
            var isLast = i == triggers.Length - 1;
            if (i > 0 || triggers[i] != 0)
            {
                builder.CompareImmediate(triggers[i]);
            }

            builder.BranchRelative(isLast ? (byte)0xD0 : (byte)0xF0, isLast ? doneLabel : bumpLabel!);
        }

        if (bumpLabel is not null)
        {
            builder.Label(bumpLabel);
        }

        builder.IncrementAbsolute(Operands.Y);
    }

    // Static orientation of a flip operand: false when omitted or constant 0, true when constant non-zero,
    // null when decided at run time.
    private static bool? StaticFlip(SdkByteExpression? flip) => flip switch
    {
        null => false,
        SdkByteExpression.Constant constant => constant.Value != 0,
        _ => null,
    };

    private void EmitStageSpriteY(SdkWordExpression yExpression)
    {
        context.Expressions.EmitWordExpressionToA(yExpression, highByte: false);
        builder.StoreAAbsolute(Operands.Y);
        if (fullWordSpriteY)
        {
            context.Expressions.EmitWordExpressionToA(yExpression, highByte: true);
            builder.StoreAAbsolute(SpriteYHigh);
        }
    }

    // Prepares Y once per inline draw: folds a constant Y at compile time (returning its normal and FlipY values),
    // or stages a variable Y into the draw operands' Y (and SpriteYHigh for word Y) and shifts it off physical line 0.
    private (int Normal, int Flipped)? EmitPrepareSpriteY(
        SdkWordExpression yExpression,
        SdkByteExpression? flipYExpression,
        NesCompiledSpriteAsset asset,
        IReadOnlyList<NesMetaspritePiece> pieces,
        bool yStaged = false)
    {
        if (pieces.Count == 0)
        {
            return null;
        }

        var flipY = StaticFlip(flipYExpression);
        var normalOffsets = DistinctYOffsets(pieces);
        var flippedOffsets = flipY == false ? normalOffsets : DistinctFlippedYOffsets(asset, pieces);

        if (yExpression is SdkWordExpression.Constant constant)
        {
            var normalTriggers = ScanlineZeroTriggerYs(normalOffsets, fullWord: true);
            var flippedTriggers = ScanlineZeroTriggerYs(flippedOffsets, fullWord: true);
            var normalY = normalTriggers.Contains(constant.Value) ? constant.Value + 1 : constant.Value;
            var flippedY = flippedTriggers.Contains(constant.Value) ? constant.Value + 1 : constant.Value;
            return (normalY, flippedY);
        }

        if (!yStaged)
        {
            EmitStageSpriteY(yExpression);
        }

        if (flipY == false)
        {
            EmitBumpSpriteYOffScanlineZero(normalOffsets, fullWordSpriteY);
        }
        else if (flipY == true)
        {
            EmitBumpSpriteYOffScanlineZero(flippedOffsets, fullWordSpriteY);
        }
        else
        {
            var normalTriggers = ScanlineZeroTriggerYs(normalOffsets, fullWordSpriteY);
            var flippedTriggers = ScanlineZeroTriggerYs(flippedOffsets, fullWordSpriteY);
            if (normalTriggers.SequenceEqual(flippedTriggers))
            {
                EmitBumpSpriteYOffScanlineZero(normalOffsets, fullWordSpriteY);
            }
            else
            {
                var normalLabel = builder.CreateLabel("sprite_y_top_normal");
                var endLabel = builder.CreateLabel("sprite_y_top_flip_end");
                context.Expressions.EmitExpressionToA(flipYExpression!);
                builder.CompareImmediate(0);
                builder.BranchRelative(0xF0, normalLabel); // BEQ normalLabel
                EmitBumpSpriteYOffScanlineZero(flippedOffsets, fullWordSpriteY);
                builder.JumpAbsolute(endLabel);
                builder.Label(normalLabel);
                EmitBumpSpriteYOffScanlineZero(normalOffsets, fullWordSpriteY);
                builder.Label(endLabel);
            }
        }

        return null;
    }

    // A = the frame: jumps to the label it returns when the frame is past the sprite's last, and keeps A otherwise.
    private string EmitJumpIfFramePastLast(NesCompiledSpriteAsset asset)
    {
        var inRangeLabel = builder.CreateLabel("sprite_frame_in_range");
        var pastLastLabel = builder.CreateLabel("sprite_frame_past_last");
        builder.CompareImmediate(asset.FrameCount);
        builder.BranchRelative(0x90, inRangeLabel); // BCC
        builder.JumpAbsolute(pastLastLabel);
        builder.Label(inRangeLabel);
        return pastLastLabel;
    }

    // A = the frame: keeps its first tile in the frame scratch.
    private void EmitSharedSpriteTileBaseFromA(NesCompiledSpriteAsset asset)
    {
        EmitMultiplyAByConstant(asset.TilesPerFrame);
        EmitAddSignedImmediate(asset.FirstTile);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
    }

    private void EmitSharedSpriteTile(
        SharedByteOperandShape frame,
        NesCompiledSpriteAsset asset,
        int pieceTileOffset,
        bool cachedDynamicTileBase)
    {
        if (frame.Kind is SharedByteOperandKind.Constant)
        {
            builder.LoadAImmediate(asset.FirstTile + frame.Constant * asset.TilesPerFrame + pieceTileOffset);
            return;
        }

        if (cachedDynamicTileBase)
        {
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
            EmitAddSignedImmediate(pieceTileOffset);
            return;
        }

        builder.LoadAAbsolute(Operands.Frame);
        EmitMultiplyAByConstant(asset.TilesPerFrame);
        EmitAddSignedImmediate(asset.FirstTile + pieceTileOffset);
    }

    private void EmitSharedSpriteDrawX(
        SharedByteOperandShape flipX,
        NesCompiledSpriteAsset asset,
        NesMetaspritePiece piece,
        int oamOffset,
        bool fullWordCoordinates)
    {
        var normalOffset = piece.XOffset;
        var flippedOffset = asset.LogicalWidth - 8 - piece.XOffset;
        if (flipX.Kind is SharedByteOperandKind.None ||
            flipX is { Kind: SharedByteOperandKind.Constant, Constant: 0 } ||
            normalOffset == flippedOffset)
        {
            EmitSharedSpriteDrawXAtOffset(normalOffset, oamOffset, fullWordCoordinates);
            return;
        }

        if (flipX.Kind is SharedByteOperandKind.Constant)
        {
            EmitSharedSpriteDrawXAtOffset(flippedOffset, oamOffset, fullWordCoordinates);
            return;
        }

        var normalLabel = builder.CreateLabel("shared_sprite_x_normal");
        var endLabel = builder.CreateLabel("shared_sprite_x_end");
        builder.LoadAAbsolute(Operands.FlipX);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, normalLabel);
        EmitSharedSpriteDrawXAtOffset(flippedOffset, oamOffset, fullWordCoordinates);
        builder.JumpAbsolute(endLabel);
        builder.Label(normalLabel);
        EmitSharedSpriteDrawXAtOffset(normalOffset, oamOffset, fullWordCoordinates);
        builder.Label(endLabel);
    }

    private void EmitSharedSpriteDrawXAtOffset(int offset, int oamOffset, bool fullWordCoordinates)
    {
        builder.LoadAAbsolute(Operands.X);
        EmitAddSignedImmediate(offset);
        EmitSharedStoreOamByte(oamOffset);
        if (!fullWordCoordinates)
        {
            EmitHidePieceCarriedOffScreen(offset, () => EmitSharedStoreOamByte(oamOffset - 3));
            return;
        }

        var endLabel = builder.CreateLabel("shared_piece_x_end");
        builder.LoadAAbsolute(SpriteXHigh);
        if (offset > 0) builder.AddImmediate(0);
        else if (offset < 0) builder.SubtractImmediate(0);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, endLabel);
        builder.LoadAImmediate(255);
        EmitSharedStoreOamByte(oamOffset - 3);
        builder.Label(endLabel);
    }

    private void EmitSharedSpriteDrawAttributes(
        SharedByteOperandShape flipX,
        int paletteSlot,
        int oamOffset,
        SpriteTransform tileFlip = SpriteTransform.None)
    {
        var baseAttrs = paletteSlot | OamFlipBits(tileFlip);
        if (flipX.Kind is SharedByteOperandKind.None ||
            flipX is { Kind: SharedByteOperandKind.Constant, Constant: 0 })
        {
            builder.LoadAImmediate(baseAttrs);
            EmitSharedStoreOamByte(oamOffset);
            return;
        }

        if (flipX.Kind is SharedByteOperandKind.Constant)
        {
            builder.LoadAImmediate(baseAttrs ^ 0x40);
            EmitSharedStoreOamByte(oamOffset);
            return;
        }

        var noFlipLabel = builder.CreateLabel("shared_sprite_flags_no_flip");
        var storeLabel = builder.CreateLabel("shared_sprite_flags_store");
        builder.LoadAAbsolute(Operands.FlipX);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, noFlipLabel);
        builder.LoadAImmediate(baseAttrs ^ 0x40);
        builder.JumpAbsolute(storeLabel);
        builder.Label(noFlipLabel);
        builder.LoadAImmediate(baseAttrs);
        builder.Label(storeLabel);
        EmitSharedStoreOamByte(oamOffset);
    }

    private void EmitSharedSpriteDrawAttributesWithTable(
        SharedByteOperandShape flipX,
        int paletteSlot,
        int oamOffset,
        string flipTableLabel)
    {
        void EmitLeaf(int attrs)
        {
            builder.LdaAbsoluteY(flipTableLabel);
            if (attrs != 0)
            {
                builder.XorImmediate(attrs);
            }

            EmitSharedStoreOamByte(oamOffset);
        }

        if (flipX.Kind is SharedByteOperandKind.None ||
            flipX is { Kind: SharedByteOperandKind.Constant, Constant: 0 })
        {
            EmitLeaf(paletteSlot);
            return;
        }

        if (flipX.Kind is SharedByteOperandKind.Constant)
        {
            EmitLeaf(paletteSlot | 0x40);
            return;
        }

        var noFlipLabel = builder.CreateLabel("shared_sprite_flags_no_flip");
        var storeLabel = builder.CreateLabel("shared_sprite_flags_store");
        builder.LoadAAbsolute(Operands.FlipX);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, noFlipLabel);
        EmitLeaf(paletteSlot | 0x40);
        builder.JumpAbsolute(storeLabel);
        builder.Label(noFlipLabel);
        EmitLeaf(paletteSlot);
        builder.Label(storeLabel);
    }

    private void EmitSharedStoreOamByte(int oamOffset) =>
        builder.StoreAAbsoluteX(checked((ushort)(NesLoweringMemory.Sprite.OamShadow + oamOffset)));

    private static RuntimeIndexedFieldCursor? SharedRuntimeIndexedFieldCursor(params object?[] expressions)
    {
        var fields = expressions
            .Select(e => e switch {
                SdkByteExpression.Variable bv => bv.Location.RuntimeAccess,
                SdkWordExpression.Variable wv => wv.Location.RuntimeAccess,
                _ => null
            })
            .OfType<SdkStorageLocation.RuntimeIndexedField>()
            .ToArray();
        if (fields.Length < 2)
        {
            return null;
        }

        var first = fields[0];
        return fields.All(field => field.BaseName == first.BaseName && field.Index == first.Index)
            ? new RuntimeIndexedFieldCursor(first.BaseName, first.Index)
            : null;
    }

    private void EmitSpriteDrawY(
        (int Normal, int Flipped)? constantY,
        SdkByteExpression? flipYExpression,
        NesCompiledSpriteAsset asset,
        NesMetaspritePiece piece,
        ushort oamAddress)
    {
        var normalOffset = piece.YOffset;
        var flippedOffset = asset.LogicalHeight - 8 - piece.YOffset;
        var flipY = StaticFlip(flipYExpression);
        if (flipY == false)
        {
            EmitPieceSpriteDrawY(constantY?.Normal, normalOffset, oamAddress);
            return;
        }

        if (flipY == true)
        {
            EmitPieceSpriteDrawY(constantY?.Flipped, flippedOffset, oamAddress);
            return;
        }

        if (constantY is { } cy)
        {
            var clampedNormal = ClampConstantPieceOamY(cy.Normal, normalOffset);
            var clampedFlipped = ClampConstantPieceOamY(cy.Flipped, flippedOffset);
            if (clampedNormal == clampedFlipped)
            {
                builder.LoadAImmediate(clampedNormal);
                EmitStoreOamByte(oamAddress);
                return;
            }
        }
        else if (normalOffset == flippedOffset)
        {
            EmitStagedSpriteDrawY(normalOffset, fullWordSpriteY, () => EmitStoreOamByte(oamAddress), () => EmitLoadOamByte(oamAddress));
            return;
        }

        var normalLabel = builder.CreateLabel("sprite_y_normal");
        var endLabel = builder.CreateLabel("sprite_y_end");
        context.Expressions.EmitExpressionToA(flipYExpression!);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, normalLabel); // BEQ normalLabel
        EmitPieceSpriteDrawY(constantY?.Flipped, flippedOffset, oamAddress);
        builder.JumpAbsolute(endLabel);
        builder.Label(normalLabel);
        EmitPieceSpriteDrawY(constantY?.Normal, normalOffset, oamAddress);
        builder.Label(endLabel);
    }

    private void EmitPieceSpriteDrawY(int? constantY, int offset, ushort oamAddress)
    {
        if (constantY is { } y)
        {
            builder.LoadAImmediate(ClampConstantPieceOamY(y, offset));
            EmitStoreOamByte(oamAddress);
            return;
        }

        EmitStagedSpriteDrawY(offset, fullWordSpriteY, () => EmitStoreOamByte(oamAddress), () => EmitLoadOamByte(oamAddress));
    }

    private int ClampConstantPieceOamY(int effectiveY, int offset)
    {
        var oamY = effectiveY + offset - 1 - BottomOverscanInset();
        return oamY >= 0 && oamY < PlayfieldOamYLimit ? oamY : 255;
    }

    // A = the frame: keeps its first tile in the frame scratch.
    private void EmitSpriteTileBaseFromA(NesCompiledSpriteAsset asset)
    {
        EmitMultiplyAByConstant(asset.TilesPerFrame);
        EmitAddSignedImmediate(asset.FirstTile);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
    }

    private void EmitSpriteTile(
        SdkByteExpression frameExpression,
        NesCompiledSpriteAsset asset,
        int pieceTileOffset,
        bool cachedDynamicTileBase)
    {
        if (frameExpression is SdkByteExpression.Constant constant)
        {
            builder.LoadAImmediate(asset.FirstTile + constant.Value * asset.TilesPerFrame + pieceTileOffset);
            return;
        }

        if (cachedDynamicTileBase)
        {
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
            EmitAddSignedImmediate(pieceTileOffset);
            return;
        }

        context.Expressions.EmitExpressionToA(frameExpression);
        EmitMultiplyAByConstant(asset.TilesPerFrame);
        EmitAddSignedImmediate(asset.FirstTile + pieceTileOffset);
    }

    private void EmitSpriteDrawX(
        SdkWordExpression xExpression,
        SdkByteExpression? flipXExpression,
        NesCompiledSpriteAsset asset,
        NesMetaspritePiece piece,
        ushort oamAddress)
    {
        var normalOffset = piece.XOffset;
        var flippedOffset = asset.LogicalWidth - 8 - piece.XOffset;
        if (flipXExpression is null || normalOffset == flippedOffset)
        {
            EmitSpriteDrawXAtOffset(xExpression, normalOffset, oamAddress);
            return;
        }

        var normalLabel = builder.CreateLabel("sprite_x_normal");
        var endLabel = builder.CreateLabel("sprite_x_end");

        context.Expressions.EmitExpressionToA(flipXExpression);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, normalLabel); // BEQ normalLabel

        EmitSpriteDrawXAtOffset(xExpression, flippedOffset, oamAddress);
        builder.JumpAbsolute(endLabel);

        builder.Label(normalLabel);
        EmitSpriteDrawXAtOffset(xExpression, normalOffset, oamAddress);
        builder.Label(endLabel);
    }

    private void EmitSpriteDrawXAtOffset(SdkWordExpression xExpression, int offset, ushort oamAddress)
    {
        if (!fullWordSpriteX && xExpression is not SdkWordExpression.Constant)
        {
            context.Expressions.EmitWordExpressionToA(xExpression, highByte: false);
            EmitAddSignedImmediate(offset);
            EmitStoreOamByte(oamAddress);
            EmitHidePieceCarriedOffScreen(offset, () => EmitStoreOamByte((ushort)(oamAddress - 3)));
            return;
        }

        var okLabel = builder.CreateLabel("piece_x_ok");

        switch (xExpression)
        {
            case SdkWordExpression.Constant c:
                int x = c.Value + offset;
                if (x >= 0 && x < 256)
                {
                    builder.LoadAImmediate((byte)x);
                    EmitStoreOamByte(oamAddress);
                }
                else
                {
                    builder.LoadAImmediate(255);
                    EmitStoreOamByte((ushort)(oamAddress - 3));
                }
                break;
            case SdkWordExpression.Variable v:
                context.Expressions.EmitWordExpressionToA(v, highByte: true);
                builder.StoreAAbsolute(SpriteXHigh);
                context.Expressions.EmitWordExpressionToA(v, highByte: false);
                EmitAddSignedImmediate(offset);
                EmitStoreOamByte(oamAddress);

                builder.LoadAAbsolute(SpriteXHigh);
                if (offset > 0) builder.AddImmediate(0);
                else if (offset < 0) builder.SubtractImmediate(0);

                builder.CompareImmediate(0);
                builder.BranchRelative(0xF0, okLabel); // BEQ okLabel

                builder.LoadAImmediate(255);
                EmitStoreOamByte((ushort)(oamAddress - 3));

                builder.Label(okLabel);
                break;
        }
    }

    private void EmitSpriteDrawAttributes(
        SdkByteExpression? flipXExpression,
        SdkByteExpression? flipYExpression,
        int paletteSlot,
        ushort oamAddress,
        SpriteTransform tileFlip = SpriteTransform.None)
    {
        var baseAttrs = paletteSlot | OamFlipBits(tileFlip);
        var flipX = StaticFlip(flipXExpression);
        if (flipX == false)
        {
            EmitSpriteDrawAttributesForFlipY(flipYExpression, baseAttrs, oamAddress);
            return;
        }

        if (flipX == true)
        {
            EmitSpriteDrawAttributesForFlipY(flipYExpression, baseAttrs ^ 0x40, oamAddress);
            return;
        }

        var noFlipLabel = builder.CreateLabel("sprite_flags_no_flip");
        var storeLabel = builder.CreateLabel("sprite_flags_store");

        context.Expressions.EmitExpressionToA(flipXExpression!);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, noFlipLabel); // BEQ noFlipLabel

        EmitSpriteDrawAttributesForFlipY(flipYExpression, baseAttrs ^ 0x40, oamAddress);
        builder.JumpAbsolute(storeLabel);

        builder.Label(noFlipLabel);
        EmitSpriteDrawAttributesForFlipY(flipYExpression, baseAttrs, oamAddress);

        builder.Label(storeLabel);
    }

    private void EmitSpriteDrawAttributesForFlipY(
        SdkByteExpression? flipYExpression,
        int attributes,
        ushort oamAddress)
    {
        var flipY = StaticFlip(flipYExpression);
        if (flipY == false)
        {
            builder.LoadAImmediate(attributes);
            EmitStoreOamByte(oamAddress);
            return;
        }

        if (flipY == true)
        {
            builder.LoadAImmediate(attributes ^ 0x80);
            EmitStoreOamByte(oamAddress);
            return;
        }

        var noFlipLabel = builder.CreateLabel("sprite_flags_no_flip_y");
        var endLabel = builder.CreateLabel("sprite_flags_end_y");
        context.Expressions.EmitExpressionToA(flipYExpression!);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xF0, noFlipLabel);
        builder.LoadAImmediate(attributes ^ 0x80);
        EmitStoreOamByte(oamAddress);
        builder.JumpAbsolute(endLabel);
        builder.Label(noFlipLabel);
        builder.LoadAImmediate(attributes);
        EmitStoreOamByte(oamAddress);
        builder.Label(endLabel);
    }

    // Computes the draw's runtime flip mask ((flipX ? 0x40 : 0) | (flipY ? 0x80 : 0)) once into
    // the draw operands' FlipX before Pass 1, while the index HoldIndexInX holds is live in X.
    private void EmitStageRuntimeDrawFlipMask(SdkByteExpression? flipXExpression, SdkByteExpression? flipYExpression)
    {
        var flipX = StaticFlip(flipXExpression);
        var flipY = StaticFlip(flipYExpression);
        var staticBits = (flipX == true ? 0x40 : 0) | (flipY == true ? 0x80 : 0);
        builder.LoadAImmediate(staticBits);
        builder.StoreAAbsolute(Operands.FlipX);
        if (flipX is null)
        {
            var skipXLabel = builder.CreateLabel("sprite_mask_skip_x");
            context.Expressions.EmitExpressionToA(flipXExpression!);
            builder.CompareImmediate(0);
            builder.BranchRelative(0xF0, skipXLabel);
            builder.LoadAImmediate(staticBits | 0x40);
            builder.StoreAAbsolute(Operands.FlipX);
            builder.Label(skipXLabel);
        }

        if (flipY is null)
        {
            var skipYLabel = builder.CreateLabel("sprite_mask_skip_y");
            context.Expressions.EmitExpressionToA(flipYExpression!);
            builder.CompareImmediate(0);
            builder.BranchRelative(0xF0, skipYLabel);
            builder.LoadAAbsolute(Operands.FlipX);
            builder.OrImmediate(0x80);
            builder.StoreAAbsolute(Operands.FlipX);
            builder.Label(skipYLabel);
        }
    }

    private void EmitLoadPreloadedSpriteByteTable(string label)
    {
        if (bandIndexedByY)
        {
            builder.LdaAbsoluteX(label);
            return;
        }

        builder.LdaAbsoluteY(label);
    }

    private static bool AssetNeedsAnyFlipTable(NesCompiledSpriteAsset asset)
    {
        if (asset.FrameCount <= 1)
        {
            return false;
        }

        for (var pieceIndex = 0; pieceIndex < asset.Pieces.Count; pieceIndex++)
        {
            if (!AllEqual(PieceFlipBytes(asset, pieceIndex)))
            {
                return true;
            }
        }

        return false;
    }

    private string RegisterSpriteByteTable(byte[] bytes)
    {
        foreach (var (existingLabel, existingBytes) in spriteByteTables)
        {
            if (existingBytes.AsSpan().SequenceEqual(bytes))
            {
                return existingLabel;
            }
        }

        var label = $"nes_sprite_tbl_{spriteByteTables.Count}";
        spriteByteTables.Add((label, bytes));
        return label;
    }

    private static int OamFlipBits(SpriteTransform flip) =>
        (flip.HasFlag(SpriteTransform.FlipX) ? 0x40 : 0) | (flip.HasFlag(SpriteTransform.FlipY) ? 0x80 : 0);

    private static byte[] PieceTileBytes(NesCompiledSpriteAsset asset, int pieceIndex)
    {
        var bytes = new byte[asset.FrameCount];
        for (var f = 0; f < asset.FrameCount; f++)
        {
            bytes[f] = checked((byte)asset.Frames[f].Pieces[pieceIndex].TileOffset);
        }

        return bytes;
    }

    private static byte[] PieceFlipBytes(NesCompiledSpriteAsset asset, int pieceIndex)
    {
        var bytes = new byte[asset.FrameCount];
        for (var f = 0; f < asset.FrameCount; f++)
        {
            bytes[f] = checked((byte)OamFlipBits(asset.Frames[f].Pieces[pieceIndex].TileFlip));
        }

        return bytes;
    }

    private static bool AllEqual(byte[] bytes)
    {
        for (var i = 1; i < bytes.Length; i++)
        {
            if (bytes[i] != bytes[0])
            {
                return false;
            }
        }

        return true;
    }

    private static bool AssetNeedsAnyRuntimeTable(NesCompiledSpriteAsset asset)
    {
        for (var p = 0; p < asset.Pieces.Count; p++)
        {
            if (!AllEqual(PieceTileBytes(asset, p)) || !AllEqual(PieceFlipBytes(asset, p)))
            {
                return true;
            }
        }

        return false;
    }

    // A banded draw stores at the piece's address in its first band, indexed by the pass's band.
    private void EmitStoreOamByte(ushort shadowAddress)
    {
        if (bandIndexedByY)
        {
            builder.StoreAAbsoluteY(shadowAddress);
            return;
        }

        builder.StoreAAbsolute(shadowAddress);
    }

    private void EmitLoadOamByte(ushort shadowAddress)
    {
        if (bandIndexedByY)
        {
            builder.LoadAAbsoluteY(shadowAddress);
            return;
        }

        builder.LoadAAbsolute(shadowAddress);
    }

    private void EmitMultiplyAByConstant(int factor)
    {
        if (factor == 1)
        {
            return;
        }

        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
        builder.LoadAImmediate(0);
        for (var i = 0; i < factor; i++)
        {
            builder.ClearCarry();
            builder.AddZeroPage(NesLoweringMemory.Runtime.ByteScratch);
        }
    }

    // A *= factor (1..255) with shifts and adds from the factor's highest bit down, keeping the low byte.
    private void EmitShiftAddMultiplyAByConstant(int factor)
    {
        if (factor == 1)
        {
            return;
        }

        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
        for (var bit = 6; bit >= 0; bit--)
        {
            if (factor >> (bit + 1) == 0)
            {
                continue;
            }

            builder.ShiftLeftA();
            if (((factor >> bit) & 1) != 0)
            {
                builder.ClearCarry();
                builder.AddZeroPage(NesLoweringMemory.Runtime.ByteScratch);
            }
        }
    }

    // A runtime byte coordinate plus a piece's offset: hides the piece (Y 255) when the add carried past 255 or
    // borrowed below 0, and when an exclusive upper bound below the PPU's own limit (239) is given (PlayfieldOamYLimit
    // under a HUD, #3394), also when the resulting OAM value reaches or passes it. The carry is the one the offset's
    // ADC or SBC left; STA preserves both A and carry.
    private void EmitHidePieceCarriedOffScreen(int offset, Action storeY, int? limit = null)
    {
        var checkLimit = limit < NesTarget.Capabilities.ScreenPixels.Height - 1;
        if (offset == 0 && !checkLimit)
        {
            return;
        }

        var onScreen = builder.CreateLabel("piece_on_screen");
        if (!checkLimit)
        {
            builder.BranchRelative(offset > 0 ? (byte)0x90 : (byte)0xB0, onScreen); // BCC / BCS onScreen
        }
        else
        {
            var hide = offset != 0 ? builder.CreateLabel("piece_hide") : null;
            if (hide is not null)
            {
                builder.BranchRelative(offset > 0 ? (byte)0xB0 : (byte)0x90, hide); // BCS / BCC hide
            }

            builder.CompareImmediate(limit!.Value);
            builder.BranchRelative(0x90, onScreen); // BCC onScreen
            if (hide is not null)
            {
                builder.Label(hide);
            }
        }

        builder.LoadAImmediate(255);
        storeY();
        builder.Label(onScreen);
    }

    private void EmitAddSignedImmediate(int offset)
    {
        if (offset == 0)
        {
            return;
        }

        if (offset is < -255 or > 255)
        {
            throw new InternalCompilerError($"An offset of {offset} reached the one-byte add; its caller keeps it within -255..255.");
        }

        if (offset > 0)
        {
            builder.ClearCarry();
            builder.AddImmediate(offset);
            return;
        }

        builder.SetCarry();
        builder.SubtractImmediate(-offset);
    }

    private readonly record struct RuntimeIndexedFieldCursor(string BaseName, SdkByteExpression Index);

    private readonly record struct SharedDrawLogicalSpriteShape(
        string SpriteId,
        int PhysicalPaletteSlot,
        SpriteTransform StaticTransform,
        SharedByteOperandShape Frame,
        SharedByteOperandShape FlipX,
        bool FullWordCoordinates);

    private IReadOnlyDictionary<SharedDrawLogicalSpriteShape, string> CreateSharedDrawLogicalSpriteSubroutines()
    {
        var shapes = draws
            .Where(operation => operation.FlipY is null)
            .Select(SharedDrawLogicalSpriteShapeFor)
            .ToArray();
        var repeated = shapes
            .GroupBy(shape => shape)
            .Where(group =>
                group.Count() > 1 &&
                patterns.Assets.TryGetValue(group.Key.SpriteId, out var spriteAsset) &&
                !spriteAsset.HasFrameLocalComposition &&
                spriteAsset.Pieces.Count > 1)
            .Select(group => group.Key)
            .ToHashSet();
        var result = new Dictionary<SharedDrawLogicalSpriteShape, string>();
        foreach (var shape in shapes)
        {
            if (repeated.Contains(shape) && !result.ContainsKey(shape))
            {
                result.Add(shape, $"{SharedDrawLogicalSpriteSubroutinePrefix}_{result.Count}");
            }
        }

        return result;
    }

    private SharedDrawLogicalSpriteShape SharedDrawLogicalSpriteShapeFor(
        SpriteDraw operation) =>
        new(
            operation.SpriteId,
            sprites.PaletteSlots(operation.SpriteId, operation.PaletteSlot)[0],
            operation.StaticTransform,
            SharedByteOperandShape.From(operation.Frame),
            SharedByteOperandShape.From(operation.FlipX),
            operation.FullWordCoordinates);
}
