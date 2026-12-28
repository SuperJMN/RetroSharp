namespace RetroSharp.TestSupport;

using System.Text.RegularExpressions;
using Xunit;

/// <summary>
/// The hardware work <c>vblank_palette_write(entry, color)</c> on every target (#4825): a byte of the machine's palette
/// memory shows from the next frame boundary, the entries the program did not write keep the palette the boot or the
/// last scene activation loaded, the entry wraps at the palette memory's size, and a program that never waits for a
/// frame gets its colors too. <c>vblank_palette_read(entry)</c> answers the byte that shows from the next frame boundary
/// (#4952): the byte the scene loaded, or the byte a write left. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>
/// and the bytes its palette memory holds.
/// </summary>
public abstract class PaletteWriteTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The bytes of the machine's palette memory: the entries before the entry wraps.</summary>
    protected abstract int PaletteBytes { get; }

    /// <summary>The first entry the program writes and the color it writes there.</summary>
    protected abstract (int Entry, int Color) First { get; }

    /// <summary>The second entry the program writes and the color it writes there.</summary>
    protected abstract (int Entry, int Color) Second { get; }

    /// <summary>The entry the program writes past the palette memory's size, which wraps to this one, and its color.</summary>
    protected abstract (int Entry, int Color) Wrapped { get; }

    /// <summary>The byte of palette memory entry <paramref name="entry"/> holds, of the colors <paramref name="shown"/>.</summary>
    protected virtual int Byte(IReadOnlyList<int> shown, int entry) => shown[entry];

    /// <summary>The colors <paramref name="shown"/> become once byte <paramref name="entry"/> of the palette memory holds <paramref name="color"/>.</summary>
    protected virtual IReadOnlyList<int> Written(IReadOnlyList<int> shown, int entry, int color) =>
        [.. shown.Select((shownColor, index) => index == entry ? color : shownColor)];

    [Fact]
    public void A_palette_write_shows_from_the_next_frame_and_a_scene_activation_loads_the_entries_it_did_not_write()
    {
        var fixture = ScreenEffectTests.RoomBWithItsOwnBackdrop();
        var reference = ColorsWithoutWrites(fixture);
        Assert.NotEqual(reference.RoomA, reference.RoomB);

        var run = Target.Run(Source, fixture);
        var frame = 0;
        void To(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, $"the game reached update {run.Byte("game.updates")} of {update} by frame {frame}");
        }

        To(20);
        Assert.Equal(reference.RoomA, run.ShownColors);

        To(21);
        var written = Written(Written(reference.RoomA, First.Entry, First.Color), Second.Entry, Second.Color);
        Assert.NotEqual(reference.RoomA, written);
        Assert.Equal(written, run.ShownColors);
        To(49);
        Assert.Equal(written, run.ShownColors);

        To(59);
        Assert.True(run.Byte("game.roomB") != 0, "room B never became active");
        Assert.Equal(reference.RoomB, run.ShownColors);

        To(61);
        Assert.Equal(Written(reference.RoomB, Wrapped.Entry, Wrapped.Color), run.ShownColors);

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_palette_write_in_a_program_that_never_waits_for_a_frame_shows_safely()
    {
        var reference = Target.Run(WithoutWrites(NoWaitSource));
        reference.RunFrames(10);

        var run = Target.Run(NoWaitSource);
        run.RunFrames(10);

        Assert.Equal(Written(Written(reference.ShownColors, First.Entry, First.Color), Second.Entry, Second.Color), run.ShownColors);
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_palette_read_answers_the_byte_the_scene_loaded_or_a_write_left()
    {
        var fixture = ScreenEffectTests.RoomBWithItsOwnBackdrop();
        var reference = ColorsWithoutWrites(fixture);

        var run = Target.Run(ReadSource, fixture);
        var frame = 0;
        while (run.Byte("game.updates") < 61 && frame < 900)
        {
            run.RunFrames(++frame);
        }

        Assert.True(run.Byte("game.roomB") != 0, "room B never became active");
        Assert.Equal(Byte(reference.RoomA, Second.Entry), run.Byte("game.sceneA"));
        Assert.Equal(First.Color, run.Byte("game.written"));
        Assert.Equal(Byte(reference.RoomB, First.Entry), run.Byte("game.sceneB"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_palette_read_in_a_program_that_never_waits_for_a_frame_answers_the_byte_written()
    {
        var reference = Target.Run(WithoutWrites(NoWaitSource));
        reference.RunFrames(10);

        var run = Target.Run(NoWaitReadSource);
        run.RunFrames(10);

        Assert.Equal(Written(Written(reference.ShownColors, First.Entry, First.Color), Second.Entry, First.Color), run.ShownColors);
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_program_that_only_reads_the_palette_answers_the_byte_it_shows()
    {
        var reference = Target.Run(WithoutWrites(NoWaitSource));
        reference.RunFrames(10);

        var run = Target.Run(OnlyReadSource);
        run.RunFrames(10);

        Assert.Equal(Byte(reference.ShownColors, Second.Entry), run.Byte("seen"));
        Assert.Equal(reference.ShownColors, run.ShownColors);
        Assert.Equal(0, run.Resets);
    }

    private string OnlyReadSource => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_read")]
        extern u8 palette_read(u8 entry);

        void Main()
        {
            Video.Init();
            u8 seen = palette_read({{Second.Entry}});
            while (true) { }
        }
        """;

    private string NoWaitReadSource => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_write")]
        extern void palette_write(u8 entry, u8 color);

        [intrinsic("vblank_palette_read")]
        extern u8 palette_read(u8 entry);

        void Main()
        {
            Video.Init();
            palette_write({{First.Entry}}, {{First.Color}});
            palette_write({{Second.Entry}}, palette_read({{First.Entry}}));
            while (true) { }
        }
        """;

    // Room A's byte at the second entry; the first entry's byte read through its wrapped entry right after a write,
    // before any frame boundary shows it; and room B's byte at the first entry, which its activation loaded over the
    // write, where the rooms differ on every target.
    private string ReadSource => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_write")]
        extern void palette_write(u8 entry, u8 color);

        [intrinsic("vblank_palette_read")]
        extern u8 palette_read(u8 entry);

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
        SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

        struct PaletteGame : IGame
        {
            u8 updates;
            u8 wrapped;
            u8 sceneA;
            u8 written;
            u8 sceneB;
            bool roomB;

            void Start()
            {
                wrapped = {{First.Entry + PaletteBytes}};
                Scene.Activate(RoomA);
            }

            void Update()
            {
                updates += 1;
                if (updates == 20)
                {
                    sceneA = palette_read({{Second.Entry}});
                    palette_write({{First.Entry}}, {{First.Color}});
                    written = palette_read(wrapped);
                }

                if (updates == 50) { Scene.Activate(RoomB); }
                if (updates == 60) { sceneB = palette_read({{First.Entry}}); }
                roomB = Scene.IsActive(RoomB);
            }

            void Draw() { Sprite.DrawWorld(Hero, 72, 64, 0); }
        }

        void Main()
        {
            PaletteGame game;
            Game.Run(ref game);
        }
        """;

    private string NoWaitSource => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_write")]
        extern void palette_write(u8 entry, u8 color);

        void Main()
        {
            Video.Init();
            palette_write({{First.Entry}}, {{First.Color}});
            palette_write({{Second.Entry}}, {{Second.Color}});
            while (true) { }
        }
        """;

    private string Source => $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_palette_write")]
        extern void palette_write(u8 entry, u8 color);

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
        SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

        struct PaletteGame : IGame
        {
            u8 updates;
            u8 wrapped;
            bool roomB;

            void Start()
            {
                wrapped = {{Wrapped.Entry + PaletteBytes}};
                Scene.Activate(RoomA);
            }

            void Update()
            {
                updates += 1;
                if (updates == 20)
                {
                    palette_write({{First.Entry}}, {{First.Color}});
                    palette_write({{Second.Entry}}, {{Second.Color}});
                }

                if (updates == 50) { Scene.Activate(RoomB); }
                if (updates == 60)
                {
                    palette_write(wrapped, {{Wrapped.Color}});
                }

                roomB = Scene.IsActive(RoomB);
            }

            void Draw() { Sprite.DrawWorld(Hero, 72, 64, 0); }
        }

        void Main()
        {
            PaletteGame game;
            Game.Run(ref game);
        }
        """;

    private static string WithoutWrites(string source) =>
        Regex.Replace(source, @"^(\s*)palette_write\(", "$1// palette_write(", RegexOptions.Multiline);

    // The colors each room shows in the same game without its palette writes.
    private (IReadOnlyList<int> RoomA, IReadOnlyList<int> RoomB) ColorsWithoutWrites(string fixture)
    {
        var run = Target.Run(WithoutWrites(Source), fixture);
        var frame = 0;
        IReadOnlyList<int> At(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, "the game without palette writes never reached update " + update);
            return run.ShownColors;
        }

        return (At(19), At(59));
    }
}
