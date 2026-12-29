namespace RetroSharp.AI.Host;

/// <summary>
/// The Game Boy's screen, drawn as its hardware composes it from one snapshot of the I/O registers, the sprite table
/// and video memory: the background with its scroll, the window, and the sprites, of 8x8 or 8x16, with their flips,
/// priorities and palettes. What the registers at one instant do not say, the game's manifest does
/// (<see cref="AIScreenManifest"/>), as the Game Boy target wrote it: the camera's place in the scene, and the band of
/// rows the game shows its page over, which two interrupts switch in and out within each frame.
/// </summary>
internal sealed class GameBoyScreen
{
    /// <summary>The manifest's target this renderer draws.</summary>
    public const string Target = "gb";

    internal const int Width = 160;
    internal const int Height = 144;
    private const ushort Registers = 0xFF40;
    private const ushort SpriteTable = 0xFE00;
    private const ushort VideoMemory = 0x8000;

    // The registers, by their place from LCDC on.
    private const int Lcdc = 0;
    private const int ScrollY = 2;
    private const int ScrollX = 3;
    private const int BackgroundPalette = 7;
    private const int ObjectPalette0 = 8;
    private const int WindowY = 10;
    private const int WindowX = 11;

    // The label of the band's `shown` value while a band shows.
    private const string BandShown = "Shown";

    // The four tones a palette register picks from, lightest first.
    private static readonly uint[] Tones = [0xFFFFFF, 0xAAAAAA, 0x555555, 0x000000];

    private readonly AIScreenManifest screen;
    private readonly List<AIBusRange> ranges = [new(Registers, 12), new(SpriteTable, 160), new(VideoMemory, 8192)];

    public GameBoyScreen(AIScreenManifest screen)
    {
        this.screen = screen;
        foreach (var leaf in new[] { screen.Camera, screen.PageBand }.OfType<AIStorageNode>().SelectMany(part => part.Fields).Select(field => field.Storage))
        {
            if (leaf.Address is { } address && Find(address, leaf.Size) < 0)
            {
                ranges.Add(new AIBusRange(address, leaf.Size));
            }
        }
    }

    /// <summary>The ranges of the bus one look reads: the registers, the sprite table, video memory and the manifest's leaves outside them.</summary>
    public IReadOnlyList<AIBusRange> Ranges => ranges;

