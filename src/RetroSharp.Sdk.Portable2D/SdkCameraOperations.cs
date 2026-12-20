namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>The Portable2D camera plugin operations, classified once from Portable2D's plugin operation IDs.</summary>
public enum SdkCameraOperationKind
{
    Init,
    SetPosition,
    Apply,
    ReadX,
    ReadY,
    VerticalScrollMax,
    FollowVerticalLimit,
}

/// <summary>Single classification table for Portable2D's camera plugin operations.</summary>
public static class SdkCameraOperations
{
    public static bool TryClassify(TargetIntrinsicDescriptor descriptor, out SdkCameraOperationKind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.CameraInitOperationId:
                kind = SdkCameraOperationKind.Init;
                return true;
            case Portable2DIds.CameraSetPositionOperationId:
                kind = SdkCameraOperationKind.SetPosition;
                return true;
            case Portable2DIds.CameraApplyOperationId:
                kind = SdkCameraOperationKind.Apply;
                return true;
            case Portable2DIds.CameraXOperationId:
                kind = SdkCameraOperationKind.ReadX;
                return true;
            case Portable2DIds.CameraYOperationId:
                kind = SdkCameraOperationKind.ReadY;
                return true;
            case Portable2DIds.CameraVerticalScrollMaxOperationId:
                kind = SdkCameraOperationKind.VerticalScrollMax;
                return true;
            case Portable2DIds.CameraFollowVerticalLimitOperationId:
                kind = SdkCameraOperationKind.FollowVerticalLimit;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    /// <summary>Returns the inline byte estimate table for camera operations on a target machine extension.</summary>
    public static IReadOnlyDictionary<string, int> InlineBytes(int setPositionBytes, int? applyBytes = null)
    {
        var table = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [Portable2DIds.CameraSetPositionOperationId] = setPositionBytes,
        };
        if (applyBytes is { } apply)
        {
            table[Portable2DIds.CameraApplyOperationId] = apply;
        }

        return table;
    }
}
