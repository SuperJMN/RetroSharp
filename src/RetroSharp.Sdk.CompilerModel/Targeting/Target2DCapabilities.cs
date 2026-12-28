namespace RetroSharp.Sdk.CompilerModel;

public sealed record Target2DCapabilities(
    string Name,
    Size2D ScreenPixels,
    Size2D ScreenTiles,
    Size2D TileSize,
    Size2D BackgroundBufferTiles,
    ScrollAxes ScrollAxes,
    bool SupportsFineScrollX,
    bool SupportsFineScrollY,
    int MaxBackgroundTileWritesPerFrame,
    int MaxAttributeWritesPerFrame,
    int SpriteCount,
    SpriteSizeMode SpriteSizeModes,
    int MaxSpritesPerScanline,
    int SpritePaletteSlots,
    int BackgroundPaletteSlots,
    SpriteTransform SupportedSpriteTransforms)
{
    public bool HasFixedTextWindow { get; init; }
    public bool QueuesBoardText { get; init; }
    public bool SpriteColumnsFirst { get; init; }
    public bool HasBuiltinTiles { get; init; } = true;
    public bool SupportsMappedBackgroundWrites { get; init; } = true;

    public required TargetColorCapabilities Color { get; init; }

    /// <summary>
    /// How the target writes the background cells a scroll uncovers, and so how
    /// <see cref="MaxBackgroundTileWritesPerFrame"/> bounds a scroll.
    /// </summary>
    public ScrollEdgeWrites ScrollEdgeWrites { get; init; }

    /// <summary>
    /// Whether the target scrolls its background as one: it keeps no band of rows still while the rest scrolls, as a
    /// window layer or a scroll split changed mid-frame does (#3241). The Master System's VDP latches its vertical scroll
    /// for the whole frame, and the target sets no split.
    /// </summary>
    public bool ScrollsBackgroundWhole { get; init; }

    /// <summary>
    /// The screen's last background rows a television may crop, its bottom overscan, where text would not show: the HUD
    /// stands above them, and keeps them blank (#3477).
    /// </summary>
    public int CroppedBottomRows { get; init; }

    /// <summary>
    /// Whether a sprite draw takes a signed X and clips the pieces left of the screen, so a draw
    /// that starts left of it shows its visible part. Targets whose sprite X is a byte wrap such a
    /// draw to the right edge instead.
    /// </summary>
    public bool ClipsSpritesAtLeftEdge { get; init; }

    /// <summary>
    /// The pixels at the left of the screen that a scrolling camera hides, so the first one it shows:
    /// a screen as wide as its tile map blanks its leftmost column to stream into it.
    /// </summary>
    public int ScrollingLeftInset { get; init; }

    /// <summary>
    /// The background cells the view's start is a multiple of where it starts centred over a background smaller than the
    /// screen (than the playfield above a HUD, vertically), which then shows once (#3524, #3635): 1, or 2 where the
    /// background's palettes cover 16-pixel cells, which a centred scene keeps whole (#3611, #3666). The view starts
    /// at the multiple nearest the centre, whether the image or the scroll shows that start, and a library's follow holds
    /// it there by the same fact.
    /// </summary>
    public int CentredStartCells { get; init; } = 1;

    /// <summary>
    /// The levels a screen fade (Screen.Play) takes from the game's colors to black, the steps by which the machine
    /// can darken its colors.
    /// </summary>
    public int ScreenFadeLevels { get; init; }

    /// <summary>
    /// The bytes of the machine's palette that <c>vblank_palette_write</c> and <c>vblank_palette_read</c> number, from
    /// 0: the colors a screen fade darkens.
    /// </summary>
    public int PaletteBytes { get; init; }

    /// <summary>
    /// The buttons the pad has, bit n for the portable button n (A, B, Select, Start, Right, Left, Up, Down), as the
    /// target's pad_read gives them: a button without its bit is never held. Every button by default, as the Game Boy's
    /// and the NES's reads give them.
    /// </summary>
    public int PadButtons { get; init; } = 0xFF;

    /// <summary>
    /// The run-time tilemap writes (a run-time Tilemap.Set or a cell of a run-time Text.Print) one vertical blank
    /// writes, the capacity of the target's tilemap queue: a run-time print of more cells takes more frames to show.
    /// </summary>
    public int TilemapQueueCapacity { get; init; }

    /// <summary>
    /// The default size in bytes of the target's battery-backed cartridge RAM, used by <c>Save</c> to place its second
    /// copy at half of the RAM (may be narrowed per build when volatile work storage shares the chip, #4234).
    /// </summary>
    public int BatteryRamBytes { get; init; }

    public ScrollAxes RuntimeBackgroundStreamingAxes { get; init; } = ScrollAxes;

    public bool SupportsScrollAxis(ScrollAxes axis)
    {
        return axis != ScrollAxes.None && ScrollAxes.HasFlag(axis);
    }

    public bool SupportsRuntimeBackgroundStreamingAxis(ScrollAxes axis)
    {
        return axis != ScrollAxes.None && RuntimeBackgroundStreamingAxes.HasFlag(axis);
    }

    public bool SupportsSpriteSize(SpriteSizeMode mode)
    {
        return mode != SpriteSizeMode.None && SpriteSizeModes.HasFlag(mode);
    }

    public bool SupportsSpriteTransform(SpriteTransform transform)
    {
        return transform != SpriteTransform.None && SupportedSpriteTransforms.HasFlag(transform);
    }
}

/// <summary>How a target writes the background cells a scroll uncovers.</summary>
public enum ScrollEdgeWrites
{
    /// <summary>A diagonal scroll's column and row in the same vertical blank: their cells together fit the per-frame
    /// budget.</summary>
    Together,

    /// <summary>A diagonal scroll's column and row in alternate frames: each fits the per-frame budget alone.</summary>
    Alternating,

    /// <summary>The target bounds its scroll commits itself, by their price in cycles, not by a count of cells.</summary>
    PricedInCycles,
}
