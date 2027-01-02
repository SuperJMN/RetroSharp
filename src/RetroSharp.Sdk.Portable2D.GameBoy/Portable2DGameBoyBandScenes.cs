namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Sdk.Portable2D.Z80Family;

/// <summary>The scenes of a program that shows bands (<see cref="GameBoyLayers"/>), and the most that one of them takes.</summary>
internal sealed record Portable2DGameBoyBandScenes(IReadOnlyList<(Portable2DZ80FamilyBandScene Scene, GameBoyBandWork Work)> Scenes)
{
    /// <summary>The bands of the program's maps; null where none shows one: a band that lies whole above its scene shows nowhere.</summary>
    internal static Portable2DGameBoyBandScenes? Of(IEnumerable<Portable2DGameBoyMap> maps)
    {
        (Portable2DZ80FamilyBandScene, GameBoyBandWork Work)[] scenes =
        [
            .. from map in maps
               let world = map.World
               where world is { Bands.Count: > 0 }
               select (new Portable2DZ80FamilyBandScene(map.RuntimeId, world.LoweredMap.Height, world.Bands), new GameBoyBandWork(world.Bands)),
        ];
        return scenes.Any(scene => scene.Work.Splits != 0) ? new(scenes) : null;
    }

    internal int MostBands => Scenes.Max(scene => scene.Work.Bands.Count);

    internal int Splits => Scenes.Max(scene => scene.Work.Splits);

    internal int FastRows => Scenes.Max(scene => scene.Work.FastRows);

    internal int ColumnCells => Scenes.Max(scene => scene.Work.ColumnCells);

    internal int Cells => Scenes.Max(scene => scene.Work.Cells);
}
