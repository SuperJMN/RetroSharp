namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The room the Game Boy offers the object patterns in the one table of 256 tiles they share with the background:
/// from <paramref name="FirstTile"/>, the first even tile after the background's. Past the table's end the patterns
/// split from the background (LCDC bit 4 clear) and start at tile 0, where they may take up to
/// <paramref name="PeakLimit"/> tiles, the ones the busiest background leaves; null without that limit.
/// <paramref name="TakenNote"/> ends the error of patterns that do not fit, with what else takes tiles.
/// </summary>
public readonly record struct GameBoyObjectPatternWindow(int FirstTile, int? PeakLimit, string TakenNote)
{
    /// <summary>The tiles the object pattern table numbers.</summary>
    public const int TableTiles = 256;

    /// <summary>
    /// The first tile of the object patterns however few tiles the background takes: sprite assets keep the numbering
    /// NES and Master System share (ADR 0012), from tile 6, so a program without a world draws sprite art as background
    /// by the same tile numbers on every target. Tiles below it stay blank.
    /// </summary>
    public const int FirstPatternTile = 6;

    /// <summary>Where split patterns end when they fit below it, so the background reads from <c>$8800</c> the tiles they leave.</summary>
    public const int SplitEnd = GameBoyBackgroundTiles.SignedHigh;

    /// <summary>Bytes of a tile's pattern.</summary>
    public const int TileBytes = 16;

    /// <summary>Tiles of an 8x16 object, which starts at an even tile.</summary>
    public const int ObjectTiles = 2;
}

/// <summary>Pattern bytes the boot loads from tile <paramref name="FirstTile"/> of the object pattern table.</summary>
public readonly record struct GameBoyPatternRun(int FirstTile, ReadOnlyMemory<byte> Data);

/// <summary>Pattern bytes that activations load, numbered <paramref name="Index"/> among the program's sets.</summary>
public readonly record struct GameBoyPatternSet(int Index, byte[] Data);

/// <summary>The set an activation loads, and the tile of the object pattern table it loads it from.</summary>
public readonly record struct GameBoyPatternSetPlace(int Index, int FirstTile);

/// <summary>Inputs handed to <see cref="GameBoyMachineExtension.CreateObjectPatterns"/> while the Game Boy builds a program's video.</summary>
public sealed class GameBoyObjectPatternSetup
{
    internal GameBoyObjectPatternSetup(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string baseDirectory,
        int firstTile)
    {
        MainBlock = mainBlock;
        Functions = functions;
        SharedBodies = sharedBodies;
        TargetIntrinsics = targetIntrinsics;
        ResourceDeclarations = resourceDeclarations;
        BaseDirectory = baseDirectory;
        FirstTile = firstTile;
    }

    public BlockSyntax MainBlock { get; }

    public ProgramFunctions Functions { get; }

    public SharedBodyPlan SharedBodies { get; }

    public TargetIntrinsicCatalog TargetIntrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    /// <summary>The directory the program's files resolve from.</summary>
    public string BaseDirectory { get; }

    /// <summary>The first tile object patterns take in a program without background tiles (ADR 0012).</summary>
    public int FirstTile { get; }
}

/// <summary>
/// The tenant of the Game Boy's object pattern memory (ADR 0019): a library that compiles a program's object art and
/// places it in the window the Game Boy offers. The Game Boy lays out video memory around what the tenant takes, loads
/// the bytes it is given and writes the palette registers the library prepared.
/// </summary>
public interface IGameBoyObjectPatterns
{
    /// <summary>The tenant has no patterns to place.</summary>
    bool IsEmpty { get; }

    /// <summary>Places the patterns in <paramref name="window"/>, anew: within its peak limit when they fit it split, else after the background.</summary>
    void Place(GameBoyObjectPatternWindow window);

    /// <summary>Keeps the placement and moves it after a background that now ends before <paramref name="firstTile"/>.</summary>
    void Move(int firstTile, string takenNote);

    /// <summary>The first tile the patterns take.</summary>
    int FirstTile { get; }

    /// <summary>The most tiles the patterns take at once, from <see cref="FirstTile"/>.</summary>
    int TileCount { get; }

    /// <summary>The patterns start at tile 0 of <c>$8000</c>, apart from the background's (LCDC bit 4 clear).</summary>
    bool Splits { get; }

    /// <summary>The tiles from <see cref="FirstTile"/> the boot loads, when it shows the map <paramref name="shown"/>, or none.</summary>
    int BootTileCount(string? shown);

    /// <summary>The patterns the boot loads, when it shows the map <paramref name="shown"/>, or none.</summary>
    IReadOnlyList<GameBoyPatternRun> BootPatterns(string? shown);

    /// <summary>The pattern sets that activations load, each once.</summary>
    IReadOnlyList<GameBoyPatternSet> Sets { get; }

    /// <summary>The set the activation of the map <paramref name="activated"/> loads, if it loads one.</summary>
    GameBoyPatternSetPlace? SetOf(string activated);

    /// <summary>What the tenant warns of the program's objects.</summary>
    IReadOnlyList<Diagnostic> Warnings { get; }
}

/// <summary>The tenant of a program compiled without a library: no object patterns.</summary>
internal sealed class GameBoyNoObjectPatterns(int firstTile) : IGameBoyObjectPatterns
{
    private int firstTile = firstTile;

    public bool IsEmpty => true;

    public void Place(GameBoyObjectPatternWindow window) => firstTile = window.FirstTile;

    public void Move(int firstTile, string takenNote) => this.firstTile = firstTile;

    public int FirstTile => firstTile;

    public int TileCount => 0;

    public bool Splits => false;

    public int BootTileCount(string? shown) => 0;

    public IReadOnlyList<GameBoyPatternRun> BootPatterns(string? shown) => [];

    public IReadOnlyList<GameBoyPatternSet> Sets => [];

    public GameBoyPatternSetPlace? SetOf(string activated) => null;

    public IReadOnlyList<Diagnostic> Warnings => [];
}
