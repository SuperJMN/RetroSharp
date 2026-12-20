namespace RetroSharp.TestSupport;

using Xunit;

// A for loop tests its condition after each pass and enters its body directly when the condition
// holds on entry (#1277); a byte stepped by one is incremented in place, and a variable read right
// after it is stored is not loaded again. Each program checks the values the loop shapes leave, written
// out by hand, and ends by setting `done`.
internal static class LoopShapeCases
{
    public static TheoryData<string, string> Programs => new()
    {
        {
            // A range whose first value passes, nested in another one.
            """
            void Main()
            {
                u8 sum = 0;
                for (i8 s in 0..3)
                {
                    for (u8 t in 0..2) { sum = sum + 1; }
                    sum = sum + (u8)s;
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "sum=9"
        },
        {
            // Bounds that stop the loop before its first pass: a variable, a constant, a condition that
            // holds in 32 bits but not at the loop variable's width (#2634), and a loop variable set by
            // an assignment rather than declared.
            """
            void Main()
            {
                u8 limit = 0;
                u8 runs = 0;
                for (u8 i = 0; i < limit; i++) { runs = runs + 1; }
                for (u8 j = 5; j < 3; j++) { runs = runs + 10; }
                for (u16 w = 256; w * w != 0; w = w + 256) { runs = runs + 20; }
                u8 k = 9;
                for (k = 0; k < limit; k++) { runs = runs + 100; }
                u8 done = 1;
                while (true) { }
            }
            """,
            "runs=0 k=0"
        },
        {
            // continue goes to the increment and break leaves the loop.
            """
            void Main()
            {
                u8 odd = 0;
                for (u8 i in 0..10)
                {
                    if ((i & 1) == 0) { continue; }
                    if (i > 7) { break; }
                    odd = odd + i;
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "odd=16"
        },
        {
            // A body that writes its loop variable.
            """
            void Main()
            {
                u8 visits = 0;
                for (u8 i in 0..10)
                {
                    visits = visits + 1;
                    i = i + 2;
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "visits=4"
        },
        {
            // Counting down through zero, and counting up to the top of a byte.
            """
            void Main()
            {
                i8 down = 0;
                for (i8 i = 3; i > -2; i--) { down = down + i; }
                u8 high = 0;
                for (u8 j = 250; j < 255; j++) { high = high + 1; }
                u16 many = 0;
                for (u16 w = 0; w < 300; w++) { many = many + 1; }
                u8 done = 1;
                while (true) { }
            }
            """,
            "down=5 high=5 many=300"
        },
        {
            // Bytes stepped by one wrap, and a value read right after it is stored.
            """
            void Main()
            {
                u8 up = 255;
                up++;
                i8 low = -128;
                low--;
                u8 v = 3;
                v = 7;
                u8 copy = v;
                v += 1;
                u8 next = v;
                u8 done = 1;
                while (true) { }
            }
            """,
            "up=0 low=127 copy=7 next=8"
        },
        {
            // A loop over elements, comparing its slot with a variable and a computed word with an
            // element's word field on either side.
            """
            struct Enemy { i16 x; u8 mode; }
            void Main()
            {
                Enemy enemies[2];
                enemies[0].x = 300;
                enemies[1].x = -5;
                i8 carried = 1;
                i16 total = 0;
                u8 hits = 0;
                for (i8 slot in 0..2)
                {
                    if (slot == carried) { hits = hits + 1; }
                    else { total = total + enemies[slot].x; }
                }
                u8 below = 0;
                u8 above = 0;
                for (i8 slot in 0..2)
                {
                    if (total - 10 < enemies[slot].x) { below = below + 1; }
                    if (enemies[slot].x > total - 400) { above = above + 1; }
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "total=300 hits=1 below=1 above=2"
        },
    };

    public static IEnumerable<(string Name, int Value)> Expectations(string expected) =>
        ElementCallSelectionCases.Expectations(expected);
}
