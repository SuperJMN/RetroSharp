namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What a scene's changed cells cost a box query whose box holds none of them (#3933): the hero's
/// <c>Scene.AabbTiles</c> and <c>Scene.TouchTiles</c> walk of <c>samples/shared/emberwick</c>, near the place that game
/// starts its hero, in a scene with no changed cell, with one below the box and with eight above it; and what the
/// list's 25 changes cost a query whose rows hold one of them, beside the box (#3708), or under it (#4071, #4127). The programs of one count differ
/// only in the query, and the test holds what the changes add to the query to a bound on each target.
/// </summary>
[LongRunning]
public sealed partial class ChangedCellQueryCostTests(ITestOutputHelper output)
{
    private static readonly string[] World =
    [
        "samples/shared/emberwick/assets/maps/world.tmj",
        "samples/shared/emberwick/assets/tilesets/world.tsj",
        "samples/shared/emberwick/assets/tilesets/world.png",
        "samples/shared/emberwick/assets/sprites/heart.png",
    ];

    private static readonly Dictionary<(string Target, string Query), int> MaxAdded = new()
    {
        [("gb", "aabb")] = 150,
        [("gb", "touch")] = 175,
        [("nes", "aabb")] = 100,
        [("nes", "touch")] = 100,
        [("sms", "aabb")] = 150,
        [("sms", "touch")] = 175,
        [("gg", "aabb")] = 150,
        [("gg", "touch")] = 175,
    };

    // The most the 24 changes off a query's rows add to it while one more lies on them, so that it walks the list.
    private static readonly Dictionary<string, int> MaxWalked = new()
    {
        ["gb"] = 2800,
        ["nes"] = 950,
        ["sms"] = 2400,
        ["gg"] = 2400,
    };

    // The most the 24 changes off a query's rows add to it while one more lies under its box, so that it answers from
    // the box's parts (#4127): read once a probe, as an unordered list was (#4071), they added 10,000 cycles and more.
    private static readonly Dictionary<string, int> MaxPassed = new()
    {
        ["gb"] = 3500,
        ["nes"] = 1100,
        ["sms"] = 3200,
        ["gg"] = 3200,
    };

    private static readonly InputScript Idle = InputScript.Parse(
        """{ "warmupSteps": 20, "measuredSteps": 30, "hold": [] }""",
        "idle script");

    // Long enough a warm-up for the program to make the list's 25 changes, one a frame, before the measure.
    private static readonly InputScript FullList = InputScript.Parse(
        """{ "warmupSteps": 40, "measuredSteps": 30, "hold": [] }""",
        "full list script");

