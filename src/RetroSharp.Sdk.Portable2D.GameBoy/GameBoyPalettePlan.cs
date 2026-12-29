namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;

// Game Boy projection of the neutral palette plan (ADR 0005). BGP keeps the identity mapping (a scene's backdrop
// exchanges two BGP indexes, GameBoyPalettes.WithBackdropTone), so the plan only chooses each pixel's tone: background
// colors take, per map, the grays that keep the colors that touch apart at the least distortion
// (PalettePlanner.PlanIdentityTones). Sprite pixels spread over the three opaque entries by relative perceptual
// lightness within each sheet, and each object palette the draws use shows on those entries the three shades its
// sprites' colors lose least in (#4118), white included.
internal static class GameBoyPalettePlan
{
    public static PalettePlanProfile Profile { get; } = PalettePlanProfile.From(GameBoyTarget.Capabilities.Color) with
    {
        BackgroundLayout = PaletteEntryLayout.Identity,
        SpriteLayout = PaletteEntryLayout.RelativeRamp,
        SingleColorRampEntry = PaletteSingleColorRamp.Thresholds(192, 96),
    };

    // The shades an object palette may show on entries 1, 2 and 3: three distinct ones, lightest first, the default
    // 0xE4 first so that it wins a tie.
    private static readonly int[][] ObjectShades = [[1, 2, 3], [0, 1, 2], [0, 1, 3], [0, 2, 3]];

    public static PaletteColorSet ColorSet(string id, PaletteKind kind, IEnumerable<int> pixels) =>
        new(id, kind, pixels
            .GroupBy(rgb => rgb)
            .ToDictionary(group => PaletteRgb.FromKey(group.Key), group => group.Count()));

    /// <summary>
    /// The object palette for the sprites drawn in it: the shades of <see cref="ObjectShades"/> their pixels lose least
    /// in. Entry 0, the transparent one, shows shade 0.
    /// </summary>
    internal static byte ObjectPalette(IReadOnlyCollection<GameBoyObjectTones> sprites)
    {
        var shades = ObjectShades.MinBy(shades => sprites.Sum(sprite => Enumerable.Range(1, 3).Sum(entry => sprite.Loss(entry, shades[entry - 1]))))!;
        return (byte)((shades[0] << 2) | (shades[1] << 4) | (shades[2] << 6));
    }

    /// <summary>The one gray, 1 or 2, a palette that shows white and black leaves out; null for any other palette.</summary>
    internal static int? GrayLeftOut(byte palette) => palette switch
    {
        0xD0 => 2, // 0-1-3
        0xE0 => 1, // 0-2-3
        _ => null,
    };
}
