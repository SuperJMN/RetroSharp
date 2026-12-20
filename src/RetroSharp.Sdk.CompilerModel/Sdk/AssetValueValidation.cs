using System.Text.Json;
using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

public static class AssetValueValidation
{
    public static string RequiredString(
        JsonElement element,
        string property,
        string path,
        string assetDescription)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"{assetDescription} '{Path.GetFileName(path)}' must declare string property '{property}'.");
        }

        return value.GetString() ?? "";
    }

    public static byte CheckedFrameDelta(string path, int currentFrame, int nextFrame, string outOfRangeMessage)
    {
        var frames = nextFrame - currentFrame;
        if (frames < 0)
        {
            throw new InternalCompilerError($"Resource '{path}' has frames out of order: {currentFrame} then {nextFrame}.");
        }

        if (frames > byte.MaxValue)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, outOfRangeMessage);
        }

        return (byte)frames;
    }
}
