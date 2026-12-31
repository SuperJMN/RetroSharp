namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Where a Z80-family target keeps a sprite draw's scratch (ADR 0016 D3.2): the words of the draw's X and Y, which the
/// routines move by the axis facts, and the byte of the piece X a store writes.
/// </summary>
/// <param name="XLow">The word of the draw's X.</param>
/// <param name="YLow">The word of the draw's Y.</param>
/// <param name="PieceX">The byte that holds the sprite table X of the piece a store writes.</param>
public sealed record Z80FamilySpriteDrawLayout(ushort XLow, ushort YLow, ushort PieceX);

/// <summary>
/// What a target's sprite table does with one axis of a piece's position: the table holds the position plus
/// <paramref name="Bias"/>, and shows the piece only while that value, read as a signed number, lies from
/// <paramref name="LowestShown"/> to <paramref name="HighestShown"/>; any other position hides it. The span from the
/// lowest to the highest is at most 255.
/// </summary>
/// <param name="Bias">What the table adds to a position, such as the line a sprite starts after or a window's offset.</param>
/// <param name="LowestShown">The lowest table value that still shows a piece, partly or whole.</param>
/// <param name="HighestShown">The highest table value that still shows a piece.</param>
public readonly record struct Z80FamilySpriteAxis(int Bias, int LowestShown, int HighestShown)
{
    /// <summary>What the routines add to the draw's coordinate, so a shown piece's position counts from 0.</summary>
    public int Shift => Bias - LowestShown;

    /// <summary>The highest position, counted from 0, that shows a piece.</summary>
    public int Span => HighestShown - LowestShown;
}

/// <summary>
/// What the shared sprite piece emission (<see cref="Z80FamilySpritePieces"/>) needs from a Z80-family target
/// (ADR 0016 D3.2): its sprite table, the draw's scratch, what its table does with each axis,
/// the bytes a piece carries for the target, the language core's operand services, what a draw sets up before its call
/// and the store of one table entry. No member takes a plan type: the emitter reads the plan, the target answers about its
/// machine.
/// </summary>
public interface IZ80FamilySpritePiecePrimitives : IZ80FamilySpriteTablePrimitives
{
    Z80FamilySpriteDrawLayout Layout { get; }

    Z80FamilySpriteAxis X { get; }

    Z80FamilySpriteAxis Y { get; }

    /// <summary>The bytes each piece of a frame carries after its offsets for <see cref="EmitStoreEntry"/>.</summary>
    int PayloadBytes { get; }

    /// <summary>RAM address of the runtime active-world byte, or null when the program has no scene activations.</summary>
    ushort? ActiveWorldAddress { get; }

    /// <summary>Resolves a canonical scene symbol to its runtime id byte.</summary>
    byte WorldRuntimeId(string sceneSymbol);

    void EmitByteExpressionToA(SdkByteExpression expression);

    void EmitWordExpressionToA(SdkWordExpression expression, bool highByte);

    bool IsWordStorage(SdkStorageLocation location);

    /// <summary>Whether the language core folds <paramref name="expression"/> to a constant, and its value.</summary>
    bool TrySourceConstant(ExpressionSyntax expression, out int value);

    /// <summary>A = <paramref name="expression"/>, through the language core.</summary>
    void EmitSourceExpressionToA(ExpressionSyntax expression);

    /// <summary>
    /// Runs <paramref name="emit"/> with the fields of <paramref name="baseName"/> indexed by <paramref name="indexName"/>
    /// read through one index offset where the language core shares it, or plainly.
    /// </summary>
    void EmitWithIndexedAddressReuse(string baseName, string indexName, Action emit);

    /// <summary>
    /// PUSH DE through the language core, which counts it in its stack depth: a band operand the draw reads while DE
    /// is pushed, such as a local kept on the stack, then still reads from the right place (#1686).
    /// </summary>
    void PushTemporaryDe();

    /// <summary>POP DE through the language core, after <see cref="PushTemporaryDe"/>.</summary>
    void PopTemporaryDe();

