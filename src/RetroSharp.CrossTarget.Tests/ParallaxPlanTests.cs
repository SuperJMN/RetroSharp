using System.Text.Json;
using RetroSharp.Cli.Tests;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

namespace RetroSharp.CrossTarget.Tests;

// How the layers of the parallax maps are grouped and shown, on a screen of 160x144 pixels with a tile map of 32x32
// cells, by consoles that take a number of bands and of planes.
public sealed class ParallaxPlanTests
{
    [Fact]
    public void Layers_that_share_no_row_are_each_a_band_at_its_own_speed()
    {
        var plan = Plan(Sample("landscape"), new Takes(bands: 5));

        Assert.Equal(["background", "ridge", "hills", "trees", "scene", "foreground"], plan.Groups.Select(Names));
        Assert.Equal(
            [LayerShow.Band, LayerShow.Band, LayerShow.Band, LayerShow.Band, LayerShow.Merged, LayerShow.Band],
            plan.Groups.Select(group => group.Show));
        Assert.Equal([(0, 3), (3, 3), (6, 3), (9, 3), (12, 4), (16, 16)], plan.Groups.Select(group => (group.FirstRow, group.Rows)));
        Assert.All(plan.Groups.Where(group => group.Show == LayerShow.Band), group => Assert.Equal(new LayerCost(2, 40), group.Cost));
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void A_layer_the_console_has_no_band_left_for_is_drawn_with_the_scene_and_the_build_warns_of_it()
    {
        var plan = Plan(Sample("landscape"), new Takes(bands: 2));

        Assert.Equal(
            [LayerShow.Band, LayerShow.Band, LayerShow.Merged, LayerShow.Merged, LayerShow.Merged, LayerShow.Merged],
            plan.Groups.Select(group => group.Show));
        Assert.Equal(["no band is left", "no plane is left"], plan.Groups[2].Limits);
        Assert.Empty(plan.Scene.Limits);
        var warnings = plan.Warnings.ToArray();
        Assert.Equal(3, warnings.Length);
        Assert.All(warnings, warning => Assert.Equal("RS2006", warning.Code));
        Assert.Contains("Tiled layer 'hills' is drawn with the scene and moves as it does: its parallax factor (0.3, 1) shows as (1, 1), because no band is left, and no plane is left.", warnings[0].Message);
        Assert.Contains("'trees'", warnings[1].Message);
        Assert.Contains("'foreground'", warnings[2].Message);
        Assert.EndsWith("landscape.tmj", warnings[0].Location.Document!.Path);

        var report = plan.Report("Landscape");
        Assert.Equal("Landscape", report.Scene);
        Assert.Equal(["band", "band", "merged", "merged", "merged", "merged"], report.Groups.Select(group => group.Shown));
        Assert.Equal([0.15, 1], report.Groups[1].Factor);
        Assert.Equal([0.15, 1], report.Groups[1].EffectiveFactor);
        Assert.Equal([0.3, 1], report.Groups[2].Factor);
        Assert.Equal([1, 1], report.Groups[2].EffectiveFactor);
        Assert.Equal((2, 40), (report.Groups[1].RamBytes, report.Groups[1].FrameCycles));
        Assert.Equal((0, 0), (report.Groups[2].RamBytes, report.Groups[2].FrameCycles));
    }

    [Fact]
    public void Neighbouring_layers_of_equal_motion_are_one_group_and_those_that_move_as_the_scene_need_no_form()
    {
        var landscape = Sample("landscape");
        var map = With(landscape, layer => layer.Name switch
        {
            "ridge" => layer with { ParallaxX = 0.3 },
            "trees" => layer with { ParallaxX = 1 },
            _ => layer,
        });

        var plan = Plan(map, new Takes(bands: 5));

        Assert.Equal(["background", "ridge+hills", "trees+scene", "foreground"], plan.Groups.Select(Names));
        Assert.Equal((3, 6, LayerShow.Band), (plan.Groups[1].FirstRow, plan.Groups[1].Rows, plan.Groups[1].Show));
        Assert.Same(plan.Groups[2], plan.Scene);
        Assert.Empty(Plan(map, LayerConsole.None).Warnings.Where(warning => warning.Message.Contains("'trees'")));
    }

    [Theory]
    [InlineData(ScrollAxes.None)]
    [InlineData(ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    public void A_layer_at_the_speed_of_the_scene_needs_no_form_wherever_its_offset_puts_it(ScrollAxes repeats)
    {
        var map = Map(
            new LogicalTileLayer(1, "moved", Rows(0, 40)) { OffsetX = 16, OffsetY = 8 },
            new LogicalTileLayer(2, "scene", Rows(10, 30)));
        var console = new Takes(bands: 1, planes: 1);

        var plan = LayerPlan.Create(map, View with { Repeats = repeats }, console);

        Assert.All(plan.Groups, group => Assert.Equal(LayerShow.Merged, group.Show));
        Assert.Equal(0, console.Asked);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Equal_layers_with_another_between_them_stay_apart_so_the_order_they_are_painted_in_holds()
    {
        var map = With(Sample("landscape"), layer => layer.Name == "hills" ? layer with { ParallaxX = 0 } : layer);

        Assert.Equal(["background", "ridge", "hills", "trees", "scene", "foreground"], Plan(map, new Takes(bands: 5)).Groups.Select(Names));
    }

    [Fact]
    public void A_layer_behind_the_openings_of_the_scene_takes_no_band_but_a_plane()
    {
        var overlap = Sample("overlap");

        var merged = Plan(overlap, new Takes(bands: 5));
        var background = merged.Groups[0];
        Assert.Equal(LayerShow.Merged, background.Show);
        Assert.Equal(["a band cannot hold it, as it shares scanlines with layer 'scene' somewhere in the camera's range", "no plane is left"], background.Limits);
        Assert.Contains("'background'", Assert.Single(merged.Warnings).Message);

        var plane = Plan(overlap, new Takes(bands: 5, planes: 1));
        Assert.Equal(LayerShow.Plane, plane.Groups[0].Show);
        Assert.Empty(plane.Warnings);
    }

    [Fact]
    public void A_band_lies_over_a_layer_that_has_a_plane_of_its_own()
    {
        var map = Map(
            new LogicalTileLayer(1, "far", Rows(0, 40)) { ParallaxX = 0.25 },
            new LogicalTileLayer(2, "near", Rows(0, 6)) { ParallaxX = 0.5 },
            new LogicalTileLayer(3, "scene", Rows(10, 30)));

        var plan = Plan(map, new Takes(bands: 1, planes: 1));

        Assert.Equal([LayerShow.Plane, LayerShow.Band, LayerShow.Merged], plan.Groups.Select(group => group.Show));
        // Without the plane the layer behind is in the scene's picture, where the two would share scanlines.
        Assert.Equal(LayerShow.Merged, Plan(map, new Takes(bands: 1)).Groups[1].Show);
    }

    [Theory]
    // The clouds stay at the top of the screen and the scene scrolls up under them.
    [InlineData(0, LayerShow.Merged)]
    // The clouds scroll up with the scene, always above it.
    [InlineData(1, LayerShow.Band)]
    public void Layers_apart_where_the_camera_starts_are_bands_only_if_they_stay_apart_over_its_whole_range(double factorY, LayerShow shown)
    {
        var clouds = new LogicalTileLayer(1, "clouds", Rows(0, 6)) { ParallaxX = 0.5, ParallaxY = factorY };
        var map = Map(clouds, new LogicalTileLayer(2, "scene", Rows(10, 30)));
        var (cloudsY, sceneY) = (map.Motion(clouds, View.Screen).Y, map.Motion(map.Scene, View.Screen).Y);
        Assert.True(48 - cloudsY.At(0) <= 80 - sceneY.At(0), "The clouds and the scene already share scanlines where the camera starts.");

        var plan = Plan(map, new Takes(bands: 1));

        Assert.Equal(shown, plan.Groups[0].Show);
    }

    [Fact]
    public void A_layer_in_front_of_one_it_covers_takes_no_plane_behind_the_scene()
    {
        var map = Map(
            new LogicalTileLayer(1, "far", Rows(0, 40)) { ParallaxX = 0.25 },
            new LogicalTileLayer(2, "near", Rows(0, 40)) { ParallaxX = 0.5 },
            new LogicalTileLayer(3, "scene", Rows(10, 30)));

        var plan = Plan(map, new Takes(planes: 2));

        Assert.Equal([LayerShow.Plane, LayerShow.Merged, LayerShow.Merged], plan.Groups.Select(group => group.Show));
        Assert.Contains("a plane behind the scene's cannot hold it, as it covers layer 'far' somewhere in the camera's range", plan.Groups[1].Limits);
    }

    [Fact]
    public void Over_a_scene_that_repeats_a_layer_at_another_speed_is_drawn_with_the_scene_unasked()
    {
        var console = new Takes(bands: 5);

        var plan = LayerPlan.Create(Sample("landscape"), View with { Repeats = ScrollAxes.Horizontal }, console);

        Assert.All(plan.Groups, group => Assert.Equal(LayerShow.Merged, group.Show));
        Assert.Equal(["the scene repeats horizontally, where a layer at another speed would jump"], plan.Groups[0].Limits);
        Assert.Equal(0, console.Asked);
    }

    [Fact]
    public void A_group_is_resident_when_the_tile_map_holds_all_the_camera_can_show_of_it()
    {
        var plan = Plan(Sample("landscape"), new Takes(bands: 5));

        // Over the camera's 416 pixels the sky never moves and the ridge moves 62, which with the screen's 160 fit the tile
        // map's 256; the hills move 125, which do not.
        var report = plan.Report("Landscape").Groups;
        Assert.Equal([true, true, false, false, null, false], report.Select(group => group.Resident));
    }

    [Theory]
    // The layer moves 48 pixels under a camera that moves 96, so the screen shows 208 pixels of it: 26 cells. Down it moves
    // as the scene does, which is 40 cells high. The art is in the first 6, and a tile map of fewer than 40 would show it
    // again below.
    [InlineData(26, 40, true)]
    [InlineData(25, 40, false)]
    [InlineData(26, 39, false)]
    public void A_group_is_resident_when_no_cell_of_its_art_shows_twice_in_the_tile_map(int columns, int rows, bool resident)
    {
        var map = Map(new LogicalTileLayer(1, "far", Rows(0, 6)) { ParallaxX = 0.5 }, new LogicalTileLayer(2, "scene", Rows(10, 30)));

        var plan = LayerPlan.Create(map, View with { Buffer = new Size2D(columns, rows) }, new Takes(bands: 1));

        Assert.Equal(resident, plan.Groups[0].Resident);
    }

    [Theory]
    // The camera may leave the scene on X, where the layer then goes past any tile map unless it stands still.
    [InlineData(0.5, false)]
    [InlineData(0, true)]
    public void A_layer_that_moves_with_a_camera_nothing_bounds_is_not_resident(double factorX, bool resident)
    {
        var map = Map(new LogicalTileLayer(1, "far", Rows(0, 6)) { ParallaxX = factorX, ParallaxY = 0 }, new LogicalTileLayer(2, "scene", Rows(10, 30)));
        var free = View with { Free = ScrollAxes.Horizontal };

        Assert.True(LayerPlan.Create(map, View, new Takes(planes: 1)).Groups[0].Resident);
        Assert.Equal(resident, LayerPlan.Create(map, free, new Takes(planes: 1)).Groups[0].Resident);
    }

    [Fact]
    public void A_resident_group_is_drawn_from_the_first_cell_the_camera_shows_of_it()
    {
        // The offset draws the layer 20 pixels to the right and 12 up of where its art lies.
        var map = Map(
            new LogicalTileLayer(1, "far", Rows(0, 40)) { ParallaxX = 0, ParallaxY = 0, OffsetX = 20, OffsetY = -12 },
            new LogicalTileLayer(2, "scene", Rows(10, 30)));

        Assert.Equal((-3, 1), Plan(map, new Takes(planes: 1)).Groups[0].DrawnFrom);
    }

    [Fact]
    public void Neighbours_that_move_alike_on_one_axis_only_are_two_groups()
    {
        var map = Map(
            new LogicalTileLayer(1, "far", Rows(0, 3)) { ParallaxX = 0.5 },
            new LogicalTileLayer(2, "near", Rows(3, 3)) { ParallaxX = 0.5, ParallaxY = 0.5 },
            new LogicalTileLayer(3, "scene", Rows(10, 30)));

        Assert.Equal(["far", "near", "scene"], Plan(map, LayerConsole.None).Groups.Select(Names));
    }

    [Fact]
    public void A_layer_over_rows_of_one_behind_it_takes_a_plane_when_their_columns_stay_apart()
    {
        // Over the camera's 96 pixels the two move 24 apart, and 192 lie between them.
        var map = Map(
            new LogicalTileLayer(1, "left", Cells(0, 40, 0, 4)) { ParallaxX = 0.25 },
            new LogicalTileLayer(2, "right", Cells(0, 40, 28, 4)) { ParallaxX = 0.5 },
            new LogicalTileLayer(3, "scene", Rows(10, 30)));

        var plan = Plan(map, new Takes(planes: 2));

        Assert.Equal([LayerShow.Plane, LayerShow.Plane, LayerShow.Merged], plan.Groups.Select(group => group.Show));
    }

    [Fact]
    public void A_layer_apart_from_another_where_that_one_moves_by_itself_takes_no_band_if_it_meets_it_drawn_with_the_scene()
    {
        // The clouds and the lamps keep their place on the screen, 32 scanlines apart, but the lamps may be drawn with
        // the scene, which scrolls them up through the clouds.
        var map = Map(
            new LogicalTileLayer(1, "clouds", Rows(0, 6)) { ParallaxX = 0.5, ParallaxY = 0 },
            new LogicalTileLayer(2, "lamps", Rows(10, 5)) { ParallaxX = 0.25, ParallaxY = 0 },
            new LogicalTileLayer(3, "scene", Rows(30, 10)));

        var plan = Plan(map, new Takes(bands: 1));

        Assert.Equal(LayerShow.Merged, plan.Groups[0].Show);
        Assert.Contains("a band cannot hold it, as it shares scanlines with layer 'lamps' somewhere in the camera's range", plan.Groups[0].Limits);
    }

    [Fact]
    public void A_layer_drawn_with_the_scene_lies_where_its_offset_puts_it()
    {
        // As above, but the lamps' offset draws them 160 pixels lower, under the scene's rows, where no scroll of the
        // scene takes them up to the clouds.
        var map = Map(
            new LogicalTileLayer(1, "clouds", Rows(0, 6)) { ParallaxX = 0.5, ParallaxY = 0 },
            new LogicalTileLayer(2, "lamps", Rows(10, 5)) { ParallaxX = 0.25, ParallaxY = 0, OffsetY = 160 },
            new LogicalTileLayer(3, "scene", Rows(30, 10)));

        var plan = Plan(map, new Takes(bands: 1));

        Assert.Equal(LayerShow.Band, plan.Groups[0].Show);
    }

    [Fact]
    public void A_scene_that_repeats_down_keeps_the_bands_of_layers_that_move_down_as_it_does()
    {
        var map = Map(
            new LogicalTileLayer(1, "across", Rows(0, 3)) { ParallaxX = 0.5 },
            new LogicalTileLayer(2, "down", Rows(3, 3)) { ParallaxY = 0.5 },
            new LogicalTileLayer(3, "scene", Rows(10, 30)));

        var plan = LayerPlan.Create(map, View with { Repeats = ScrollAxes.Vertical }, new Takes(bands: 2));

        Assert.Equal([LayerShow.Band, LayerShow.Merged, LayerShow.Merged], plan.Groups.Select(group => group.Show));
        Assert.Equal(["the scene repeats vertically, where a layer at another speed would jump"], plan.Groups[1].Limits);
    }

    [Fact]
    public void A_playfield_shorter_than_the_screen_lets_the_camera_go_further_down()
    {
        // The sky keeps its place at the top and the scene's first row lies under it where the camera ends over a
        // playfield of the screen's height; over one 16 scanlines shorter it scrolls 16 further, into the sky.
        var map = Map(
            new LogicalTileLayer(1, "sky", Rows(0, 6)) { ParallaxX = 0.5, ParallaxY = 0 },
            new LogicalTileLayer(2, "scene", Rows(28, 12)));

        LayerShow Shown(int playfield) =>
            LayerPlan.Create(map, View with { PlayfieldHeight = playfield }, new Takes(bands: 1)).Groups[0].Show;

        Assert.Equal((LayerShow.Band, LayerShow.Merged), (Shown(144), Shown(128)));
    }

    [Fact]
    public void Tiles_of_the_scene_layer_outside_the_slice_the_scene_shows_share_no_scanline_with_a_band()
    {
        // The scene is the map's rows from 10 on; the scene layer also holds tiles above, which no target draws.
        var map = new LogicalTiledMap(
            [new LogicalTileset(1, "tiles", 8, 8, 1, 1, null, new Dictionary<int, WorldTileFlags>())],
            [new LogicalTileLayer(1, "sky", Rows(0, 6)) { ParallaxX = 0.5 }, new LogicalTileLayer(2, "scene", Rows(0, 40))],
            scene: 1,
            new WorldTileFlags[32 * 30],
            new LogicalTiledMapGeometry(32, 40, 1, 1, worldY: 10, worldHeight: 30, streamY: 0, width: 32, height: 30, expandedWorldY: 10))
        {
            ParallaxOrigin = (80, 72),
        };

        Assert.Equal(LayerShow.Band, Plan(map, new Takes(bands: 1)).Groups[0].Show);
    }

    [Fact]
    public void A_layer_with_no_tile_takes_no_form_and_no_warning()
    {
        var console = new Takes(bands: 1);
        var map = Map(
            new LogicalTileLayer(1, "far", Rows(0, 3)) { ParallaxX = 0.5 },
            new LogicalTileLayer(2, "empty", Rows(0, 0)) { ParallaxX = 0.25 },
            new LogicalTileLayer(3, "more", Rows(3, 3)) { ParallaxX = 0.5 },
            new LogicalTileLayer(4, "scene", Rows(10, 30)));

        Assert.Equal(["far+more", "scene"], Plan(map, console).Groups.Select(Names));
        Assert.Equal(1, console.Asked);
        Assert.Empty(Plan(map, LayerConsole.None).Warnings.Where(warning => warning.Message.Contains("'empty'")));
    }

    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void Every_console_shows_the_bands_it_can_warns_of_the_other_layers_and_reports_the_speed_it_shows(string target)
    {
        var build = ManifestBuilds.Build(ManifestBuilds.Samples().Single(sample => sample.Id == "parallax-landscape"), target);

        string[] layers = ["background", "ridge", "hills", "trees", "foreground"];
        string[] merged = target is "md" or "sms" or "gg" ? [] : layers;

        Assert.Equal(merged, layers.Where(layer => (build.Output + build.Errors).Contains($"warning RS2006: Tiled layer '{layer}' is drawn with the scene")));
        using var report = JsonDocument.Parse(File.ReadAllText(build.BuildReport));
        var groups = Assert.Single(report.RootElement.GetProperty("layers").EnumerateArray().ToArray()).GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(6, groups.Length);
        Assert.All(groups, group =>
        {
            var name = group.GetProperty("layers")[0].GetString();
            var apart = name != "scene" && !merged.Contains(name);
            Assert.Equal((apart ? "band" : "merged", apart ? group.GetProperty("factor")[0].GetDouble() : 1), (group.GetProperty("shown").GetString(), EffectiveX(group)));
        });
        Assert.Equal(0.15, groups[1].GetProperty("factor")[0].GetDouble());

        static double EffectiveX(JsonElement group) => group.GetProperty("effectiveFactor")[0].GetDouble();
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_map_with_only_its_scene_layer_has_no_plan(string target)
    {
        var build = ManifestBuilds.Build(ManifestBuilds.Samples().Single(sample => sample.Id == "collectibles"), target);

        using var report = JsonDocument.Parse(File.ReadAllText(build.BuildReport));
        Assert.False(report.RootElement.TryGetProperty("layers", out _));
        Assert.DoesNotContain("RS2006", build.Output + build.Errors);
    }

    private static LayerView View => new((160, 144), 144, new Size2D(32, 32));

    private static LogicalTiledMap Sample(string name) => LogicalTiledMapImporter.Load(ParallaxSamples.Map(name));

    private static LayerPlan Plan(LogicalTiledMap map, LayerConsole console) =>
        LayerPlan.Create(map, View, console);

    private static string Names(LayerGroup group) => string.Join('+', group.Layers.Select(layer => layer.Name));

    // The map with each of its layers changed.
    private static LogicalTiledMap With(LogicalTiledMap map, Func<LogicalTileLayer, LogicalTileLayer> change) => new(
        map.Tilesets, [.. map.Layers.Select(change)], map.Layers.ToList().IndexOf(map.Scene), map.WorldFlags, map.Geometry)
    {
        ParallaxOrigin = map.ParallaxOrigin,
    };

    // The cells of a layer of 32x40 tiles with a tile in each cell of some rows.
    private static uint[] Rows(int first, int count) => Cells(first, count, 0, 32);

    // The same with a tile in some columns of those rows only.
    private static uint[] Cells(int firstRow, int rows, int firstColumn, int columns) =>
    [
        .. Enumerable.Range(0, 32 * 40).Select(cell =>
            cell / 32 >= firstRow && cell / 32 < firstRow + rows && cell % 32 >= firstColumn && cell % 32 < firstColumn + columns ? 1u : 0u),
    ];

    // A map of 32x40 tiles of 8 pixels, all of it the scene's slice, whose parallax origin is the centre of the screen
    // where the camera starts: every layer lies there where the map draws it.
    private static LogicalTiledMap Map(params LogicalTileLayer[] layers) => new(
        [new LogicalTileset(1, "tiles", 8, 8, 1, 1, null, new Dictionary<int, WorldTileFlags>())],
        layers,
        scene: layers.Length - 1,
        new WorldTileFlags[32 * 40],
        new LogicalTiledMapGeometry(32, 40, 1, 1, worldY: 0, worldHeight: 40, streamY: 0, width: 32, height: 40, expandedWorldY: 0))
    {
        ParallaxOrigin = (80, 72),
    };

    // A console with room for some bands and planes, each at the same cost.
    private sealed class Takes(int bands = 0, int planes = 0) : LayerConsole
    {
        public int Asked { get; private set; }

        public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
        {
            Asked++;
            return shown.Count(taken => taken.Show == how) < (how == LayerShow.Band ? bands : planes)
                ? LayerAnswer.Takes(new LayerCost(2, 40))
                : LayerAnswer.Refuses(how == LayerShow.Band ? "no band is left" : "no plane is left");
        }
    }
}
