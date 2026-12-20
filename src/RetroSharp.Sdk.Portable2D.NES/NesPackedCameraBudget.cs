namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;

// Public view of the packed-camera staging shape. Budget reporting and format
// documentation consume these numbers instead of restating the runtime layout.
public static class NesPackedCameraBudget
{
    // A streamed column restores the whole buffered band, so its payload can be
    // taller than the visible screen.
    public static int MaximumColumnPayloadTiles => NesPackedCameraRuntime.MaximumColumnPayloadLength;

    public static int MaximumAttributeBytes => NesPackedCameraRuntime.MaximumAttributeBytes;

    // The attribute bytes a column commit of a band this many rows tall writes at most, over every row of the
    // four-screen name tables the band may start at: a band that crosses into the lower name tables takes one
    // partial attribute block more.
    public static int MaximumAttributeBytesOfBand(int rows) =>
        Enumerable.Range(0, NesPackedCameraRuntime.FourScreenRows - rows + 1)
            .Max(start => new NesPackedColumnCommit(start, rows).AttributeCount);

    public static int EdgeSlotBytes =>
        NesPackedCameraRuntime.AttributeStagingOffset + NesPackedCameraRuntime.MaximumAttributeBytes;

    public static int CurrentStagingBytes => NesWorldPackRuntimeLayout.CurrentStagingBytes;

    public static int MaximumStagingBytes => NesWorldPackRuntimeLayout.MaximumStagingBytes;
}
