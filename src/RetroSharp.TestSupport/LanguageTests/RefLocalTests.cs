namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A ref local is another name for the element or field it names, with its index taken once where it is
/// declared (#1368). Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class RefLocalTests
{
    internal abstract ITargetUnderTest Target { get; }

    // Statements run in Main after two bolts are set up; the values are written out by hand.
    public static TheoryData<string, string> Cases => new()
    {
        // A constant index, then a runtime one.
        { "ref Bolt mine = ref bolts[2]; mine.x = 9; mine.y = mine.x + 1;", "bolts[2].x=9 bolts[2].y=10 bolts[1].x=20" },
        { "ref Bolt mine = ref bolts[index]; mine.x = 9; mine.y = mine.x + 1;", "bolts[1].x=9 bolts[1].y=10 bolts[2].x=30" },

        // A field, and a nested field, of a runtime element.
        { "ref u8 speed = ref bolts[index].y; speed = speed + 5;", "bolts[1].y=26 bolts[2].y=31" },
        { "ref Motion m = ref bolts[index].motion; m.dx = 7; m.dy = m.dx + 1;", "bolts[1].motion.dx=7 bolts[1].motion.dy=8 bolts[2].motion.dx=0" },

        // Writing the index after the declaration leaves the alias on its element.
        { "ref Bolt mine = ref bolts[index]; index = 2; mine.x = 9; bolts[index].y = 99;", "bolts[1].x=9 bolts[2].x=30 bolts[2].y=99 index=2" },

        // Writing the index through a later alias leaves the alias where it was.
        { "ref Bolt mine = ref bolts[index]; ref u8 j = ref index; j = 2; mine.x = 9;", "bolts[1].x=9 bolts[2].x=30 index=2" },

        // A local spelled like another function's constant is a variable: written after the alias, it does not move it.
        { "ref Bolt mine = ref bolts[Last]; Last = 2; mine.x = 9;", "bolts[1].x=9 bolts[2].x=30 Last=2" },

        // The alias is declared again on every pass of a loop body.
        { "for (u8 k in 0..3) { ref Bolt mine = ref bolts[k]; mine.x = mine.x + k; }", "bolts[0].x=10 bolts[1].x=21 bolts[2].x=32" },

        // Forwarding with ref, and a method call, act on the element.
        { "ref Bolt mine = ref bolts[index]; Nudge(ref mine); Nudge(ref mine);", "bolts[1].y=23 bolts[2].y=31" },
        { "ref Bolt mine = ref bolts[index]; mine.Move(3); mine.Move(4);", "bolts[1].x=27 bolts[2].x=30" },

        // An element of a scalar array.
        { "ref u8 e = ref arr[index]; e++; e += 2;", "arr[1]=3 arr[0]=0" },

        // A name the target uses, declared again in a nested block, does not move the alias.
        { "ref Bolt mine = ref bolts[index]; ref u8 c = ref counter; { Bolt bolts[3]; u8 counter = 7; mine.x = 9; c = 5; }", "bolts[1].x=9 counter=5" },
        { "ref u8 c = ref counter; for (u8 counter in 0..3) { c = c + 1; }", "counter=4" },

        // A local of a nested block named like the alias is another variable, which leaves the target alone.
        { "ref u8 c = ref counter; { u8 c = 7; c = c + 2; arr[0] = c; } c = c + 1;", "counter=2 arr[0]=9" },

        // Copying the alias copies the value.
        { "ref u8 speed = ref bolts[index].y; u8 copy = speed; copy = 1; speed = speed + 2;", "bolts[1].y=23 copy=1" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_ref_local_acts_on_the_storage_it_names(string statements, string expected)
    {
        var run = Target.RunToDone(Source(statements));

        foreach (var (name, value) in ElementCallSelectionCases.Expectations(expected))
        {
            Assert.Equal(value, run.Unsigned(name));
        }
    }

    // A variable of a nested block that hides an enclosing block's constant is a variable: written after the
    // alias, it does not move it. The same holds for a loop variable.
    [Fact]
    public void A_variable_hiding_an_enclosing_constant_is_not_taken_for_the_constant()
    {
        var run = Target.RunToDone("""
            struct Bolt { u8 x; u8 y; }
            struct Pool { Bolt bolts[3]; }
            void Main()
            {
                Pool pool;
                const u8 k = 0;
                if (pool.bolts[0].y == 0) { u8 k = 1; ref Bolt b = ref pool.bolts[k]; k = 2; b.x = 7; }
                for (u8 k in 1..2) { ref Bolt c = ref pool.bolts[k]; k = 2; c.y = 5; }
                u8 one = pool.bolts[1].x;
                u8 two = pool.bolts[2].x;
                u8 oneY = pool.bolts[1].y;
                u8 twoY = pool.bolts[2].y;
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(7, run.Unsigned("one"));
        Assert.Equal(0, run.Unsigned("two"));
        Assert.Equal(5, run.Unsigned("oneY"));
        Assert.Equal(0, run.Unsigned("twoY"));
    }

    private static string Source(string statements) => $$"""
        struct Motion { u8 dx; u8 dy; }
        struct Bolt
        {
            u8 x;
            u8 y;
            Motion motion;

            void Move(u8 d) { x = x + d; }
        }
        void Nudge(ref Bolt b) { b.y = b.y + 1; }
        void Other() { const u8 Last = 0; u8 unused = Last; }

        void Main()
        {
            Bolt bolts[3];
            bolts[0].x = 10;
            bolts[1].x = 20;
            bolts[1].y = 21;
            bolts[2].x = 30;
            bolts[2].y = 31;
            u8 index = 1;
            u8 counter = 1;
            u8 Last = 1;
            u8 arr[3];
            {{statements}}
            u8 done = 1;
            while (true) { }
        }
        """;
}
