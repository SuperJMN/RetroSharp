namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The Master System's and the Game Gear's colors as the library's palette plans see them (#4950): the machine's
/// hardware color palette, and the color a CRAM entry shows.
/// </summary>
internal static class MasterSystemColors
{
    extension(MasterSystemProfile profile)
    {
        /// <summary>The machine's fixed hardware color palette (RGB222 on Master System, RGB444 on Game Gear).</summary>
        public TargetColorPalette ColorPalette => TargetColorPalette.For(profile.Capabilities.Color.ColorSpace);

        /// <summary>The color a CRAM entry shows.</summary>
        public PaletteRgb CramRgb(ushort color)
        {
            var (red, green, blue) = profile.CramLevels(color);
            return new PaletteRgb(red, green, blue);
        }
    }
}
