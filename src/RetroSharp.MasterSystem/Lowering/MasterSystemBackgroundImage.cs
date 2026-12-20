namespace RetroSharp.MasterSystem.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The background the static setup leaves the Master System or Game Gear to load and run (ADR 0019), as plain data: the
/// boot image, the read-only data, the run-time compiler and the tile animation read the setup's result only through this.
/// It holds what the machine loads or sizes (bytes, tile numbers, sizes, counts) and no type of the library that set it
/// up, which keeps its own data for the hooks it answers later (#4981).
/// </summary>
public sealed record MasterSystemBackgroundImage
{
    /// <summary>The work required by the VDP for this image, with sprite entries reserved before other draws.</summary>
    public int ReservedSpriteCount { get; init; }
    public CellWriteUsage? CellWrites { get; init; }

    /// <summary>The tile the background's own patterns start at: the boot loads the built-in tiles before it.</summary>
    public const int FirstTile = MasterSystemBuiltinTiles.Count;

    /// <summary>
    /// The RGB222 colors of background entries 0-3 before any palette write: white, orange, red and black, the colors the
    /// NES starts its background with, so the built-in tiles show without a palette. White is the backdrop of the empty
    /// scene.
    /// </summary>
    public static IReadOnlyList<byte> DefaultBackgroundColors { get; } = [0x3F, 0x0B, 0x03, 0x00];

    /// <summary>
    /// The background of a program built without a library that sets it up: the built-in tiles in their default colors,
    /// the border showing entry 0's, no cell drawn and no map.
    /// </summary>
    public static MasterSystemBackgroundImage Blank(MasterSystemProfile profile)
    {
        var cram = new ushort[MasterSystemVram.CramEntries];
        for (var entry = 0; entry < DefaultBackgroundColors.Count; entry++)
        {
            cram[entry] = profile.CramFromSmsColor(DefaultBackgroundColors[entry]);
        }

        // The border shows sprite entry 0, which copies the background's entry 0.
        cram[MasterSystemObjectPatternWindow.CramBase] = cram[0];
        return new()
        {
            Uploads = false,
            NameTableRows = null,
            SpritePaletteTiles = null,
            Patterns = [],
            SpritePaletteFirstTile = 256,
            SpritePalettePatterns = [],
            SpriteTilePatterns = [],
            GlyphFirstTile = 0,
            GlyphPatterns = [],
            Cram = profile.CramBytes(cram),
            ActivatesMaps = false,
            Fonts = [],
            Warnings = [],
        };
    }

    /// <summary>Whether the boot has anything of the setup's to upload: drawn cells, colors or sprite assets.</summary>
    public required bool Uploads { get; init; }

    /// <summary>
    /// The name table rows that differ from cleared VRAM, as the first row and its little-endian words (tile index,
    /// attributes); null when the setup draws no cell. Boot has already zeroed the rest, so only these rows are uploaded.
    /// </summary>
    public required (int FirstRow, byte[] Words)? NameTableRows { get; init; }

    /// <summary>
    /// The tiles every write of a name-table cell gives the sprite palette (name table attribute bit 3), at boot and at
    /// run time; null when there are none.
    /// </summary>
    public required (int First, int End)? SpritePaletteTiles { get; init; }

    /// <summary>The 4bpp patterns of the one scene's tiles, which follow the built-in tiles, and the glyphs when it has any.</summary>
    public required byte[] Patterns { get; init; }

    /// <summary>The tile of the first of <see cref="SpritePalettePatterns"/>.</summary>
    public required int SpritePaletteFirstTile { get; init; }

    /// <summary>The 4bpp patterns of the one scene's tiles that show in the sprite palette, which end at the 256th (#4157).</summary>
    public required byte[] SpritePalettePatterns { get; init; }

    /// <summary>
    /// The sprite assets' patterns the background shows from the first tile after the built-in ones (ADR 0012); empty
    /// when it shows none.
    /// </summary>
    public required byte[] SpriteTilePatterns { get; init; }

    /// <summary>Whether the background shows the sprite assets' tiles (<see cref="SpriteTilePatterns"/>).</summary>
    public bool ShowsSpriteTiles => SpriteTilePatterns.Length != 0;

    /// <summary>The tile of the first of <see cref="GlyphPatterns"/>.</summary>
    public required int GlyphFirstTile { get; init; }

    /// <summary>The 4bpp patterns of the glyphs of the setup's prints, in the background pattern table.</summary>
    public required byte[] GlyphPatterns { get; init; }

    /// <summary>Extra patterns to place after the initial sprite upload.</summary>
    public MasterSystemSpriteUpload? ExtraSprites { get; init; }

    public required byte[] Cram { get; init; }

    public required bool ActivatesMaps { get; init; }

    public required IReadOnlyList<BuildReportFont> Fonts { get; init; }

    /// <summary>What the setup lowered with a loss the program should hear about, such as quantized colors.</summary>
    public required IReadOnlyList<Diagnostic> Warnings { get; init; }
}

public sealed class MasterSystemSpriteUpload
{
    public MasterSystemSpriteUpload(string label, int firstTile, byte[] bytes)
    {
        const int tiles = MasterSystemObjectPatternWindow.Tiles;
        if (firstTile is < 0 or >= tiles || bytes.Length > (tiles - firstTile) * MasterSystemVram.TileBytes)
        {
            throw new InternalCompilerError($"Sprite upload '{label}' exceeds the {tiles}-tile sprite pattern table.");
        }

        Label = label;
        FirstTile = firstTile;
        Bytes = bytes;
    }

    public string Label { get; }
    public int FirstTile { get; }
    public byte[] Bytes { get; }
}
