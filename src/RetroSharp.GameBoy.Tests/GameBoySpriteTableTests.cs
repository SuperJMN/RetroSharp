namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>The Game Boy's OAM scan takes the first 10 sprites in OAM order that cover a line.</summary>
public sealed class GameBoySpriteTableTests : SpriteTableTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    protected override int LineLimit => 10;

    // Each activation writes BGP for its scene (#2360).
    [Theory]
    [InlineData("#000000", false)]
    [InlineData("#ffffff", true)]
    public void An_activated_scene_shows_the_backgroundcolor_of_its_map_as_the_backdrop(string backgroundColor, bool light) =>
        AssertSceneBackdrop(backgroundColor, light, activated: true);

    // A scene's commit ends the sprites' period, so the draws made before it in the frame leave the table to those
    // after it, which take it from its first entry, the one OAM gives priority.
    [Fact]
    public void A_draw_right_after_a_scene_activation_takes_the_table_from_its_first_entry()
    {
        var directory = SpriteClippingScenario.AssetDirectory();
        WriteEmptyRoom(directory, "one.tmj", "#ffffff");
        WriteEmptyRoom(directory, "two.tmj", "#ffffff");
        // Nineteen draw sites of two entries each, five to a row, take all but the last two of the table's forty entries.
        var drawsBefore = string.Join(" ", Enumerable.Range(0, 19).Select(index => $"Sprite.Draw(Box, {index % 5 * 16}, {index / 5 * 16}, 0);"));
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Box = Sprite.Asset("box.png", 16, 16);
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");

            void Main()
            {
                Video.Init();
                u8 done = 0;
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{drawsBefore}}
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Sprite.Draw(Box, 64, 96, 0);
                Video.WaitVBlank();
                done = 1;
                while (true) { }
            }
            """;
        var run = Target.Run(source, directory);

        run.RunUntil("done", 1);

        var shown = run.ShownSprites;
        Assert.Equal([0, 1], shown.Select(cell => cell.Slot).Distinct().Order());
        Assert.Equal([(64, 96), (64, 104), (72, 96), (72, 104)], shown.Select(cell => (cell.X, cell.Y)).Order());
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }
}
