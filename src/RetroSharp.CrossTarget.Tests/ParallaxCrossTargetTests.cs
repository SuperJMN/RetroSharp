namespace RetroSharp.CrossTarget.Tests;

using System.Text.Json;
using RetroSharp.Cli;
using RetroSharp.FrameBudget;
using RetroSharp.FrameBudget.Tests;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The programs of samples/parallax on every target, by what the screen shows (<see cref="ParallaxPicture"/>), with
/// each layer at the speed the build report gives it.
/// </summary>
internal static class ParallaxSamples
{
    internal static TheoryData<string> Targets => new(SupportedTargets.Ids);

    internal static FrameBudgetBuilds.Build Build(string name, string target) => FrameBudgetBuilds.Sample($"parallax-{name}", target);

    internal static string Map(string name) => TestRepository.File($"samples/parallax/assets/maps/{name}.tmj");

    internal static ParallaxPicture Picture(string name, FrameBudgetBuilds.Build build) => new(Map(name), build.BuildReport);

    /// <summary>How the build report says each layer of the program's scene shows, from the back: its form and factors.</summary>
    internal static (string Layer, string Shown, double X, double Y)[] Shown(this FrameBudgetBuilds.Build build)
    {
        using var report = JsonDocument.Parse(File.ReadAllText(build.BuildReport));
        return
        [
            .. from @group in report.RootElement.GetProperty("layers")[0].GetProperty("groups").EnumerateArray()
               let factor = @group.GetProperty("effectiveFactor")
               from layer in @group.GetProperty("layers").EnumerateArray()
               select (layer.GetString()!, @group.GetProperty("shown").GetString()!, factor[0].GetDouble(), factor[1].GetDouble()),
        ];
    }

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
        var build = Build(name, target);
        using var screen = ConsoleScreen.PowerOn(target, build.Rom);

        // The frames the route takes, and a twentieth more.
        var maximumFrames = (route.Length + (4 * rest)) * 21 / 20;
        var (frames, positions) = Picture(name, build).Follow(screen, route, maximumFrames, (_, _) => true);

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
    [InlineData("sms")]
    [InlineData("gg")]
    [InlineData("md")]
    public void The_Sega_consoles_move_the_six_strips_at_their_own_speeds(string target) => Assert.Equal(
        new[] { ("background", 0), ("ridge", 0.15), ("hills", 0.3), ("trees", 0.6), ("scene", 1), ("foreground", 1.4) },
        ParallaxSamples.Build("landscape", target).Shown().Select(layer => (layer.Layer, layer.X)));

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

    // The layers' positions come from Camera.X, the camera a target has reached, which is the one on screen.
    [Theory]
    [MemberData(nameof(Targets))]
    public void Layers_follow_the_camera_on_screen_while_it_walks_to_the_one_requested(string target)
    {
        const int start = 48, end = 148, rest = 40;
        var build = FrameBudgetBuilds.Program("landscape-jump", $$"""
            import RetroSharp.Portable2D;
            SceneAsset Landscape = Scene.Load("assets/maps/landscape.tmj");
            struct Jumps : IGame
            {
                u8 frames;
                u8 requested;
                u8 reached;
                void Start() { requested = {{start}}; }
                void Update()
                {
                    reached = (u8)Camera.X();
                    frames++;
                    if (frames == {{rest}}) { frames = 0; requested = requested == {{start}} ? {{end}} : {{start}}; }
                    Camera.SetPosition(requested, 0);
                }
                void Draw() { }
            }
            void Main() { Jumps game; Game.Run(ref game); }
            """, target,
            "samples/parallax/assets/maps/landscape.tmj", "samples/parallax/assets/tilesets/parallax.tsj", "samples/parallax/assets/tilesets/parallax.png");
        var picture = ParallaxSamples.Picture("landscape", build);
        using var screen = ConsoleScreen.PowerOn(target, build.Rom);
        var map = LogicalTiledMapImporter.Load(ParallaxSamples.Map("landscape"));
        var layers = map.Layers.Select(layer => map.Motion(layer, (screen.Width, screen.Height)).X).ToArray();
        long[] Positions(int camera) => [.. layers.Select(layer => layer.At(camera))];
        var (shown, reached, behind) = (new List<int>(), new List<int>(), 0);
        for (var frame = 0; !shown.Contains(end) || shown[^1] != start; frame++)
        {
            Assert.True(frame < 300, $"The screen showed cameras {string.Join(' ', shown)} and not the whole trip.");
            screen.RunFrame();
            var camera = Enumerable.Range(start, end - start + 1).Cast<int?>().FirstOrDefault(x => picture.Shows(screen, (x!.Value, 0), (_, _) => true));
            if (camera is not { } displayed)
            {
                // Before the first picture, and while the Mega Drive draws a far view again with its display off.
                Assert.True(shown.Count == 0 || screen.Picture().Distinct().Count() == 1, $"Frame {frame} shows no camera of the walk.");
                continue;
            }

            behind += Positions(displayed).SequenceEqual(Positions(screen.ByteAt(build.Field("requested")))) ? 0 : 1;
            if (shown.LastOrDefault() != displayed) shown.Add(displayed);
            var read = screen.ByteAt(build.Field("reached"));
            if (reached.LastOrDefault() != read) reached.Add(read);
        }

        Assert.True(behind > 0, "No frame showed another camera than the one requested.");
        Assert.Equal(shown.SkipLast(1), reached.Take(shown.Count - 1));
        Assert.Equal(new long[] { 0, 15, 30, 60, 100, 140 }, Positions(end).Zip(Positions(shown[0]), (far, near) => far - near));
    }
}

public sealed class ParallaxOverlapCrossTargetTests
{
    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_wall_and_what_its_openings_show_pan_and_return_without_drift(string target) => ParallaxSamples.AssertPans("overlap", target);

    [Fact]
    public void The_Mega_Drive_shows_what_the_openings_reveal_at_its_own_speed() =>
        Assert.Equal(new[] { ("background", "plane", 0.5, 1.0), ("scene", "merged", 1.0, 1.0) }, ParallaxSamples.Build("overlap", "md").Shown());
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
        var picture = ParallaxSamples.Picture("diagonal", build);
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

    [Fact]
    public void The_Mega_Drive_moves_the_field_behind_the_platforms_at_its_own_speed_on_both_axes() =>
        Assert.Equal(new[] { ("background", "plane", 0.5, 0.25), ("scene", "merged", 1.0, 1.0) }, ParallaxSamples.Build("diagonal", "md").Shown());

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

        var (_, positions) = ParallaxSamples.Picture("stress", build).Follow(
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
