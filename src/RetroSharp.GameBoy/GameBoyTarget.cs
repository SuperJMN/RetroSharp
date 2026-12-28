namespace RetroSharp.GameBoy;

using RetroSharp.Sdk.CompilerModel;

public static class GameBoyTarget
{
    public static TargetIntrinsicCatalog Intrinsics { get; } = new TargetIntrinsicCatalog(
        "gb",
        "Game Boy",
        [
            .. TargetIntrinsicCatalog.PortableIntrinsics,
            .. TargetIntrinsicCatalog.BatteryRam,
            .. TargetIntrinsicCatalog.TileUploads,
        ]).WithInlineBytes(new Dictionary<TargetIntrinsicOperation, int>
        {
            // EmitWaitFrame emits publication, commit and scroll logic inline.
            [TargetIntrinsicOperation.WaitVBlank] = 150,
        });

    public static Target2DCapabilities Capabilities { get; } = new(
        Name: "gb",
        ScreenPixels: new Size2D(160, 144),
        ScreenTiles: new Size2D(20, 18),
        TileSize: new Size2D(8, 8),
        BackgroundBufferTiles: new Size2D(32, 32),
        ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
        SupportsFineScrollX: true,
        SupportsFineScrollY: true,
        MaxBackgroundTileWritesPerFrame: 21,
        MaxAttributeWritesPerFrame: 0,
        SpriteCount: GameBoyRuntimeMemoryLayout.Sprites.HardwareSpriteCount,
        SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
        MaxSpritesPerScanline: 10,
        SpritePaletteSlots: 2,
        BackgroundPaletteSlots: 1,
        SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
    {
        Color = new TargetColorCapabilities(
            ColorsPerPalette: 4,
            BitsPerPixel: 2,
            ColorSpace: TargetColorSpace.Grayscale4,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: false,
            MaxPaletteSlotsPerSprite: 2,
            BackgroundPalettes: 1,
            SpritePalettes: 2,
            BackgroundPalettesShareFirstColor: false),
        // A diagonal camera step writes its column and its row in alternate frames: 21 cells a vertical blank.
        ScrollEdgeWrites = ScrollEdgeWrites.Alternating,
        // Four shades a palette: three levels darken every shade by one up to the darkest.
        SpriteColumnsFirst = true,
        HasBuiltinTiles = false,
        ScreenFadeLevels = 3,
        // BGP, OBP0 and OBP1.
        PaletteBytes = 3,
        TilemapQueueCapacity = GameBoyRuntimeMemoryLayout.TilemapWrites.Capacity,
        BatteryRamBytes = GameBoyBatteryRam.Hardware.Cartridge.Bytes,
    };
}
