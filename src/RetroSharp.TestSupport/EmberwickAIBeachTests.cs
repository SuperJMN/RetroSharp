namespace RetroSharp.TestSupport;

using RetroSharp.AI.Host;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The beach of <c>samples/emberwick-ai</c> (#4478, #4542) and the monkey in one of its palms, which the game does not
/// expose: the hero walks from the overworld onto the beach through the gap in its east wall of trees, both animated
/// water rows (breaking shore waves and shimmering sea) advance across frames, the monkey raises its 8x8 throwing hand
/// above its 16x16 body during windup and throws a 16x16 coconut that costs him a heart once he stands below its palm,
/// nothing the host reads of the game names the monkey, the sword on the palm drives it off for good, and he walks
/// back, played with the host attached. Each target project derives a sealed class naming its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class EmberwickAIBeachTests
{
    // On the overworld: the path along the meadow's south row of grass, east of the start, and the cell west of the gap
    // in the east wall of trees, which is where the beach's door puts the hero back.
    private static readonly (int X, int Y) EastOfTheStart = (592, 256);
    private static readonly (int X, int Y) BesideTheGap = (592, 344);

    // On the beach: where the overworld's door puts the hero, inside its west gap; the sand below that gap, past the
    // west wall; the monkey's seat in the crown of the east palm (cells 12-13, 2); and the cell below its middle.
    private static readonly (int X, int Y) InsideTheGap = (16, 40);
    private static readonly (int X, int Y) PastTheWall = (32, 64);
    private static readonly (int X, int Y) MonkeySeat = (200, 32);
    private static readonly (int X, int Y) BelowThePalm = (200, 64);

    // The beach's two animated water rows in world pixels: row 6 (breaking shore waves) and row 7 (shimmering sea).
    private const int ShoreRowWorldY = 96;
    private const int SeaRowWorldY = 112;
    private const int TileRowHeight = 16;

    internal abstract ITargetUnderTest Target { get; }

    internal virtual AIFrame CaptureFrame(EmberwickAIHeadlessGame game) => game.Frame();

    [Fact]
    public async Task On_the_beach_the_monkey_nothing_names_throws_a_coconut_that_costs_a_heart_and_the_sword_on_its_palm_drives_it_off()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        var events = game.Runtime.CreateEventCursor();

        await game.WalkToAsync(EastOfTheStart.X, EastOfTheStart.Y);
        await game.WalkToAsync(BesideTheGap.X, BesideTheGap.Y);
        await game.WalkIntoDoorAsync("right", "Beach");
        Assert.Equal(InsideTheGap, game.Player.Hero);
        await game.WalkToAsync(PastTheWall.X, InsideTheGap.Y);
        await game.WalkToAsync(PastTheWall.X, PastTheWall.Y);

        // Standing still on the beach: both the shore wave row and the sea row cycle through multiple animated frames.
        var beachLook = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        Assert.Equal(AILookSource.Screen, beachLook.Source);
        var beachPicture = beachLook.Picture!;
        var shoreFrames = new HashSet<string>(StringComparer.Ordinal);
        var seaFrames = new HashSet<string>(StringComparer.Ordinal);
        for (var sample = 0; sample < 4; sample++)
        {
            if (sample > 0)
            {
                await game.StepAsync(15);
            }

            var frame = CaptureFrame(game);
            shoreFrames.Add(BandHash(frame, ShoreRowWorldY - beachPicture.WorldY, TileRowHeight));
            seaFrames.Add(BandHash(frame, SeaRowWorldY - beachPicture.WorldY, TileRowHeight));
        }

        Assert.True(shoreFrames.Count >= 3, $"Expected at least 3 distinct animated shore wave frames on {Target.Name}, got {shoreFrames.Count}.");
        Assert.True(seaFrames.Count >= 3, $"Expected at least 3 distinct animated sea water frames on {Target.Name}, got {seaFrames.Count}.");

        // The meadow's slimes may have hit him on the way: he stands on the beach with three hearts.
        game.Player.Set(["player", "body", "hp"], 3);
        var hurts = game.Runtime.CreateEventCursor();
        await game.WalkToAsync(BelowThePalm.X, BelowThePalm.Y);

        var palmLook = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        Assert.Equal(AILookSource.Screen, palmLook.Source);
        var palmPicture = palmLook.Picture!;
        var monkeyScreenX = MonkeySeat.X - palmPicture.WorldX;
        var monkeyScreenY = MonkeySeat.Y - palmPicture.WorldY;
        var heroScreenY = BelowThePalm.Y - palmPicture.WorldY;

        // Step until the monkey's coconut hits: during windup its 8x8 raised hand appears above its 16x16 body,
        // and the thrown coconut renders as a 16x16 (2x2) sprite on its way to the hero.
        var sawRaisedHand = false;
        var sawLargeCoconut = false;
        var hurt = await StepUntilAsync(game, hurts, "HeroHurt", frames: 240, onFrame: () =>
        {
            var cells = game.Run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet();
            if (cells.Contains((monkeyScreenX, monkeyScreenY))
                && cells.Contains((monkeyScreenX + 8, monkeyScreenY))
                && cells.Contains((monkeyScreenX, monkeyScreenY + 8))
                && cells.Contains((monkeyScreenX + 8, monkeyScreenY + 8))
                && cells.Contains((monkeyScreenX + 8, monkeyScreenY - 8)))
            {
                sawRaisedHand = true;
            }

            // A 16x16 coconut falling between the monkey's body and the hero has a 2x2 cell block below the palm crown.
            if (cells.Any(c =>
                c.X >= monkeyScreenX - 16 && c.X <= monkeyScreenX + 16
                && c.Y > monkeyScreenY + 8 && c.Y < heroScreenY - 4
                && cells.Contains((c.X + 8, c.Y))
                && cells.Contains((c.X, c.Y + 8))
                && cells.Contains((c.X + 8, c.Y + 8))))
            {
                sawLargeCoconut = true;
            }
        });
        Assert.True(sawRaisedHand, $"Expected the monkey to draw its 8x8 raised hand above its 16x16 body during throw windup on {Target.Name}.");
        Assert.True(sawLargeCoconut, $"Expected the thrown coconut to render as a 16x16 sprite on {Target.Name}.");
        // The coconut leaves him two hearts, on the beach (RoomId 6).
        Assert.Equal((2, 6), ((int)hurt.Arg0, (int)hurt.Arg1));

        // His hearts whole again, so no later coconut fells him while he walks back below the palm from the knockback.
        game.Player.Set(["player", "body", "hp"], 3);
        await game.StepAsync(10);
        await game.WalkToAsync(BelowThePalm.X, BelowThePalm.Y);
        await game.HoldAsync("up", 2);

        // Facing the palm, with the monkey throwing at him: the state, the look and the bundle name no monkey.
        var state = await game.Runtime.Session.ReadStateAsync();
        Assert.DoesNotContain("monkey", state.ToJsonNode().ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));
        Assert.Equal(("Beach", "Up"), (look.Room, look.Hero.Facing));
        Assert.Empty(look.Actors);
        Assert.Contains("palm tree", look.Ahead!.Classes);
        var bundle = EmberwickAIHeadlessGame.Build(Target).Bundle;
        Assert.Empty(
            from file in Directory.EnumerateFiles(bundle.Root, "*", SearchOption.AllDirectories)
            where !file.EndsWith(".png", StringComparison.Ordinal)
            where File.ReadAllText(file).Contains("monkey", StringComparison.OrdinalIgnoreCase)
            select file);

        await game.HoldAsync("a", 2);
        await game.StepAsync(60);
        var after = game.Runtime.CreateEventCursor();
        await game.StepAsync(400);
        // Still below the palm, within the monkey's reach.
        Assert.Equal(BelowThePalm.Y, game.Player.Hero.Y);
        Assert.InRange(game.Player.Hero.X, BelowThePalm.X - 8, BelowThePalm.X + 8);
        Assert.DoesNotContain(game.Runtime.DrainEvents(after).Events, recorded => recorded.Event.Name == "HeroHurt");

        await game.WalkToAsync(PastTheWall.X, PastTheWall.Y);
        await game.WalkToAsync(PastTheWall.X, InsideTheGap.Y);
        await game.WalkIntoDoorAsync("left", "World");
        Assert.Equal(BesideTheGap, game.Player.Hero);

        // Each RoomChanged carries the room entered and the room left, by the game's RoomId: World 0, Beach 6.
        Assert.Equal(
            [(6, 0), (0, 6)],
            game.Runtime.DrainEvents(events).Events
                .Where(recorded => recorded.Event.Name == "RoomChanged")
                .Select(recorded => ((int)recorded.Event.Arg0, (int)recorded.Event.Arg1)));
        Assert.Equal(0, game.Run.Resets);
    }

    // The first event named that the game emitted since the cursor, running frames until it does, at most the frames given.
    private static async Task<AIGameEvent> StepUntilAsync(EmberwickAIHeadlessGame game, AIEventCursor events, string name, int frames, Action? onFrame = null)
    {
        for (var frame = 0; frame <= frames; frame++)
        {
            if (frame > 0)
            {
                await game.StepAsync(1);
            }

            onFrame?.Invoke();

            if (game.Runtime.DrainEvents(events).Events.FirstOrDefault(recorded => recorded.Event.Name == name) is { } recorded)
            {
                return recorded.Event;
            }
        }

        Assert.Fail($"No {name} in {frames} frames; the hero stands at {game.Player.Hero}.");
        return null!;
    }

    private static string BandHash(AIFrame frame, int topY, int height) =>
        string.Join(',', frame.Pixels.Skip(topY * frame.Width).Take(height * frame.Width));
}
