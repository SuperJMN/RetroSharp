namespace RetroSharp.NES;

using RetroSharp.Sdk.CompilerModel;

public static class NesTarget
{
    public static TargetIntrinsicCatalog Intrinsics { get; } =
        new TargetIntrinsicCatalog("nes", "NES", [.. TargetIntrinsicCatalog.PortableIntrinsics, .. TargetIntrinsicCatalog.BatteryRam])
            .WithInlineBytes(new Dictionary<TargetIntrinsicOperation, int>
            {
                // EmitWaitFrame emits its boundary and scroll work inline.
                [TargetIntrinsicOperation.WaitVBlank] = 120,
            });

    public static Target2DCapabilities Capabilities { get; } = new(
        Name: "nes",
        ScreenPixels: new Size2D(256, 240),
        ScreenTiles: new Size2D(32, 30),
        TileSize: new Size2D(8, 8),
        BackgroundBufferTiles: new Size2D(64, 60),
        ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
        SupportsFineScrollX: true,
        SupportsFineScrollY: true,
        // Portable per-frame background budget: the most tiles and attribute bytes one streamed map
        // column or row may write, and the height of a Tiled world above
        // which camera scrolling uses the packed camera runtime (NesRomBuilder).
        // The camera's own column commits are separate, taller shapes, bounded by their price in
        // cycles rather than by a tile count: the packed runtime's edge commit (up to
        // NesPackedCameraBudget.MaximumColumnPayloadTiles rows plus
        // NesPackedCameraBudget.MaximumAttributeBytes attribute bytes) and the column of a world
        // kept whole in ROM, up to the 60 rows of the four-screen nametables
        // (priced by the library's raw column commit). Their fit inside VBlank is
        // checked jointly with the retained-OAM publication by NesFramePlan.RequireVideoSafeBudget.
        MaxBackgroundTileWritesPerFrame: 32,
        MaxAttributeWritesPerFrame: 11,
        SpriteCount: 64,
        SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
        MaxSpritesPerScanline: 8,
        SpritePaletteSlots: 4,
        BackgroundPaletteSlots: 4,
        SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
    {
        Color = new TargetColorCapabilities(
            ColorsPerPalette: 4,
            BitsPerPixel: 2,
            ColorSpace: TargetColorSpace.Indexed64,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: false,
            MaxPaletteSlotsPerSprite: 2,
            BackgroundPalettes: 4,
            SpritePalettes: 4,
            BackgroundPalettesShareFirstColor: true),
        // The camera's commits are bounded by their price in cycles (NesFramePlan.RequireVideoSafeBudget).
        ScrollEdgeWrites = ScrollEdgeWrites.PricedInCycles,
        RuntimeBackgroundStreamingAxes = ScrollAxes.Horizontal | ScrollAxes.Vertical,
        // A scene narrower than the screen shows once, centred (#3602, #3611), and one shorter than the playfield too
        // (#3666), from a start that keeps the 16-pixel cells of the attributes whole.
        CentredStartCells = 2,
        // Four rows of brightness in the master palette, then black.
        ScreenFadeLevels = 4,
        // The PPU palette's 32 bytes.
        PaletteBytes = 32,
        // Row 29, lines 232 to 239, falls in the bottom overscan many televisions and emulators crop.
        CroppedBottomRows = 1,
        TilemapQueueCapacity = NesRuntimeMemoryLayout.TilemapWrites.Capacity,
        BatteryRamBytes = NesBatteryRam.Bytes,
    };

}
