namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;

// The Master System starts from the portable surface that Game Boy and NES share; target
// slices widen it when their runtime lands (see docs/MasterSystemTarget.md).
public static class MasterSystemTarget
{
    private static readonly IReadOnlyDictionary<TargetIntrinsicOperation, int> InlineIntrinsicBytes =
        new Dictionary<TargetIntrinsicOperation, int>
        {
            // EmitWaitFrame emits the frame-boundary sequence inline; EmitApply calls a shared runtime subroutine.
            [TargetIntrinsicOperation.WaitVBlank] = 60,
        };

    public static TargetIntrinsicCatalog Intrinsics { get; } =
        new TargetIntrinsicCatalog("sms", "Master System", [.. TargetIntrinsicCatalog.PortableIntrinsics, .. TargetIntrinsicCatalog.BatteryRam, .. TargetIntrinsicCatalog.TileUploads])
            .WithInlineBytes(InlineIntrinsicBytes);

    /// <summary>The Game Gear's intrinsics: the Master System's, under its own target id.</summary>
    public static TargetIntrinsicCatalog GameGearIntrinsics { get; } =
        new TargetIntrinsicCatalog("gg", "Game Gear", [.. TargetIntrinsicCatalog.PortableIntrinsics, .. TargetIntrinsicCatalog.BatteryRam, .. TargetIntrinsicCatalog.TileUploads])
            .WithInlineBytes(InlineIntrinsicBytes);

    public static Target2DCapabilities Capabilities { get; } = new(
        Name: "sms",
        ScreenPixels: new Size2D(256, 192),
        ScreenTiles: new Size2D(32, 24),
        TileSize: new Size2D(8, 8),
        // The 32x28 name table: four spare rows for vertical streaming, none horizontally, so
        // horizontal streaming writes the leading edge under the VDP's blanked left column.
        BackgroundBufferTiles: new Size2D(32, 28),
        ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
        SupportsFineScrollX: true,
        SupportsFineScrollY: true,
        // Both edges of a diagonal camera step in one VBlank, after the sprite table upload: the
        // validator counts a 25-row column and a 33-tile row (58), and the camera writes 57 (its row
        // covers the 32 name table columns). VBlank has room for both, so the second axis is not
        // staggered to a later frame. Name-table entries carry their own palette and flip bits, so
        // there is no separate attribute plane.
        MaxBackgroundTileWritesPerFrame: 64,
        MaxAttributeWritesPerFrame: 0,
        SpriteCount: 64,
        SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
        MaxSpritesPerScanline: 8,
        // Logical four-tone slots projected onto the two 16-color hardware palettes: background
        // slots into palette 0, sprite slots into palette 1 (sprites cannot select palette 0).
        SpritePaletteSlots: 4,
        BackgroundPaletteSlots: 4,
        // The VDP cannot flip sprites; only background name-table entries carry flip bits. A flipped
        // draw shows mirrored copies of its asset's frames and tiles instead.
        SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
    {
        // A draw's X is a word: pieces left of the screen are hidden, the rest show.
        ClipsSpritesAtLeftEdge = true,
        // The VDP latches its vertical scroll for the whole frame and the target sets no split, so the HUD under a
        // camera that scrolls the map is sprites (#3241).
        ScrollsBackgroundWhole = true,
        // The buttons pad_read sets: no Select (ADR 0008); Start is Pause on the Master System and port $00 on the Game Gear.
        PadButtons = MasterSystemInput.PadButtons,
        // Sprites always draw from the second palette, which background tiles may also select.
        Color = new TargetColorCapabilities(
            ColorsPerPalette: 16,
            BitsPerPixel: 4,
            ColorSpace: TargetColorSpace.Rgb222,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: true,
            MaxPaletteSlotsPerSprite: 4,
            BackgroundPalettes: 2,
            SpritePalettes: 1,
            BackgroundPalettesShareFirstColor: false),
        RuntimeBackgroundStreamingAxes = ScrollAxes.Horizontal | ScrollAxes.Vertical,
        // The screen is as wide as the name table, so a scrolling camera blanks its leftmost column.
        ScrollingLeftInset = 8,
        // Three levels take one from each component down to black.
        ScreenFadeLevels = FadeLevels(TargetColorSpace.Rgb222),
        PaletteBytes = MasterSystemVram.CramEntries,
        TilemapQueueCapacity = MasterSystemRuntimeMemoryLayout.TilemapWrites.Capacity,
        BatteryRamBytes = MasterSystemBatteryRam.Bytes,
    };

    /// <summary>
    /// The Game Gear: the Master System's VDP draws the same 256x192 image, and the LCD shows the
    /// 160x144 window of it from (48, 24), with 12-bit colors (ADR 0013).
    /// </summary>
    public static Target2DCapabilities GameGearCapabilities { get; } = Capabilities with
    {
        Name = "gg",
        ScreenPixels = new Size2D(160, 144),
        ScreenTiles = new Size2D(20, 18),
        // The window leaves spare name-table columns, and blanks none.
        ScrollingLeftInset = 0,
        ScreenFadeLevels = FadeLevels(TargetColorSpace.Rgb444),
        // Two bytes a color.
        PaletteBytes = 2 * MasterSystemVram.CramEntries,
        Color = Capabilities.Color with { ColorSpace = TargetColorSpace.Rgb444 },
    };

    /// <summary>The bits of a color component in CRAM, which the screen effect fades one at a time.</summary>
    internal static int ColorFieldBits(TargetColorSpace colorSpace) => colorSpace == TargetColorSpace.Rgb444 ? 4 : 2;

    private static int FadeLevels(TargetColorSpace colorSpace) => (1 << ColorFieldBits(colorSpace)) - 1;
}
