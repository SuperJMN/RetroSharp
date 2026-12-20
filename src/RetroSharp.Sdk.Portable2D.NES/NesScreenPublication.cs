namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// What a tool that places the console's frame in the scene needs, as the runtime keeps it
/// (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>, #4537), on the NES. Each leaf is a byte or a word of the
/// program's internal 2 KiB RAM, or a constant.
/// <list type="bullet">
/// <item><see cref="ScreenPublication.CameraName"/>: <c>x</c> and <c>y</c>, the scene's pixel the screen's top-left pixel shows (plus
/// <c>xHigh</c>/<c>yHigh</c> when an unpacked 16-bit axis keeps its high byte in page 3, <c>startColumn</c> in 8-pixel
/// cells when a program without a horizontal camera activates scenes with varying narrow-scene image starts, and
/// <c>offsetY</c> when a moving vertical camera shifts the picture down by the bottom overscan inset),
/// together with <c>overscanTop</c> and <c>overscanBottom</c>, the NTSC overscan lines above and below that cores such
/// as FCEUmm crop by default.</item>
/// </list>
/// Portable2D publishes the page's (<see cref="ScreenPublication.PageBandName"/>) itself.
/// </summary>
internal static class NesScreenPublication
{
    // The 8 NTSC top overscan lines cropped by cores such as FCEUmm by default; bottom overscan comes from target capabilities.
    internal const int TopOverscanLines = 8;

    internal static int BottomOverscanLines =>
        NesTarget.Capabilities.CroppedBottomRows * NesTarget.Capabilities.TileSize.Height;

    internal static SdkPluginLinkedStorage Published(Portable2DNesCamera lowerer, SdkPluginMemoryRegion region)
    {
        SdkPluginLinkedStorage Scalar(string type, int address) => SdkPluginLinkedStorage.Scalar(type, region, address);

        var place = new List<SdkPluginLinkedField>();
        switch (lowerer.CameraAxisStorage(ScrollAxes.Horizontal, shown: true))
        {
            case NesScreenAxisStorage.Constant constant:
                place.Add(new("x", SdkPluginLinkedStorage.Constant("i16", constant.Value)));
                break;
            case NesScreenAxisStorage.StartColumn startColumn:
                place.Add(new("x", SdkPluginLinkedStorage.Constant("i16", 0)));
                place.Add(new("startColumn", Scalar("i8", startColumn.Address)));
                break;
            case NesScreenAxisStorage.Word word:
                place.Add(new("x", Scalar("i16", word.Address)));
                break;
            case NesScreenAxisStorage.Byte low:
                place.Add(new("x", Scalar("u8", low.Address)));
                break;
            case NesScreenAxisStorage.SplitWord split:
                place.Add(new("x", Scalar("u8", split.LowAddress)));
                place.Add(new("xHigh", Scalar("i8", split.HighAddress)));
                break;
        }

        var insetY = lowerer.BottomOverscanInset();
        switch (lowerer.CameraAxisStorage(ScrollAxes.Vertical, shown: true))
        {
            case NesScreenAxisStorage.Constant constant:
                place.Add(new("y", SdkPluginLinkedStorage.Constant("i16", constant.Value + insetY)));
                break;
            case NesScreenAxisStorage.Word word:
                place.Add(new("y", Scalar("i16", word.Address)));
                AddOffsetY();
                break;
            case NesScreenAxisStorage.Byte low:
                place.Add(new("y", Scalar("u8", low.Address)));
                AddOffsetY();
                break;
            case NesScreenAxisStorage.SplitWord split:
                place.Add(new("y", Scalar("u8", split.LowAddress)));
                place.Add(new("yHigh", Scalar("i8", split.HighAddress)));
                AddOffsetY();
                break;
        }

        place.Add(new("overscanTop", SdkPluginLinkedStorage.Constant("u8", TopOverscanLines)));
        place.Add(new("overscanBottom", SdkPluginLinkedStorage.Constant("u8", BottomOverscanLines)));
        return SdkPluginLinkedStorage.Struct(ScreenPublication.CameraName, place);

        void AddOffsetY()
        {
            if (insetY != 0)
            {
                place.Add(new("offsetY", SdkPluginLinkedStorage.Constant("u8", insetY)));
            }
        }
    }
}

/// <summary>Where one axis of the NES scroll/position lives at run time.</summary>
internal abstract record NesScreenAxisStorage
{
    public sealed record Constant(int Value) : NesScreenAxisStorage;

    public sealed record StartColumn(ushort Address) : NesScreenAxisStorage;

    public sealed record Byte(ushort Address) : NesScreenAxisStorage;

    public sealed record Word(ushort Address) : NesScreenAxisStorage;

    public sealed record SplitWord(ushort LowAddress, ushort HighAddress) : NesScreenAxisStorage;
}
