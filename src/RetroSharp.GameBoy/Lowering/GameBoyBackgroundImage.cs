namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The background the static setup leaves the Game Boy to load (ADR 0019), as plain data: the ROM's boot image and
/// read-only data and the run time read the setup's background only through this. It holds what the machine loads or
/// sizes (bytes, tile numbers, counts) and no type of the library that set it up, which keeps its own data for the
/// hooks it answers later (#4978).
/// </summary>
public record GameBoyBackgroundImage
{
    public virtual string PayloadName => "payload";
    public virtual string FlagPlaneName => "flag-plane";

    /// <summary>Video work needed by this image. A missing queue answer leaves the raw intrinsics in charge.</summary>
    public CellWriteUsage? CellWrites { get; init; }
    public int WindowRows { get; init; }
    public int PlayfieldRows { get; init; } = GameBoyTarget.Capabilities.ScreenTiles.Height;
    public bool HoldsDisplay { get; init; }
    public bool HoldsBootDisplay { get; init; }
    public bool StreamsMap { get; init; }
    public bool StreamsColumns { get; init; }
    public bool StreamsRows { get; init; }

    public bool OmitColumns { get; init; }

    public bool UsePackedData { get; init; }

    public bool UsesOriginOffset { get; init; }

    /// <summary>The tile the background's own patterns start at; tile 0 stays blank.</summary>
    public const int FirstTile = 1;

    /// <summary>Bytes of a tile's 2bpp pattern.</summary>
    public const int TileBytes = 16;

    /// <summary>The 2bpp patterns of the background's own tiles, from <see cref="FirstTile"/> on.</summary>
    public required byte[] Patterns { get; init; }

    /// <summary>The background's tiles from <see cref="FirstTile"/> on.</summary>
    public int TileCount => Patterns.Length / TileBytes;

    /// <summary>The 32x32 tile map the boot copies to <c>$9800</c>.</summary>
    public required byte[] TileMap { get; init; }

    /// <summary>The background palette the boot writes to BGP.</summary>
    public required byte Bgp { get; init; }

    /// <summary>The object palette the boot writes to OBP0.</summary>
    public required byte Obp0 { get; init; }

    /// <summary>The object palette the boot writes to OBP1.</summary>
    public required byte Obp1 { get; init; }

    /// <summary>The glyph patterns the boot loads from tile <see cref="GlyphFirstTile"/>, apart from the background's own; none when the glyphs are among those.</summary>
    public required byte[] GlyphPatterns { get; init; }

    /// <summary>The tile of the first of <see cref="GlyphPatterns"/>.</summary>
    public required int GlyphFirstTile { get; init; }

    /// <summary>The fonts the glyphs come from, as the build report lists them.</summary>
    public required IReadOnlyList<BuildReportFont> Fonts { get; init; }

    /// <summary>What the setup warns of, which the build reports with the program's warnings.</summary>
    public required IReadOnlyList<Diagnostic> Warnings { get; init; }

    /// <summary>The maps a program's activations load one at a time, with the display off; null for any other program.</summary>
    public virtual GameBoyActivatedMaps? Activations => null;

    /// <summary>The map by columns, which the camera streams; empty without a streamed map.</summary>
    public required GameBoyMapColumns Columns { get; init; }

    /// <summary>The packed map the setup loaded, if any.</summary>
    public required GameBoyPackedMap? PackedMap { get; init; }

    /// <summary>
    /// The background of a program built without a library that sets it up: no patterns of its own, the blank tile in
    /// every cell, and BGP, OBP0 and OBP1 at their identity shades.
    /// </summary>
    public static GameBoyBackgroundImage Blank => new()
    {
        Patterns = [],
        TileMap = new byte[32 * 32],
        Bgp = IdentityShades,
        Obp0 = IdentityShades,
        Obp1 = IdentityShades,
        GlyphPatterns = [],
        GlyphFirstTile = 0,
        Fonts = [],
        Warnings = [],
        Columns = new GameBoyMapColumns(new Dictionary<int, byte[]>(), 0, new Dictionary<int, byte[]>(), 0, new Dictionary<int, byte[]>(), 0),
        PackedMap = null,
    };

    /// <summary>A palette register that shows each color index as the shade of its number.</summary>
    public const byte IdentityShades = 0xE4;

    /// <summary>Whether an animated tile of the maps has stable tiles on both sides of <paramref name="tile"/>.</summary>
    public virtual bool AnimatedTileSpans(int tile) => false;

    /// <summary>The placed tile numbers available to an imported ROM table, or null for an unknown resource.</summary>
    public virtual IReadOnlyList<GameBoyAnimationTileIds>? AnimationTilesOf(string resource) => null;
}

/// <summary>
/// Each map's copy sources, the first tile they use and the object-set key for the image shown at boot.
/// </summary>
public sealed record GameBoyActivatedMaps(IReadOnlyList<GameBoyMapImage> Maps, int FirstTile, string? StartupSymbol);

/// <summary>The copy sources and object-set key for one map in an activation table.</summary>
public record GameBoyMapImage
{
    public required byte RuntimeId { get; init; }

    /// <summary>The name of the declaration that loads it, which every activated map has; null for a scene a statement composes.</summary>
    public required string? Name { get; init; }

    /// <summary>The symbol of the declaration that loads it, which every activated map has; null for a scene a statement composes.</summary>
    public required string? Symbol { get; init; }

    /// <summary>The 32x32 tile map an activation copies; the background's for the one map.</summary>
    public required byte[] TileMap { get; init; }

    /// <summary>The map's own 2bpp patterns.</summary>
    public required byte[] Patterns { get; init; }

    /// <summary>The map's own tiles.</summary>
    public int TileCount => Patterns.Length / GameBoyBackgroundImage.TileBytes;
}

/// <summary>
/// A map by columns of <paramref name="Height"/> tiles, the background's columns over its
/// <paramref name="RowPadding"/> rows above, and its flag columns of <paramref name="FlagHeight"/> rows.
/// </summary>
public sealed record GameBoyMapColumns(
    IReadOnlyDictionary<int, byte[]> Map,
    int Height,
    IReadOnlyDictionary<int, byte[]> Background,
    int RowPadding,
    IReadOnlyDictionary<int, byte[]> Flags,
    int FlagHeight);

/// <summary>A packed map's bytes and its size in hardware tiles.</summary>
public sealed record GameBoyPackedMap(byte[] Bytes, int HardwareWidth, int HardwareHeight);