    /// <summary>
    /// The picture of the snapshot <paramref name="bytes"/>, the bytes of <see cref="Ranges"/>. While a band shows, the
    /// lines down to its line draw the scene with the scroll the manifest places, whatever the registers held at the
    /// snapshot's instant, and those below draw the band when <paramref name="pageBand"/> asks for it, and the scene
    /// otherwise.
    /// </summary>
    public AIScreenView Render(IReadOnlyList<byte[]> bytes, bool pageBand)
    {
        Func<ushort, byte> readByte = address =>
        {
            var range = Find(address, 1);
            return bytes[range][address - ranges[range].Start];
        };

        AIScalarValue Field(AIStorageNode part, string name)
        {
            var leaf = part.Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal))?.Storage
                ?? throw new AIManifestException($"The manifest's {part.Type} has no field '{name}'.");
            return AIStorageCodec.ReadScalar(leaf, readByte);
        }

        int Value(AIStorageNode part, string name) => checked((int)Field(part, name).RawValue);

        var registers = bytes[0];
        var lcdc = registers[Lcdc];
        var camera = screen.Camera;
        var worldX = Value(camera, "x") - (camera.Fields.Any(field => field.Name == "originX") ? Value(camera, "originX") : 0);
        var band = screen.PageBand is { } described
            && Field(described, "shown").EnumName == BandShown
                ? described
                : null;
        (byte Lcdc, byte ScrollX, byte ScrollY) Scrolled(AIStorageNode shown, string part) => (
            (byte)(Value(shown, part + "Map") == 0x9C00 ? lcdc | 0x08 : lcdc & ~0x08),
            (byte)Value(shown, part + "ScrollX"),
            (byte)Value(shown, part + "ScrollY"));

        var pixels = Compose(registers, bytes[1], bytes[2], line => band is null
            ? (lcdc, registers[ScrollX], registers[ScrollY])
            : Scrolled(band, pageBand && line > Value(band, "line") ? "page" : "scene"));
        return new AIScreenView(Width, Height, pixels, Tones, worldX, Value(camera, "y"));
    }

    /// <summary>
    /// The screen's pixels, row by row, each its tone from 0, the lightest, to 3: composed from the registers from LCDC
    /// on, the sprite table and video memory, with the LCDC and scroll <paramref name="lineRegisters"/> gives each line.
    /// A display that is off, by <paramref name="registers"/>, is blank.
    /// </summary>
    internal static byte[] Compose(
        byte[] registers,
        byte[] sprites,
        byte[] video,
        Func<int, (byte Lcdc, byte ScrollX, byte ScrollY)> lineRegisters)
    {
        var pixels = new byte[Width * Height];
        if ((registers[Lcdc] & 0x80) == 0)
        {
            return pixels;
        }

        int Color(int tile, int x, int y)
        {
            var low = video[tile + (y * 2)];
            var high = video[tile + (y * 2) + 1];
            return (((high >> (7 - x)) & 1) << 1) | ((low >> (7 - x)) & 1);
        }

        // A pixel of a tile map: LCDC bit 4 picks where the tiles' pictures are, from $8000 or, signed, around $9000.
        int MapColor(byte lcdc, int map, int x, int y)
        {
            var tile = video[map - VideoMemory + ((y >> 3) * 32) + (x >> 3)];
            return Color((lcdc & 0x10) != 0 ? tile * 16 : 0x1000 + ((sbyte)tile * 16), x & 7, y & 7);
        }

        static byte Tone(byte palette, int color) => (byte)((palette >> (color * 2)) & 3);

        var windowLine = 0;
        var colors = new int[Width];
        for (var line = 0; line < Height; line++)
        {
            var (lcdc, scrollX, scrollY) = lineRegisters(line);
            var spriteHeight = (lcdc & 0x04) != 0 ? 16 : 8;
            var windowLeft = registers[WindowX] - 7;
            var window = (lcdc & 0x20) != 0 && registers[WindowY] <= line && windowLeft < Width;
            for (var x = 0; x < Width; x++)
            {
                // LCDC bit 0 clear blanks the background and the window.
                colors[x] = (lcdc & 0x01) == 0
                    ? 0
                    : window && x >= windowLeft
                        ? MapColor(lcdc, (lcdc & 0x40) != 0 ? 0x9C00 : 0x9800, x - windowLeft, windowLine)
                        : MapColor(lcdc, (lcdc & 0x08) != 0 ? 0x9C00 : 0x9800, (x + scrollX) & 0xFF, (line + scrollY) & 0xFF);
                pixels[(line * Width) + x] = Tone(registers[BackgroundPalette], colors[x]);
            }

            if (window)
            {
                windowLine++;
            }

            if ((lcdc & 0x02) == 0)
            {
                continue;
            }

            // A line shows the first ten sprites of the table that cross it; where two overlap, the one further left
            // wins, then the earlier in the table.
            var onLine = Enumerable.Range(0, 40)
                .Where(entry => line >= sprites[entry * 4] - 16 && line < sprites[entry * 4] - 16 + spriteHeight)
                .Take(10)
                .OrderBy(entry => sprites[(entry * 4) + 1])
                .ToArray();
            for (var x = 0; x < Width; x++)
            {
                foreach (var entry in onLine)
                {
                    var column = x - (sprites[(entry * 4) + 1] - 8);
                    if (column is < 0 or >= 8)
                    {
                        continue;
                    }

                    var attributes = sprites[(entry * 4) + 3];
                    var row = line - (sprites[entry * 4] - 16);
                    var tile = spriteHeight == 16 ? sprites[(entry * 4) + 2] & 0xFE : sprites[(entry * 4) + 2];
                    var color = Color(
                        tile * 16,
                        (attributes & 0x20) != 0 ? 7 - column : column,
                        (attributes & 0x40) != 0 ? spriteHeight - 1 - row : row);
                    if (color == 0)
                    {
                        continue;
                    }

                    // Bit 7 puts the sprite behind every background colour but the first.
                    if ((attributes & 0x80) == 0 || colors[x] == 0)
                    {
                        pixels[(line * Width) + x] = Tone(registers[ObjectPalette0 + ((attributes >> 4) & 1)], color);
                    }

                    break;
                }
            }
        }

        return pixels;
    }

    // The range that holds the bytes, or -1.
    private int Find(ushort address, int size) =>
        ranges.FindIndex(range => address >= range.Start && address + size <= range.Start + range.Length);
}
