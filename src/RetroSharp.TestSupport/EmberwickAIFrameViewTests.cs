namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The view of <c>samples/emberwick-ai</c> from the console's frame (#4465): on a console that gives its RAM and its
/// frame, as RetroArch does for the Master System and the Game Gear with its AI Service on, <c>look</c> shows the screen
/// as the emulator draws it, sprites included, placed in the scene by the camera the target publishes. Where the frame
/// stands is checked against the sprite table the machine shows, which the host does not read. Each target project
/// derives a sealed class naming its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class EmberwickAIFrameViewTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The fields of the camera the target's build publishes: its place, and the columns its hardware hides, if any.</summary>
    internal abstract string[] CameraFields { get; }

    /// <summary>The screen rows at the bottom that the target leaves for overscan above which the HUD sits (1 on NES, 0 on SMS/GG).</summary>
    internal virtual int CroppedBottomRows => 0;

    // What the manifest says of the screen, from the storage the target publishes: the camera's words and the state of
    // the page the sample's dialogue box shows over a band of rows.
    [Fact]
    public void The_build_publishes_where_the_screen_stands_and_the_rows_its_page_covers()
    {
        var screen = EmberwickAIHeadlessGame.Build(Target).Bundle.Manifest.Screen!;

        Assert.Equal(CameraFields, screen.Camera.Fields.Select(field => field.Storage.Value is { } constant ? $"{field.Name}={constant}" : field.Name));
        Assert.Equal(["shown", "row"], screen.PageBand!.Fields.Select(field => field.Name));
    }

    // The hero left of the slime that walks the overworld's lower lane, and the camera at rest.
    [Fact]
    public async Task A_look_at_the_screen_is_the_consoles_frame_with_the_slime_where_the_machine_draws_it()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        game.Player.PlaceHero(232, 320, "Right");
        await game.StepAsync(180);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        var picture = look.Picture!;
        var frame = game.Frame();
        Assert.Equal((AILookSource.Screen, "World", null), (look.Source, look.Room, look.Missing));
        Assert.Equal((Target.ScreenWidth * 2, Target.ScreenHeight * 2, 2), (picture.Width, picture.Height, picture.Scale));
        Assert.Equal(frame.Pixels, EmberwickAIHeadlessGame.Colors(picture));
        // The hero stands still: his sprite's four cells are where his declared position falls in the picture.
        var hero = look.Hero.InPicture!.Value;
        Assert.Equal((hero.X / 2, hero.Y / 2), SpriteNear(game, hero.X / 2, hero.Y / 2, reach: 0));
        // The slime walks: its declared position leads its sprite by a step.
        var slime = look.Actors.First(actor => actor.Name == "Slime" && actor.InPicture is not null).InPicture!.Value;
        var drawn = SpriteNear(game, slime.X / 2, slime.Y / 2, reach: 1)!.Value;
        Assert.Equal(Cell(frame.Pixels, frame.Width, drawn.X, drawn.Y), Cell(EmberwickAIHeadlessGame.Colors(picture), frame.Width, drawn.X, drawn.Y));
    }

    // The window around the hero, the form a talk carries: 64 by 64 of the frame's pixels at 4x. The hero is put just
    // left of where the slime walks, the slime in front of him.
    [Fact]
    public async Task A_look_around_the_hero_is_the_window_of_the_consoles_frame_around_him_with_the_slime_in_front_of_him()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        game.Player.PlaceHero(232, 320, "Right");
        await game.StepAsync(180);
        var walking = (await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen))).Actors.First(actor => actor.Name == "Slime" && actor.InPicture is not null);
        var (heroX, heroY) = (walking.X - 20, walking.Y - 12);
        game.Player.PlaceHero(heroX, heroY, "Right");
        await game.StepAsync(2);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));
        var screen = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        var picture = look.Picture!;
        var frame = game.Frame();
        var (left, top) = (picture.WorldX - screen.Picture!.WorldX, picture.WorldY - screen.Picture.WorldY);
        Assert.Equal((AILookSource.Screen, heroX + 8 - 32, heroY + 8 - 32, 256, 256, 4), (look.Source, picture.WorldX, picture.WorldY, picture.Width, picture.Height, picture.Scale));
        Assert.Equal(
            (from y in Enumerable.Range(top, 64) from x in Enumerable.Range(left, 64) select frame.Pixels[(y * frame.Width) + x]).ToArray(),
            EmberwickAIHeadlessGame.Colors(picture));
        Assert.Contains(look.Actors, actor => actor.Name == "Slime" && actor.InPicture is not null);
    }

    // The cave's entry, a scene that is not the first: the hero walks in through the cave's mouth.
    [Fact]
    public async Task In_a_scene_entered_through_a_door_the_frame_is_placed_in_that_scene()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        game.Player.PlaceHero(320, 56, "Up");
        game.Run.Held.Add("up");
        await game.StepAsync(40);
        game.Run.Held.Remove("up");
        await game.StepAsync(180);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        var hero = look.Hero.InPicture!.Value;
        Assert.Equal((AILookSource.Screen, "Entry"), (look.Source, look.Room));
        Assert.Equal(game.Frame().Pixels, EmberwickAIHeadlessGame.Colors(look.Picture!));
        Assert.Equal((hero.X / 2, hero.Y / 2), SpriteNear(game, hero.X / 2, hero.Y / 2, reach: 0));
    }

    // Lyra called away from the slimes' lanes, the hero beside her facing her, and A: the talk's box covers the bottom rows.
    [Fact]
    public async Task While_the_dialogue_box_shows_the_view_is_the_frames_rows_above_it()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = 320, ["targetY"] = 288 });
        game.Player.PlaceHero(296, 288, "Right");
        await game.StepAsync(180);
        var open = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        game.Run.Held.Add("a");
        await game.StepAsync(3);
        game.Run.Held.Remove("a");
        await game.StepAsync(60);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        var whole = await AIScreen.LookAsync(game.Runtime.Session, pageBand: true);

        var picture = look.Picture!;
        var frame = game.Frame();
        // The box takes the playfield's last rows above the HUD's two (leaving any bottom overscan rows untouched).
        var rows = (Target.ScreenHeight / 8) - CroppedBottomRows - 6;
        Assert.Equal(Target.ScreenHeight * 2, open.Picture!.Height);
        Assert.Equal((AILookSource.Screen, Target.ScreenWidth * 2, rows * 8 * 2), (look.Source, picture.Width, picture.Height));
        Assert.Equal(frame.Pixels.Take(frame.Width * rows * 8), EmberwickAIHeadlessGame.Colors(picture));
        Assert.Equal((open.Picture.WorldX, open.Picture.WorldY), (picture.WorldX, picture.WorldY));
        Assert.Equal(frame.Pixels, EmberwickAIHeadlessGame.Colors(whole.View!));
        // The box is in the frame: the rows the view leaves out differ from what the screen showed there before it opened.
        Assert.NotEqual(EmberwickAIHeadlessGame.Colors(open.Picture).Skip(frame.Width * rows * 8), frame.Pixels.Skip(frame.Width * rows * 8));
    }

    // From the press of A that opens the box to the box whole, and from the B that closes it to the scene whole again: a
    // look on every frame is the frame's rows above the box, or the whole frame, never the map's, whatever the name
    // table's rows hold while they are written.
    [Fact]
    public async Task While_the_dialogue_box_opens_and_closes_every_look_is_the_frame_whole_or_above_the_box()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = 320, ["targetY"] = 288 });
        game.Player.PlaceHero(296, 288, "Right");
        await game.StepAsync(180);

        // 80 frames covers the NES box's 33-column opening and closing bands (about 66 frames) as well as SMS/GG.
        game.Run.Held.Add("a");
        var opening = await LooksAsync(game, 3);
        game.Run.Held.Remove("a");
        opening.AddRange(await LooksAsync(game, 80));
        game.Run.Held.Add("b");
        var closing = await LooksAsync(game, 3);
        game.Run.Held.Remove("b");
        closing.AddRange(await LooksAsync(game, 80));

        var (whole, above) = (Target.ScreenHeight * 2, ((Target.ScreenHeight / 8) - CroppedBottomRows - 6) * 8 * 2);
        Assert.Equal([(AILookSource.Screen, whole), (AILookSource.Screen, above)], opening.Distinct());
        Assert.Equal([(AILookSource.Screen, above), (AILookSource.Screen, whole)], closing.Distinct());
    }

    // The source and the height of a look at the screen after each of the next frames.
    private static async Task<List<(AILookSource Source, int Height)>> LooksAsync(EmberwickAIHeadlessGame game, int frames)
    {
        var looks = new List<(AILookSource, int)>();
        for (var i = 0; i < frames; i++)
        {
            await game.StepAsync(1);
            var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
            looks.Add((look.Source, look.Picture!.Height));
        }

        return looks;
    }

    // Start opens the bag, the game's page over the whole screen: the frame shows nothing of the scene, so the look
    // draws the scene from its map.
    [Fact]
    public async Task While_the_bag_covers_the_whole_screen_the_frame_gives_no_view_and_the_look_is_the_map()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        await game.StepAsync(60);
        game.Run.Held.Add("start");
        await game.StepAsync(3);
        game.Run.Held.Remove("start");
        await game.StepAsync(60);

        var screen = await AIScreen.LookAsync(game.Runtime.Session);
        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        Assert.Null(screen.View);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", screen.Reason);
        Assert.Equal((AILookSource.Map, "World"), (look.Source, look.Room));
    }

    // The top-left corner of the 16 by 16 sprite, four cells of the table the machine shows, within 'reach' pixels of a
    // place on the screen, if any.
    private static (int X, int Y)? SpriteNear(EmberwickAIHeadlessGame game, int x, int y, int reach)
    {
        var cells = game.Run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet();
        return (from dy in Enumerable.Range(-reach, (reach * 2) + 1)
                from dx in Enumerable.Range(-reach, (reach * 2) + 1)
                let corner = (X: x + dx, Y: y + dy)
                where new[] { (0, 0), (8, 0), (0, 8), (8, 8) }.All(part => cells.Contains((corner.X + part.Item1, corner.Y + part.Item2)))
                select ((int X, int Y)?)corner).FirstOrDefault();
    }

    // The 16 by 16 pixels from (x, y) of a picture 'width' pixels wide.
    private static uint[] Cell(IReadOnlyList<uint> pixels, int width, int x, int y) =>
        [.. from row in Enumerable.Range(y, 16) from column in Enumerable.Range(x, 16) select pixels[(row * width) + column]];
}
