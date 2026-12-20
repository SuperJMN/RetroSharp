namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A ref local's target is written for its name in the rest of its block, so a nested local that would capture the
/// target, or be taken for the alias, takes a name of its own; what the compiler says of that local names it as its
/// author wrote it (#3473).
/// </summary>
public sealed class RefLocalLowererTests
{
    [Theory]
    [InlineData("{ ref u8 c = ref a[i]; i = 1; c = 5; }", "index of the alias 'c', fixed for its block")]
    [InlineData("{ u8 counter = 0; points[points[counter].X] = p; }", "index of the struct copy 'points[points[counter].X] = p', evaluated once")]
    [InlineData("for (u8 counter in 0..2) { points[points[counter].X] = p; }", "index of the struct copy 'points[points[counter].X] = p', evaluated once")]
    public void A_local_renamed_apart_from_the_alias_is_reported_under_its_written_name(string block, string reason)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            struct Point { u8 X; u8 Y; }
            void Main() {
                u8 a[2];
                Point points[4];
                Point p;
                u8 i = 0;
                u8 counter = 1;
                ref u8 c = ref counter;
                {{block}}
                c = 2;
            }
            """);
        parsed.Should().Succeed();

        var main = Prepared.Of(parsed.Value).Program.Functions.Single(function => function.Name == "Main");

        StoredLocals.Reasons(main.Block).Should().Equal(reason);
    }

    // A constant is never written, so an index made only of constants is read where the alias is used, at no cost, whether
    // it names a constant of the program, an enum's member, a static class's constant or one the block declares, by the
    // declaration the name reads, so a local of that name in another block does not hide it (#2703).
    [Theory]
    [InlineData("ref u8 c = ref a[Last - 1];", new string[0])]
    [InlineData("ref u8 c = ref a[(u8)Slot.Second + 0];", new string[0])]
    [InlineData("ref u8 c = ref a[Limits.Top - 1];", new string[0])]
    [InlineData("const u8 Near = 1; ref u8 c = ref a[Near + 0];", new string[0])]
    [InlineData("{ u8 Last = i; } ref u8 c = ref a[Last - 1];", new string[0])]
    [InlineData("ref u8 c = ref a[i + Last - 2];", new[] { "index of the alias 'c', fixed for its block" })]
    [InlineData("ref u8 c = ref a[(u8)slot + 0];", new[] { "index of the alias 'c', fixed for its block" })]
    [InlineData("u8 Last = i; ref u8 c = ref a[Last - 1];", new[] { "index of the alias 'c', fixed for its block" })]
    [InlineData("Point Slot; ref u8 c = ref a[Slot.X + 0];", new[] { "index of the alias 'c', fixed for its block" })]
    [InlineData("ref u8 c = ref a[origin.X + 0];", new[] { "index of the alias 'c', fixed for its block" })]
    public void An_alias_whose_index_is_made_of_constants_reads_it_in_place(string alias, string[] reasons)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            const u8 Last = 2;
            enum Slot { First, Second }
            static class Limits { const u8 Top = 2; }
            struct Point { u8 X; u8 Y; }
            Point origin;
            void Main() {
                u8 a[3];
                u8 i = 0;
                Slot slot = Slot.First;
                {{alias}}
                c = 5;
            }
            """);
        parsed.Should().Succeed();

        var main = Prepared.Of(parsed.Value).Program.Functions.Single(function => function.Name == "Main");

        StoredLocals.Reasons(main.Block).Should().Equal(reasons);
    }
}
