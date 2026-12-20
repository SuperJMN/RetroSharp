namespace RetroSharp.Cli.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

// Emberwick's overworld, samples/shared/emberwick's and samples/emberwick-ai's own with its house (#4477): the hedge of bushes
// stands between the hero's start and the wand's chest, and the sword opens it. The hero's body is 16x16 on the map's
// 16-pixel grid, so he moves between two cells only through a cell both border: what he reaches is the 4-connected cells
// whose tiles their tileset does not mark solid.
public sealed class EmberwickWorldMapTests
{
    public static TheoryData<string> Maps => new()
    {
        "samples/shared/emberwick/assets/maps/world.tmj",
        "samples/emberwick-ai/assets/maps/world.tmj",
    };

    [Theory]
    [MemberData(nameof(Maps))]
    public void The_hedge_stands_between_the_start_and_the_chest(string path)
    {
        var map = World.Read(path);

        var reached = map.Reach(cut: []);

        Assert.NotEmpty(map.Bushes);
        Assert.DoesNotContain(map.Beside(map.Chest), reached.Contains);
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void Cutting_one_bush_of_the_hedge_opens_the_way_to_the_chest(string path)
    {
        var map = World.Read(path);

        var gates = map.Bushes.Where(bush => map.Beside(map.Chest).Any(map.Reach(cut: [bush]).Contains)).ToArray();

        Assert.NotEmpty(gates);
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void With_the_hedge_cut_the_hero_reaches_every_object_of_the_map(string path)
    {
        var map = World.Read(path);

        var reached = map.Reach(cut: map.Bushes);

        var unreached = map.Objects.Where(cells => !cells.Any(cell => reached.Contains(cell) || map.Beside(cell).Any(reached.Contains))).ToArray();
        Assert.Empty(unreached);
    }

    private sealed record World(int Width, int Height, bool[] Solid, IReadOnlyList<(int Column, int Row)> Bushes, (int Column, int Row) Chest, (int Column, int Row) Start, IReadOnlyList<(int Column, int Row)[]> Objects)
    {
        // The map as the game's build imports it: its world layer's tiles, each with its tileset's collision and kinds,
        // and its objects.
        public static World Read(string path)
        {
            var map = LogicalTiledMapImporter.Load(TestRepository.File(path));
            var (width, height, cell) = (map.Geometry.SourceWidth, map.Geometry.SourceHeight, map.Tilesets.Select(each => each.TileWidth).Distinct().Single());
            var tiles = map.WorldGids
                .Select(gid => (int)LogicalTileset.CleanTiledGid(gid))
                .Select(gid => (Tileset: map.Tilesets.LastOrDefault(each => each.FirstGid <= gid), Gid: gid))
                .Select(tile => (tile.Tileset, Id: tile.Gid - (tile.Tileset?.FirstGid ?? 0)))
                .ToArray();
            string? Kind(int index) => tiles[index].Tileset?.TileKinds.GetValueOrDefault(tiles[index].Id);
            (int, int) At(int index) => (index % width, index / width);

            // The cells an object's box covers, a point's the one it lies in.
            (int Column, int Row)[] Covered(LogicalActorSpawn box) =>
                [.. from column in Enumerable.Range(box.X / cell, (box.X + Math.Max(1, box.Width) - 1) / cell - box.X / cell + 1)
                    from row in Enumerable.Range(box.Y / cell, (box.Y + Math.Max(1, box.Height) - 1) / cell - box.Y / cell + 1)
                    select (column, row)];

            var objects = map.ActorSpawnLayers.Values.SelectMany(layer => layer).ToArray();
            return new World(
                width,
                height,
                tiles.Select(tile => tile.Tileset?.TileFlags.GetValueOrDefault(tile.Id).HasFlag(WorldTileFlags.Solid) == true).ToArray(),
                Enumerable.Range(0, tiles.Length).Where(i => Kind(i) == "Bush").Select(At).ToArray(),
                At(Enumerable.Range(0, tiles.Length).Single(i => Kind(i) == "Chest")),
                Covered(objects.Single(o => o.Name == "start"))[0],
                objects.Where(o => o.Width > 0 && o.Height > 0).Select(Covered).ToArray());
        }

        public IEnumerable<(int Column, int Row)> Beside((int Column, int Row) cell) =>
            [(cell.Column - 1, cell.Row), (cell.Column + 1, cell.Row), (cell.Column, cell.Row - 1), (cell.Column, cell.Row + 1)];

        // The cells the hero walks to from the start, with the bushes named cut.
        public HashSet<(int Column, int Row)> Reach(IReadOnlyCollection<(int Column, int Row)> cut)
        {
            bool Free((int Column, int Row) cell) =>
                cell.Column >= 0 && cell.Column < Width && cell.Row >= 0 && cell.Row < Height &&
                (!Solid[cell.Row * Width + cell.Column] || cut.Contains(cell));

            Assert.True(Free(Start), $"The start {Start} is not a free cell.");
            var reached = new HashSet<(int Column, int Row)> { Start };
            var open = new Queue<(int Column, int Row)>([Start]);
            while (open.TryDequeue(out var cell))
            {
                foreach (var next in Beside(cell).Where(Free).Where(reached.Add))
                {
                    open.Enqueue(next);
                }
            }

            return reached;
        }
    }
}
