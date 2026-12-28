namespace RetroSharp.TestSupport;

using Xunit;

// Fields of a fixed array element selected at run time take computed right sides: reads of the
// same or another element, `pure` helper and SDK calls, every 16-bit compound operator, and
// receiver methods that update the element from its own fields. Expected values are written out
// by hand. The element stride is five bytes, so loading the index multiplies through the targets'
// scratch storage.
internal static class RuntimeIndexedFieldCases
{
    // Three walkers, plain arrays and operands every case may read.
    private const string Elements = """
                                    Walker walkers[3];
                                    walkers[0].x = 100;
                                    walkers[0].step = 9;
                                    walkers[0].y = 1;
                                    walkers[0].z = 3;
                                    walkers[1].x = 1000;
                                    walkers[1].step = -7;
                                    walkers[1].y = 40;
                                    walkers[1].z = 2;
                                    walkers[2].x = 300;
                                    walkers[2].step = 5;
                                    walkers[2].y = 7;
                                    walkers[2].z = 4;
                                    u8 values[3];
                                    values[0] = 0;
                                    values[1] = 0;
                                    values[2] = 9;
                                    i16 words[3];
                                    words[0] = 0;
                                    words[1] = 1234;
                                    words[2] = 2000;
                                    u8 index = 1;
                                    u8 other = 2;
                                    u8 a = 200;
                                    u8 b = 7;
                                    i16 speed = 500;
                                    i16 wide = -1234;
                                    """;

    internal static TheoryData<string, string, int> All => new()
    {
        // Byte fields.
        { "walkers[1].y", "walkers[index].y = 255; walkers[index].y++;", 0 },
        { "walkers[1].y", "walkers[index].y = 0; walkers[index].y--;", 255 },
        { "walkers[1].y", "walkers[index].y = walkers[index].z + 3;", 5 },
        { "walkers[1].y", "walkers[index].y = walkers[index].y * walkers[other].z;", 160 },
        { "walkers[1].y", "walkers[index].y += walkers[index].z * 3;", 46 },
        { "walkers[1].y", "walkers[index].y -= walkers[other].y + 1;", 32 },
        { "walkers[1].y", "walkers[index].y ^= walkers[other].z;", 44 },
        { "walkers[1].y", "walkers[index].y += a / b;", 68 },
        { "walkers[1].y", "walkers[index].y -= a / b;", 12 },
        { "walkers[1].y", "walkers[index].y &= a / b;", 8 },
        { "walkers[1].y", "walkers[index].y = Twice(walkers[index].z) + 1;", 5 },
        { "walkers[1].y", "walkers[index].y += Twice(walkers[other].z);", 48 },

        // Word fields.
        { "walkers[1].x", "walkers[index].x = 253; walkers[index].x += 5;", 258 },
        { "walkers[1].x", "walkers[index].x = 256; walkers[index].x--;", 255 },
        { "walkers[1].x", "walkers[index].x = 0; walkers[index].x -= a;", 65336 },
        { "walkers[1].x", "walkers[index].x = walkers[other].x - walkers[index].x;", 64836 },
        { "walkers[1].x", "walkers[index].x = walkers[index].x ^ (walkers[other].x | 1);", 709 },
        { "walkers[1].x", "walkers[index].x = 256; walkers[index].x += walkers[index].step;", 249 },
        { "walkers[1].x", "walkers[index].y = 255; walkers[index].x += walkers[index].y;", 1255 },
        { "walkers[2].x", "if (walkers[index].y > 1) { index = other; } walkers[index].x += walkers[index].step;", 305 },
        { "walkers[1].x", "walkers[index].x = walkers[index].x + walkers[index].step;", 993 },
        { "walkers[1].x", "walkers[index].x += speed;", 1500 },
        { "walkers[1].x", "walkers[index].x -= speed;", 500 },
        { "walkers[1].x", "walkers[index].x -= wide;", 2234 },
        { "walkers[1].x", "walkers[index].x += a;", 1200 },
        { "walkers[1].x", "walkers[index].x += 300;", 1300 },
        { "walkers[1].x", "walkers[index].x -= 1100;", 65436 },
        { "walkers[1].x", "walkers[index].x += walkers[index].step;", 993 },
        { "walkers[1].x", "walkers[index].x += walkers[other].x - 50;", 1250 },
        { "walkers[1].x", "walkers[index].x -= walkers[other].x * 4;", 65336 },
        { "walkers[1].x", "walkers[index].x &= walkers[other].x + 4;", 288 },
        { "walkers[1].x", "walkers[index].x |= speed;", 1020 },
        { "walkers[1].x", "walkers[index].x ^= 0x0F0F;", 3303 },
        { "walkers[1].x", "walkers[index].x &= wide;", 808 },
        { "walkers[1].x", "walkers[index].x ^= a;", 800 },

        // Receiver methods update the selected element from its own fields.
        { "walkers[1].x", "walkers[index].Advance();", 993 },
        { "walkers[1].y", "walkers[index].Settle();", 42 },
        { "walkers[0].x", "for (u8 i = 0; i < 3; i++) { walkers[i].Advance(); }", 109 },
        { "walkers[2].x", "for (u8 i = 0; i < 3; i++) { walkers[i].Advance(); }", 305 },

        // Plain array elements take the same right sides.
        { "values[1]", "values[index] = values[other] + walkers[index].z;", 11 },
        { "words[1]", "words[index] += words[other] - walkers[other].x;", 2934 },
        { "words[1]", "words[index] ^= words[other];", 770 },
    };

