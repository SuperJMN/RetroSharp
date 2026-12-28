namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using Xunit;

// Programs that read word fields and constants through trivial pure accessors (a field, a constant)
// on a class, an element of a closed generic's array at a constant or run-time index, and through a
// generic helper constrained to the accessors' interface: each form must cost what reading the field
// or the constant at the call site costs, and keep the accessor's word width.
internal static class TrivialAccessorProgram
{
    internal const string Declarations = """
                                         interface IBox
                                         {
                                             pure i16 Left();
                                             pure i16 Width();
                                             pure i16 Low();
                                         }

                                         struct Box : IBox
                                         {
                                             i16 x;
                                             u8 low;
                                             pure i16 Left() => x;
                                             pure i16 Width() => 8;
                                             pure i16 Low() => low;
                                         }

                                         struct Boxes<T, const N> where T : IBox
                                         {
                                             T slots[N];
                                         }

                                         static class Probe
                                         {
                                             static inline pure bool Reaches<T, const N>(Boxes<T, N> boxes, u8 slot, i16 limit) where T : IBox =>
                                                 boxes.slots[slot].Left() + boxes.slots[slot].Width() > limit;
                                         }
                                         """;

    // Locals the checks and the size programs use, declared before them.
    internal const string Locals = """
                                   u8 failures = 0;
                                   u8 lastFailure = 0;
                                   u8 done = 0;
                                   u8 r = 0;
                                   u8 i = 1;
                                   u8 small = 0;
                                   i16 limit = 0;
                                   i16 sum = 0;
                                   Box box;
                                   Boxes<Box, 3> boxes;
                                   """;

    // A statement through the accessors, and the same statement with the field or constant written.
    internal static TheoryData<string, string> SizeComparisons => new()
    {
        { "if (box.Left() < limit) { r += 1; }", "if (box.x < limit) { r += 1; }" },
        { "if (box.Left() + box.Width() > limit) { r += 1; }", "if (box.x + 8 > limit) { r += 1; }" },
        { "if (boxes.slots[1].Left() + boxes.slots[1].Width() > limit) { r += 1; }", "if (boxes.slots[1].x + 8 > limit) { r += 1; }" },
        { "if (boxes.slots[i].Left() + boxes.slots[i].Width() > limit) { r += 1; }", "if (boxes.slots[i].x + 8 > limit) { r += 1; }" },
        { "if (Probe.Reaches(boxes, i, limit)) { r += 1; }", "if (boxes.slots[i].x + 8 > limit) { r += 1; }" },
        { "sum = boxes.slots[i].Left() + box.Width();", "sum = boxes.slots[i].x + 8;" },
    };

    internal static string SizeProgram(string statement) => $$"""
        {{Declarations}}

        void Main() {
            {{Locals}}
            box.x = 300;
            boxes.slots[1].x = -20;
            limit = 290;
            {{statement}}
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Counts a failure for every check whose result disagrees with C#, which computes in int: the
    // accessors return i16, so a sum with a byte is a word sum.
    internal static string Checks()
    {
        var builder = new StringBuilder();
        var check = 0;
        void Check(string setup, string condition, bool expected)
        {
            builder.AppendLine(setup);
            builder.AppendLine(CultureInfo.InvariantCulture, $"if ({condition}) {{ r = 1; }} else {{ r = 0; }}");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {(expected ? 1 : 0)}) {{ failures += 1; lastFailure = {++check}; }}");
        }

        foreach (var x in new[] { -32768, -300, -9, -8, 0, 281, 282, 32000 })
        {
            foreach (var limit in new[] { -1, 0, 290 })
            {
                var setup = $"box.x = {x}; boxes.slots[0].x = {x}; boxes.slots[2].x = {x}; i = 2; limit = {limit};";
                Check(setup, "box.Left() < limit", x < limit);
                Check(setup, "box.Left() + box.Width() > limit", x + 8 > limit);
                Check(setup, "boxes.slots[0].Left() + boxes.slots[0].Width() > limit", x + 8 > limit);
                Check(setup, "boxes.slots[i].Left() + boxes.slots[i].Width() > limit", x + 8 > limit);
                Check(setup, "Probe.Reaches(boxes, i, limit)", x + 8 > limit);
                Check($"{setup} sum = boxes.slots[i].Left() + box.Width();", "sum == limit", x + 8 == limit);
            }
        }

        // A byte plus a word accessor is a word sum, as the accessor's type says.
        foreach (var value in new[] { 0, 247, 248, 250, 255 })
        {
            Check($"small = {value};", "small + box.Width() > 255", value + 8 > 255);
            Check($"small = 10; box.low = {value};", "box.Low() + small > 255", value + 10 > 255);
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }

    internal static string ChecksProgram() => $$"""
        {{Declarations}}

        void Main() {
            {{Locals}}
            {{Checks()}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;
}
