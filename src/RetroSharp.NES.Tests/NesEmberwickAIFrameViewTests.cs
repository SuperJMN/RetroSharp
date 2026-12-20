namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesEmberwickAIFrameViewTests : EmberwickAIFrameViewTests
{
    private const int OverscanLines = 8;

    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // The NES publishes NTSC overscan (8 lines top and bottom) so FCEUmm's 256x224 frames and full 256x240 frames both place.
    internal override string[] CameraFields => ["x", "y", "overscanTop=8", "overscanBottom=8"];

    internal override int CroppedBottomRows => NesTarget.Capabilities.CroppedBottomRows;

    // FCEUmm posts 256x224 frames (8 lines cropped top and bottom) by default: in the scrolling overworld, look places
    // the cropped frame at worldY = camera.y + 8 and offsets the dialogue box's pageBand row by those 8 top lines.
    [Fact]
    public async Task A_256x224_FCEUmm_frame_places_the_scrolling_world_hero_slime_and_dialogue_band_accurately()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true, cropFrame: CropOverscan);
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = 320, ["targetY"] = 288 });
        game.Player.PlaceHero(296, 288, "Right");
        await game.StepAsync(180);

        var open = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        var fullFrame = game.Frame();
        var cropped = CropOverscan(fullFrame);
        Assert.Equal((AILookSource.Screen, "World", null), (open.Source, open.Room, open.Missing));
        Assert.Equal((256 * 2, 224 * 2, 2), (open.Picture!.Width, open.Picture.Height, open.Picture.Scale));
        Assert.Equal(cropped.Pixels, EmberwickAIHeadlessGame.Colors(open.Picture));
        // The hero's sprite sits 8 lines higher in the 224px cropped frame than on the 240px PPU screen.
        var hero = open.Hero.InPicture!.Value;
        Assert.Contains(game.Run.ShownSprites, cell => (cell.X, cell.Y) == (hero.X / 2, (hero.Y / 2) + OverscanLines));

        // Open the dialogue box: row 23 on the 240px screen is line 23*8 - 8 = 176 in the 224px cropped frame.
        await game.HoldAsync("a", 3);
        await game.StepAsync(60);

        var boxed = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        var whole = await AIScreen.LookAsync(game.Runtime.Session, pageBand: true);
        var croppedBoxFrame = CropOverscan(game.Frame());
        var expectedHeight = ((Target.ScreenHeight / 8) - CroppedBottomRows - 6) * 8 - OverscanLines;
        Assert.Equal((AILookSource.Screen, 256 * 2, expectedHeight * 2), (boxed.Source, boxed.Picture!.Width, boxed.Picture.Height));
        Assert.Equal((open.Picture.WorldX, open.Picture.WorldY), (boxed.Picture.WorldX, boxed.Picture.WorldY));
        Assert.Equal(croppedBoxFrame.Pixels.Take(256 * expectedHeight), EmberwickAIHeadlessGame.Colors(boxed.Picture));
        Assert.Equal((256, 224, open.Picture.WorldX, open.Picture.WorldY), (whole.View!.Width, whole.View.Height, whole.View.WorldX, whole.View.WorldY));
        Assert.Equal(croppedBoxFrame.Pixels, EmberwickAIHeadlessGame.Colors(whole.View));
    }

    // Centred smaller scenes (House and Cellar, both 20x16 cells in a 32x27 playfield): the NES camera starts at
    // (-48, -48), and both 256x240 and FCEUmm 256x224 frames place the hero's sprite accurately in scene coordinates.
    [Fact]
    public async Task Centred_smaller_scenes_House_and_Cellar_place_both_240_and_224_frames_at_their_centred_origin()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        game.Player.PlaceHero(96, 320, "Up");
        await game.WalkIntoDoorAsync("up", "House");

        await AssertCentredRoomAsync(game, "House", expectedWorldX: -48, expectedWorldY: -48);

        game.Player.PlaceHero(128, 32, "Up");
        await game.WalkIntoDoorAsync("up", "Cellar");

        await AssertCentredRoomAsync(game, "Cellar", expectedWorldX: -48, expectedWorldY: -48);
    }

    // Beach (40x16 cells in a 32x27 playfield): starts at (0, -48), and the unexposed monkey sitting in the east palm
    // at Monkey.SeatX = 200, Monkey.SeatY = 32 draws its 16x16 crouching OAM sprites at the exact pixel coordinates
    // that the placed 256x224 FCEUmm frame maps (200, 32) to.
    [Fact]
    public async Task Beach_places_both_240_and_224_frames_with_the_hero_and_unexposed_monkey_sprites_aligned()
    {
        const int MonkeySeatX = 200;
        const int MonkeySeatY = 32;

        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target, givesFrame: true);
        game.Player.PlaceHero(592, 344, "Right");
        await game.WalkIntoDoorAsync("right", "Beach");
        await game.StepAsync(20);

        await AssertCentredRoomAsync(game, "Beach", expectedWorldX: 0, expectedWorldY: -48);

        var cropped = CropOverscan(game.Frame());
        var croppedSession = new AIGameSession(
            game.Runtime.Manifest,
            new HeadlessEmulatorTransport(game.Run.ByteAt, game.Run.SetByteAt, readFrame: () => cropped));
        var croppedLook = await AIScreen.LookAsync(croppedSession);
        var view = croppedLook.View!;
        var (monkeyInViewX, monkeyInViewY) = view.Locate(MonkeySeatX, MonkeySeatY);
        var oamCells = game.Run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet();
        Assert.All(
            from dy in new[] { 0, 8 }
            from dx in new[] { 0, 8 }
            select (monkeyInViewX + dx, monkeyInViewY + OverscanLines + dy),
            expected => Assert.Contains(expected, oamCells));
        Assert.DoesNotContain((monkeyInViewX + 8, monkeyInViewY + OverscanLines - 8), oamCells);
    }

    private static async Task AssertCentredRoomAsync(EmberwickAIHeadlessGame game, string room, int expectedWorldX, int expectedWorldY)
    {
        var fullLook = await game.Runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        var fullPicture = fullLook.Picture!;
        Assert.Equal((AILookSource.Screen, room, null), (fullLook.Source, fullLook.Room, fullLook.Missing));
        Assert.Equal((expectedWorldX, expectedWorldY), (fullPicture.WorldX, fullPicture.WorldY));

        var fullHero = fullLook.Hero.InPicture!.Value;
        Assert.Contains(game.Run.ShownSprites, cell => (cell.X, cell.Y) == (fullHero.X / 2, fullHero.Y / 2));

        // Same room with a 256x224 FCEUmm overscan-cropped frame: WorldX matches, WorldY is +8, pixels match the middle 224 rows.
        var cropped = CropOverscan(game.Frame());
        var croppedSession = new AIGameSession(
            game.Runtime.Manifest,
            new HeadlessEmulatorTransport(game.Run.ByteAt, game.Run.SetByteAt, readFrame: () => cropped));
        var croppedLook = await AIScreen.LookAsync(croppedSession);
        Assert.Null(croppedLook.Reason);
        Assert.Equal((256, 224, expectedWorldX, expectedWorldY + OverscanLines), (croppedLook.View!.Width, croppedLook.View.Height, croppedLook.View.WorldX, croppedLook.View.WorldY));
        Assert.Equal(cropped.Pixels, EmberwickAIHeadlessGame.Colors(croppedLook.View));
    }

    private static AIFrame CropOverscan(AIFrame full) => new(
        full.Width,
        full.Height - (OverscanLines * 2),
        [.. full.Pixels.Skip(full.Width * OverscanLines).Take(full.Width * (full.Height - (OverscanLines * 2)))]);
}
