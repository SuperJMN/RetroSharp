namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using Xunit;

public sealed class SymbolFileProjectionTests
{
    [Fact]
    public void Serialize_symbols_dedupes_identical_name_address_pairs_and_orders_by_address_then_name()
    {
        var text = SymbolFileProjection.SerializeSymbols(
            "Test",
            [
                ("zebra", 0x1234),
                ("alpha", 0x0010),
                ("zebra", 0x1234),
                ("beta", 0x0010),
            ],
            []);

        Assert.Equal(
            "0010 alpha\n0010 beta\n1234 zebra\n",
            text);
    }

    // The debug MCPs read BANK:ADDR as the bank a symbol needs mapped at its address; a symbol in fixed memory has none.
    [Fact]
    public void Serialize_symbols_writes_the_bank_of_a_code_symbol_in_a_bank_after_those_in_fixed_memory()
    {
        var text = SymbolFileProjection.SerializeSymbols(
            "Test",
            [("score", 0xC000)],
            [
                new BuildReportSymbol("Far()", 2, 0x4000),
                new BuildReportSymbol("Near()", null, 0x0150),
                new BuildReportSymbol("Other()", 1, 0x4100),
            ]);

        Assert.Equal(
            "0150 Near()\nC000 score\n01:4100 Other()\n02:4000 Far()\n",
            text);
    }

    [Fact]
    public void Serialize_symbols_rejects_the_same_name_mapped_to_two_different_addresses()
    {
        var error = Assert.Throws<InternalCompilerError>(() =>
            SymbolFileProjection.SerializeSymbols(
                "Test",
                [
                    ("duplicate", 0x1234),
                    ("duplicate", 0x5678),
                ],
                []));

        Assert.Equal(
            "Test debugger symbol 'duplicate' maps to both $1234 and $5678.",
            error.Message);
    }

    [Fact]
    public void Serialize_symbols_rejects_the_same_name_in_two_banks()
    {
        var error = Assert.Throws<InternalCompilerError>(() =>
            SymbolFileProjection.SerializeSymbols(
                "Test",
                [],
                [
                    new BuildReportSymbol("Twice()", 1, 0x4000),
                    new BuildReportSymbol("Twice()", 2, 0x4000),
                ]));

        Assert.Equal(
            "Test debugger symbol 'Twice()' maps to both $01:4000 and $02:4000.",
            error.Message);
    }

    [Fact]
    public void Serialize_symbols_uses_the_supplied_target_label_in_the_collision_message()
    {
        var error = Assert.Throws<InternalCompilerError>(() =>
            SymbolFileProjection.SerializeSymbols(
                "Other Target",
                [
                    ("duplicate", 0x0001),
                    ("duplicate", 0x0002),
                ],
                []));

        Assert.StartsWith("Other Target debugger symbol 'duplicate'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_symbols_produces_a_single_trailing_newline_terminated_line_per_entry()
    {
        var text = SymbolFileProjection.SerializeSymbols("Test", [("only", 0xABCD)], []);

        Assert.Equal("ABCD only\n", text);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', text);
    }

    // The reader gives back what the writer wrote: each symbol by name, with the bank a code symbol in a bank needs.
    [Fact]
    public void Parse_symbols_reads_back_each_symbol_the_writer_wrote_with_its_bank()
    {
        var text = SymbolFileProjection.SerializeSymbols(
            "Test",
            [("score", 0xC000), ("Type::field", 0xC001)],
            [new BuildReportSymbol("Near()", null, 0x0150), new BuildReportSymbol("Far()~2", 2, 0x4000)]);

        Assert.Equal(
            new Dictionary<string, DebuggerSymbol>
            {
                ["Near()"] = new(null, 0x0150),
                ["score"] = new(null, 0xC000),
                ["Type::field"] = new(null, 0xC001),
                ["Far()~2"] = new(2, 0x4000),
            },
            SymbolFileProjection.ParseSymbols(text));
    }

    // A line the debug MCP servers would skip, or a name given twice, is no line of the format: the reader refuses it.
    [Theory]
    [InlineData("C000")]
    [InlineData("C000 ")]
    [InlineData("C0G0 score")]
    [InlineData("1000000 score")]
    [InlineData("FFFFC000 score")]
    [InlineData("01:02:4000 Far()")]
    [InlineData("C000 score ; note")]
    [InlineData("C000 #score")]
    [InlineData("C000 score\nC001 score")]
    public void Parse_symbols_refuses_a_line_the_debuggers_would_skip(string text)
    {
        var error = Assert.Throws<InvalidDataException>(() => SymbolFileProjection.ParseSymbols(text + "\n"));

        Assert.Contains($"'{text.Split('\n')[^1]}'", error.Message, StringComparison.Ordinal);
    }
}
