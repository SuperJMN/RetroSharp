namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;
using Xunit;

public abstract class MasterSystemSpriteTableTestBase : SpriteTableTests
{
    // A scene's commit ends the sprites' period, so the draws made before it in the frame leave the table to those
    // after it, which take it from its first entry, the one the VDP gives priority.
    [Fact]
    public void A_draw_right_after_a_scene_activation_takes_the_table_from_its_first_entry()
    {
        var directory = SpriteClippingScenario.AssetDirectory();
        WriteEmptyRoom(directory, "one.tmj", "#ffffff");
        WriteEmptyRoom(directory, "two.tmj", "#ffffff");
        // Three draw sites of four entries each take the table's first twelve entries before each step of the
        // activation, the last of which commits the scene.
        var drawsBefore = string.Join(" ", Enumerable.Range(0, 3).Select(index => $"Sprite.Draw(Box, {index * 16}, 0, 0);"));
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
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); {{drawsBefore}} }
                Sprite.Draw(Box, 64, 96, 0);
                Video.WaitVBlank();
                done = 1;
                while (true) { }
            }
            """;
        var run = Target.Run(source, directory);

        run.RunUntil("done", 1);

        var shown = run.ShownSprites;
        Assert.Equal([0, 1, 2, 3], shown.Select(cell => cell.Slot).Distinct().Order());
        Assert.Equal([(64, 96), (64, 104), (72, 96), (72, 104)], shown.Select(cell => (cell.X, cell.Y)).Order());
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // Fifteen draw sites take the rest of the frame, so the activation's first step begins on an active line of the
    // next picture: it turns the display off there, before it writes the name table.
    [Fact]
    public void A_scene_activation_begun_late_in_a_frame_writes_video_safely()
    {
        var directory = SpriteClippingScenario.AssetDirectory();
        WriteEmptyRoom(directory, "one.tmj", "#ffffff");
        WriteEmptyRoom(directory, "two.tmj", "#ffffff");
        var draws = string.Join(" ", Enumerable.Range(0, 15).Select(index => $"Sprite.Draw(Box, {index % 4 * 16}, {index / 4 * 16}, 0);"));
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
                {{draws}}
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

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Sprite_entry_set_scene_activation_keeps_sprite_hud()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.TestSupport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var tiles = TestRepository.Path("samples/shared/managed-world/tiles.png");
            var font = TestRepository.Path("samples/text-print/assets/fonts/font.png");
            File.Copy(font, Path.Combine(directory, "font.png"));
            foreach (var name in new[] { "one.tmj", "two.tmj" })
            {
                File.WriteAllText(
                    Path.Combine(directory, name),
                    $$"""
                      {
                        "type": "map", "orientation": "orthogonal", "infinite": false,
                        "width": 40, "height": 32, "tilewidth": 8, "tileheight": 8,
                        "backgroundcolor": "#ffffff",
                        "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                        "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
                                        "image": "{{tiles}}", "imagewidth": 16, "imageheight": 8 } ],
                        "layers": [ { "type": "tilelayer", "name": "scene", "width": 40, "height": 32, "data": [{{string.Join(',', Enumerable.Repeat(0, 40 * 32))}}] } ]
                      }
                      """);
            }

            const string source = """
                import RetroSharp.Portable2D;

                [intrinsic("sprite_entry_set")]
                extern void hw_sprite_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);

                [target("sms")] u8 OriginX() { return 0; }
                [target("gg")] u8 OriginX() { return 48; }
                [target("sms")] u8 OriginY() { return 255; }
                [target("gg")] u8 OriginY() { return 23; }

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
                SceneAsset One = Scene.Load("one.tmj");
                SceneAsset Two = Scene.Load("two.tmj");

                void Main()
                {
                    Video.Init();
                    Camera.Init(40, 0, 32);
                    u8 ready = 0;
                    u8 done = 0;
                    Scene.BeginActivate(One);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    Camera.SetPosition(4, 4);
                    Camera.Apply();
                    Hud.Print(Ui, 1, 0, "HUD");
                    hw_sprite_set(50, (u8)(OriginX() + 48), (u8)(OriginY() + 48), 2, 0);
                    Video.WaitVBlank();
                    ready = 1;
                    Video.WaitVBlank();
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    Video.WaitVBlank();
                    done = 1;
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                """;

            var run = Target.Run(source, directory);

            // Precondition: both the sprite HUD (low reserved slots) and raw slot 50 are visible on scene One.
            run.RunUntil("ready", 1);
            var before = run.ShownSprites;
            Assert.True(before.Any(cell => cell.Slot < 8), $"{Target.Name}: setup no longer draws the HUD with sprites.");
            Assert.Contains(before, cell => cell.Slot == 50);

            // After activating Two: raw slot 50 is cleared, while the sprite HUD keeps its reserved slots.
            run.RunUntil("done", 1);
            var after = run.ShownSprites;
            Assert.DoesNotContain(after, cell => cell.Slot == 50);
            Assert.True(after.Count(cell => cell.Slot < 8) >= 3, $"{Target.Name}: Scene.Activate hid the sprite HUD.");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>The VDP takes the first 8 sprites in SAT order that cover a line.</summary>
public sealed class MasterSystemSpriteTableTests : MasterSystemSpriteTableTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    protected override int LineLimit => 8;
}

/// <summary>The Game Gear takes the same 8, with the LCD window's offset taken away from the sprites' positions.</summary>
public sealed class GameGearSpriteTableTests : MasterSystemSpriteTableTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    protected override int LineLimit => 8;
}
