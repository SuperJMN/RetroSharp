namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Text passed to a text sink's parameter, a string or interpolated text, is written by calls of the sink's members, in
/// order, before the call receives the sink's one instance (#1224). The test sink logs each call it receives with its
/// arguments: the language formats no number, so a width or a format reaches the sink as constants. Each target project
/// derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class TextSinkTests
{
    internal abstract ITargetUnderTest Target { get; }

    // Log codes: 1 Begin x y; 2 Text <which text>; 3 Unsigned low high alignment digits radix width; 4 Signed low high
    // alignment digits width; 5 Value <which shape>; 9 the call itself with the parts its instance counted.
    internal const string Program = """
        [text_sink] struct Probe
        {
            u8 parts;
            void Begin(u8 x, u8 y) { parts = 0; Log.Add(1); Log.Add(x); Log.Add(y); }
            void Text(string text)
            {
                parts += 1;
                Log.Add(2);
                Log.Add(text == "SCORE " ? 10 : text == " " ? 11 : text == "HP" ? 12 : text == "LIVES" ? 13 : text == "{}\"" ? 14 : 0);
            }
            void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width)
            {
                parts += 1;
                Log.Add(3); Log.Add((u8)value); Log.Add((u8)(value >> 8)); Log.Add((u8)alignment); Log.Add(digits); Log.Add(radix); Log.Add(width);
            }
            void Signed(i16 value, i8 alignment, u8 digits, u8 width)
            {
                parts += 1;
                Log.Add(4); Log.Add((u8)value); Log.Add((u8)(value >> 8)); Log.Add((u8)alignment); Log.Add(digits); Log.Add(width);
            }
            void Value(Shape shape) { parts += 1; Log.Add(5); Log.Add(20 + (u8)shape); }
        }
        enum Shape { Dot, Star }
        static class Log
        {
            static u8 entries[176];
            static u8 count;
            static void Add(u8 value) { entries[count] = value; count += 1; }
        }
        static class Screen
        {
            static void Print(u8 x, u8 y, [text_sink_args("x", "y")] Probe text) { Log.Add(9); Log.Add(text.parts); }
        }
        void Show(u8 x, u8 y = 11, [text_sink_args("x", "y")] Probe text) { Log.Add(9); Log.Add(text.parts); }
        void Banner() => Screen.Print(18, 19, "HP");
        struct Hero { u8 lives; }
        void Tag<T>(T who, u8 x, u8 y, [text_sink_args("x", "y")] Probe text) { Log.Add(9); Log.Add(text.parts); }
        void Grow(ref Hero who, u8 x, u8 y, [text_sink_args("x", "y")] Probe text) { who.lives += 1; Log.Add(9); Log.Add(text.parts); }
        const string Lives = "LIVES";
        static class Calls { static u8 made; }
        u8 Next() { Calls.made += 1; return Calls.made + 40; }
        void Main()
        {
            u16 score = 1234;
            i8 hp = -5;
            u8 flags = 171;
            i16 depth = -1;
            u16 big = 12345;
            Screen.Print(1, 2, $"SCORE {score:D6}");
            Screen.Print(3, 4, $"{hp,4} {hp,-4}");
            Screen.Print(5, 6, $"{flags:X2}{depth:X4}{big,2}{flags,6:D3}");
            Screen.Print(7, 8, "HP");
            Screen.Print(Next(), 9, $"{Lives}{Next()}{{}}\"");
            Screen.Print(y: 21, text: $"{Calls.made}{Next()}", x: Next());
            Show(flags, text: $"HP");
            Hero hero;
            Tag(hero, 12, 13, $"{hp}{Calls.made:X}{Next()}");
            Grow(ref hero, 14, 15, $"{Next()}");
            Shape shape = Shape.Star;
            Screen.Print(16, 17, $"{Shape.Dot}{shape}");
            Banner();
            Log.Add(hero.lives);
            u8 done = 1;
            while (true) { }
        }
        """;

    [Fact]
    public void Text_passed_to_a_sink_is_written_by_its_members_in_order_before_the_call_receives_its_instance()
    {
        var run = Target.RunToDone(Program);

        var count = run.Value("Log::count");
        Assert.Equal<IEnumerable<int>>(
            [
                1, 1, 2, 2, 10, 3, 210, 4, 0, 6, 10, 6, 9, 2,
                1, 3, 4, 4, 251, 255, 4, 0, 4, 2, 11, 4, 251, 255, 252, 0, 4, 9, 3,
                1, 5, 6, 3, 171, 0, 0, 2, 16, 2, 3, 255, 255, 0, 4, 16, 4, 3, 57, 48, 2, 0, 10, 5, 3, 171, 0, 6, 3, 10, 6, 9, 4,
                1, 7, 8, 2, 12, 9, 1,
                1, 41, 9, 2, 13, 3, 42, 0, 0, 0, 10, 3, 2, 14, 9, 3,
                1, 44, 21, 3, 2, 0, 0, 0, 10, 3, 3, 43, 0, 0, 0, 10, 3, 9, 2,
                1, 171, 11, 2, 12, 9, 1,
                1, 12, 13, 4, 251, 255, 0, 0, 4, 3, 4, 0, 0, 0, 16, 2, 3, 45, 0, 0, 0, 10, 3, 9, 3,
                1, 14, 15, 3, 46, 0, 0, 0, 10, 3, 9, 1,
                1, 16, 17, 5, 20, 5, 21, 9, 2,
                1, 18, 19, 2, 12, 9, 1,
                1,
            ],
            Enumerable.Range(0, count).Select(index => run.Value($"Log::entries[{index}]")).ToList());
        run.AssertValues("Calls::made=6");
    }
}
