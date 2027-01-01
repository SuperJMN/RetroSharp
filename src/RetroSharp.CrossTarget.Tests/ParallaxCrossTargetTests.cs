namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Cli;
using RetroSharp.FrameBudget;
using RetroSharp.FrameBudget.Tests;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The programs of samples/parallax on every target, by what the screen shows (<see cref="ParallaxPicture"/>). Every
/// layer moves with the scene, as no target gives a layer a speed of its own.
/// </summary>
internal static class ParallaxSamples
{
    internal static TheoryData<string> Targets => new(SupportedTargets.Ids);

    internal static FrameBudgetBuilds.Build Build(string name, string target) => FrameBudgetBuilds.Sample($"parallax-{name}", target);

    internal static string Map(string name) => TestRepository.File($"samples/parallax/assets/maps/{name}.tmj");

    /// <summary>The address of a field of the program's game.</summary>
    internal static int Field(this FrameBudgetBuilds.Build build, string name) =>
        SymbolFileProjection.ParseSymbols(File.ReadAllText(build.Symbols!))[$"game.{name}"].Address;

    /// <summary>
    /// The 100-pixel pan of landscape and overlap, two round trips of it: every frame shows the map, one pixel further
    /// but for the rests of 30 frames at the ends, and the camera comes back to the pixel it left.
    /// </summary>
    internal static void AssertPans(string name, string target)
    {
        const int start = 48, end = 148, rest = 30;
        (int, int)[] right = [.. Enumerable.Range(start, end - start).Select(x => (x, 0))];
        (int, int)[] left = [.. Enumerable.Range(start + 1, end - start).Reverse().Select(x => (x, 0))];
        (int, int)[] route = [.. right, .. left, .. right, .. left, (start, 0)];
        using var screen = ConsoleScreen.PowerOn(target, Build(name, target).Rom);

        // The frames the route takes, and a twentieth more.
        var maximumFrames = (route.Length + (4 * rest)) * 21 / 20;
        var (frames, positions) = new ParallaxPicture(Map(name)).Follow(screen, route, maximumFrames, (_, _) => true);

        Assert.True(positions == route.Length, $"After {frames} frames the screen had shown {positions} of the route's {route.Length} positions.");
        Assert.True(frames >= route.Length + (3 * rest), $"The route took {frames} frames: the camera did not rest at its ends.");
    }
}

public sealed class ParallaxLandscapeCrossTargetTests
{
    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_landscape_pans_100_pixels_and_returns_without_drift(string target) => ParallaxSamples.AssertPans("landscape", target);

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_landscape_builds_the_same_cartridge_from_tmx_and_tmj(string target)
    {
        string Source(string map) => File.ReadAllText(TestRepository.File("samples/parallax/landscape.rcs")).Replace("landscape.tmj", map);
        byte[] Rom(string map) => FrameBudgetBuilds.Program(
            "landscape", Source(map), target,
            $"samples/parallax/assets/maps/{map}", "samples/parallax/assets/tilesets/parallax.tsj", "samples/parallax/assets/tilesets/parallax.png").Rom;

        Assert.Contains("landscape.tmx", Source("landscape.tmx"));
        Assert.Equal(Rom("landscape.tmj"), Rom("landscape.tmx"));
    }
}

public sealed class ParallaxOverlapCrossTargetTests
{
    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_wall_and_what_its_openings_show_pan_and_return_without_drift(string target) => ParallaxSamples.AssertPans("overlap", target);
}

public sealed class ParallaxDiagonalCrossTargetTests
{
    // The box that touches the scene, and the hero the program draws there.
    private const int BoxX = 72;
    private const int BoxY = 64;
    private const int BoxSize = 16;

    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void Two_round_trips_on_both_axes_show_the_scene_and_touch_it_alike(string target)
    {
        (int X, int Y)[] right = [.. Enumerable.Range(0, 73).Select(step => (step * 4, Math.Min(step * 4, 216)))];
        (int X, int Y)[] trip = [.. right, .. right.Reverse().Skip(1)];
        var build = ParallaxSamples.Build("diagonal", target);
        var picture = new ParallaxPicture(ParallaxSamples.Map("diagonal"));
        // The trip ends as it returns to its start, before it touches anything there.
        var contacts = trip.SkipLast(1).Count(camera => picture.TouchesSolid(camera.X + BoxX, camera.Y + BoxY, BoxSize));
        Assert.InRange(contacts, 10, trip.Length - 10);
        using var screen = ConsoleScreen.PowerOn(target, build.Rom);

        for (var trips = 1; trips <= 2; trips++)
        {
            var (frames, positions) = picture.Follow(screen, trip, trip.Length * 21 / 20, BesideTheHero);

            Assert.True(positions == trip.Length, $"After {frames} frames the screen had shown {positions} of the trip's {trip.Length} positions.");
            Assert.Equal(trips, screen.ByteAt(build.Field("trips")));
            Assert.Equal(contacts, screen.ByteAt(build.Field("lastContacts")));
            for (var frame = 0; picture.Shows(screen, trip[0], BesideTheHero); frame++)
            {
                Assert.True(frame < 60, "The program stayed at the start of the route.");
                screen.RunFrame();
            }

            Assert.False(picture.Shows(screen, trip[1], BesideTheHero), "The program left again without activating the scene.");
        }
    }

