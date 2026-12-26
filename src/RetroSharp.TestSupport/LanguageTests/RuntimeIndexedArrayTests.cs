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
    public void The_last_field_of_a_byte_scaled_array_carries_into_the_next_page()
    {
        var run = Target.RunToDone("""
            struct Entry { u16 position; u8 age; }
            void Main() {
                u8 guard[8];
                guard[6] = 37;
                Entry entries[85];
                entries[0].age = 17;
                entries[84].age = 254;
                u8 i = 84;
                do { break; } while (i >= 4);
                entries[i].age++;
                u8 last = entries[i].age;
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("guard[6]=37 entries[0].age=17 entries[84].age=255 last=255");
    }

    [Fact]
    public void Updating_words_across_127_and_128_returns_the_stored_values_and_preserves_zero()
    {
        var run = Target.RunToDone("""
            void Main() {
                u16 data[130];
                data[0] = 0x1234;
                data[127] = 0x00FF;
                data[128] = 0xABCD;
                data[129] = 0x0102;
                u8 source = 129;
                u16 result = 0;
                for (u8 i = 127; i < 129; i += 1) {
                    result = (data[i] += data[source]);
                }
                u8 low = (u8)data[source];
                u8 updated = (u8)(data[source] -= 3);
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues($"data[0]={0x1234} data[127]={0x0201} data[128]={0xACCF} result={0xACCF} low=2 updated=255 data[129]=255");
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
