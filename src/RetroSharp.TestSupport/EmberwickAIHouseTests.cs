namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The house of <c>samples/emberwick-ai</c> (#4477), which nothing in Tiled names: the hero walks from the start into it
/// through its door in the overworld, the bed inside stops him, a look facing it names nothing in front of him nor
/// around but boxes the bed's cell in its picture (#4495), and he walks out through the house's door; and its cellar's
/// puzzle (#4479), whose pieces nothing names either: the block he pushes onto the switch, unless Lyra stands on it, lowers
/// the gate in front of the chest, for good. Played alike on every target with the host attached. Each target project derives a sealed class naming
/// its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class EmberwickAIHouseTests
{
    // The cell below the house's door in the overworld, which is where the house's door puts the hero back.
    internal static readonly (int X, int Y) BelowTheDoor = (96, 320);

    // Where the overworld's door puts the hero in the house: above its way out.
    private static readonly (int X, int Y) InsideTheDoor = (80, 96);

    // The cell below the bed, which stands in the house's third column, on its second and third rows.
    private static readonly (int X, int Y) BelowTheBed = (32, 48);

    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public async Task The_hero_walks_into_the_house_the_bed_stops_him_nothing_names_it_and_he_walks_out()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target);
        var events = game.Runtime.CreateEventCursor();

        await game.WalkToAsync(BelowTheDoor.X, BelowTheDoor.Y);
        await game.WalkIntoDoorAsync("up", "House");
        Assert.Equal(InsideTheDoor, game.Player.Hero);

        await game.WalkToAsync(BelowTheBed.X, InsideTheDoor.Y);
        await game.WalkToAsync(BelowTheBed.X, BelowTheBed.Y + 16);
        await game.HoldAsync("up", 40);
        Assert.Equal(BelowTheBed, game.Player.Hero);

        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));
        Assert.Equal(("House", "Up"), (look.Room, look.Hero.Facing));
        Assert.Empty(look.Terrain);

        // No class names the bed's cell in front of him, (32, 32), and the caption boxes it in the picture all the same.
        var (bedX, bedY) = look.Picture!.Locate(BelowTheBed.X, BelowTheBed.Y - 16);
        Assert.Empty(look.Ahead!.Classes);
        Assert.Equal(new AILookBox(bedX, bedY, 16 * look.Picture.Scale, 16 * look.Picture.Scale), look.Ahead.InPicture);

        await game.WalkToAsync(BelowTheBed.X, InsideTheDoor.Y);
        await game.WalkToAsync(InsideTheDoor.X, InsideTheDoor.Y);
        await game.WalkIntoDoorAsync("down", "World");
        Assert.Equal(BelowTheDoor, game.Player.Hero);

        // Each RoomChanged carries the room entered and the room left, by the game's RoomId: World 0, House 4.
        Assert.Equal(
            [(4, 0), (0, 4)],
            game.Runtime.DrainEvents(events).Events
                .Where(recorded => recorded.Event.Name == "RoomChanged")
                .Select(recorded => ((int)recorded.Event.Arg0, (int)recorded.Event.Arg1)));
        Assert.Equal(0, game.Run.Resets);
    }

    // Where the cellar's stairs put the hero back in the house: below its stairs down, in its north-east corner.
    private static readonly (int X, int Y) BelowTheStairs = (128, 32);

    // Where the house's stairs put the hero in the cellar: above its stairs up, in its south-west corner.
    internal static readonly (int X, int Y) AboveTheStairs = (16, 80);

    // The cell below the cellar's gate, and the gate's own, with the chest behind it.
    private static readonly (int X, int Y) BelowTheGate = (64, 48);
    private static readonly (int X, int Y) InTheGate = (64, 32);

    // The cell left of the block, at the open end of the lane of pots that holds it and, past it, the switch.
    private static readonly (int X, int Y) LeftOfTheBlock = (96, 80);
    private static readonly (int X, int Y) OnTheSwitch = (128, 80);

    // A free cell of the cellar's floor, by its south wall, away from every way the hero walks.
    private static readonly (int X, int Y) OutOfTheWay = (48, 96);

    [Fact]
    public async Task The_block_pushed_onto_the_switch_opens_the_cellar_gate_which_stays_open_when_the_hero_comes_back()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target);
        var events = game.Runtime.CreateEventCursor();

        await game.WalkToAsync(BelowTheDoor.X, BelowTheDoor.Y);
        await game.WalkIntoDoorAsync("up", "House");
        await WalkDownToTheCellarAsync(game);
        Assert.Equal(AboveTheStairs, game.Player.Hero);

        // The gate stops him, and nothing names it, in front of him or around.
        await game.WalkToAsync(AboveTheStairs.X, BelowTheGate.Y);
        await game.WalkToAsync(BelowTheGate.X, BelowTheGate.Y);
        await game.HoldAsync("up", 40);
        Assert.Equal(BelowTheGate, game.Player.Hero);
        var look = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Around));
        Assert.Equal(("Cellar", "Up"), (look.Room, look.Hero.Facing));
        Assert.Empty(look.Terrain);
        Assert.Empty(look.Ahead!.Classes);

        // With Lyra standing on the switch, leaning right on the block moves nothing.
        await game.WalkToAsync(LeftOfTheBlock.X, LeftOfTheBlock.Y);
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "Cellar", ["targetX"] = OnTheSwitch.X, ["targetY"] = OnTheSwitch.Y });
        await game.HoldAsync("right", 80);
        Assert.Equal(LeftOfTheBlock, game.Player.Hero);

        // Once she is off it, leaning right on the block pushes it onto the switch, where it stays, and he stops behind it.
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "Cellar", ["targetX"] = OutOfTheWay.X, ["targetY"] = OutOfTheWay.Y });
        await game.HoldAsync("right", 80);
        Assert.Equal((LeftOfTheBlock.X + 16, LeftOfTheBlock.Y), game.Player.Hero);

        // The gate is open: he walks into it, and the chest behind it opens.
        await game.WalkToAsync(LeftOfTheBlock.X - 16, LeftOfTheBlock.Y);
        await game.WalkToAsync(BelowTheGate.X, BelowTheGate.Y);
        await game.HoldAsync("up", 40);
        Assert.Equal(InTheGate, game.Player.Hero);
        await game.StepAsync(4);
        var cellar = (await game.Runtime.ReadWorldAsync()).Scenes.Single(scene => scene.Name == "Cellar");
        Assert.Contains("cellar-7", cellar.Changes.Select(change => change.Tile));

        // Up the stairs and back down, the gate is still open.
        await game.WalkToAsync(BelowTheGate.X, BelowTheGate.Y);
        await game.WalkToAsync(AboveTheStairs.X, BelowTheGate.Y);
        await game.WalkToAsync(AboveTheStairs.X, AboveTheStairs.Y);
        await game.WalkIntoDoorAsync("down", "House");
        Assert.Equal(BelowTheStairs, game.Player.Hero);
        await game.WalkIntoDoorAsync("up", "Cellar");
        await game.WalkToAsync(AboveTheStairs.X, BelowTheGate.Y);
        await game.WalkToAsync(BelowTheGate.X, BelowTheGate.Y);
        await game.HoldAsync("up", 40);
        Assert.Equal(InTheGate, game.Player.Hero);

        // Each RoomChanged carries the room entered and the room left: World 0, House 4, Cellar 5.
        Assert.Equal(
            [(4, 0), (5, 4), (4, 5), (5, 4)],
            game.Runtime.DrainEvents(events).Events
                .Where(recorded => recorded.Event.Name == "RoomChanged")
                .Select(recorded => ((int)recorded.Event.Arg0, (int)recorded.Event.Arg1)));
        Assert.Equal(0, game.Run.Resets);
    }

    // From inside the house's door to its stairs down, around the table and the pots, and down them.
    internal static async Task WalkDownToTheCellarAsync(EmberwickAIHeadlessGame game)
    {
        await game.WalkToAsync(112, InsideTheDoor.Y);
        await game.WalkToAsync(112, BelowTheStairs.Y);
        await game.WalkToAsync(BelowTheStairs.X, BelowTheStairs.Y);
        await game.WalkIntoDoorAsync("up", "Cellar");
    }
}
