namespace RetroSharp.TestSupport;

/// <summary>
/// Characters of more than 256 frames (#442), alike on every target. As in <see cref="SpriteVariantsScenario"/>, whose
/// AssertPlays reads both, beside each drawing of Hero stands the same one of Whole, whose file holds it already put together
/// among a few, moved by how far apart the two say the tip of the sword is.
/// </summary>
internal static class WideFramesScenario
{
    // What each place shows: the look goes round the places, and the eighth asks for a drawing the tag does not have.
    private const string Show =
        """
        void Show(SpriteFrame frame, u8 whole, u8 row, bool left) {
            i16 x = left ? 80 : 16;
            i16 y = 12 + row * 24;
            SpritePoint tip = Sprite.Point(Hero, "sword/tip", frame, left);
            SpritePoint expected = Sprite.Point(Whole, "sword/tip", whole, left);
            Sprite.Draw(Hero, x, y, frame, left);
            Sprite.Draw(Whole, x + 32 + tip.x - expected.x, y + tip.y - expected.y, whole, left);
        }
        """;

    /// <summary>
    /// 68 drawings with two swords and two shields: 272 frames, whose last 68 have both of the hidden ones. The steps are those
    /// whose frame with both is 204, 255, 256 and 271.
    /// </summary>
    public const string Combinations =
        $$"""
        import RetroSharp.Portable2D;
        SpriteAsset Hero = Sprite.Asset("hero.aseprite");
        SpriteAsset Whole = Sprite.Asset("whole.aseprite");
        AnimationClip Walk = Animation.Clip(Hero, "walk");
        {{Show}}
        void Main() {
            Video.Init();
            u8 steps[4];
            steps[0] = 0; steps[1] = 51; steps[2] = 52; steps[3] = 67;
            u8 turn = 0;
            u8 past = 68;
            while (true) {
                turn += 1;
                for (u8 at in 0..7) {
                    u8 whole = (at + (turn >> 2)) & 15;
                    SpriteFrame frame = Animation.Pose(Walk, steps[whole >> 2]);
                    if ((whole & 1) != 0) { frame = Sprite.Variant(Hero, "sword/long", frame); }
                    if ((whole & 2) != 0) { frame = Sprite.Variant(Hero, "shield/iron", frame); }
                    Show(frame, whole, at >> 1, (at & 1) != 0);
                }
                Sprite.Draw(Hero, 80, 84, Sprite.Variant(Hero, "sword/long", Sprite.Variant(Hero, "shield/iron", Animation.Pose(Walk, past))));
                Video.WaitVBlank();
            }
        }
        """;

    /// <summary>How many looks <see cref="Combinations"/> shows.</summary>
    public const int CombinationsShown = 16;

    /// <summary>
    /// A file of 300 frames whose clips are its last: a walk of four drawings from frame 254 and a wave of two that moves the
    /// sword alone, played over it, whose frames come after those of the file.
    /// </summary>
    public const string Animations =
        $$"""
        import RetroSharp.Portable2D;
        SpriteAsset Hero = Sprite.Asset("hero.aseprite");
        SpriteAsset Whole = Sprite.Asset("whole.aseprite");
        AnimationClip Walk = Animation.Clip(Hero, "walk");
        AnimationClip Wave = Animation.Clip(Hero, "wave");
        AnimationClip Early = Animation.Clip(Hero, "early");
        {{Show}}
        void Main() {
            Video.Init();
            u8 turn = 0;
            u8 past = 4;
            SpriteFrame kept[2];
            while (true) {
                turn += 1;
                for (u8 at in 0..7) {
                    u8 whole = (at + (turn >> 2)) % 14;
                    u8 tick = (whole & 3) * 6;
                    SpriteFrame frame = 299;
                    if (whole < 3) { frame = Animation.Frame(Walk, tick); }
                    else if (whole == 3) { frame = Animation.Pose(Walk, 3); }
                    else if (whole < 12) { frame = Animation.Over(Wave, whole < 8 ? 0 : 6, Walk, tick); }
                    else if (whole == 12) { frame = Animation.Frame(Early, 7); }
                    // A frame past 255 is told from the one 256 before it, and an array keeps it.
                    if (whole == 13 && frame == 43) { frame = 0; }
                    kept[at & 1] = frame;
                    Show(kept[at & 1], whole, at >> 1, (at & 1) != 0);
                }
                Sprite.Draw(Hero, 80, 84, Animation.Pose(Walk, past));
                Video.WaitVBlank();
            }
        }
        """;

    /// <summary>How many looks <see cref="Animations"/> shows.</summary>
    public const int AnimationsShown = 14;