    private static bool BesideTheHero(int x, int y) => x is < BoxX or >= BoxX + BoxSize || y is < BoxY or >= BoxY + BoxSize;
}

public sealed class ParallaxStressCrossTargetTests
{
    private const int Frames = 660;

    // The lamps, the sprites and the water lie below this line of the map, in this order.
    private const int StillRows = 96;
    private const int WalkersY = 104;
    private const int WaterY = 112;

    // On the Game Boy the camera's edge over an animated scene takes two frames now and then (#478). The HUD takes the last
    // row of the screen, and on the NES the last a television shows.
    [Theory]
    [InlineData("gb", 620, 136)]
    [InlineData("nes", 654, 224)]
    [InlineData("sms", 654, 184)]
    [InlineData("gg", 654, 136)]
    [InlineData("md", 654, 216)]
    public void The_scene_keeps_its_pace_under_everything_a_game_does(string target, int usefulFrames, int hudY)
    {
        (int X, int Y)[] right = [.. Enumerable.Range(0, 100).Select(x => (x * 2, 0))];
        (int X, int Y)[] left = [.. Enumerable.Range(1, 100).Reverse().Select(x => (x * 2, 0))];
        (int X, int Y)[] route = [.. Enumerable.Repeat(right.Concat(left), 4).SelectMany(trip => trip)];
        var build = ParallaxSamples.Build("stress", target);
        using var screen = ConsoleScreen.PowerOn(target, build.Rom);
        string Box(uint[] picture, int x, int y, int width) =>
            string.Join(' ', from row in Enumerable.Range(y, 8) from column in Enumerable.Range(x, width) select picture[(row * screen.Width) + column]);
        bool OnScreen(int x, int width) => x >= screen.Left && x + width <= screen.Width;
        var (walkersDue, walkersShown, hudChanges, musicFrames) = (0, 0, 0, 0);
        var hud = "";
        var water = new HashSet<string>();

        var (_, positions) = new ParallaxPicture(ParallaxSamples.Map("stress")).Follow(
            screen, route, Frames, (_, y) => y < StillRows, (picture, step) =>
            {
                // Nothing but the walkers shows over the sky here. The game draws them from its first step on.
                foreach (var x in Enumerable.Range(0, step == 0 ? 0 : 4).Select(walker => WalkerX(walker, step) - route[step].X + 4).Where(x => OnScreen(x, 8)))
                {
                    walkersDue++;
                    walkersShown += Box(picture, x, WalkersY, 8).Split(' ').Distinct().Count() > 1 ? 1 : 0;
                }

                foreach (var x in new[] { 96, 224, 352 }.Select(x => x - route[step].X).Where(x => OnScreen(x, 8)))
                {
                    water.Add(Box(picture, x, WaterY, 8));
                }

                var shownHud = Box(picture, 8, hudY, 24);
                hudChanges += shownHud == hud ? 0 : 1;
                hud = shownHud;

                // The first effect plays on step 16 and the next ones overlap, so only the music sounds before it.
                musicFrames += step < 12 && screen.Sounded ? 1 : 0;
            });

        Assert.InRange(positions, usefulFrames, Frames);
        Assert.InRange(screen.ByteAt(build.Field("edits")), (positions / 16) - 2, (positions / 16) + 2);
        Assert.True(walkersDue > Frames, $"Only {walkersDue} walkers came on screen: the route no longer shows them.");
        Assert.Equal(walkersDue, walkersShown);
        Assert.InRange(hudChanges, positions / 16, positions / 8);
        Assert.InRange(water.Count, 2, 4);
        Assert.True(musicFrames > 0, "No music sounded before the first effect.");
    }

    // A walker goes a pixel a step between 64 and 448, to the right first.
    private static int WalkerX(int walker, int step)
    {
        var x = 96 + (walker * 40) + step;
        return x <= 448 ? x : x <= 832 ? 896 - x : x - 768;
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_stress_never_resets_or_writes_video_memory_unsafely(string target)
    {
        var report = ParallaxSamples.Build("stress", target).Measure(new InputScript(0, Frames, []));

        Assert.Equal(Frames, report.Steps.Count);
        Assert.Equal(0, report.Safety.Resets);
        Assert.True(report.Safety.UnsafeVideoWrites == 0, string.Join(", ", report.Safety.Examples));
    }

    public static TheoryData<string> Targets => ParallaxSamples.Targets;
}
