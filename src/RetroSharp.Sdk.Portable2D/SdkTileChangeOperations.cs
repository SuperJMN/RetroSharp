namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>The Portable2D tile-change and collectible plugin operations, classified once from Portable2D's plugin operation IDs.</summary>
public enum SdkTileChangeOperationKind
{
    ChangeCount,
    ChangeCell,
    ChangeFlags,
    ChangeRow,
    WorldCollect,
    WorldSetTile,
    WorldTileChange,
}

/// <summary>Single classification table for Portable2D's tile-change and collectible plugin operations.</summary>
public static class SdkTileChangeOperations
{
    public static bool Emit(SdkTileChangeOperation operation, Action<SdkCollectWorldTilesCall> collect,
        Action<SdkSetWorldTileCall> set, Action<SdkReadChangeListCall> list, Action<SdkReadWorldTileChangeCall> read)
    {
        switch (operation)
        {
            case SdkCollectWorldTilesCall take: collect(take); break;
            case SdkSetWorldTileCall write: set(write); break;
            case SdkReadChangeListCall entry: list(entry); break;
            case SdkReadWorldTileChangeCall change: read(change); break;
            default: return false;
        }
        return true;
    }

    public static bool TryClassify(TargetIntrinsicDescriptor descriptor, out SdkTileChangeOperationKind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.ChangeCountOperationId:
                kind = SdkTileChangeOperationKind.ChangeCount;
                return true;
            case Portable2DIds.ChangeCellOperationId:
                kind = SdkTileChangeOperationKind.ChangeCell;
                return true;
            case Portable2DIds.ChangeFlagsOperationId:
                kind = SdkTileChangeOperationKind.ChangeFlags;
                return true;
            case Portable2DIds.ChangeRowOperationId:
                kind = SdkTileChangeOperationKind.ChangeRow;
                return true;
            case Portable2DIds.WorldCollectOperationId:
                kind = SdkTileChangeOperationKind.WorldCollect;
                return true;
            case Portable2DIds.WorldSetTileOperationId:
                kind = SdkTileChangeOperationKind.WorldSetTile;
                return true;
            case Portable2DIds.WorldTileChangeOperationId:
                kind = SdkTileChangeOperationKind.WorldTileChange;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
