namespace RetroSharp.FrameBudget.Tests;

using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What a walk of <c>Scene.TouchTiles</c> over the box of a top-down hero costs when no tile under it has a kind
/// (#3703): the box of <c>samples/shared/emberwick</c>, 18 by 18 pixels one pixel around a 16 by 16 body that stands on a
/// tile boundary, so it covers four tiles each way, at the place that game starts its hero in its overworld. A game
/// of the genre walks such a box on every frame. Two programs differ only in the box's size, 18 against 0, which
/// walks nothing, and the test holds the difference to a bound on each target.
/// </summary>
public sealed class TileTouchWalkCostTests(ITestOutputHelper output)
{
    private static readonly string[] World =
    [
        "samples/shared/emberwick/assets/maps/world.tmj",
        "samples/shared/emberwick/assets/tilesets/world.tsj",
        "samples/shared/emberwick/assets/tilesets/world.png",
        "samples/shared/emberwick/assets/sprites/heart.png",
    ];

    // The most the walk may cost a step, in each target's cycles. Before #3703 the walk read every tile of its box:
    // on samples/shared/emberwick it cost about 30,700 T-cycles on the Game Boy, 25,700 T-states on the Master System and
    // the Game Gear and 11,600 cycles on the NES. Now the target says which rows of the box hold a tile with a kind,
    // and the walk reads only those: the Game Boy reads its collision plane, the Master System its flag rows and the
    // NES its packed scene's rows of metatiles in place (#3925).
    private static readonly Dictionary<string, int> MaxWalk = new()
    {
        ["gb"] = 6000,
        ["nes"] = 4000,
        ["sms"] = 5000,
        ["gg"] = 5000,
    };

    private static readonly InputScript Idle = InputScript.Parse(
        """{ "warmupSteps": 20, "measuredSteps": 30, "hold": [] }""",
        "idle script");

    public static TheoryData<string> Targets => new(FrameBudgetBuilds.TilemapTargets);

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_walk_over_a_heros_box_without_a_kind_under_it_stays_within_its_bound(string target)
    {
        var walked = FrameBudgetBuilds.Program("touch_walk", Source(size: 18, changes: false), target, World).Measure(Idle);
        var empty = FrameBudgetBuilds.Program("touch_empty", Source(size: 0, changes: false), target, World).Measure(Idle);
        var walk = walked.Summary.MeanCycles - empty.Summary.MeanCycles;
        output.WriteLine(
            $"{target}: walked {walked.Summary.MeanCycles:0.#}, empty {empty.Summary.MeanCycles:0.#}, walk {walk:0.#} {walked.Unit}");

        Assert.Equal(Idle.MeasuredSteps, walked.Steps.Count);
        Assert.Equal(Idle.MeasuredSteps, empty.Steps.Count);
        // The walk finds no kind, so both programs leave the same picture: a hit would light the marker sprite.
        Assert.Equal(empty.Steps.Select(step => step.Picture), walked.Steps.Select(step => step.Picture));
        Assert.True(walk > 0, $"{target}: the walk costs {walk:0.#} {walked.Unit}, so the test no longer walks a box.");
        Assert.True(
            walk <= MaxWalk[target],
            $"{target}: the walk costs {walk:0.#} {walked.Unit}, over the bound of {MaxWalk[target]}.");
    }

    // A scene keeps a tile Scene.SetTile changed until it is activated again, so a game that opens a chest walks a
    // changed scene from then on: the walk still passes the rows without a kind, the changed tile's rows apart.
    [Theory]
    [MemberData(nameof(Targets))]
    public void A_walk_in_a_scene_with_a_changed_tile_outside_its_box_stays_within_the_same_bound(string target)
    {
        var walked = FrameBudgetBuilds.Program("touch_walk_changed", Source(size: 18, changes: true), target, World).Measure(Idle);
        var empty = FrameBudgetBuilds.Program("touch_empty_changed", Source(size: 0, changes: true), target, World).Measure(Idle);
        var unchanged = FrameBudgetBuilds.Program("touch_walk", Source(size: 18, changes: false), target, World).Measure(Idle);
        var walk = walked.Summary.MeanCycles - empty.Summary.MeanCycles;
        output.WriteLine(
            $"{target}: walked {walked.Summary.MeanCycles:0.#}, empty {empty.Summary.MeanCycles:0.#}, walk {walk:0.#} {walked.Unit}");

        Assert.Equal(empty.Steps.Select(step => step.Picture), walked.Steps.Select(step => step.Picture));
        Assert.True(
            walked.Steps[^1].Picture != unchanged.Steps[^1].Picture,
            $"{target}: the scene shows no changed tile, so the test no longer walks a changed scene.");
        Assert.True(walk > 0, $"{target}: the walk costs {walk:0.#} {walked.Unit}, so the test no longer walks a box.");
        Assert.True(
            walk <= MaxWalk[target],
            $"{target}: the walk in a changed scene costs {walk:0.#} {walked.Unit}, over the bound of {MaxWalk[target]}.");
    }

    // The hero's box covers rows 31..34 of 8x8 tiles; the tile the changing program opens lies in rows 28..29, on
    // the screen and outside the box.
    private static string Source(int size, bool changes) =>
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

        struct WalkGame : IGame
        {
            Spot hero;
            u8 touched;
            bool changed;

            void Start()
            {
                hero.x = 288;
                hero.y = 256;
                Camera.Follow(hero);
            }

            void Update()
            {
                {{(changes ? "if (!changed) { changed = Scene.SetTile(272, 224, \"chest-open\"); }" : "")}}
                TileTouch touch = Scene.TouchTiles(hero.x - 1, hero.y - 1, {{size}}, {{size}});
                while (touch.Next()) { touched = 1; }
            }

            void Draw()
            {
                if (touched != 0) { Sprite.Draw(Marker, 40, 40, 0); }
            }
        }

        void Main()
        {
            WalkGame game;
            Game.Run(ref game);
        }
        """;
}