    /// <summary>
    /// What a draw that has pieces sets up before it reads its operands, such as a palette chosen from a value read at
    /// run time. May clobber every register.
    /// </summary>
    void EmitBeforeOperands(SpriteDraw draw);

    /// <summary>
    /// What a draw that has pieces sets up before its call, such as the tiles it shows or its palette: B = the first
    /// hardware sprite its pass reserves, DE = the frame it asks for. Leaves DE at the frame to show and B as it was;
    /// may clobber A, C, HL and the flags. <paramref name="firstSprite"/> and <paramref name="stride"/> are
    /// the draw's reservation.
    /// </summary>
    void EmitBeforeDraw(SpriteDraw draw, int firstSprite, int stride);

    /// <summary>
    /// Optional target-specific frame selection for <see cref="SpriteResidency.Paged"/> assets (#4586, #4587): emits
    /// <c>DE = frame pointer</c> (or <see cref="Z80FamilySpritePieces.EmptyFrameLabel"/>) and returns
    /// <see langword="true"/> when handled. <paramref name="emitFlipBranch"/> emits the flip decision tree invoking its
    /// leaf action per reachable orientation while reading flip expressions through the active
    /// indexed address reuse scope if any.
    /// </summary>
    bool TryEmitPagedFrame(
        SpriteDraw draw,
        Z80FamilySprite sprite,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch,
        Func<Z80FamilySprite, SpriteTransform, string> frameTableLabel) => false;

    /// <summary>
    /// The byte, set by <see cref="EmitBeforeOperands"/>, that is not 0 while <paramref name="draw"/> shows its sprite's
    /// <see cref="Z80FamilySprite.Recolored"/> frames; null for a draw that never does.
    /// </summary>
    ushort? RecoloredFlag(SpriteDraw draw) => null;

    /// <summary>
    /// Optional cleanup emitted immediately after the draw routine call (for example, resetting a paged sprite tile
    /// base to zero after a paged draw so static draws read zero without per-site overhead).
    /// </summary>
    void EmitAfterDraw(SpriteDraw draw)
    {
    }

    /// <summary>
    /// Optional target-specific unsigned draw body emitted immediately after <see cref="Z80FamilySpriteTable.EmitTake"/>
    /// inside <c>sprite_draw</c>: <c>B</c> = first hardware sprite entry, <c>C</c> = reserved sprites (&gt;= 1),
    /// <c>DE</c> = frame pointer. Returns <see langword="true"/> when emitted; it owns the on-screen piece loop and
    /// jumps to <paramref name="spareHideLabel"/> with <c>B</c> = first spare entry and <c>C</c> = spare count (&gt;= 1)
    /// whenever entries must be hidden.
    /// </summary>
    bool TryEmitUnsignedDrawBody(string label, string spareHideLabel) => false;

    /// <summary>
    /// Optional target-specific on-screen piece loop emitted at <c>sprite_draw_on_screen</c> when
    /// <c>sprite_draw_signed</c> is present: <c>B</c> = first hardware sprite entry, <c>C</c> = piece count (&gt;= 1),
    /// <c>DE</c> = first piece, stack top = <c>AF</c> with <c>A</c> = spare count, and
    /// <see cref="Z80FamilySpriteDrawLayout.XLow"/> / <see cref="Z80FamilySpriteDrawLayout.YLow"/> hold the draw's
    /// 8-bit coordinates. When <paramref name="unsignedBodyEmitted"/> is <see langword="true"/>, the target may jump
    /// into the on-screen loop emitted by <see cref="TryEmitUnsignedDrawBody"/>; when <see langword="false"/>, it
    /// emits that loop here. Returns <see langword="true"/> when emitted.
    /// </summary>
    bool TryEmitSignedOnScreenPieces(bool unsignedBodyEmitted, string spareHideLabel) => false;

    /// <summary>
    /// The store of one shown piece: A = its table Y, <see cref="Z80FamilySpriteDrawLayout.PieceX"/> = its table X,
    /// B = its entry of the table, DE = its payload. Writes the sprite's table entry and leaves DE past the payload. Keeps
    /// B, C and DE otherwise; may clobber A, HL and the flags.
    /// </summary>
    void EmitStoreEntry();
}
