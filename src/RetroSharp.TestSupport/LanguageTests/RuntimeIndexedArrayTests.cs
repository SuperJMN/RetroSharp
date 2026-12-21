namespace RetroSharp.TestSupport;

using Xunit;

public abstract class RuntimeIndexedArrayTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData("u8", 0xAB, 0x98)]
    [InlineData("u16", 0xABCD, 0x9876)]
    public void Reading_and_writing_element_128_leaves_element_zero_intact(string type, int original, int replacement)
    {
        var run = Target.RunToDone($$"""
            void Main() {
                {{type}} data[129];
                data[0] = 42;
                data[128] = {{original}};
                u8 i = 128;
                {{type}} value = data[i];
                data[i] = {{replacement}};
                {{type}} first = data[0];
                {{type}} last = data[128];
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues($"value={original} first=42 last={replacement}");
    }

    [Fact]
    public void A_loop_testing_word_elements_passes_127_and_128_before_the_sentinel()
    {
        var run = Target.RunToDone("""
            void Main() {
                u16 data[130];
                data[0] = 0;
                data[127] = 0x1234;
                data[128] = 0xABCD;
                data[129] = 0;
                u8 i = 127;
                u16 first = data[i];
                while (data[i] != 0) {
                    i += 1;
                }
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(0x1234, run.Unsigned("first"));
        Assert.Equal(129, run.Unsigned("i"));
    }
}
