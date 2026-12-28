namespace RetroSharp.FrameBudget.Tests;

using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What a <c>Scene.AabbTiles</c> over the 16 by 16 box of a top-down hero costs on the Game Boy (#3757) and the NES
/// (#3753) when no tile under it is solid: the box of <c>samples/shared/emberwick</c>'s hero, off the tile grid on both axes so it covers
/// three tiles each way, near the place that game starts its hero in its overworld. A hero walking on a diagonal
/// asks two such queries a frame and each pacing enemy one. Two programs differ only in the query, and the test
/// holds the difference to a bound.
/// </summary>
public sealed class AabbTilesCostTests(ITestOutputHelper output)
{
    private static readonly string[] World =
    [
        "samples/shared/emberwick/assets/maps/world.tmj",
        "samples/shared/emberwick/assets/tilesets/world.tsj",
        "samples/shared/emberwick/assets/tilesets/world.png",
        "samples/shared/emberwick/assets/sprites/heart.png",
    ];

    // The most one query may cost, in each target's cycles. Before #3757 the Game Boy read each cell of the box through
    // the whole lookup of one cell, about 6,000 T-cycles, and before #3753 the NES compiled the walk of the box's cells
    // at each call, 5,942 cycles of a frame of 29,781; each now reads the box's rows in place through one routine.
    private static readonly Dictionary<string, int> MaxQuery = new()
    {
        ["gb"] = 2500,
        ["nes"] = 1500,
    };

    private static readonly InputScript Idle = InputScript.Parse(
        """{ "warmupSteps": 20, "measuredSteps": 30, "hold": [] }""",
        "idle script");

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    public void A_query_over_a_heros_box_without_a_solid_tile_under_it_stays_within_its_bound(string target)
    {
        var queried = FrameBudgetBuilds.Program("aabb_query", Source(queries: true), target, World).Measure(Idle);
        var empty = FrameBudgetBuilds.Program("aabb_empty", Source(queries: false), target, World).Measure(Idle);
        var query = queried.Summary.MeanCycles - empty.Summary.MeanCycles;
        output.WriteLine(
            $"{target}: queried {queried.Summary.MeanCycles:0.#}, empty {empty.Summary.MeanCycles:0.#}, query {query:0.#} {queried.Unit}");

        Assert.Equal(Idle.MeasuredSteps, queried.Steps.Count);
        Assert.Equal(Idle.MeasuredSteps, empty.Steps.Count);
        // The query finds no solid tile, so both programs leave the same picture: a hit would light the marker.
        Assert.Equal(empty.Steps.Select(step => step.Picture), queried.Steps.Select(step => step.Picture));
        Assert.True(query > 0, $"{target}: the query costs {query:0.#} {queried.Unit}, so the test no longer asks one.");
        Assert.True(
            query <= MaxQuery[target],
            $"{target}: the query costs {query:0.#} {queried.Unit}, over the bound of {MaxQuery[target]}.");
    }

    private static string Source(bool queries) =>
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
            bool blocked;

            void Start()
            {
                hero.x = 291;
                hero.y = 259;
                Camera.Follow(hero);
            }

            void Update()
            {
                {{(queries ? "blocked = Scene.AabbTiles(hero.x, hero.y, 16, 16, CollisionFlag.Solid);" : "")}}
            }

            void Draw()
            {
                if (blocked) { Sprite.Draw(Marker, 40, 40, 0); }
            }
        }

        void Main()
        {
            QueryGame game;
            Game.Run(ref game);
        }
        """;
}
