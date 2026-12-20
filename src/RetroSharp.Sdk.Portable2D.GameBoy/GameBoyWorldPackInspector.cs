namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;

public static class GameBoyWorldPackInspector
{
    public static WorldPackInspection Inspect(string path) =>
        WorldPackInspector.Inspect(
            path,
            GameBoyBackgroundImage.FirstTile,
            (mapPath, firstTile) => GameBoyTiledMapImporter.CompileWorldPack(mapPath, firstTile),
            compiled => compiled.Pack,
            compiled => compiled.SerializedBytes,
            compiled => compiled.GeneratedTileData);
}
