namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The room the NES offers object patterns in: the 256-tile object pattern table, whose first
/// <see cref="ResidentTiles"/> tiles from <see cref="FirstTile"/> stay resident and whose upper half, from
/// <see cref="WindowFirstTile"/>, MMC3 R1 switches per map; MMC3 R0 switches the lower 2 KiB as a bank window,
/// among <see cref="BankPages"/> pages of 1 KiB.
/// </summary>
public static class NesObjectPatternTable
{
    /// <summary>Bytes of an 8x8 2bpp pattern.</summary>
    public const int TileBytes = 16;

    /// <summary>The first tile object patterns take: tiles 1 to 5 hold the built-in patterns.</summary>
    public const int FirstTile = 6;

    /// <summary>The tiles the table numbers.</summary>
    public const int Tiles = 256;

    /// <summary>The tiles that stay resident whatever MMC3 R1 shows.</summary>
    public const int ResidentTiles = 128;

    /// <summary>The first tile of the window MMC3 R1 switches.</summary>
    public const int WindowFirstTile = 128;

    /// <summary>The CHR pages of 1 KiB a bank register can address.</summary>
    public const int BankPages = 256;
}

/// <summary>The CHR banks of 2 KiB an art shows through MMC3 R0, each its pattern bytes from <see cref="NesObjectPatternTable.FirstTile"/>.</summary>
public sealed record NesPatternBanks(IReadOnlyList<byte[]> Banks);

/// <summary>Inputs handed to <see cref="NesMachineExtension.CreateObjectPatterns"/> while the NES builds a program's video.</summary>
public sealed class NesObjectPatternSetup
{
    internal NesObjectPatternSetup(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string baseDirectory)
    {
        MainBlock = mainBlock;
        Functions = functions;
        TargetIntrinsics = targetIntrinsics;
        ResourceDeclarations = resourceDeclarations;
        BaseDirectory = baseDirectory;
    }

    /// <summary>Main's body, whose SDK calls an extension collects with the program's functions.</summary>
    public BlockSyntax MainBlock { get; }

    /// <summary>The program's functions, which the calls in <see cref="MainBlock"/> reach.</summary>
    public ProgramFunctions Functions { get; }

    /// <summary>The target's intrinsics, which an extension's operation collector tells apart from SDK calls.</summary>
    public TargetIntrinsicCatalog TargetIntrinsics { get; }

    /// <summary>The program's resource declarations, which name the assets the SDK calls use.</summary>
    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    /// <summary>The directory the program's files resolve from.</summary>
    public string BaseDirectory { get; }
}

/// <summary>
/// The tenant of the NES's object pattern table (ADR 0019): a library that compiles a program's object art and places
/// it in the room <see cref="NesObjectPatternTable"/> describes. The tenant places its palettes. The NES
/// assigns the CHR pages of the sets and banks the tenant gives, writes their bytes and switches
/// MMC3 R0 and R1; it reads nothing else of the art.
/// </summary>
public interface INesObjectPatterns
{
    /// <summary>Constant values and diagnostics known once the object palettes have been placed.</summary>
    int? Value(TargetIntrinsicDescriptor intrinsic);
    IReadOnlyList<Diagnostic> PaletteWarnings { get; }

    /// <summary>Places the patterns in the table, once the palettes recoloured them.</summary>
    void Place(NesBackgroundImage image);

    /// <summary>The first tile the patterns take.</summary>
    int FirstTile { get; }

    /// <summary>The most tiles the patterns take at once, from <see cref="FirstTile"/>.</summary>
    int TileCount { get; }

    /// <summary>The resident patterns' bytes, from <see cref="FirstTile"/>.</summary>
    byte[] ResidentPatterns { get; }

    /// <summary>The pattern sets the R1 window shows, each once; empty when every map shows the same.</summary>
    IReadOnlyList<byte[]> WindowSets { get; }

    /// <summary>The set of <see cref="WindowSets"/> the map <paramref name="map"/> shows, or null for none.</summary>
    int? WindowSetOf(string map);

    /// <summary>The patterns past the resident tiles that the R1 window shows whatever the map; empty without.</summary>
    byte[] SpillPatterns { get; }

    /// <summary>The arts shown through R0 banks.</summary>
    IReadOnlyList<NesPatternBanks> BankedPatterns { get; }

    /// <summary>Tells the CHR page of each bank of <see cref="BankedPatterns"/>[<paramref name="index"/>].</summary>
    void PlaceBanks(int index, IReadOnlyList<int> pages);

    /// <summary>The patterns a program without background tiles reads as background, from tile 6 (ADR 0012).</summary>
    byte[] BackgroundPatterns { get; }

    /// <summary>The tiles of <see cref="BackgroundPatterns"/>.</summary>
    int BackgroundTileCount { get; }

    /// <summary>What the tenant warns of the program's objects.</summary>
    IReadOnlyList<Diagnostic> Warnings { get; }
}

/// <summary>The object patterns of a program built without a library that places any.</summary>
internal sealed class NesNoObjectPatterns : INesObjectPatterns
{
    public int? Value(TargetIntrinsicDescriptor intrinsic) => null;

    public IReadOnlyList<Diagnostic> PaletteWarnings => [];


    public void Place(NesBackgroundImage image)
    {
    }

    public int FirstTile => NesObjectPatternTable.FirstTile;

    public int TileCount => 0;

    public byte[] ResidentPatterns => [];

    public IReadOnlyList<byte[]> WindowSets => [];

    public int? WindowSetOf(string map) => null;

    public byte[] SpillPatterns => [];

    public IReadOnlyList<NesPatternBanks> BankedPatterns => [];

    public void PlaceBanks(int index, IReadOnlyList<int> pages) =>
        throw new InternalCompilerError("The NES placed object pattern banks that no library asked for.");

    public byte[] BackgroundPatterns => [];

    public int BackgroundTileCount => 0;

    public IReadOnlyList<Diagnostic> Warnings => [];
}
