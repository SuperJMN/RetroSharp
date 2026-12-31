namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// The sword and the shield of a character changed while it plays its animations (#353), alike on every target. Beside each
/// drawing of Hero stands the same one of Whole, whose file holds it already put together, moved by how far apart the two say
/// the tip of the sword is. Seven looks go round seven places, so every place changes look now and then.
/// </summary>
internal static class SpriteVariantsScenario
{
    public const string Source =
        """
        import RetroSharp.Portable2D;
        SpriteAsset Hero = Sprite.Asset("hero.aseprite");
        SpriteAsset Whole = Sprite.Asset("whole.aseprite");
        AnimationClip Walk = Animation.Clip(Hero, "walk");
        AnimationClip Blink = Animation.Clip(Hero, "blink");
        void Show(SpriteFrame frame, u8 whole, u8 row, bool left) {
            i16 x = left ? 80 : 16;
            i16 y = 12 + row * 24;
            SpritePoint tip = Sprite.Point(Hero, "sword/tip", frame, left);
            SpritePoint expected = Sprite.Point(Whole, "sword/tip", whole, left);
            Sprite.Draw(Hero, x, y, frame, left);
            Sprite.Draw(Whole, x + 32 + tip.x - expected.x, y + tip.y - expected.y, whole, left);
        }
        SpriteFrame Arm(SpriteAsset who, SpriteFrame frame) { return Sprite.Variant(who, "shield/iron", frame); }
        void Main() {
            Video.Init();
            u8 turn = 0;
            u8 past = 9;
            while (true) {
                turn += 1;
                for (u8 at in 0..7) {
                    u8 whole = (at + (turn >> 2)) % 7;
                    // The first drawing of the walk, and one of its second half.
                    SpriteFrame frame = Animation.Frame(Walk, (whole & 1) * 12);
                    switch (whole) {
                        case 1 { frame = Sprite.Variant(Hero, "sword/long", 0); }
                        // Chosen at run time: Whole has no such variant.
                        case 2 { SpriteAsset who = turn == 0 ? Whole : Hero; frame = Arm(who, frame); }
                        case 3 { frame = Arm(Hero, Sprite.Variant(Hero, "sword/long", frame)); }
                        case 4 { frame = Sprite.Variant(Hero, "sword/long", Arm(Hero, Animation.Over(Blink, 0, Walk, 12))); }
                        // The last call for a part wins, also with the variant the file shows.
                        case 5 { frame = Sprite.Variant(Hero, "sword/short", Sprite.Variant(Hero, "sword/long", Arm(Hero, Animation.Over(Blink, 7, Walk, 0)))); }
                        case 6 { frame = Sprite.Variant(Hero, "sword/none", frame); }
                    }
                    Show(frame, whole, at >> 1, (at & 1) != 0);
                }
                // No drawing of the tag, whatever the hero carries.
                Sprite.Draw(Hero, 80, 84, Sprite.Variant(Hero, "sword/long", Animation.Pose(Blink, past)));
                Video.WaitVBlank();
            }
        }
        """;

    // The layers of the hero, from the back: the sword passes between the legs and the head.
    private const int Legs = 0, Short = 3, Long = 5, Glow = 6, Head = 8, Wood = 11, Iron = 13, HeadPoint = 15, Tip = 17, LongTip = 19;

    // Where the head is in each drawing of the walk.
    private static readonly (int X, int Y)[] Shared = [(4, 2), (5, 4)];
    private static readonly (int X, int Y)[] Own = [(3, 1), (3, 2), (5, 3), (4, 5)];

