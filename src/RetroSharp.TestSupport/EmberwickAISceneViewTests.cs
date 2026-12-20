namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The scene view of <c>samples/emberwick-ai</c> (#4464): on a console that gives no video memory, as RetroArch's cores
/// for the NES and the Master System, <c>look</c> draws the scene from the bundle's map and the target's art, as the game
/// shows it now; and on every console it draws the companion's room around her when she is elsewhere. The picture is
/// checked against the map as the build's importer reads it, drawn with the image the target's importer reads. Each
/// target project derives a sealed class naming its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class EmberwickAISceneViewTests
{
    // The sample's own overworld, with the house (#4477), and the cave's entry, which it shares from samples/shared/emberwick.
    private const string World = "samples/emberwick-ai/assets/maps/world.tmj";
    private const string Entry = "samples/shared/emberwick/assets/maps/entry.tmj";

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The file of the overworld's tileset image the target's build reads: its variant when it has one.</summary>
    internal abstract string WorldArt { get; }

    // The Tree, Lake and Signpost scenes of #4457.
    [Theory]
    [InlineData(216, 192, "Up")]
    [InlineData(432, 336, "Right")]
    [InlineData(352, 228, "Up")]
    public async Task A_look_around_the_hero_on_a_console_with_no_video_memory_is_the_map_drawn_with_the_targets_art(int x, int y, string facing)
    {
        await using var game = await StartAsync();
        game.Player.PlaceHero(x, y, facing);
        await game.StepAsync(180);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));

        var picture = look.Picture!;
        Assert.Equal((AILookSource.Map, "World"), (look.Source, look.Room));
        Assert.Equal((x, y), (look.Hero.X, look.Hero.Y));
        // The window is 64 by 64 of the scene's pixels around the centre of the hero's 16x16 body, at 4x.
        Assert.Equal((x + 8 - 32, y + 8 - 32, 256, 256, 4), (picture.WorldX, picture.WorldY, picture.Width, picture.Height, picture.Scale));
        Assert.Equal(MapWindow(World, picture.WorldX, picture.WorldY, 64, 64), EmberwickAIHeadlessGame.Colors(picture));
        Assert.Equal(picture.Locate(x, y), look.Hero.InPicture);
    }

    // The player's screen, where the camera is not known: the window of the target's screen around the hero's centre,
    // at 2x.
    [Fact]
    public async Task A_look_at_the_screen_on_a_console_with_no_video_memory_is_the_targets_screen_of_the_map_around_the_hero()
    {
        await using var game = await StartAsync();
        game.Player.PlaceHero(216, 192, "Up");
        await game.StepAsync(180);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        var picture = look.Picture!;
        var (width, height) = Target.Id switch
        {
            "gb" or "gg" => (160, 144),
            "sms" => (256, 192),
            "nes" => (256, 240),
            _ => throw new InvalidOperationException(Target.Id),
        };
        Assert.Equal((AILookSource.Map, "World"), (look.Source, look.Room));
        Assert.Equal((224 - (width / 2), 200 - (height / 2), width * 2, height * 2, 2), (picture.WorldX, picture.WorldY, picture.Width, picture.Height, picture.Scale));
        Assert.Equal(MapWindow(World, picture.WorldX, picture.WorldY, width, height), EmberwickAIHeadlessGame.Colors(picture));
    }

    // The bundle carries the target's art under the name the tileset gives it.
    [Fact]
    public void The_bundle_carries_the_tileset_image_the_targets_build_reads()
    {
        var bundle = Build().Bundle;

        Assert.Equal(
            File.ReadAllBytes(TestRepository.File($"samples/shared/emberwick/assets/tilesets/{WorldArt}")),
            File.ReadAllBytes(Path.Combine(bundle.Root, "shared", "emberwick", "assets", "tilesets", "world.png")));
    }

    // The chest behind the hedge: beside it, the hero touches it, the game draws it open, and the picture shows the tile
    // the tileset names chest-open in its cell.
    [Fact]
    public async Task After_the_hero_opens_the_chest_the_scene_view_shows_it_open()
    {
        await using var game = await StartAsync();
        game.Player.PlaceHero(528, 80, "Right");
        await game.StepAsync(60);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));

        var picture = look.Picture!;
        var closed = MapWindow(World, picture.WorldX, picture.WorldY, 64, 64);
        var open = MapWindow(World, picture.WorldX, picture.WorldY, 64, 64, (34, 5, "chest-open"));
        Assert.NotEqual(closed, open);
        Assert.Equal(open, EmberwickAIHeadlessGame.Colors(picture));
    }

    // Lyra sent to the cave's entry by her Teleport tool while the hero stands in the overworld: a look around her draws the
    // entry around her; a place of the overworld off the hero's screen, where neither stands, is refused. The hero stands
    // where the picture's part of the entry lies in the overworld, so that neither he nor the cell in front of him is placed
    // in a picture of another room.
    [Fact]
    public async Task A_look_around_the_companion_in_another_room_shows_her_room_and_a_place_where_neither_stands_is_refused()
    {
        await using var game = await StartAsync();
        game.Player.PlaceHero(56, 72, "Up");
        await game.StepAsync(180);
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "Entry", ["targetX"] = 64, ["targetY"] = 64 });
        await game.StepAsync(12);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around, AILookCentre.Companion));
        var elsewhere = await Assert.ThrowsAsync<ArgumentException>(() => game.Runtime.LookAsync(new AILookRequest(AILookForm.Around, AILookCentre.Position, 216 + 400, 192)));

        var picture = look.Picture!;
        Assert.Equal((AILookSource.Map, "Entry"), (look.Source, look.Room));
        Assert.Equal((64, 64, "Entry"), (look.Companion!.X, look.Companion.Y, look.Companion.Room));
        Assert.Equal((32, 32), (picture.WorldX, picture.WorldY));
        Assert.Equal(MapWindow(Entry, 32, 32, 64, 64), EmberwickAIHeadlessGame.Colors(picture));
        Assert.Equal(picture.Locate(64, 64), look.Companion.InPicture);
        Assert.Null(look.Hero.InPicture);
        Assert.Null(look.Ahead!.InPicture);
        Assert.Contains("is not on the player's screen", elsewhere.Message, StringComparison.Ordinal);
    }

    private Task<EmberwickAIHeadlessGame> StartAsync() => EmberwickAIHeadlessGame.StartAsync(Target);

    private (TargetBuild Build, AIGameBundle Bundle) Build() => EmberwickAIHeadlessGame.Build(Target);

    // The 'width' by 'height' pixels of a map file from (left, top), as the build's importer reads its scene layer, each cell
    // drawn from its tile in the image the target's importer reads, a pixel under half opaque black; with a cell changed to
    // the tile its tileset names.
    private uint[] MapWindow(string map, int left, int top, int width, int height, params (int Column, int Row, string Tile)[] changed)
    {
        var read = LogicalTiledMapImporter.Load(TestRepository.File(map));
        var images = read.Tilesets.ToDictionary(tileset => tileset, tileset => new TiledTilesetCells(tileset, Target.Id).Image!);
        var gids = (uint[])read.WorldGids.Clone();
        foreach (var (column, row, tile) in changed)
        {
            gids[(row * read.Geometry.SourceWidth) + column] = read.Tilesets
                .SelectMany(tileset => tileset.TileNames.Where(name => name.Value == tile).Select(name => (uint)(tileset.FirstGid + name.Key)))
                .Single();
        }

        var size = read.Geometry.TileScaleX * 8;
        var window = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var gid = gids[(((top + y) / size) * read.Geometry.SourceWidth) + ((left + x) / size)];
                var tileset = read.Tilesets.Last(each => each.FirstGid <= gid);
                var image = images[tileset];
                var local = (int)gid - tileset.FirstGid;
                var at = image.PixelOffset((local % tileset.Columns * tileset.TileWidth) + ((left + x) % size), (local / tileset.Columns * tileset.TileHeight) + ((top + y) % size));
                window[(y * width) + x] = image.RgbaPixels[at + 3] < 128
                    ? 0
                    : ((uint)image.RgbaPixels[at] << 16) | ((uint)image.RgbaPixels[at + 1] << 8) | image.RgbaPixels[at + 2];
            }
        }

        return window;
    }
}
