using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D;

public sealed record SpriteFrameAssetContext(
    string AssetDescription,
    string ColorIndexDescription);

public static class SpriteFrameAsset
{
    public static int RoundUp(int value, int unit)
    {
        return ((value + unit - 1) / unit) * unit;
    }

    public static List<List<string>> ValidateFrames(
        List<List<string>>? frames,
        string path,
        SpriteFrameAssetContext context)
    {
        if (frames is null || frames.Count == 0)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' must contain at least one frame.");
        }

        if (frames[0].Count == 0)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' frames must contain at least one row.");
        }

        var height = frames[0].Count;
        var width = frames[0][0].Length;
        if (width == 0)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' frames must contain at least one column.");
        }

        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            var frame = frames[frameIndex];
            if (frame.Count != height)
            {
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' frame {frameIndex} has inconsistent height.");
            }

            for (var rowIndex = 0; rowIndex < frame.Count; rowIndex++)
            {
                var row = frame[rowIndex];
                if (row.Length != width)
                {
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' frame {frameIndex}, row {rowIndex} has inconsistent width.");
                }

                foreach (var pixel in row)
                {
                    if (pixel is < '0' or > '3')
                    {
                        throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{context.AssetDescription} '{Path.GetFileName(path)}' can only use {context.ColorIndexDescription} 0, 1, 2, and 3.");
                    }
                }
            }
        }

        return frames;
    }

}
