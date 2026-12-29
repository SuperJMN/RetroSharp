namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// One compiled map slice within a multi-map <see cref="GameBoyCompositeWorld"/>, which the static setup reads; the ROM
/// and the run time read it as plain data (<see cref="Lowering.GameBoyMapImage"/>).
/// </summary>
internal sealed record GameBoyCompiledMap(
    WorldAssetDeclaration Declaration,
    GameBoyTiledWorldPack World,
    byte[] TileMap,
    int OriginTileX,
    byte RuntimeId,
    bool RepeatsHorizontally)
{
    public int Width => World.LoweredMap.Width;

    public int Height => World.LoweredMap.Height;

    public int StreamY => World.LoweredMap.StreamY;

    /// <summary>The map's own background tiles.</summary>
    public int TileCount => World.GeneratedTileData.Length / 16;
}

/// <summary>
/// Passive compiled multi-map layout populated by a <see cref="Lowering.GameBoyMachineExtension"/>
/// during program preparation and read by the static setup, which leaves it to the ROM and the run time as plain data
/// (<see cref="Lowering.GameBoyActivatedMaps"/>).
/// </summary>
internal sealed class GameBoyCompositeWorld
{
    private readonly IReadOnlyDictionary<string, GameBoyCompiledMap> mapsBySymbol;

    internal GameBoyCompositeWorld(
        IReadOnlyList<GameBoyCompiledMap> maps,
        GameBoyTiledWorldPack compositeWorld,
        GameBoyMapLayout layout)
    {
        Maps = maps;
        CompositeWorld = compositeWorld;
        Size = layout.Size;
        StartupMapId = layout.StartupId;
        FirstSceneTile = layout.FirstSceneTile;
        mapsBySymbol = maps.ToDictionary(map => map.Declaration.Handle.Symbol, StringComparer.Ordinal);
    }

    public IReadOnlyList<GameBoyCompiledMap> Maps { get; }

    public GameBoyTiledWorldPack CompositeWorld { get; }

    public GameBoyCompositeSize Size { get; }

    public byte StartupMapId { get; }

    /// <summary>The first background slot of every map's own tiles (<see cref="GameBoyBackgroundTiles"/>).</summary>
    public int FirstSceneTile { get; }

    /// <summary>The background tiles the maps take from <see cref="FirstSceneTile"/>: those of the largest.</summary>
    public int SceneTileRoom => Maps.Max(map => map.TileCount);

    /// <summary>The map shown at boot, if any.</summary>
    public GameBoyCompiledMap? StartupMap => Maps.FirstOrDefault(map => map.RuntimeId == StartupMapId);

    public GameBoyCompiledMap Resolve(string symbol) =>
        mapsBySymbol.TryGetValue(symbol, out var map)
            ? map
            : throw new InternalCompilerError($"Unknown compiled Game Boy map '{symbol}'.");
}
