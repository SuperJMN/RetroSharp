using System.Globalization;

namespace RetroSharp.AI.Host;

/// <summary>
/// The player's screen from the frame the console gives (<see cref="IEmulatorMemoryTransport.ReadFrameAsync"/>, #4465),
/// for a target whose video memory nothing rebuilds: the frame, sprites and HUD included, placed in the scene by what the
/// manifest's <c>screen</c> says, as the target's build wrote it (<see cref="AIScreenManifest"/>) and as the console's RAM
/// holds it now.
/// <list type="bullet">
/// <item><c>camera</c>: <c>x</c> and <c>y</c>, the scene's pixel the screen's top-left pixel shows (optionally with
/// signed high bytes <c>xHigh</c>/<c>yHigh</c> where a target keeps a 16-bit coordinate in non-contiguous RAM bytes,
/// <c>startColumn</c> in 8-pixel cells for a scene centred in its nametable image, and <c>offsetY</c> for a fixed
/// vertical scroll inset); where the hardware hides columns at the screen's left, <c>hiddenLeft</c>, how many pixels;
/// and where an emulator crops NTSC overscan at top and bottom, <c>overscanTop</c> and <c>overscanBottom</c>, how many
/// lines each: an emulator may leave those pixels out of its frame, which then starts at (<c>hiddenLeft</c>,
/// <c>overscanTop</c>) on the screen.</item>
/// <item><c>pageBand</c>, in a game that covers its scene: <c>shown</c>, not zero while the screen shows the game's page
/// in place of the scene, and <c>row</c>, the first row of cells of 8 pixels the page shows from (the whole screen
/// without it).</item>
/// </list>
/// </summary>
internal static class AIFrameView
{
    // The side in pixels of a screen cell, by which a band's row and a centred image's start column count.
    private const int Cell = 8;

    /// <summary>
    /// The view of <paramref name="frame"/> on a screen of <paramref name="viewport"/> pixels, or why there is none: a
    /// frame that is neither the screen nor the screen trimmed by its declared hidden left columns or vertical overscan
    /// cannot be placed. While the game shows its page, the view is the rows above it, and none when the page covers
    /// every visible row of the frame, unless <paramref name="pageBand"/> asks for the screen as the player sees it.
    /// </summary>
    public static AIScreenLook Place(AIFrame frame, AIViewport viewport, AIStructValue camera, AIStructValue? band, bool pageBand)
    {
        var hiddenLeft = Optional(camera, "hiddenLeft");
        var overscanTop = Optional(camera, "overscanTop");
        var overscanBottom = Optional(camera, "overscanBottom");
        if (!TryAxis(frame.Width, viewport.Width, hiddenLeft, 0, out var left)
            || !TryAxis(frame.Height, viewport.Height, overscanTop, overscanBottom, out var top))
        {
            return new AIScreenLook(null, UnexpectedSizeReason(frame, viewport, hiddenLeft, overscanTop, overscanBottom));
        }

        var height = frame.Height;
        if (!pageBand && band is not null && Required(band, "shown") != 0)
        {
            height = Math.Min(height, (Optional(band, "row") * Cell) - top);
            if (height <= 0)
            {
                return new AIScreenLook(null, "The game's page covers the whole screen, so the console's frame shows nothing of the scene.");
            }
        }

        var colors = new uint[frame.Width * height];
        for (var i = 0; i < colors.Length; i++)
        {
            colors[i] = frame.Pixels[i] & 0xFFFFFF;
        }

        var worldX = Axis(camera, "x", "xHigh") + (Optional(camera, "startColumn") * Cell) + left;
        var worldY = Axis(camera, "y", "yHigh") + Optional(camera, "offsetY") + top;
        return new AIScreenLook(AIScreenView.OfColors(frame.Width, height, colors, worldX, worldY), null);
    }

    private static bool TryAxis(int frameSize, int viewportSize, int leadTrim, int trailTrim, out int offset)
    {
        if (frameSize == viewportSize)
        {
            offset = 0;
            return true;
        }

        if (leadTrim >= 0 && trailTrim >= 0 && leadTrim + trailTrim > 0 && frameSize == viewportSize - leadTrim - trailTrim)
        {
            offset = leadTrim;
            return true;
        }

        offset = 0;
        return false;
    }

    private static string UnexpectedSizeReason(AIFrame frame, AIViewport viewport, int hiddenLeft, int overscanTop, int overscanBottom)
    {
        var alternatives = new List<string>();
        if (hiddenLeft > 0)
        {
            alternatives.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{viewport.Width - hiddenLeft} by {viewport.Height} without the {hiddenLeft} columns its hardware hides at the left"));
        }

        if (overscanTop >= 0 && overscanBottom >= 0 && overscanTop + overscanBottom > 0)
        {
            alternatives.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{viewport.Width} by {viewport.Height - overscanTop - overscanBottom} without {overscanTop} top and {overscanBottom} bottom lines of overscan"));
        }

        var accepted = alternatives.Count > 0 ? ", or " + string.Join(", or ", alternatives) : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"The console's frame is {frame.Width} by {frame.Height} pixels, and the game's screen {viewport.Width} by {viewport.Height}{accepted}: nothing says which of the screen's pixels the frame holds.");
    }

    private static int Axis(AIStructValue part, string name, string highName)
    {
        var low = Required(part, name);
        return Scalar(part, highName) is { } high ? (high << 8) | (low & 0xFF) : low;
    }

    private static int Required(AIStructValue part, string name) =>
        Scalar(part, name) ?? throw new AIManifestException($"The manifest's {part.TypeName} has no field '{name}'.");

    private static int Optional(AIStructValue part, string name) => Scalar(part, name) ?? 0;

    private static int? Scalar(AIStructValue part, string name) =>
        part.Fields.TryGetValue(name, out var value) && value is AIScalarValue scalar ? checked((int)scalar.RawValue) : null;
}
