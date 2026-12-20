using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// When the redraw queue drops a write along one axis (ADR 0016 D2.2): the write keeps its place while its stamp lies
/// from <see cref="Before"/> cells before the camera's position to <see cref="After"/> cells after it, and the drain
/// drops it otherwise, since the camera has scrolled its cell out of the tilemap ring and drawn the cell from the world
/// since. Every target's drain reads it from the plan; none computes it.
/// </summary>
/// <param name="Before">The cells a write's stamp may lie before the camera's position.</param>
/// <param name="After">The cells a write's stamp may lie after the camera's position.</param>
public sealed record WorldRedrawStaleness(int Before, int After)
{
    /// <summary>The stamps that keep a write's place: <see cref="Before"/> + <see cref="After"/> + 1.</summary>
    public int Span => Before + After + 1;

    /// <summary>
    /// The drop rule of <paramref name="ring"/>; null without one. A write keeps its place while the camera moves fewer
    /// cells either way than the ring holds beyond the resident ones, less the one the camera streams into next. Stops
    /// the build on a ring that cannot hold its resident cells, and on a ring with no spare cell, where no move would
    /// keep a write's place.
    /// </summary>
    internal static WorldRedrawStaleness? Of(WorldRedrawRing? ring)
    {
        if (ring is null)
        {
            return null;
        }

        if (ring.ResidentCells < 1 || ring.ResidentCells > ring.Cells)
        {
            throw new InternalCompilerError(
                $"A redraw ring of {ring.Cells} cells holds {ring.ResidentCells} resident cells; it holds from 1 to {ring.Cells}.");
        }

        var drift = ring.Cells - ring.ResidentCells - 1;
        if (drift < 0)
        {
            throw new InternalCompilerError(
                $"A redraw ring of {ring.Cells} cells holds {ring.ResidentCells} resident cells, which leaves no spare cell for a write stamped with the camera's position.");
        }

        return new WorldRedrawStaleness(drift, drift);
    }
}
