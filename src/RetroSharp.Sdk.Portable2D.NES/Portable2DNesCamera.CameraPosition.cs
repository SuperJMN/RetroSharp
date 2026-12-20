namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

// A byte of the camera's position as Sprite.DrawWorld and Camera.Follow read it (camera_x, camera_y).
internal enum NesCameraByte
{
    XLow,
    XHigh,
    YLow,
    YHigh,
}

internal sealed partial class Portable2DNesCamera
{
    internal void EmitCameraByteToA(NesCameraByte cameraByte)
    {
        var axis = cameraByte is NesCameraByte.XLow or NesCameraByte.XHigh ? ScrollAxes.Horizontal : ScrollAxes.Vertical;
        var high = cameraByte is NesCameraByte.XHigh or NesCameraByte.YHigh;
        switch (CameraAxisStorage(axis, shown: false))
        {
            case NesScreenAxisStorage.Constant constant:
                builder.LoadAImmediate(high ? (constant.Value >> 8) & 0xFF : constant.Value & 0xFF);
                break;
            case NesScreenAxisStorage.StartColumn:
                if (high)
                {
                    EmitStartColumnSignToA();
                }
                else
                {
                    EmitStartColumnToA(pixels: true);
                }

                break;
            case NesScreenAxisStorage.Byte low:
                if (high)
                {
                    builder.LoadAImmediate(0);
                }
                else
                {
                    EmitLoadAxisByte(low.Address);
                }

                break;
            case NesScreenAxisStorage.Word word:
                EmitLoadAxisByte(high ? checked((ushort)(word.Address + 1)) : word.Address);
                break;
            case NesScreenAxisStorage.SplitWord split:
                EmitLoadAxisByte(high ? split.HighAddress : split.LowAddress);
                break;
        }
    }

    /// <summary>
    /// Single source of truth for where one axis of the NES camera lives: for <paramref name="shown"/> (scroll
    /// registers and <see cref="NesScreenPublication"/>), idle axes fold to constant 0 and packed cameras read their
    /// visible words; for logical reads (<see cref="EmitCameraByteToA"/>), non-image-start axes read the main-thread
    /// camera RAM directly.
    /// </summary>
    public NesScreenAxisStorage CameraAxisStorage(ScrollAxes axis, bool shown)
    {
        if (axis == ScrollAxes.Horizontal)
        {
            if (ImageStartsLeft)
            {
                return ConstantStartColumn is { } start
                    ? new NesScreenAxisStorage.Constant(start * SdkCameraStreamPlan.TilePixels)
                    : new NesScreenAxisStorage.StartColumn(Activation.StartColumn);
            }

            if (shown && (cameraConfig is null || !Streaming.StreamsColumns))
            {
                return new NesScreenAxisStorage.Constant(0);
            }

            return CameraRamAxis(ScrollAxes.Horizontal, visible: shown);
        }

        if (ImageStartRow < 0)
        {
            return new NesScreenAxisStorage.Constant(ImageStartRow * SdkCameraStreamPlan.TilePixels);
        }

        if (!useFourScreenNametables || (shown && (cameraConfig is null || !Streaming.StreamsRows)))
        {
            return new NesScreenAxisStorage.Constant(0);
        }

        return CameraRamAxis(ScrollAxes.Vertical, visible: shown);
    }

    // The RAM location holding an axis of the camera: visible words for scroll capture / screen publication under a
    // packed camera, or the camera's zero-page low byte (plus page-3 high byte when wider than one byte).
    // A program without a camera keeps it at the world's origin.
    private NesScreenAxisStorage CameraRamAxis(ScrollAxes axis, bool visible)
    {
        if (ram.Camera is null)
        {
            return new NesScreenAxisStorage.Constant(0);
        }

        if (axis == ScrollAxes.Horizontal)
        {
            var word = cameraConfig is { } config && !KeepsXInAByte(config);
            if (visible && usePackedColumns)
            {
                return word
                    ? new NesScreenAxisStorage.Word(Packed.VisibleCameraXLow)
                    : new NesScreenAxisStorage.Byte(Packed.VisibleCameraXLow);
            }

            return word
                ? new NesScreenAxisStorage.SplitWord(CameraRam.X, CameraRam.XHigh)
                : new NesScreenAxisStorage.Byte(CameraRam.X);
        }

        var wordY = useFourScreenNametables && cameraConfig is { } yConfig && !KeepsYInAByte(yConfig);
        if (visible && usePackedColumns)
        {
            return wordY
                ? new NesScreenAxisStorage.Word(Packed.VisibleCameraYLow)
                : new NesScreenAxisStorage.Byte(Packed.VisibleCameraYLow);
        }

        return wordY
            ? new NesScreenAxisStorage.SplitWord(CameraRam.Y, CameraRam.YHigh)
            : new NesScreenAxisStorage.Byte(CameraRam.Y);
    }

    private void EmitLoadAxisByte(ushort address)
    {
        if (address <= byte.MaxValue)
        {
            builder.LoadAZeroPage((byte)address);
        }
        else
        {
            builder.LoadAAbsolute(address);
        }
    }
}
