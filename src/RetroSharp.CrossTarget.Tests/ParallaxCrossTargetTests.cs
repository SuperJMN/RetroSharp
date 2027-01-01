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

        var (frames, positions) = new ParallaxPicture(Map(name)).Follow(screen, route, (_, _) => true);

        Assert.Equal(401, positions);
        Assert.InRange(frames, positions + (3 * rest), (positions + (4 * rest)) * 21 / 20);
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
            var (frames, _) = picture.Follow(screen, trip, BesideTheHero);

            Assert.InRange(frames, trip.Length, trip.Length * 21 / 20);
            Assert.Equal(trips, screen.ByteAt(build.Field("trips")));
            Assert.Equal(contacts, screen.ByteAt(build.Field("lastContacts")));
            // The program activates the scene again at the start of the route.
            picture.RunUntilGone(screen, trip[0], BesideTheHero);
        }
    }

    private static bool BesideTheHero(int x, int y) => x is < BoxX or >= BoxX + BoxSize || y is < BoxY or >= BoxY + BoxSize;
}

public sealed class ParallaxStressCrossTargetTests
{
    private const int Frames = 660;

    // The water, the lamps and the sprites lie below this line.
    private const int StillRows = 96;

    // On the Game Boy the camera's edge over an animated scene takes two frames now and then.
    [Theory]
    [InlineData("gb", 620)]
    [InlineData("nes", 654)]
    [InlineData("sms", 654)]
    [InlineData("gg", 654)]
    [InlineData("md", 654)]
    public void The_scene_keeps_its_pace_under_everything_a_game_does(string target, int usefulFrames)
    {
        (int, int)[] right = [.. Enumerable.Range(0, 100).Select(x => (x * 2, 0))];
        (int, int)[] left = [.. Enumerable.Range(1, 100).Reverse().Select(x => (x * 2, 0))];
        (int, int)[] route = [.. Enumerable.Repeat(right.Concat(left), 4).SelectMany(trip => trip)];
        var build = ParallaxSamples.Build("stress", target);
        using var screen = ConsoleScreen.PowerOn(target, build.Rom);

        var (_, positions) = new ParallaxPicture(ParallaxSamples.Map("stress")).Follow(screen, route, (_, y) => y < StillRows, Frames);

        Assert.InRange(positions, usefulFrames, Frames);
        Assert.InRange(screen.ByteAt(build.Field("count")), positions / 16, (positions / 16) + 2);
        Assert.InRange(screen.ByteAt(build.Field("edits")), (positions / 16) - 2, (positions / 16) + 2);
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
