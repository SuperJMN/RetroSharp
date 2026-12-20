using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Sdk.Portable2D.NES;

public static class NesWorldPackInspector
{
    public static WorldPackInspection Inspect(string path) =>
        WorldPackInspector.Inspect(
            path,
            NesObjectPatternTable.FirstTile,
            (mapPath, firstGeneratedTile) => NesTiledWorldImporter.CompileWorldPack(mapPath, firstGeneratedTile),
            compiled => compiled.Pack,
            compiled => compiled.SerializedBytes,
            compiled => compiled.GeneratedTileData);
}