    /// <summary>
    /// Writes the art, with a file of its own for <paramref name="console"/> when there is one, whose walk has twice the drawings.
    /// The walk lasts 18 ticks and the blink 12, whose second half has no head.
    /// </summary>
    public static void WriteArt(string directory, string? console)
    {
        Write(Shared, 150, "aseprite");
        if (console is not null) Write(Own, 75, $"{console}.aseprite");

        void Write((int X, int Y)[] heads, int milliseconds, string extension)
        {
            var walk = heads.Length;
            var hero = heads.Index().Aggregate(Character(), (art, head) => art.Frame(milliseconds,
                [Legged(head.Index), Blade(Short, head.Index), Blade(Long, head.Index), Shine(Glow), Face(Head, head.Item, "2112"), Board(Wood, head.Index), Board(Iron, head.Index),
                    Mark(HeadPoint, head.Item), Mark(Tip, At(Short, head.Index)), Mark(LongTip, At(Long, head.Index))]));
            hero.Frame(100, Face(Head, (9, 9), "2222"), Mark(HeadPoint, (9, 9)), Mark(Tip, (0, 0)), Mark(LongTip, (0, 0)))
                .Frame(100, Mark(HeadPoint, (9, 9)), Mark(Tip, (0, 0)), Mark(LongTip, (0, 0)))
                .Tag("walk", 0, walk - 1).Tag("blink", walk, walk + 1)
                .Write(directory, $"hero.{extension}");

            // Each look in the order of the program: the drawing of the walk, the sword, the shield and the eyes, if there is a head.
            var second = walk * 12 / 18;
            (int Step, int? Sword, int Shield, string? Eyes)[] looks =
                [(0, Short, Wood, "2112"), (0, Long, Wood, "2112"), (0, Short, Iron, "2112"), (second, Long, Iron, "2112"),
                    (second, Long, Iron, "2222"), (0, Short, Iron, null), (0, null, Wood, "2112")];
            looks.Aggregate(new TestAseprite(16, 16).Layer("legs").Layer("blade").Layer("glow").Layer("head").Layer("board")
                    .Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Slice("box", (0, 2, 0, 12, 16)),
                (art, look) => art.Frame(100,
                [
                    Legged(look.Step),
                    .. look.Sword is { } sword ? [Blade(sword, look.Step) with { Layer = 1 }] : Array.Empty<TestAseprite.Cel>(),
                    .. look.Sword == Long ? [Shine(2)] : Array.Empty<TestAseprite.Cel>(),
                    .. look.Eyes is { } eyes ? [Face(3, heads[look.Step], eyes)] : Array.Empty<TestAseprite.Cel>(),
                    Board(look.Shield, look.Step) with { Layer = 4, Order = look.Step % 2 == 0 ? 0 : -2 },
                    Mark(7, At(look.Sword ?? Short, look.Step)),
                ])).Write(directory, $"whole.{extension}");
        }

        static TestAseprite Character() => new TestAseprite(16, 16).Layer("legs")
            .Layer("sword", type: 1).Layer("short", type: 1, level: 1).Layer("blade", level: 2)
            .Layer("long", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2).Layer("glow", level: 2)
            .Layer("none", layerFlags: 0, type: 1, level: 1)
            .Layer("head")
            .Layer("shield", type: 1).Layer("wood", type: 1, level: 1).Layer("board", level: 2).Layer("iron", layerFlags: 0, type: 1, level: 1).Layer("board", level: 2)
            .Layer("points", type: 1).Layer("head", level: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Layer("long", type: 1, level: 2).Layer("tip", level: 3)
            .Slice("box", (0, 2, 0, 12, 16));

        static TestAseprite.Cel Legged(int step) => TestAseprite.Cel.Of(Legs, 2 + step, 12, "4444", "4004");
        static (int X, int Y) At(int sword, int step) => sword == Long ? (9, 1 + step) : (10, 7);
        static TestAseprite.Cel Blade(int sword, int step) =>
            TestAseprite.Cel.Of(sword, At(sword, step).X, At(sword, step).Y, [.. Enumerable.Repeat("2", sword == Long ? 10 : 3)]);
        static TestAseprite.Cel Shine(int layer) => TestAseprite.Cel.Of(layer, 10, 5, "44");
        static TestAseprite.Cel Face(int layer, (int X, int Y) at, string eyes) => TestAseprite.Cel.Of(layer, at.X, at.Y, "2222", eyes, "2222");

        // The shield passes behind the head in every other drawing.
        static TestAseprite.Cel Board(int shield, int step) =>
            TestAseprite.Cel.Of(shield, 5, 5, [.. shield == Wood ? new[] { "444", "444", "444" } : ["242", "424", "242"]]) with { Order = step % 2 == 0 ? 0 : Head - 1 - shield };
        static TestAseprite.Cel Mark(int layer, (int X, int Y) at) => TestAseprite.Cel.Of(layer, at.X, at.Y, "1");
    }

    /// <summary>Puts on Knight every sword of <see cref="WriteKnight"/> but the last.</summary>
    public const string ReportSource =
        """
        import RetroSharp.Portable2D;
        SpriteAsset Knight = Sprite.Asset("knight.aseprite");
        void Main() {
            Video.Init();
            u8 at = 0;
            while (true) {
                at = (at + 1) & 7;
                SpriteFrame frame = at & 1;
                switch (at >> 1) {
                    case 1 { frame = Sprite.Variant(Knight, "sword/bent", frame); }
                    case 2 { frame = Sprite.Variant(Knight, "sword/held", frame); }
                    case 3 { frame = Sprite.Variant(Knight, "sword/plain", frame); }
                }
                Sprite.Draw(Knight, 40, 40, frame);
                Video.WaitVBlank();
            }
        }
        """;

    /// <summary>
    /// Two frames of a head over a sword, a cell each. Bent is another drawing than plain in the first frame only, held is
    /// plain with its point elsewhere, and lost, another drawing in both, is not used.
    /// </summary>
    public static void WriteKnight(string directory)
    {
        string[] plain = ["1222", "1122", "1112", "1111", "2221"], bent = ["2", "2222222", "1", "1111"], lost = ["12121212", "2", "2", "1"];
        var art = new TestAseprite(8, 16).Layer("head").Layer("sword", type: 1);
        foreach (var (name, flags) in new[] { ("plain", 1), ("bent", 0), ("held", 0), ("lost", 0) }) art.Layer(name, flags, type: 1, level: 1).Layer("blade", level: 2);
        art.Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Layer("held", type: 1, level: 2).Layer("tip", level: 3)
            .Frame(100, [TestAseprite.Cel.Of(0, 0, 0, "11111", "20000", "20000"), .. Swords(bent)])
            .Frame(100, [TestAseprite.Cel.Of(0, 0, 0, "2200", "2200", "1111", "2000"), .. Swords(plain)])
            .Write(directory, "knight.aseprite");

        TestAseprite.Cel[] Swords(string[] second) =>
            [.. new[] { plain, second, plain, lost }.Index().Select(sword => TestAseprite.Cel.Of(3 + (2 * sword.Index), 0, 8, [.. sword.Item.Select(row => row.PadRight(8, '0'))])), TestAseprite.Cel.Of(12, 1, 1, "1"), TestAseprite.Cel.Of(14, 2, 2, "1")];
    }

    /// <summary>
    /// Bent adds a frame, with <paramref name="tiles"/> tiles of its own, and held two that show the tiles of the file's; plain
    /// and lost add nothing, so they are not told.
    /// </summary>
    public static void AssertReported(IEnumerable<BuildReportSection> report, int tiles)
    {
        var knight = Assert.Single((BuildReportSpriteVariants[])report.Single(section => section.Name == "spriteVariants").Content);
        Assert.Equal("Knight", knight.Name);
        Assert.Equal([new BuildReportSpriteVariant("sword/bent", 1, tiles), new BuildReportSpriteVariant("sword/held", 2, 0)], knight.Variants);
    }

    /// <summary>
    /// Plays the <paramref name="frames"/> displayed frames in which every one of <paramref name="count"/> looks goes round every
    /// place; <paramref name="frame"/> plays one and gives the color of the sprite at a pixel of the screen, or null where there
    /// is none. In none of them does Hero look like anything but Whole.
    /// </summary>
    public static void AssertPlays(Func<Func<int, int, int?>> frame, int count = 7, int frames = 90)
    {
        var looks = Enumerable.Range(0, 7).Select(_ => new HashSet<string>()).ToArray();
        for (var played = 0; played < frames; played++)
        {
            var ink = frame();
            for (var at = 0; at < 7; at++)
            {
                var (left, top) = (12 + (at % 2 * 64), 12 + (at / 2 * 24));
                string Shown(int x) => string.Join('\n', Enumerable.Range(top, 16).Select(row => string.Concat(Enumerable.Range(x, 20).Select(column => ink(column, row) is { } color ? $"{color & 0xFFFFFF:x6} " : "...... "))));
                Assert.Equal(Shown(left + 32), Shown(left));
                looks[at].Add(Shown(left));
            }

            // The eighth place, of a drawing the tag does not have.
            Assert.All(from y in Enumerable.Range(76, 32) from x in Enumerable.Range(72, 64) select ink(x, y), Assert.Null);
        }

        Assert.Equal(Enumerable.Repeat(count, 7), looks.Select(seen => seen.Count));
    }
}
