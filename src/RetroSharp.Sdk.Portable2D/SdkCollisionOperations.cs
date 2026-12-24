namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>The Portable2D collision query plugin operations, classified once from Portable2D's plugin operation IDs.</summary>
public enum SdkCollisionOperationKind
{
    WorldRun,
    WorldAabbTiles,
    WorldAabbHitTop,
    CameraAabbTiles,
    CameraAabbHitTop,
    WorldTileKindScan,
    WorldTileFlagsAt,
}

/// <summary>Single classification table for Portable2D's collision query plugin operations.</summary>
public static class SdkCollisionOperations
{
    public static bool TryClassify(TargetIntrinsicDescriptor descriptor, out SdkCollisionOperationKind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.WorldRunOperationId:
                kind = SdkCollisionOperationKind.WorldRun;
                return true;
            case Portable2DIds.WorldAabbTilesOperationId:
                kind = SdkCollisionOperationKind.WorldAabbTiles;
                return true;
            case Portable2DIds.WorldAabbHitTopOperationId:
                kind = SdkCollisionOperationKind.WorldAabbHitTop;
                return true;
            case Portable2DIds.CameraAabbTilesOperationId:
                kind = SdkCollisionOperationKind.CameraAabbTiles;
                return true;
            case Portable2DIds.CameraAabbHitTopOperationId:
                kind = SdkCollisionOperationKind.CameraAabbHitTop;
                return true;
            case Portable2DIds.WorldTileKindScanOperationId:
                kind = SdkCollisionOperationKind.WorldTileKindScan;
                return true;
            case Portable2DIds.WorldTileFlagsAtOperationId:
                kind = SdkCollisionOperationKind.WorldTileFlagsAt;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
