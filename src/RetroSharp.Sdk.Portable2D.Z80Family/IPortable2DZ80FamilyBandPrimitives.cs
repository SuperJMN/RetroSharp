namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Z80Family.Lowering;

/// <summary>A scene of the program with the bands it shows, its rows and the number the program activates it by.</summary>
public sealed record Portable2DZ80FamilyBandScene(int Id, int Height, IReadOnlyList<LayerGroup> Bands);

/// <summary>
/// Where the bands keep their state: the camera's X they were placed for, the scratch of placing them, the band whose
/// columns are being staged, the scene's and each band's place of <see cref="Portable2DZ80FamilyBands.MoverBytes"/>, how
/// many cells wait for the commit and where the next one goes; and, within one page, who moves each row of the tile map.
/// </summary>
public readonly record struct Portable2DZ80FamilyBandState(
    ushort PlacedX, ushort Placing, ushort Band, ushort Movers, ushort Count, ushort NextCell, ushort RowMovers);

/// <summary>
/// What the shared bands (<see cref="Portable2DZ80FamilyBands"/>) need from a Z80-family target: where its camera and its
/// tile map's rows are, what a split writes, and how a column is staged and its cells are kept for the commit.
/// </summary>
public interface IPortable2DZ80FamilyBandPrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    /// <summary>The program's scenes that show bands.</summary>
    IReadOnlyList<Portable2DZ80FamilyBandScene> Scenes { get; }

    /// <summary>The byte with the active scene's number; null in a program that activates none.</summary>
    ushort? ActiveScene { get; }

    Portable2DZ80FamilyBandState State { get; }

    /// <summary>The rows the tile map goes round in, and the most of them a picture shows.</summary>
    int RingRows { get; }

    int VisibleRows { get; }

    /// <summary>The columns the tile map holds of a layer, from the one its position is in: its first and its last.</summary>
    int TrailingColumn { get; }

    int LeadingColumn { get; }

    void EmitRuntime(RuntimeRoutine routine);

    /// <summary>HL = the camera's X in the active scene's pixels. May change any register.</summary>
    void EmitCameraXToHl();

    /// <summary>A = the tile map's row at the top of the screen. Changes A and the flags only.</summary>
    void EmitTopRowToA();

    /// <summary>A = the scanline the screen's second row starts at. Changes A, B and the flags only.</summary>
    void EmitSecondRowLineToA();

    /// <summary>The picture starts in a row that mover D moves. Keeps D; may change any other register.</summary>
    void EmitStartPicture();

    /// <summary>From scanline C on, mover D moves the picture. Keeps D; may change any other register.</summary>
    void EmitSplit();

    /// <summary>HL = a row of the active scene, a signed word, and A = the tile map's row it lies at, as the camera stands.</summary>
    void EmitFirstRowToHlAndA();

    /// <summary>
    /// HL, a word, is the active scene's column that the band of <see cref="Portable2DZ80FamilyBandState.Band"/> comes
    /// into, past the scene or not: stages it and lists its cells. May change any register.
    /// </summary>
    void EmitColumnEntered();

    /// <summary>
    /// After a column of a band: to <paramref name="again"/> for its next one, which there may not be, or to
    /// <paramref name="next"/>, another band, where the frame has no room for it. May change any register.
    /// </summary>
    void EmitAfterColumn(string again, string next);

    /// <summary>A = the tile map's first row a staged column holds, and then, with it in E, B = how many rows. Keeps D; E too in the second.</summary>
    void EmitStagedRowToA();

    void EmitStagedRowsToB();

    /// <summary>
    /// At <paramref name="find"/>, with A a mover and C rows left from the one whose mover HL points to: goes on with HL
    /// past the next row that A moves, or to <paramref name="none"/>. Keeps A and DE.
    /// </summary>
    void EmitFindRow(string find, string none);

    /// <summary>After a row was found, with the flags its search left: to <paramref name="find"/> while rows are left.</summary>
    void EmitLoopWhileRowsLeft(string find);

    /// <summary>
    /// Keeps the staged column's cell of the row before HL at DE, for the commit, and leaves DE past it. May change A, B
    /// and HL; keeps C.
    /// </summary>
    void EmitStoreCell();

    /// <summary>After a scene's bands were placed anew: no cell waits. May change any register.</summary>
    void EmitClearCells();
}