    // Right sides that call the SDK, with button A held or not. The element address is computed
    // before the call, and a compound assignment reads the element after it, as for a field.
    internal static TheoryData<string, string, bool, int> InputCalls => new()
    {
        { "walkers[1].y", "walkers[index].y = walkers[index].z + (Input.IsDown(Button.A) ? 1 : 0);", true, 3 },
        { "walkers[1].y", "walkers[index].y = walkers[index].z + (Input.IsDown(Button.A) ? 1 : 0);", false, 2 },
        { "walkers[1].y", "walkers[index].y = Input.IsDown(Button.A) ? walkers[other].z : walkers[index].z;", true, 4 },
        { "walkers[1].y", "walkers[index].y += Input.IsDown(Button.A) ? 5 : 0;", true, 45 },
        { "walkers[1].y", "walkers[index].y -= Input.IsDown(Button.A) ? walkers[index].z : 0;", true, 38 },
        { "walkers[1].y", "walkers[index].y ^= Input.IsDown(Button.A) ? 1 : 0;", true, 41 },
        { "walkers[1].x", "walkers[index].x = walkers[index].x + (Input.IsDown(Button.A) ? 300 : 0);", true, 1300 },
        { "walkers[1].x", "walkers[index].x -= Input.IsDown(Button.A) ? 300 : 0;", true, 700 },
        { "walkers[1].x", "walkers[index].x |= Input.IsDown(Button.A) ? 0x1000 : 0;", true, 5096 },
        { "walkers[1].y", "walkers[index].Press();", true, 3 },
        { "walkers[1].x", "walkers[index].Press();", true, 1100 },
        { "walkers[1].x", "walkers[index].Press();", false, 1000 },
        { "values[1]", "values[index] = values[other] + (Input.IsDown(Button.A) ? 1 : 0);", true, 10 },
    };

    internal static string InputSource(string statement) => $$"""
        import RetroSharp.Portable2D;

        struct Walker
        {
            i16 x;
            i8 step;
            u8 y;
            u8 z;

            void Press()
            {
                y = z + (Input.IsDown(Button.A) ? 1 : 0);
                x += Input.IsDown(Button.A) ? 100 : 0;
            }
        }

        void Main()
        {
            Video.Init();
            {{Elements}}
            Input.Poll();
            {{statement}}
            u8 done = 1;
            while (true) { }
        }
        """;

    internal static string Source(string statement) => $$"""
        struct Walker
        {
            i16 x;
            i8 step;
            u8 y;
            u8 z;

            void Advance()
            {
                x = x + step;
            }

            void Settle()
            {
                y += z;
                x -= step;
            }
        }

        pure u8 Twice(u8 value)
        {
            return value + value;
        }

        void Main()
        {
            {{Elements}}
            {{statement}}
            u8 done = 1;
            while (true) { }
        }
        """;
}