    public static TheoryData<string, string> Cases()
    {
        var cases = new TheoryData<string, string>();
        foreach (var target in FrameBudgetBuilds.TilemapTargets)
        {
            foreach (var query in new[] { "aabb", "touch" })
            {
                cases.Add(target, query);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Changed_cells_outside_a_box_add_at_most_their_bound_to_its_query(string target, string query)
    {
        var (none, _) = Query(target, query, 0);
        foreach (var changes in new[] { 1, 8 })
        {
            var (changed, last) = Query(target, query, changes);
            // Every change is made: the last picture is the one of a program that always lights the marker of
            // changes made.
            var made = FrameBudgetBuilds.Program($"changed_made_{changes}", Source("none", changes, marksChanges: false), target, World).Measure(Idle);
            Assert.Equal(made.Steps[^1].Picture, last);
            var added = changed - none;
            output.WriteLine($"{target} {query}: none {none:0.#}, with {changes} changes {changed:0.#}, added {added:0.#}");

            Assert.True(
                added <= MaxAdded[(target, query)],
                $"{target}: {changes} changed cells outside the box add {added:0.#} cycles to its {query} query, over the bound of {MaxAdded[(target, query)]}.");
        }
    }

    // A query whose rows hold a change, beside the box, walks the list for one under it: the change alone, in cell
    // (1, 16), and with 24 more off its rows, the list full, in columns 1 to 24 of rows 1 to 12 and the one on its rows
    // in cell (25, 16).
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_full_list_adds_at_most_its_bound_to_a_query_whose_rows_hold_a_change(string target, string query)
    {
        const string rows = "made == 24 ? 256 : 16 + (i16)(made % 12) * 16";
        var (one, _) = Query(target, query, 1, "256", FullList);
        var (full, _) = Query(target, query, 25, rows, FullList);
        var added = full - one;
        output.WriteLine($"{target} {query}: one change on its rows {one:0.#}, the list full {full:0.#}, added {added:0.#}");

        Assert.True(
            added <= MaxWalked[target],
            $"{target}: 24 changed cells more add {added:0.#} cycles to its {query} query, whose rows hold one, over the bound of {MaxWalked[target]}.");
    }

    // With just one changed row the SDK can reject a box by column alone.
    private static readonly Dictionary<(string Target, string Query), int> MaxSameRowOutsideColumns = new()
    {
        [("gb", "aabb")] = 300,
        [("gb", "touch")] = 700,
        [("nes", "aabb")] = 200,
        [("nes", "touch")] = 300,
        [("sms", "aabb")] = 300,
        [("sms", "touch")] = 550,
        [("gg", "aabb")] = 300,
        [("gg", "touch")] = 550,
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_changed_cell_on_the_box_row_outside_its_columns_skips_the_walk(string target, string query)
    {
        var (none, _) = Query(target, query, 0);
        var (beside, last) = Query(target, query, 1, "256", Idle);
        var made = FrameBudgetBuilds.Program("changed_made_1_row256", Source("none", 1, marksChanges: false, rows: "256"), target, World).Measure(Idle);
        Assert.Equal(made.Steps[^1].Picture, last);
        var added = beside - none;
        output.WriteLine($"{target} {query}: none {none:0.#}, same row outside columns {beside:0.#}, added {added:0.#}");

        Assert.True(
            added <= MaxSameRowOutsideColumns[(target, query)],
            $"{target}: a changed cell on the box's row outside its columns adds {added:0.#} cycles to its {query} query, over the bound of {MaxSameRowOutsideColumns[(target, query)]}.");
    }

    // The most changes on a camera box's rows, all of them far from its columns, add to its query.
    private static readonly Dictionary<string, int> MaxCameraFarColumns = new()
    {
        ["gb"] = 600,
        ["nes"] = 300,
        ["sms"] = 600,
        ["gg"] = 600,
    };

    // A side-scroller's blocks change on the rows its boxes ask about, columns away from them (#256): the query passes
    // them by column and reads the map as if there were none.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Changes_on_a_camera_boxs_rows_far_from_its_columns_add_at_most_their_bound(string target)
    {
        const string rows = "240 + (i16)made * 16";
        var (none, _) = Query(target, "camera", 0);
        var (far, last) = Query(target, "camera", 3, rows, column: "16", tile: "grass");
        Assert.Equal(Made(target, 3, rows, "16", Idle), last);
        var added = far - none;
        output.WriteLine($"{target}: none {none:0.#}, with three far changes on its rows {far:0.#}, added {added:0.#}");

        Assert.True(
            added <= MaxCameraFarColumns[target],
            $"{target}: three changes on the camera box's rows, far from its columns, add {added:0.#} cycles to its query, over the bound of {MaxCameraFarColumns[target]}.");
    }

    // The targets whose list is in order of row and column (#4071), each query.
    public static TheoryData<string, string> PassedCases()
    {
        var cases = new TheoryData<string, string>();
        foreach (var target in FrameBudgetBuilds.TilemapTargets.Where(MaxPassed.ContainsKey))
        {
            foreach (var query in new[] { "aabb", "touch" })
            {
                cases.Add(target, query);
            }
        }

        return cases;
    }

    // A query whose box holds a change answers from the box's parts (#4127): the change alone, grass in cell (18, 16)
    // under the box, and with the 24 of the test above off its rows, the list full. The list in order of row and column
    // (#4071) passes the 24 once a query, not once a part.
    [Theory]
    [MemberData(nameof(PassedCases))]
    public void A_full_list_adds_at_most_its_bound_to_a_query_whose_box_holds_a_change(string target, string query)
    {
        const string under = "made == 24 ? 256 : 16 + (i16)(made % 12) * 16";
        const string column = "made == 24 ? 288 : at";
        var (one, oneLast) = Query(target, query, 1, "256", FullList, column: "288", tile: "grass");
        var (full, fullLast) = Query(target, query, 25, under, FullList, column: column, tile: "grass");

        // A cached strip can be cheaper than a map read beside the box.
        // Prove the query sees a change at this position with a positive hit.
        Assert.Equal(Made(target, 1, "256", "288"), oneLast);
        Assert.Equal(Made(target, 25, under, column), fullLast);
        CheckList(MeasureList(target, query, 18, "probe", null), query, 18, "probe", null, true);
        var added = full - one;
        output.WriteLine($"{target} {query}: one change under its box {one:0.#}, the list full {full:0.#}, added {added:0.#}");

        Assert.True(
            added <= MaxPassed[target],
            $"{target}: 24 changed cells off its rows add {added:0.#} cycles to its {query} query, whose box holds a change, over the bound of {MaxPassed[target]}.");
    }

    // The last picture of the program that always lights the marker of changes made, with grass at `rows` and `column`.
    private static ulong Made(string target, int changes, string rows, string column, InputScript? script = null) =>
        FrameBudgetBuilds.Program($"changed_made_{changes}_under", Source("none", changes, marksChanges: false, rows: rows, column: column, tile: "grass"), target, World).Measure(script ?? FullList).Steps[^1].Picture;

    // What the query costs a step in a scene with `changes` changed cells, the program that asks it less the one
    // that does not, and the last picture they leave. A change's row is `rows`, by default the diagonal's, its column
    // `column`, by default the diagonal's, and its tile `tile`.
    private (double Cost, ulong LastPicture) Query(string target, string query, int changes, string? rows = null, InputScript? script = null, string column = "at", string tile = "chest-open")
    {
        script ??= Idle;
        var name = (rows is null ? $"{changes}" : $"{changes}_rows") + (column == "at" ? "" : "_under");
        var asked = FrameBudgetBuilds.Program($"changed_{query}_{name}", Source(query, changes, rows: rows, column: column, tile: tile), target, World).Measure(script);
        var empty = FrameBudgetBuilds.Program($"changed_none_{name}", Source("none", changes, rows: rows, column: column, tile: tile), target, World).Measure(script);
        output.WriteLine($"{target} {query} with {changes}: asked {asked.Summary.MeanCycles:0.#}, empty {empty.Summary.MeanCycles:0.#} {asked.Unit}");

        Assert.Equal(script.MeasuredSteps, asked.Steps.Count);
        Assert.Equal(script.MeasuredSteps, empty.Steps.Count);
        // The query finds nothing, so both programs leave the same picture: a hit would light its marker.
        Assert.Equal(empty.Steps.Select(step => step.Picture), asked.Steps.Select(step => step.Picture));
        return (asked.Summary.MeanCycles - empty.Summary.MeanCycles, empty.Steps[^1].Picture);
    }

    // Both the hero's box and the walk one pixel around it cover columns 18..19 and rows 16..17.
    // One change lies below it, in cell (1, 25); more lie above it, on the diagonal from cell (1, 1). A
    // marker shows once every one is made.
    private static string Source(string query, int changes, bool marksChanges = true, string? rows = null, string column = "at", string tile = "chest-open") =>
        $$"""
        import RetroSharp.Portable2D;

        SceneAsset World = Scene.Load("assets/maps/world.tmj");
        SpriteAsset Marker = Sprite.Asset("assets/sprites/heart.png", 8, 8);

        enum TileKind { None, Chest, Bush, Heart, Gem, Key, Lock }

        struct Spot : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct QueryGame : IGame
        {
            Spot hero;
            bool hit;
            u8 made;

            void Start()
            {
                hero.x = 291;
                hero.y = 259;
                Camera.Follow(hero);
            }

            void Update()
            {
                if (made < {{changes}})
                {
                    i16 at = 16 + (i16)made * 16;
                    if (Scene.SetTile({{column}}, {{rows ?? (changes == 1 ? "400" : "at")}}, "{{tile}}")) { made = made + 1; }
                }

                {{QueryLine(query)}}
            }

            void Draw()
            {
                if (hit) { Sprite.Draw(Marker, 40, 40, 0); }
                if ({{(marksChanges ? $"made == {changes}" : $"made <= {changes}")}}) { Sprite.Draw(Marker, 60, 40, 0); }
            }
        }

        void Main()
        {
            QueryGame game;
            Game.Run(ref game);
        }
        """;

    private static string QueryLine(string query) => query switch
    {
        "aabb" => "hit = Scene.AabbTiles(hero.x, hero.y, 16, 16, CollisionFlag.Solid);",
        "camera" => "hit = Camera.AabbOverlaps(Camera.ScreenX(hero.x), hero.y, 16, 16, CollisionFlag.Solid);",
        "touch" => "TileTouch touch = Scene.TouchTiles(hero.x - 1, hero.y - 1, 18, 18); while (touch.Next()) { hit = true; }",
        _ => "",
    };
}
