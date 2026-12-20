namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using Xunit;

public sealed class RamBlockTests
{
    [Fact]
    public void A_block_lays_its_fields_out_in_the_order_of_its_declaration_and_publishes_those_with_an_owner()
    {
        var (block, fields) = Declare(hasExtra: true);

        fields.Place(0xC100);

        Assert.Equal((0xC100, 14), (block.Start, block.Length));
        Assert.Equal([0xC100, 0xC102, 0xC10C, 0xC10D], new ushort[] { block.Position, block.Queue, block.Extra, block.Last });
        Assert.Equal([new("probe.Position", 0), new("other.Extra", 12), new("probe.Last", 13)], fields.Symbols);
    }

    [Fact]
    public void A_field_the_program_does_not_use_takes_no_bytes_and_cannot_be_read()
    {
        var (block, fields) = Declare(hasExtra: false);

        fields.Place(0xC100);

        Assert.Equal((13, 0xC10C), (block.Length, (ushort)block.Last));
        Assert.DoesNotContain(fields.Symbols, symbol => symbol.Name == "other.Extra");
        Assert.Contains("'probe.Extra'", Assert.Throws<InternalCompilerError>(() => (ushort)block.Extra).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fields_over_another_share_its_bytes_one_after_the_other_and_never_run_past_it()
    {
        var (block, fields) = Declare(hasExtra: true);

        fields.Place(0xC100);

        Assert.Equal([0xC102, 0xC104], new ushort[] { block.Head, block.Tail });
        Assert.Contains("'probe.Third'", Assert.Throws<InternalCompilerError>(() => fields.Field(7, over: nameof(block.Queue), name: "Third")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_no_target_placed_cannot_be_read()
    {
        var (block, _) = Declare(hasExtra: true);

        Assert.Contains("'probe'", Assert.Throws<InternalCompilerError>(() => (ushort)block.Position).Message, StringComparison.Ordinal);
        Assert.Contains("'probe'", Assert.Throws<InternalCompilerError>(() => ((ProbeBlock?)null).Required()).Message, StringComparison.Ordinal);
    }

    private static (ProbeBlock Block, RamBlockFields Fields) Declare(bool hasExtra)
    {
        var fields = new RamBlockFields(ProbeBlock.Name);
        return (new ProbeBlock(fields, hasExtra), fields);
    }

    private sealed class ProbeBlock(RamBlockFields ram, bool hasExtra) : RamBlock(ram), IRamBlock
    {
        public static string Name => "probe";

        internal RamField Position { get; } = ram.Field(2, "probe");

        internal RamField Queue { get; } = ram.Field(10);

        internal RamField Head { get; } = ram.Field(2, over: nameof(Queue));

        internal RamField Tail { get; } = ram.Field(2, over: nameof(Queue));

        internal RamField Extra { get; } = ram.Field(1, "other", used: hasExtra);

        internal RamField Last { get; } = ram.Field(1, "probe");
    }
}
