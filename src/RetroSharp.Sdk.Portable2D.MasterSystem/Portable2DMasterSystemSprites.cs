namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

/// <summary>
/// Portable2D's logical sprites on the Master System and Game Gear (#4839): the draws, Sprite.Width and the animation
/// clips, over the shared placement and clipping of pieces (#1725) and the sprite table's period (#4516), which the
/// draws fill in the compacted shadow of the sprite attribute table (SAT) the frame end uploads in VBlank.
/// </summary>
/// <remarks>
/// Every draw site reserves the hardware sprites of its widest frame at compile time; at run time each pass that runs
/// takes as many entries of the shadow and writes them, each piece clipped against the screen unless the whole frame
/// is on screen, and the rest hidden. The shadow's Y bytes are adjacent from the start of a page and a Y above the
/// visible lines hides a sprite. The VDP draws a sprite on the line after its Y, shows the lower rows of one starting
/// up to 7 lines above the screen, as its Y wraps to $F8-$FE, hides pieces starting at or below the playfield's bottom
/// (Viewport.Height, #3394), and has no negative X, so a piece past the left edge is hidden whole. On the Game Gear
/// the position first moves into the LCD window of the VDP's image, so pieces that leave the window's other edges are
/// drawn outside it, unseen, or hidden as on the Master System. Every frame end uploads any queued paged sprite tiles
/// and the entries taken, ends the list after them and gives them back, so a sprite shows only on frames that draw it
/// and a draw that does not run costs the frame end nothing. Boot starts the first period, and a scene's commit ends
/// one, dropping the draws made before it.
/// </remarks>
internal sealed class Portable2DMasterSystemSprites(
    MasterSystemLoweringContext context,
    Portable2DMasterSystemRam ram,
    Portable2DMasterSystemSpriteEffects effects,
    Sdk2DCallReader calls,
    SdkFrameBoundaryPlan frame,
    Portable2DMasterSystemCamera camera,
    MasterSystemVideoImage video) : IZ80FamilySpritePiecePrimitives, ISdkSpriteEmitter
{
    private const int TileSize = 8;

    private Z80FamilySpritePieces? pieces;
    private Portable2DMasterSystemPagedSprites? paged;
    private SpritePlacementPlan? placement;

    private Portable2DMasterSystemSpritePatterns Patterns => video.ObjectPatterns;

    // The hardware sprites of each draw, after those the target reserves, planned once for the whole program (#4563).
    private SpritePlacementPlan Placement => placement ??= Patterns.PlanPlacement();

    private Portable2DMasterSystemRam.SpriteTableBlock TableState => ram.SpriteTable.Required();

    private Portable2DMasterSystemRam.SpriteDrawBlock Draw => ram.SpriteDraw.Required();

    /// <summary>The sprites paged through a double buffer of tiles in VBlank (#4587).</summary>
    internal Portable2DMasterSystemPagedSprites Paged => paged ??= new(context, ram, Patterns);

    // The frames of every sprite the program draws, in each orientation it draws them, in the assets' order; a sprite
    // a draw may show with Flash or Glow also has its copy in the effects' colors (#4637).
    private Z80FamilySpritePieces Pieces => pieces ??= new(this, PieceSprites());

    /// <summary>The program draws logical sprites, whose routines lead the fixed region.</summary>
    internal bool DrawsSprites => frame.DrawsLogicalSprites;

    public void EmitDraw(FunctionCall call)
    {
        var draw = calls.ReadDraw(call);
        Pieces.EmitDraw(draw, Placement.ForDraw(draw.Site), Patterns.Residency.GuardFor(draw.Site));
    }

    public void EmitWidth(string assetSymbol) =>
        Z80FamilySpritePieces.EmitWidth(this, Patterns.SpriteTarget.Asset(Patterns.LogicalWidths, assetSymbol));

    public void EmitAnimationFrame(string clipSymbol, ExpressionSyntax tick) =>
        Z80FamilySpriteAnimation.EmitFrame(this, SpriteAnimationClip.Find(Patterns.AnimationClips, clipSymbol), tick);

    public void EmitAnimationAdvance(string clipSymbol, ExpressionSyntax tick) =>
        Z80FamilySpriteAnimation.EmitAdvance(this, SpriteAnimationClip.Find(Patterns.AnimationClips, clipSymbol), tick);

    /// <summary>The end of the sprites' period, in a program that draws sprites.</summary>
    internal static void EmitPeriodEnd(MasterSystemLoweringContext context, SdkFrameBoundaryPlan frame)
    {
        if (frame.DrawsLogicalSprites)
        {
            context.Builder.Call(Z80FamilySpriteTable.PeriodEndLabel);
        }
    }

    /// <summary>The draw routines with the frames they read, the paged sprites' routines and the frame end.</summary>
    internal void EmitRoutines()
    {
        Pieces.EmitRoutinesAndData();
        Paged.EmitRoutinesAndTables();
        EmitFrameEnd();
    }

    // The frame end the frame waits call in VBlank, where any write rate is safe: any queued paged sprite tiles, the
    // sprite attribute table, and the end of the sprites' period, which gives the entries back to the next frame's
    // draws. Where raw sprite_entry_set writes coexist, the period's end first hides the entries the draws left
    // ([Cursor..PublishedEnd)) and the whole 64-entry shadow goes, as on the Game Boy; otherwise only the entries up
    // to the cursor go, and the period's end follows.
    private void EmitFrameEnd()
    {
        var hardware = context.Hardware;
        Builder.Label(hardware.SpriteFrameEndLabel);
        // Leave room for concurrent writes beside the SAT and any mandatory edges.
        var shared = frame.Does(SdkFrameBoundaryJob.TilemapWrites)
            || frame.Does(SdkFrameBoundaryJob.TileAnimation)
            || frame.Does(SdkFrameBoundaryJob.TileChangeDrain);
        Paged.EmitVBlankUpload(camera.PendingNameTableEdges, shared);
        if (frame.WritesSpriteEntries)
        {
            Builder.Call(Z80FamilySpriteTable.PeriodEndLabel);
            hardware.EmitFullSpriteTableUpload();
            Builder.Return();
        }
        else
        {
            hardware.EmitSpriteTableUpload(Table.Cursor);
        }

        new Z80FamilySpriteTable(this).EmitPeriodEndRoutine(Paged.ClearClaims);
    }

    private IReadOnlyList<Z80FamilySprite> PieceSprites()
    {
        var patterns = Patterns;
        var assetsBySymbol = patterns.Assets.ToDictionary(asset => asset.Symbol, StringComparer.Ordinal);
        return patterns.Assets
            .Where(asset => patterns.DrawnOrientations.ContainsKey(asset.Symbol))
            .Select(asset => PieceSprite(asset, patterns.DrawnOrientations[asset.Symbol], Paged.IsPaged(asset.Symbol)) with
            {
                Recolored = patterns.Effects.Copies.GetValueOrDefault(asset.Symbol) is { } copy
                    ? PieceSprite(assetsBySymbol[copy], patterns.DrawnOrientations[asset.Symbol], isPaged: false)
                    : null,
            })
            .ToArray();
    }

    // A piece carries its tile; a paged asset's draws select their frame from the double buffer instead of a table.
    private static Z80FamilySprite PieceSprite(MasterSystemSpriteAsset asset, SpriteOrientations orientations, bool isPaged) => new(
        asset.Symbol,
        asset.Name,
        orientations,
        orientations.Flips.ToDictionary(
            flip => flip,
            flip => (IReadOnlyList<Z80FamilySpriteFrame>)asset.FramesFor(flip).Select(frame => new Z80FamilySpriteFrame(
                frame.Pieces.Select(piece => new Z80FamilySpritePiece(
                    piece.XOffset,
                    piece.YOffset,
                    [(byte)piece.TileOffset])).ToArray())).ToArray()),
        EmitFrameTable: !isPaged);

    public IZ80FamilyCodeBuilder Builder => context.Builder;

    public ushort FirstY => MasterSystemLoweringMemory.Sprites.YTableStart;

    public int YStride => 1;

    public byte HiddenY => context.Hardware.HiddenSpriteY;

    public int HardwareSprites => MasterSystemLoweringMemory.Sprites.HardwareSpriteCount;

    // The HUD drawn with sprites keeps the first entries (#3241).
    public int FirstEntry => Patterns.SpriteTarget.Reserved.Count;

    public Z80FamilySpriteTableLayout Table => new(
        TableState.Cursor,
        TableState.Mark,
        ram.SpritePasses.Required().PassMarks,
        ram.SpritePasses.Required().PassEntries,
        PublishedEnd: frame.WritesSpriteEntries ? TableState.PublishedEnd : null);

    public Z80FamilySpriteDrawLayout Layout => new(
        Draw.XLow,
        Draw.YLow,
        Draw.PieceX);

    public Z80FamilySpriteAxis X => new(context.Hardware.Profile.WindowX, 0, byte.MaxValue);

    public Z80FamilySpriteAxis Y => new(
        context.Hardware.Profile.WindowY - 1,
        -(TileSize - 1) - 1,
        context.Hardware.Profile.WindowY + (camera.PlayfieldRows * TileSize) - 2);

    public int PayloadBytes => 1;

    public ushort? ActiveWorldAddress => video.ActivatesWorlds
        ? ram.WorldActivation?.ActiveWorld
            ?? throw new InternalCompilerError("Master System multi-scene sprite lowering requires the reserved active map index address.")
        : null;

    public byte WorldRuntimeId(string sceneSymbol) =>
        checked((byte)video.ActivatedWorlds.Single(scene => scene.Symbol == sceneSymbol).Id);

    public void EmitByteExpressionToA(SdkByteExpression expression) => context.Expressions.EmitByteExpressionToA(expression);

    public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) => context.Expressions.EmitWordExpressionToA(expression, highByte);

    public bool TrySourceConstant(ExpressionSyntax expression, out int value) => context.Expressions.TrySourceConstant(expression, out value);

    public void EmitSourceExpressionToA(ExpressionSyntax expression) => context.Expressions.EmitSourceExpressionToA(expression);

    // The Master System's draws do not reuse the operands' indexed address.
    public void EmitWithIndexedAddressReuse(string baseName, string indexName, Action emit) => emit();

    public void PushTemporaryDe() => context.Expressions.PushTemporaryDe();

    public void PopTemporaryDe() => context.Expressions.PopTemporaryDe();

    public void EmitBeforeOperands(SpriteDraw draw) => effects.EmitBeforeOperands(draw);

    public ushort? RecoloredFlag(SpriteDraw draw) => effects.RecoloredFlag(draw);

    public void EmitBeforeDraw(SpriteDraw draw, int firstSprite, int stride)
    {
    }

    public bool TryEmitPagedFrame(
        SpriteDraw draw,
        Z80FamilySprite sprite,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch,
        Func<Z80FamilySprite, SpriteTransform, string> frameTableLabel) =>
        Paged.TryEmitFrame(draw, emitFlipBranch);

    public void EmitAfterDraw(SpriteDraw draw) => Paged.EmitAfterDraw(draw);

    private const string OnScreenLoadedLabel = $"{Z80FamilySpritePieces.DrawLabel}_on_screen_loaded";
    private const string OnScreenDoneLabel = $"{Z80FamilySpritePieces.DrawLabel}_on_screen_done";

    // Z80 register-resident draw body for unsigned-offset sprites on Master System and Game Gear (#4787,
    // ADR 0016 D3.2). Uses Z80-only instructions forbidden in SM83-shared Z80Family (EXX, EX AF,AF', LDI,
    // LD DE,(nn)) and the split page-aligned SAT shadow tables ($C100 Y, $C140 X/pattern) to keep coordinates,
    // tile base, and shadow pointers in registers across the piece loops.
    // Both interrupt handlers (IM 1 at $0038 and NMI at $0066 in MasterSystemRomBuilder) save/restore
    // only AF and never touch BC, DE, HL, AF', or the alternate register set. Every exit path executes
    // an even number of EXX instructions so the main register bank is always active on return.
    public bool TryEmitUnsignedDrawBody(string label, string spareHideLabel)
    {
        ValidateShadowAndAxisInvariants();

        var shadowPage = MasterSystemLoweringMemory.Sprites.ShadowPage;
        var xpLowStart = (byte)(MasterSystemLoweringMemory.Sprites.XPatternTableStart & 0xFF);

        var clippedFromB0 = $"{label}_clipped_b0";
        var clippedFromB1 = $"{label}_clipped_b1";
        var highNonZero = $"{label}_high_nonzero";
        var yClippedFromB0 = $"{label}_y_clipped_b0";
        var yClippedReady = $"{label}_y_clipped_ready";
        var yClipYReady = $"{label}_y_clip_y_ready";
        var yClipLoop = $"{label}_y_clip_loop";
        var yClipCarry = $"{label}_y_clip_carry";
        var yClipSpan = $"{label}_y_clip_span";
        var yClipHideDecE = $"{label}_y_clip_hide_dec_e";
        var yClipHide = $"{label}_y_clip_hide";
        var allHidden = $"{label}_all_hidden";
        var xNotNeg = $"{label}_x_not_neg";
        var generalY = $"{label}_general_y";
        var xClipReady = $"{label}_x_clip_ready";
        var xClipLoop = $"{label}_x_clip_loop";
        var xClipCarry = $"{label}_x_clip_carry";
        var xClipShow = $"{label}_x_clip_show";
        var xClipHideDecC = $"{label}_x_clip_hide_dec_c";
        var xClipHide = $"{label}_x_clip_hide";
        var yNotPos = $"{label}_y_not_pos";
        var clippedLoop = $"{label}_clipped_loop";
        var xCarry = $"{label}_x_carry";
        var xOk = $"{label}_x_ok";
        var yCarry = $"{label}_y_carry";
        var yCheckSpan = $"{label}_y_check_span";
        var clippedDone = $"{label}_clipped_done";
        var hideXDecH = $"{label}_hide_x_dec_h";
        var hideX = $"{label}_hide_x";
        var hideYDecB = $"{label}_hide_y_dec_b";
        var hideY = $"{label}_hide_y";

        // 1. Piece count & spare sprites (Bank 0: B = firstEntry, C = reserved >= 1, DE = frame).
        Builder.Emit(0xEB); // EX DE,HL: HL = frame
        Builder.LoadAFromHl(); // LD A,(HL): piece count
        Builder.OrAFromA();
        Builder.JumpAbsolute(0xCA, spareHideLabel); // JP Z: 0 pieces -> hide all C reserved entries from B
        Builder.Emit(0x57); // LD D,A: piece count (1..64)
        Builder.LoadAFromC();
        Builder.Emit(0x92); // SUB D: spare count (sets Z iff spare == 0)
        Builder.Emit(0x08); // EX AF,AF': preserve spare count and Z flag in AF'

        // 2. Load X and Y words once into Bank 1 (HL' = X, DE' = Y) and check XHigh | YHigh == 0.
        // Unsigned piece offsets with X.Shift >= 0 and Y.Shift >= 0 always have xFirst == 0 and yFirst == 0,
        // so checking XLow < xRange (frame+2) and YLow < yRange (frame+4) is exact.
        Builder.Emit(0xD9); // EXX -> Bank 1
        Builder.LoadHlAbsolute(Draw.XLow);
        Builder.LoadDeAbsolute(Draw.YLow);
        Builder.LoadAFromH();
        Builder.Emit(0xB2); // OR D
        Builder.JumpRelative(0x20, highNonZero); // JR NZ -> XHigh != 0 or YHigh != 0

        Builder.LoadAFromL();
        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL = frame)
        Builder.IncrementHl();
        Builder.IncrementHl();    // HL -> xRange (frame+2)
        Builder.Emit(0xBE);       // CP (HL): xRange
        Builder.JumpAbsolute(0xD2, clippedFromB0); // JP NC -> X >= xRange: general clipped
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.LoadAFromE();
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.IncrementHl();
        Builder.IncrementHl();    // HL -> yRange (frame+4)
        Builder.Emit(0xBE);       // CP (HL): yRange
        Builder.JumpRelative(0x30, yClippedFromB0); // JR NC -> X on-screen, Y >= yRange: Y-only clipped
        Builder.IncrementHl();    // HL = firstPiece (Bank 0); L' = XLow, E' = YLow (Bank 1)

        // 3. On-screen register piece loop (zero-jump fallthrough from bounds check; also entered from
        // sprite_draw_signed via TryEmitSignedOnScreenPieces).
        EmitOnScreenBody(label, spareHideLabel);

        // 4. Y-only-clipped register loop (X is guaranteed on-screen; AF' preserves spare + Z).
        // Bank 0: HL = piecePtr, DE = xpPtr, B = count (DJNZ), C = $FF (when !Paged.HasAssets).
        // Bank 1: HL' = yPtr, D' = shifted Y_low, E' = shifted Y_high (0 or $FF), B' = baseX, C' = DrawTileBase (when paged).
        Builder.Label(yClippedFromB0);
        Builder.IncrementHl();    // HL = frame+5 = firstPiece
        Builder.JumpRelative(0x18, yClippedReady);

        Builder.Label(highNonZero);
        Builder.LoadAFromH();
        Builder.OrAFromA();
        Builder.JumpAbsolute(0xC2, clippedFromB1); // JP NZ -> XHigh != 0: general clipped
        Builder.LoadAFromL();
        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL = frame)
        Builder.IncrementHl();
        Builder.IncrementHl();    // HL -> xRange (frame+2)
        Builder.Emit(0xBE);       // CP (HL): xRange
        Builder.JumpAbsolute(0xD2, clippedFromB0); // JP NC -> X >= xRange: general clipped
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.IncrementHl();    // HL = frame+5 = firstPiece (falls straight into yClippedReady)

        Builder.Label(yClippedReady);
        Builder.Emit(0xD9);       // EXX -> Bank 1 (L' = XLow, DE' = Y)
        Builder.Emit(0x4D);       // LD C,L: preserve XLow
        Builder.Emit(0xEB);       // EX DE,HL: HL' = Y
        EmitShiftAndRejectAxis(Y, loadPairOpcode: 0x11, addHlPairOpcode: 0x19, yClipYReady, allHidden);

        Builder.Emit(0x55, 0x5C); // LD D,L; LD E,H: D' = shifted Y_low, E' = shifted Y_high
        Builder.LoadAFromC();     // A = XLow
        EmitAddBiasToA(X.Bias);
        Builder.LoadBFromA();     // B' = baseX
        if (Paged.HasAssets)
        {
            Builder.LoadA(ram.PagedSprites.Required().DrawTileBase);
            Builder.LoadCFromA(); // C' = DrawTileBase
        }

        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL = firstPiece, B = firstEntry, D = pieces)
        EmitInitShadowPointersAndCount(initLdiCounter: !Paged.HasAssets);
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.LoadLFromA();
        Builder.LoadHImmediate(shadowPage); // HL' = yPtr
        Builder.Emit(0xD9);       // EXX -> Bank 0

        Builder.Label(yClipLoop);
        Builder.IncrementHl();    // HL -> yOff
        Builder.LoadAFromHl();    // A = yOff
        Builder.Emit(0xD9);       // EXX -> Bank 1
        EmitClipPieceAxis(Y, addLowOpcode: 0x82, incHighOpcode: 0x1C, decHighOpcode: 0x1D, yClipCarry, yClipSpan, yClipHide);
        Builder.StoreHlA();       // LD (HL),A: store Y
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.LoadAFromB();     // A = baseX
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.DecrementHl();    // HL -> xOff
        Builder.AddAFromHl();     // baseX + xOff
        Builder.Emit(0x12);       // LD (DE),A: store X
        Builder.Emit(0x1C);       // INC E: xpPtr -> tile
        Builder.IncrementHl();    // HL -> yOff
        Builder.IncrementHl();    // HL -> tile
        EmitStorePieceTile(pagedAddRegOpcode: 0x81); // ADD A,C' when paged, LDI when static
        Builder.DecrementBJumpIfNotZero(yClipLoop); // DJNZ yClipLoop
        Builder.JumpAbsolute(OnScreenDoneLabel);

        EmitClipPieceAxisCarry(incHighOpcode: 0x1C, decHighOpcode: 0x1D, yClipCarry, yClipSpan, yClipHideDecE);

        Builder.Label(yClipHideDecE);
        Builder.Emit(0x1D);       // DEC E: restore Y_high
        Builder.Label(yClipHide);
        Builder.Emit(0x36, HiddenY); // LD (HL),HiddenY
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL points to yOff)
        Builder.IncrementHl();    // HL -> tile
        Builder.IncrementHl();    // HL -> next piece xOff
        Builder.Emit(0x1C, 0x1C); // INC E; INC E: advance xpPtr past X and tile
        Builder.DecrementBJumpIfNotZero(yClipLoop); // DJNZ yClipLoop
        Builder.JumpAbsolute(OnScreenDoneLabel);

        // 5. General clipped path: normalize Bank 0 HL to frame+2 (&xRange), shift X (HL') and Y (DE')
        // in registers, and reject completely off-screen draws.
        Builder.Label(clippedFromB1);
        Builder.Emit(0xD9); // EXX -> Bank 0 (HL = frame)
        Builder.IncrementHl();
        Builder.IncrementHl(); // HL = frame+2 (&xRange)
        Builder.Label(clippedFromB0);
        Builder.Emit(0xD9); // EXX -> Bank 1

        EmitShiftAndRejectAxis(X, loadPairOpcode: 0x01, addHlPairOpcode: 0x09, spanOkLabel: null, allHidden);
        // When X_high == $FF (A == 0 after INC A), reject sprites completely off the left edge using xRange (frame+2):
        // on SMS (X.Shift == 0), xRange = min(256 - maxX, 255); on GG (X.Shift > 0), xRange + (X.Shift - 1) = 255 - maxX.
        Builder.OrAFromA();
        Builder.JumpRelative(0x20, xNotNeg); // JR NZ (X_high == $00)
        Builder.Emit(0xD9);                  // EXX -> Bank 0 (HL = frame+2 = &xRange)
        Builder.LoadAFromHl();
        Builder.Emit(0xD9);                  // EXX -> Bank 1
        if (X.Shift != 0)
        {
            Builder.OrAFromA();
            Builder.JumpRelative(0x28, xNotNeg); // JR Z: xRange == 0 (maxX too large to bound from xRange)
            Builder.AddAImmediate(X.Shift - 1);
        }

        Builder.LoadBFromA();
        Builder.LoadAFromL();
        Builder.CompareB();                  // Carry set iff X_low < threshold => shifted X + maxX < 0
        Builder.JumpAbsolute(0xDA, allHidden); // JP C, allHidden
        Builder.Label(xNotNeg);

        // When Y is completely on-screen (YHigh == 0 and YLow < yRange), use the X-only-clipped register loop
        // (common during horizontal camera scrolling) without shifting or word-clipping Y per piece.
        Builder.LoadAFromD();
        Builder.OrAFromA();
        Builder.JumpRelative(0x20, generalY); // JR NZ: YHigh != 0 -> general 2D clipped
        Builder.LoadAFromE();
        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL = frame+2)
        Builder.IncrementHl();
        Builder.IncrementHl();    // HL = frame+4 (&yRange)
        Builder.Emit(0xBE);       // CP (HL): yRange
        Builder.JumpAbsolute(0xDA, xClipReady); // JP C: Y on-screen -> X-only clipped
        Builder.DecrementHl();
        Builder.DecrementHl();    // restore HL = frame+2 for general clipped
        Builder.Emit(0xD9);       // EXX -> Bank 1

        Builder.Label(generalY);
        Builder.Emit(0xEB); // EX DE,HL: HL' = Y, DE' = shifted X
        EmitShiftAndRejectAxis(Y, loadPairOpcode: 0x01, addHlPairOpcode: 0x09, yNotPos, allHidden);

        // Bank 1: BC' = shifted Y (B' = Y_high, C' = Y_low), HL' = shifted X (H' = X_high, L' = X_low).
        Builder.Emit(0x44, 0x4D); // LD B,H; LD C,L
        Builder.Emit(0xEB);       // EX DE,HL

        // Bank 0: spill spare from AF' onto the stack (clippedLoop uses EX AF,AF' for piece X),
        // advance HL from frame+2 to firstPiece (frame+5) and pass to Bank 1's DE' via stack,
        // and initialize shadow pointers (HL = yPtr, DE = xpPtr), B = pieces, C = DrawTileBase.
        Builder.Emit(0xD9); // EXX -> Bank 0 (HL = frame+2, B = firstEntry, D = pieces)
        Builder.Emit(0x08); // EX AF,AF': retrieve spare count from AF'
        Builder.PushAf();   // keep spare on stack across clippedLoop
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.IncrementHl(); // HL = frame+5 = firstPiece
        Builder.PushHl();
        Builder.LoadAFromB();
        Builder.LoadLFromA();
        Builder.LoadHImmediate(shadowPage);
        Builder.AddAFromA();
        Builder.AddAImmediate(xpLowStart);
        Builder.LoadEFromA();
        Builder.Emit(0x42); // LD B,D: piece count for DJNZ
        Builder.LoadDImmediate(shadowPage);
        if (Paged.HasAssets)
        {
            Builder.LoadA(ram.PagedSprites.Required().DrawTileBase);
            Builder.LoadCFromA();
        }

        Builder.Emit(0xD9); // EXX -> Bank 1
        Builder.PopDe();    // DE' = firstPiece
        Builder.Emit(0xD9); // EXX -> Bank 0 (4+4=8 T < JR 12 T; loop head switches to Bank 1)

        // 6. Register-resident 2D clipped piece loop.
        // Bank 1: DE' = piecePtr, HL' = shifted X, BC' = shifted Y.
        // Bank 0: HL = yPtr, DE = xpPtr, B = count (DJNZ), C = DrawTileBase (when paged).
        Builder.Label(clippedLoop);
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: X offset
        EmitClipPieceAxis(X, addLowOpcode: 0x85, incHighOpcode: 0x24, decHighOpcode: 0x25, xCarry, xOk, hideX);
        Builder.Emit(0x08);       // EX AF,AF': save table X in A'

        Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: Y offset
        EmitClipPieceAxis(Y, addLowOpcode: 0x81, incHighOpcode: 0x04, decHighOpcode: 0x05, yCarry, yCheckSpan, hideY);

        // Store shown piece: A = table Y, A' = table X, DE' = tile byte.
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.StoreHlA();       // LD (HL),A: store Y
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.Emit(0x08);       // EX AF,AF': A = table X
        Builder.Emit(0x12);       // LD (DE),A: store X
        Builder.Emit(0x1C);       // INC E: xpPtr -> tile byte
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: piece tile
        Builder.Emit(0xD9);       // EXX -> Bank 0
        if (Paged.HasAssets)
        {
            Builder.AddAFromC();  // ADD A,C: tile + DrawTileBase
        }

        Builder.Emit(0x12);       // LD (DE),A: store tile
        Builder.Emit(0x1C);       // INC E: xpPtr -> next X byte
        Builder.DecrementBJumpIfNotZero(clippedLoop); // DJNZ clippedLoop

        Builder.Label(clippedDone);
        Builder.PopAf();          // A = spare count (Bank 0 active, L = firstEntry + pieces)
        Builder.OrAFromA();
        Builder.Emit(0xC8);       // RET Z
        Builder.LoadCFromA();     // C = spare count
        Builder.Emit(0x45);       // LD B,L: first spare entry
        Builder.JumpAbsolute(spareHideLabel);

        // Out-of-line carry and hide branches (entered in Bank 1).
        EmitClipPieceAxisCarry(incHighOpcode: 0x24, decHighOpcode: 0x25, xCarry, xOk, hideXDecH);
        EmitClipPieceAxisCarry(incHighOpcode: 0x04, decHighOpcode: 0x05, yCarry, yCheckSpan, hideYDecB);

        Builder.Label(hideXDecH);
        Builder.Emit(0x25);       // DEC H: restore X_high
        Builder.Label(hideX);
        Builder.Emit(0x13);       // INC DE: skip Y offset
        Builder.JumpRelative(0x18, hideY); // JR hideY (avoid falling through DEC B)

        Builder.Label(hideYDecB);
        Builder.Emit(0x05);       // DEC B: restore Y_high
        Builder.Label(hideY);
        Builder.Emit(0x13);       // INC DE: skip tile byte
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.Emit(0x36, HiddenY); // LD (HL),HiddenY
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.Emit(0x1C, 0x1C); // INC E; INC E: advance xpPtr past X and tile
        Builder.DecrementBJumpIfNotZero(clippedLoop); // DJNZ clippedLoop
        Builder.JumpRelative(0x18, clippedDone);      // JR clippedDone

        Builder.Label(allHidden);
        Builder.Emit(0xD9);       // EXX -> Bank 0 (B = firstEntry, D = pieces)
        Builder.Emit(0x08);       // EX AF,AF': retrieve spare count from AF'
        Builder.Emit(0x82);       // ADD A,D: A = reserved (>= 1)
        Builder.LoadCFromA();
        Builder.JumpAbsolute(spareHideLabel);

        // 7. X-only-clipped register loop (Y is guaranteed on-screen; AF' preserves spare + Z).
        // Entered in Bank 0: HL = frame+4, B = firstEntry, D = pieces; Bank 1: HL' = shifted X, E' = YLow.
        // Loop state: Bank 0: HL = piecePtr, DE = xpPtr, B = count (DJNZ), C = $FF (when !Paged.HasAssets).
        //             Bank 1: HL' = yPtr, D' = baseY, B' = shifted X_low, C' = shifted X_high ($00/$FF), E' = DrawTileBase (paged).
        Builder.Label(xClipReady);
        Builder.IncrementHl();    // HL = frame+5 = firstPiece
        EmitInitShadowPointersAndCount(initLdiCounter: !Paged.HasAssets);

        Builder.Emit(0xD9);       // EXX -> Bank 1 (A = firstEntry, HL' = shifted X, E' = YLow)
        Builder.Emit(0x45, 0x4C); // LD B,L; LD C,H: B' = shifted X_low, C' = shifted X_high
        Builder.LoadLFromA();
        Builder.LoadHImmediate(shadowPage); // HL' = yPtr
        if ((byte)(Y.Bias & 0xFF) == 0xFF)
        {
            Builder.Emit(0x1D, 0x53); // DEC E; LD D,E: baseY = YLow - 1
        }
        else
        {
            Builder.LoadAFromE();
            EmitAddBiasToA(Y.Bias);
            Builder.LoadDFromA();
        }

        if (Paged.HasAssets)
        {
            Builder.LoadA(ram.PagedSprites.Required().DrawTileBase);
            Builder.LoadEFromA(); // E' = DrawTileBase
        }

        Builder.Emit(0xD9);       // EXX -> Bank 0

        Builder.Label(xClipLoop);
        Builder.LoadAFromHl();    // A = xOff
        Builder.IncrementHl();    // HL -> yOff
        Builder.Emit(0xD9);       // EXX -> Bank 1
        EmitClipPieceAxis(X, addLowOpcode: 0x80, incHighOpcode: 0x0C, decHighOpcode: 0x0D, xClipCarry, xClipShow, xClipHide);
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.Emit(0x12);       // LD (DE),A: store X
        Builder.Emit(0x1C);       // INC E: xpPtr -> tile
        Builder.LoadAFromHl();    // A = yOff
        Builder.IncrementHl();    // HL -> tile
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.Emit(0x82);       // ADD A,D: baseY + yOff
        Builder.StoreHlA();       // LD (HL),A: store Y
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.Emit(0xD9);       // EXX -> Bank 0
        EmitStorePieceTile(pagedAddRegOpcode: 0x83); // ADD A,E' when paged, LDI when static
        Builder.DecrementBJumpIfNotZero(xClipLoop); // DJNZ xClipLoop
        Builder.JumpAbsolute(OnScreenDoneLabel);

        EmitClipPieceAxisCarry(incHighOpcode: 0x0C, decHighOpcode: 0x0D, xClipCarry, xClipShow, xClipHideDecC);

        Builder.Label(xClipHideDecC);
        Builder.Emit(0x0D);       // DEC C: restore X_high
        Builder.Label(xClipHide);
        Builder.Emit(0x36, HiddenY); // LD (HL),HiddenY
        Builder.Emit(0x2C);       // INC L: advance yPtr
        Builder.Emit(0xD9);       // EXX -> Bank 0 (HL points to yOff)
        Builder.IncrementHl();    // HL -> tile
        Builder.IncrementHl();    // HL -> next piece xOff
        Builder.Emit(0x1C, 0x1C); // INC E; INC E: advance xpPtr past X and tile
        Builder.DecrementBJumpIfNotZero(xClipLoop); // DJNZ xClipLoop
        Builder.JumpAbsolute(OnScreenDoneLabel);

        return true;
    }

    // Adapter at sprite_draw_on_screen for sprite_draw_signed (DE = firstPiece, B = firstEntry,
    // C = pieces, stack top = AF with spare count): moves spare into AF' and XLow/YLow into Bank 1,
    // then enters OnScreenLoadedLabel (or emits the on-screen body directly when no unsigned sprite exists).
    public bool TryEmitSignedOnScreenPieces(bool unsignedBodyEmitted, string spareHideLabel)
    {
        ValidateShadowAndAxisInvariants();

        Builder.Emit(0xEB); // EX DE,HL: HL = firstPiece
        Builder.Emit(0x51); // LD D,C: piece count
        Builder.PopAf();    // A = spare count
        Builder.OrAFromA(); // set Z iff spare == 0
        Builder.Emit(0x08); // EX AF,AF': save spare count and Z flag in AF'
        Builder.Emit(0xD9); // EXX -> Bank 1
        Builder.LoadA(Draw.XLow);
        Builder.LoadLFromA();
        Builder.LoadA(Draw.YLow);
        Builder.LoadEFromA();
        Builder.Emit(0xD9); // EXX -> Bank 0
        if (unsignedBodyEmitted)
        {
            Builder.JumpAbsolute(OnScreenLoadedLabel);
        }
        else
        {
            EmitOnScreenBody(Z80FamilySpritePieces.DrawLabel, spareHideLabel);
        }

        return true;
    }

    // On-screen register piece loop (Bank 0: HL = piecePtr, DE = xpPtr, B = count, C = $FF for LDI or baseX when paged;
    // Bank 1: HL' = yPtr, D' = baseY, E' = baseX for static or DrawTileBase when paged; AF' = spare + Z).
    private void EmitOnScreenBody(string label, string spareHideLabel)
    {
        var shadowPage = MasterSystemLoweringMemory.Sprites.ShadowPage;
        var staticLoop = $"{label}_on_screen_static";
        var pagedSetup = $"{label}_on_screen_paged_setup";
        var pagedLoop = $"{label}_on_screen_paged";

        Builder.Label(OnScreenLoadedLabel);
        EmitInitShadowPointersAndCount(initLdiCounter: true);

        Builder.Emit(0xD9);       // EXX -> Bank 1 (A = firstEntry, L' = XLow, E' = YLow)
        var smsFastBias = (byte)(Y.Bias & 0xFF) == 0xFF && (X.Bias & 0xFF) == 0;
        if (smsFastBias)
        {
            Builder.Emit(0x1D, 0x53); // DEC E; LD D,E: baseY = YLow - 1
            Builder.Emit(0x5D);       // LD E,L: baseX = XLow
            Builder.LoadLFromA();
            Builder.LoadHImmediate(shadowPage); // HL' = yPtr
        }
        else
        {
            Builder.Emit(0x45);       // LD B,L: preserve XLow while L' becomes firstEntry
            Builder.LoadLFromA();
            Builder.LoadHImmediate(shadowPage); // HL' = yPtr
            Builder.LoadAFromE();
            EmitAddBiasToA(Y.Bias);
            Builder.LoadDFromA();     // D' = baseY
            Builder.LoadAFromB();
            EmitAddBiasToA(X.Bias);
            Builder.LoadEFromA();     // E' = baseX (and A = baseX)
        }

        if (Paged.HasAssets)
        {
            Builder.LoadA(ram.PagedSprites.Required().DrawTileBase);
            Builder.OrAFromA();
            Builder.JumpRelative(0x20, pagedSetup); // JR NZ, pagedSetup
        }

        if (smsFastBias || Paged.HasAssets)
        {
            Builder.LoadAFromE();     // A = baseX for staticLoop
        }

        Builder.Emit(0xD9);       // EXX -> Bank 0

        // Static on-screen piece loop (93 T/piece, 88 T on last piece): A enters each iteration with baseX,
        // and LDI copies the tile byte while advancing HL and DE without modifying A.
        Builder.Label(staticLoop);
        Builder.AddAFromHl();     // ADD A,(HL): baseX + X offset
        Builder.IncrementHl();    // INC HL: Y offset
        Builder.Emit(0x12);       // LD (DE),A: store X
        Builder.Emit(0x1C);       // INC E: advance to tile byte
        Builder.LoadAFromHl();    // LD A,(HL): Y offset
        Builder.IncrementHl();    // INC HL: piece tile
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.Emit(0x82);       // ADD A,D: baseY + Y offset
        Builder.StoreHlA();       // LD (HL),A: store Y
        Builder.Emit(0x2C);       // INC L: advance Y pointer
        Builder.LoadAFromE();     // LD A,E: reload baseX for next iteration (preserved by LDI and DJNZ)
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.Emit(0xED, 0xA0); // LDI: store tile, INC HL, INC DE, DEC BC (C starts at $FF, <= 64 pieces)
        Builder.DecrementBJumpIfNotZero(staticLoop); // DJNZ staticLoop

        Builder.Label(OnScreenDoneLabel);
        Builder.Emit(0x08);       // EX AF,AF': restore spare count and Z flag
        Builder.Emit(0xC8);       // RET Z
        Builder.LoadCFromA();
        Builder.Emit(0xD9);       // EXX -> Bank 1 (L' = firstEntry + pieces)
        Builder.LoadAFromL();
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.LoadBFromA();
        Builder.JumpAbsolute(spareHideLabel);

        if (Paged.HasAssets)
        {
            Builder.Label(pagedSetup);
            Builder.Emit(0x43);       // LD B,E: preserve baseX
            Builder.LoadEFromA();     // E' = DrawTileBase
            Builder.LoadAFromB();     // A = baseX
            Builder.Emit(0xD9);       // EXX -> Bank 0
            Builder.LoadCFromA();     // C = baseX
            EmitPagedOnScreenLoop(pagedLoop);
            Builder.JumpRelative(0x18, OnScreenDoneLabel); // JR OnScreenDoneLabel
        }
    }

    // Bank 0: B = firstEntry, D = pieces -> DE = xpPtr ($C140 + 2*firstEntry), B = pieces, A = firstEntry,
    // and optionally C = $FF so LDI copies static tiles without borrowing from B.
    private void EmitInitShadowPointersAndCount(bool initLdiCounter)
    {
        var shadowPage = MasterSystemLoweringMemory.Sprites.ShadowPage;
        var xpLowStart = (byte)(MasterSystemLoweringMemory.Sprites.XPatternTableStart & 0xFF);

        Builder.LoadAFromB();
        Builder.AddAFromA();
        Builder.AddAImmediate(xpLowStart);
        Builder.LoadEFromA();
        Builder.LoadAFromB();
        Builder.Emit(0x42);       // LD B,D: piece count for DJNZ
        Builder.LoadDImmediate(shadowPage); // DE = xpPtr
        if (initLdiCounter)
        {
            Builder.Emit(0x0E, 0xFF); // LD C,$FF: LDI copies static tile without borrowing from B
        }
    }

    // Shifts HL' by axis.Shift (using the specified scratch register pair), rejects coordinates outside
    // H' in {$FF, $00}, and when axis.Span < 255 rejects H' == 0 && L' > axis.Span. Leaves A = H' + 1 when span == 255.
    private void EmitShiftAndRejectAxis(Z80FamilySpriteAxis axis, byte loadPairOpcode, byte addHlPairOpcode, string? spanOkLabel, string allHiddenLabel)
    {
        if (axis.Shift != 0)
        {
            var shift = unchecked((ushort)axis.Shift);
            Builder.Emit(loadPairOpcode, (byte)shift, (byte)(shift >> 8)); // LD rp, axis.Shift
            Builder.Emit(addHlPairOpcode);                                 // ADD HL, rp
        }

        Builder.LoadAFromH();
        Builder.IncrementA();
        Builder.CompareImmediate(2);
        Builder.JumpAbsolute(0xD2, allHiddenLabel); // JP NC: high byte not in {$FF, $00}
        if (axis.Span < byte.MaxValue)
        {
            Builder.DecrementA();
            Builder.JumpRelative(0x20, spanOkLabel!); // JR NZ (high byte == $FF)
            Builder.LoadAFromL();
            Builder.CompareImmediate(axis.Span + 1);
            Builder.JumpAbsolute(0xD2, allHiddenLabel); // JP NC: low byte > axis.Span
            Builder.Label(spanOkLabel!);
        }
    }

    // Clips one unsigned piece offset in A against a shifted 16-bit axis coordinate in (highReg, lowReg) in Bank 1:
    // branches to carryLabel on 8-bit carry, to hideLabel if out of 0..axis.Span, and leaves the table value in A.
    private void EmitClipPieceAxis(
        Z80FamilySpriteAxis axis,
        byte addLowOpcode,
        byte incHighOpcode,
        byte decHighOpcode,
        string carryLabel,
        string okLabel,
        string hideLabel)
    {
        Builder.Emit(addLowOpcode);             // ADD A, lowReg
        Builder.JumpRelative(0x38, carryLabel); // JR C, carryLabel
        Builder.Emit(incHighOpcode, decHighOpcode); // INC highReg; DEC highReg: Z iff high == 0 (preserves A)
        Builder.JumpRelative(0x20, hideLabel);  // JR NZ, hideLabel
        Builder.Label(okLabel);
        if (axis.Span < byte.MaxValue)
        {
            Builder.CompareImmediate(axis.Span + 1);
            Builder.JumpRelative(0x30, hideLabel); // JR NC, hideLabel
        }

        if ((axis.LowestShown & 0xFF) != 0)
        {
            Builder.AddAImmediate(axis.LowestShown & 0xFF);
        }
    }

    // Out-of-line carry handler for EmitClipPieceAxis: visible iff highReg was $FF (INC wraps to 0), restoring highReg.
    private void EmitClipPieceAxisCarry(byte incHighOpcode, byte decHighOpcode, string carryLabel, string okLabel, string hideDecLabel)
    {
        Builder.Label(carryLabel);
        Builder.Emit(incHighOpcode);              // INC highReg: Z iff highReg was $FF
        Builder.JumpRelative(0x20, hideDecLabel); // JR NZ
        Builder.Emit(decHighOpcode);              // DEC highReg: restore $FF
        Builder.JumpRelative(0x18, okLabel);
    }

    // Bank 0: HL -> piece tile, DE -> shadow tile. Copies static tile via LDI, or adds paged DrawTileBase from Bank 1.
    private void EmitStorePieceTile(byte pagedAddRegOpcode)
    {
        if (Paged.HasAssets)
        {
            Builder.LoadAFromHl();        // A = tile
            Builder.IncrementHl();        // HL -> next xOff
            Builder.Emit(0xD9);           // EXX -> Bank 1
            Builder.Emit(pagedAddRegOpcode); // ADD A, <tileBaseReg>: tile + DrawTileBase
            Builder.Emit(0xD9);           // EXX -> Bank 0
            Builder.Emit(0x12);           // LD (DE),A: store tile
            Builder.Emit(0x1C);           // INC E: xpPtr -> next X
        }
        else
        {
            Builder.Emit(0xED, 0xA0);     // LDI: store tile, INC HL, INC DE, DEC BC
        }
    }

    private void ValidateShadowAndAxisInvariants()
    {
        var yStart = MasterSystemLoweringMemory.Sprites.YTableStart;
        var xpStart = MasterSystemLoweringMemory.Sprites.XPatternTableStart;
        var shadowPage = MasterSystemLoweringMemory.Sprites.ShadowPage;
        var spriteCount = MasterSystemLoweringMemory.Sprites.HardwareSpriteCount;
        if ((yStart >> 8) != shadowPage
            || (yStart & 0xFF) != 0
            || (xpStart >> 8) != shadowPage
            || (xpStart & 0xFF) + (spriteCount * 2) > 0x100
            || spriteCount > byte.MaxValue
            || X.LowestShown != 0
            || X.Span != byte.MaxValue
            || X.Shift < 0
            || X.Shift > byte.MaxValue
            || Y.Shift < 0)
        {
            throw new InternalCompilerError(
                "Master System sprite shadow tables must stay on ShadowPage and X/Y axis bounds must fit the Z80 register draw path.");
        }
    }

    private void EmitAddBiasToA(int bias)
    {
        switch ((byte)(bias & 0xFF))
        {
            case 0:
                return;
            case 1:
                Builder.IncrementA();
                return;
            case 0xFF:
                Builder.DecrementA();
                return;
            default:
                Builder.AddAImmediate(bias & 0xFF);
                return;
        }
    }

    private void EmitPagedOnScreenLoop(string label)
    {
        Builder.Label(label);
        Builder.LoadAFromC();     // LD A,C: baseX
        Builder.AddAFromHl();     // ADD A,(HL): baseX + X offset
        Builder.IncrementHl();    // INC HL: Y offset
        Builder.Emit(0x12);       // LD (DE),A: store X
        Builder.Emit(0x1C);       // INC E: advance to tile byte
        Builder.LoadAFromHl();    // LD A,(HL): Y offset
        Builder.IncrementHl();    // INC HL: piece tile
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.Emit(0x82);       // ADD A,D: baseY + Y offset
        Builder.StoreHlA();       // LD (HL),A: store Y
        Builder.Emit(0x2C);       // INC L: advance Y pointer
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.LoadAFromHl();    // LD A,(HL): piece tile
        Builder.IncrementHl();    // INC HL: next piece X offset
        Builder.Emit(0xD9);       // EXX -> Bank 1
        Builder.AddAFromE();      // ADD A,E: tile + DrawTileBase
        Builder.Emit(0xD9);       // EXX -> Bank 0
        Builder.Emit(0x12);       // LD (DE),A: store tile
        Builder.Emit(0x1C);       // INC E: advance to next X byte
        Builder.DecrementBJumpIfNotZero(label); // DJNZ label
    }

    // The Y table and the X and tile pairs share the shadow page. When the program has paged sprite assets,
    // DrawTileBase holds 0 for static resident/scene sprites and the active double-buffer base for paged draws.
    public void EmitStoreEntry()
    {
        Builder.LoadHImmediate(MasterSystemLoweringMemory.Sprites.ShadowPage);
        Builder.Emit(0x68);       // LD L,B
        Builder.StoreHlA();       // Y
        Builder.LoadAFromB();
        Builder.AddAFromA();
        Builder.AddAImmediate(MasterSystemLoweringMemory.Sprites.XPatternTableStart & 0xFF);
        Builder.LoadLFromA();
        Builder.LoadA(Draw.PieceX);
        Builder.StoreHlA();       // X
        Builder.Emit(0x2C);       // INC L
        if (Paged.HasAssets)
        {
            Builder.LoadA(ram.PagedSprites.Required().DrawTileBase);
            Builder.StoreHlA();
            Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: piece tile (absolute if static, slot-relative if paged)
            Builder.Emit(0x86);       // ADD A,(HL)
        }
        else
        {
            Builder.Emit(0x1A, 0x13); // LD A,(DE); INC DE: the tile
        }

        Builder.StoreHlA();       // tile
    }
}
