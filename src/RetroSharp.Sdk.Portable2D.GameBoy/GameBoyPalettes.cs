namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;

/// <summary>The program's three DMG palette registers: the background palette and the two object palettes.</summary>
internal sealed class GameBoyPalettes
{
    /// <summary>BGP: two bits per color index, index 0 in the low bits.</summary>
    public byte Background { get; private set; } = GameBoyBackgroundImage.IdentityShades;

    /// <summary>OBP0.</summary>
    public byte Object0 { get; private set; } = GameBoyBackgroundImage.IdentityShades;

    /// <summary>OBP1.</summary>
    public byte Object1 { get; private set; } = GameBoyBackgroundImage.IdentityShades;

    internal void SetBackgroundColor(int index, int color)
    {
        Background = WithColor(Background, index, color);
    }

    internal void SetObjectColor(int slot, int index, int color)
    {
        if (slot == 0)
        {
            Object0 = WithColor(Object0, index, color);
            return;
        }

        Object1 = WithColor(Object1, index, color);
    }

    // The object palettes a declaration set, which keep its shades.
    private readonly bool[] declaredObjects = new bool[2];

    // Per-scene planned (OBP0, OBP1) pairs when the program declares multiple scenes (#4570).
    private readonly Dictionary<string, (byte Object0, byte Object1)> sceneObjects = new(StringComparer.Ordinal);

    /// <summary>Returns the (OBP0, OBP1) palette pair active in <paramref name="sceneSymbol"/>.</summary>
    internal (byte Object0, byte Object1) ObjectsFor(string sceneSymbol) =>
        sceneObjects.TryGetValue(sceneSymbol, out var pair) ? pair : (Object0, Object1);

    internal void ApplyLogical(int slot, IReadOnlyList<int> colors, PaletteKind kind)
    {
        if (kind == PaletteKind.Sprite)
        {
            declaredObjects[slot] = true;
        }

        for (var i = 0; i < colors.Count; i++)
        {
            if (kind == PaletteKind.Background)
            {
                SetBackgroundColor(i, colors[i]);
                continue;
            }

            SetObjectColor(slot, i, colors[i]);
        }
    }

    /// <summary>
    /// Gives each object palette that draws select and no declaration set the shades the sprites drawn in it ask for
    /// (<see cref="GameBoyPalettePlan.ObjectPalette"/>, #4118), read as the tones of the patterns' tenant: OBP0 and
    /// OBP1 for each map whose activation shows patterns of its own (#4570), and for the boot, which shows the startup
    /// map's or else those shown whatever the map. A palette no draw selects keeps its shades, which Flash and Glow
    /// start from.
    /// </summary>
    internal void PlanObjects(Portable2DGameBoySpritePatterns patterns, string? startupMap = null)
    {
        sceneObjects.Clear();
        var boot = ComputeObjectPair(patterns, map: null);
        foreach (var map in patterns.PaletteMaps)
        {
            sceneObjects[map] = ComputeObjectPair(patterns, map);
        }

        if (startupMap is not null && sceneObjects.TryGetValue(startupMap, out var startupPair))
        {
            boot = startupPair;
        }

        Object0 = boot.Object0;
        Object1 = boot.Object1;
    }

    private (byte Object0, byte Object1) ComputeObjectPair(Portable2DGameBoySpritePatterns patterns, string? map)
    {
        var obp0 = Object0;
        var obp1 = Object1;
        foreach (var palette in Enumerable.Range(0, 2).Where(palette => !declaredObjects[palette]))
        {
            var tones = patterns.Tones(palette, map);
            if (tones.Count == 0)
            {
                continue;
            }

            var shades = GameBoyPalettePlan.ObjectPalette(tones);
            if (palette == 0)
            {
                obp0 = shades;
            }
            else
            {
                obp1 = shades;
            }
        }

        return (obp0, obp1);
    }

    /// <summary>
    /// The register with color indexes 0 and <paramref name="tone"/> exchanged: a scene whose backdrop is that tone keeps
    /// its shades while index 0, the one transparent pixels and empty cells show, takes the backdrop.
    /// </summary>
    internal static byte WithBackdropTone(byte palette, int tone)
    {
        var shadeOfBackdrop = (palette >> (tone * 2)) & 0x03;
        var shadeOfZero = palette & 0x03;
        return WithColor(WithColor(palette, 0, shadeOfBackdrop), tone, shadeOfZero);
    }

    private static byte WithColor(byte palette, int index, int color)
    {
        var shift = index * 2;
        return (byte)((palette & ~(0x03 << shift)) | ((color & 0x03) << shift));
    }
}