    private const int Body = 0, Short = 3, Long = 5, Wood = 8, Iron = 10, Tip = 13, LongTip = 15;

    private const int Wide = 300, Walk = 254, Wave = 297;

    public static void WriteCombinations(string directory)
    {
        var hero = Enumerable.Range(0, 68).Aggregate(Character(), (art, step) => art.Frame(50,
            [Marks(step), Blade(Short, step), Blade(Long, step), Board(Wood), Board(Iron), Mark(Tip, At(Short, step)), Mark(LongTip, At(Long, step))]));
        hero.Tag("walk", 0, 67).Write(directory, "hero.aseprite");

        var looks = from step in new[] { 0, 51, 52, 67 } from shield in new[] { Wood, Iron } from sword in new[] { Short, Long } select (step, sword, shield);
        looks.Aggregate(Together(), (art, look) => art.Frame(100,
                [Marks(look.step), Blade(look.sword, look.step) with { Layer = 1 }, Board(look.shield) with { Layer = 2 }, Mark(5, At(look.sword, look.step))]))
            .Write(directory, "whole.aseprite");
    }

    public static void WriteAnimations(string directory)
    {
        // The two of the wave hold the sword alone, a long one that stands elsewhere in each.
        var hero = Enumerable.Range(0, Wide).Aggregate(Character(), (art, step) => art.Frame(100, step is Wave or Wave + 1
            ? [Blade(Long, step) with { Layer = Short }, Mark(Tip, At(Long, step))]
            : [Marks(step), Blade(Short, step), Board(Wood), Mark(Tip, At(Short, step))]));
        hero.Tag("walk", Walk, Walk + 3).Tag("wave", Wave, Wave + 1).Tag("early", 40, 42).Write(directory, "hero.aseprite");

        var walk = Enumerable.Range(Walk, 4).ToArray();
        (int Step, int Sword, int At)[] looks =
        [
            .. walk.Select(step => (step, Short, step)), .. walk.Select(step => (step, Long, Wave)), .. walk.Select(step => (step, Long, Wave + 1)),
            (41, Short, 41), (Wide - 1, Short, Wide - 1),
        ];
        looks.Aggregate(Together(), (art, look) => art.Frame(100,
                [Marks(look.Step), Blade(look.Sword, look.At) with { Layer = 1 }, Board(Wood) with { Layer = 2 }, Mark(5, At(look.Sword, look.At))]))
            .Write(directory, "whole.aseprite");
    }

    private static TestAseprite Character() => new TestAseprite(16, 16).Layer("body")
        .Layer("sword", type: 1).Layer("short", type: 1, level: 1).Layer("blade", level: 2).Layer("long", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2)
        .Layer("shield", type: 1).Layer("wood", type: 1, level: 1).Layer("board", level: 2).Layer("iron", layerFlags: 0, type: 1, level: 1).Layer("board", level: 2)
        .Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Layer("long", type: 1, level: 2).Layer("tip", level: 3);

    private static TestAseprite Together() => new TestAseprite(16, 16).Layer("body").Layer("blade").Layer("board")
        .Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2);

    // The number of the drawing in base 18, a digit for each of the two cells above, so a target stores few tiles.
    private static TestAseprite.Cel Marks(int step)
    {
        string Digit(int digit, int row) => (digit / 6 * 2) + 1 == row ? new string('2', (digit % 6) + 1).PadRight(7, '4') + "2" : row == 7 ? "44444442" : "00000002";
        return TestAseprite.Cel.Of(Body, 0, 0, [.. Enumerable.Range(0, 8).Select(row => Digit(step / 18, row) + Digit(step % 18, row))]);
    }

    private static TestAseprite.Cel Blade(int sword, int step) => sword == Short ? TestAseprite.Cel.Of(sword, 9, 9, "22", "22")
        : TestAseprite.Cel.Of(sword, 9, 9, [.. Enumerable.Repeat(step == Wave ? "4444" : "2222", 6)]);

    private static TestAseprite.Cel Board(int shield) => TestAseprite.Cel.Of(shield, 1, 9, [.. shield == Wood ? new[] { "444", "444" } : ["242", "424", "242", "424"]]);

    // The place of the tip says the drawing and the sword, whatever the art shows.
    private static (int X, int Y) At(int sword, int step) => sword == Short ? (step % 12, step % 7) : (15 - (step % 9), 8 + (step % 8));

    private static TestAseprite.Cel Mark(int layer, (int X, int Y) at) => TestAseprite.Cel.Of(layer, at.X, at.Y, "1");
}
