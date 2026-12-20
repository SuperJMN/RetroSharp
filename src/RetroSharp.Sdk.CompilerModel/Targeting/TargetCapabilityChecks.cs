using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

public static class TargetCapabilityChecks
{
    public static void RequireScrollAxis(SourceSpan span, Target2DCapabilities capabilities, ScrollAxes requestedAxis)
    {
        if (capabilities.SupportsScrollAxis(requestedAxis))
        {
            return;
        }

        throw Diagnostics.Error(
            span,
            DiagnosticCodes.SdkOperationTarget,
            TargetCapabilityErrorFormatter.UnsupportedFeature(
                capabilities,
                FormatScrollAxis(requestedAxis),
                []));
    }

    public static void RequireSpriteTransform(SourceSpan span, Target2DCapabilities capabilities, SpriteTransform requestedTransform)
    {
        if (requestedTransform == SpriteTransform.None || capabilities.SupportsSpriteTransform(requestedTransform))
        {
            return;
        }

        throw Diagnostics.Error(
            span,
            DiagnosticCodes.SdkOperationTarget,
            TargetCapabilityErrorFormatter.UnsupportedFeature(
                capabilities,
                FormatSpriteTransform(requestedTransform),
                []));
    }

    private static string FormatScrollAxis(ScrollAxes axis)
    {
        return axis switch
        {
            ScrollAxes.Horizontal => "horizontal scrolling",
            ScrollAxes.Vertical => "vertical scrolling",
            _ => $"{axis} scrolling",
        };
    }

    private static string FormatSpriteTransform(SpriteTransform transform)
    {
        return transform switch
        {
            SpriteTransform.FlipX => "sprite FlipX",
            SpriteTransform.FlipY => "sprite FlipY",
            _ => $"sprite transform {transform}",
        };
    }
}
