namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The boot image and placement information a library returns from
/// <see cref="NesMachineExtension.CreateBackgroundImage"/> (ADR 0019).
/// </summary>
public record NesBackgroundImage
{
    public virtual string PayloadName => "payload";

    /// <summary>The library releases rendering itself when its first image is ready.</summary>
    public bool BootHoldsRendering { get; init; }
    public bool StreamsMap { get; init; }
    public bool StreamsColumns { get; init; }
    public int PlayfieldRows { get; init; } = NesTarget.Capabilities.ScreenTiles.Height;
    public (int Top, int Rows, SourceSpan At)? Split { get; init; }
    public bool CoversSplit { get; init; }

    /// <summary>Bytes of a 1 KiB CHR page.</summary>
    public const int ChrPageBytes = 1_024;

    /// <summary>Bytes of a name table, its attributes included.</summary>
    public const int NameTableBytes = 1_024;

    /// <summary>
    /// The palette RAM before any palette write: four background palettes, then four sprite palettes. Its backdrop is
    /// the empty scene's, white on every target; entry 16 ($3F10) mirrors the backdrop.
    /// </summary>
    public static IReadOnlyList<byte> DefaultPaletteRam { get; } =
    [
        0x30, 0x27, 0x16, 0x0F,
        0x0F, 0x01, 0x11, 0x21,
        0x0F, 0x06, 0x16, 0x26,
        0x0F, 0x09, 0x19, 0x29,
        0x30, 0x27, 0x16, 0x30,
        0x0F, 0x01, 0x11, 0x21,
        0x0F, 0x06, 0x16, 0x26,
        0x0F, 0x09, 0x19, 0x29,
    ];

    /// <summary>
    /// The background of a program built without a library that sets it up: the default palette RAM, blank name
    /// tables, no pattern set, glyph or map.
    /// </summary>
    public static NesBackgroundImage Blank() => new()
    {
        PaletteRam = [.. DefaultPaletteRam],
        NameTables = new byte[4 * NameTableBytes],
        UploadsFourNameTables = false,
        PatternSets = [],
        GlyphPatterns = [],
        GlyphFirstTile = 0,
        Fonts = [],
        Warnings = [],
        ImageStartRow = 0,
        RowsTaken = 0,
        ColumnsTaken = 0,
    };

    /// <summary>The 32 bytes of palette RAM the boot writes at <c>$3F00</c>: the background's and the objects' palettes.</summary>
    public required byte[] PaletteRam { get; init; }

    /// <summary>The bytes of the four name tables, attributes included, from <c>$2000</c>.</summary>
    public required byte[] NameTables { get; init; }

    /// <summary>Whether the boot uploads all four name tables, or only the first two.</summary>
    public required bool UploadsFourNameTables { get; init; }

    /// <summary>The name-table bytes the boot uploads.</summary>
    public int NameTableUploadBytes => UploadsFourNameTables ? 4 * NameTableBytes : 2 * NameTableBytes;

    /// <summary>The CHR pattern sets of the background, one per scene's working set, in the order of their pages.</summary>
    public required IReadOnlyList<NesBackgroundPatternSet> PatternSets { get; init; }

    /// <summary>The CHR page the background's pattern sets end at: page 8 without any.</summary>
    public int ChrPagesEnd => PatternSets.Count == 0 ? 8 : PatternSets[^1].ChrPageBase + PatternSets[^1].PageCount;

    /// <summary>The glyph patterns of the setup's prints, in every background pattern set from <see cref="GlyphFirstTile"/>.</summary>
    public required byte[] GlyphPatterns { get; init; }

    /// <summary>The tile of the first of <see cref="GlyphPatterns"/>.</summary>
    public required int GlyphFirstTile { get; init; }

    /// <summary>The fonts the glyphs come from, as the build report lists them.</summary>
    public required IReadOnlyList<BuildReportFont> Fonts { get; init; }

    /// <summary>What the setup warns of, which the build reports with the program's asset warnings.</summary>
    public required IReadOnlyList<Diagnostic> Warnings { get; init; }

    /// <summary>The world row name-table row 0 shows, which the build report lists: 0 without a world.</summary>
    public required int ImageStartRow { get; init; }

    /// <summary>The name-table rows, from the first, the scenes take, which a HUD split leaves to the HUD (#1226).</summary>
    public required int RowsTaken { get; init; }

    /// <summary>The name-table columns, from the first, the scenes take, which a HUD split leaves to the HUD (#3361).</summary>
    public required int ColumnsTaken { get; init; }

    /// <summary>One key per map in placement order, including maps with no object window set.</summary>
    public IReadOnlyList<string> WindowKeys { get; init; } = [];
    public int MapCount => WindowKeys.Count;
    public virtual void PlaceWindows(IReadOnlyDictionary<string, int> pages) { }
    /// <summary>The changes of scroll down the picture, or null when the whole of it moves together.</summary>
    public virtual NesScrollSchedule? PrepareSchedule() => null;
    public virtual bool WritesCellPalettes => false;
    public virtual bool StagesPlainColumns => false;
    public virtual bool UsesResidentGrid => false;
    public virtual int? GridLimit => null;
    public virtual IReadOnlyList<byte[]>? ColumnAttributes => null;
    public virtual IReadOnlyList<int> SpritePalettes(string key, int slot) => [slot];

    /// <summary>A segmented R6 payload, optionally inline on mapper 0, with any further banked sets.</summary>
    public virtual byte[]? Payload => null;
    public virtual bool NeedsPayload(bool streams) => false;
    public virtual bool PreferInline => false;
    public virtual bool RequiresR6 => false;
    public virtual IReadOnlyList<(string Owner, byte[] Bytes)> AdditionalPayloads => [];
    public virtual IEnumerable<(string Owner, int Length)> PinnedSections(bool includeRows) => [];

}

/// <summary>
/// The room the NES offers background patterns in: each scene's CHR pattern set, from <see cref="FirstChrPage"/>, numbers
/// its tiles from <see cref="FirstTile"/>, after the built-in tiles, up to the table's <see cref="Tiles"/>; MMC3 addresses
/// <see cref="NesObjectPatternTable.BankPages"/> CHR pages.
/// </summary>
public static class NesBackgroundPatternTable
{
    /// <summary>The first tile background patterns take: tiles 1 to 5 hold the built-in patterns.</summary>
    public const int FirstTile = 6;

    /// <summary>The tiles the table numbers.</summary>
    public const int Tiles = 256;

    /// <summary>The CHR page the first background pattern set starts at, after the object pattern table's four.</summary>
    public const int FirstChrPage = 4;
}

/// <summary>
/// A background CHR pattern set: its <paramref name="Patterns"/> from <paramref name="FirstTile"/> of the set that starts
/// at CHR page <paramref name="ChrPageBase"/>, and the pages MMC3 banks in after its first three, if any
/// (<paramref name="BankedPages"/>).
/// </summary>
public sealed record NesBackgroundPatternSet(int ChrPageBase, int FirstTile, byte[] Patterns, byte[]? BankedPages)
{
    /// <summary>The CHR pages the set takes.</summary>
    public int PageCount => BankedPages is null ? 4 : 3 + BankedPages.Length / NesBackgroundImage.ChrPageBytes;
}
