namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A word assignment whose right operand reads the destination sees the value the destination had
/// before the assignment, not a partial result stored while evaluating the left operand, on every
/// target. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class WordAssignmentSelfReadTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData("x = sample - x;", 80)]
    [InlineData("x = 1000 - x;", 830)]
    [InlineData("x = sample + x;", 420)]
    [InlineData("x = sample - (x - 20);", 100)]
    [InlineData("x = sample + (20 - x);", 100)]
    [InlineData("x = (x + 1) - x;", 1)]
    [InlineData("x = (sample - x) + 5;", 85)]
    [InlineData("x = sample - Identity(x);", 80)]
    [InlineData("x = sample - Returned(x);", 80)]
    [InlineData("x = sample - (u8)x;", 80)]
    [InlineData("x = sample - x; x = 0 - x;", -80)]
    [InlineData("x = sample - x; x += 1;", 81)]
    [InlineData("point.x = sample - point.x;", 80, "point.x")]
    [InlineData("values[1] = sample - values[1];", 80, "values[1]")]
    [InlineData("values[1] = sample - values[index];", 80, "values[1]")]
    [InlineData("points[1].x = sample - points[index].x;", 80, "points[1].x")]
    [InlineData("switch (shots[1]) { case Near d { switch (shots[index]) { case Near s { d.x = sample - s.x; } case Far { } } } case Far { } } switch (shots[1]) { case Near r { x = r.x; } case Far { } }", 80)]
    [InlineData("k = sample - points[(u8)k].x;", 80, "k")]
    [InlineData("point.x = sample - PeekX(ref point);", 80, "point.x")]
    [InlineData("y = sample - x;", 80, "y")]
    public void Word_assignment_reads_destination_before_overwriting_it(string statement, int expected, string destination = "x")
    {
        var source = $$"""
            struct Point { i16 x; }
            struct Near { i16 x; }
            struct Far { u8 n; }
            union Shot(Near, Far);
            inline pure i16 Identity(i16 value) => value;
            i16 Returned(i16 value) { return value; }
            i16 PeekX(ref Point value) => value.x;
            void Main()
            {
                i16 x = 170;
                i16 y = 0;
                i16 k = 1;
                i16 sample = 250;
                Point point;
                point.x = 170;
                Point points[2];
                points[0].x = 0;
                points[1].x = 170;
                i16 values[2];
                values[0] = 0;
                values[1] = 170;
                Near near = { x: 0 };
                Near far = { x: 170 };
                Shot shots[2] = [near, far];
                u8 index = 1;
                {{statement}}
                u8 done = 1;
                while (true) { }
            }
            """;
        var run = Target.RunToDone(source);

        Assert.Equal(expected, run.Signed(destination));
    }

    [Theory]
    [InlineData("a.src", 4863)]
    [InlineData("(u16)((i16)a.src)", 4863)]
    [InlineData("a.src + 1", 4864)]
    [InlineData("Step(a.src)", 4864)]
    public void Overlapping_union_fields_read_both_bytes_before_the_low_store(string expression, int expected)
    {
        var run = Target.RunToDone($$"""
            struct A { u16 src; }
            struct B { u8 pad; u16 dst; }
            union U(A, B);
            inline u16 Step(u16 n) { return n + 1; }
            void Main()
            {
                u16 result = 0;
                A first = { src: 8 };
                B second = { pad: 255, dst: 13330 };
                U u = first;
                switch (u)
                {
                    case A a
                    {
                        u = second;
                        // The views share one payload. The high byte of
                        // a.src (0x12ff) is the low byte of b.dst (0x3412).
                        switch (u)
                        {
                            case A { }
                            case B b
                            {
                                b.dst = {{expression}};
                                result = b.dst;
                            }
                        }
                    }
                    case B { }
                }
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(expected, run.Signed("result"));
    }
}
