namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

public sealed class ProjectImmutableDataReaderTests
{
    [Theory]
    [InlineData("{", "valid JSON", DiagnosticCodes.ProjectManifestInvalid)]
    [InlineData("{}", "'tables' array")]
    [InlineData("{\"tables\":[]}", "at least one table")]
    [InlineData("{\"tables\":[{\"name\":\"bad-name\",\"values\":[1]}]}", "valid RetroSharp identifier")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[]}]}", "must hold 1..256 bytes, got 0")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[-1]}]}", "value 0 is outside byte range")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[256]}]}", "value 0 is outside byte range")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[1.5]}]}", "value 0 is outside byte range")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[\"1\"]}]}", "value 0 is outside byte range")]
    [InlineData("{\"tables\":[{\"name\":\"x\",\"values\":[1]},{\"name\":\"x\",\"values\":[2]}]}", "table 'x' is declared more than once")]
    [InlineData("{\"tables\":[],\"tables\":[]}", "JSON property '$.tables' is declared more than once")]
    public void Invalid_byte_tables_report_artifact_diagnostics(string source, string detail, string code = DiagnosticCodes.ProjectFieldInvalid)
    {
        AssertError(source, detail, code);
    }

    [Theory]
    [InlineData("[]", "\"alphabet\":\".X\",", "1..255 records")]
    [InlineData("[{\"id\":\"a\",\"rows\":[\"X\"]},{\"id\":\"a\",\"rows\":[\"X\"]}]", "\"alphabet\":\".X\",", "record 'a' is declared more than once")]
    [InlineData("[{\"id\":\"a\",\"rows\":[\"XX\",\"X\"]}]", "\"alphabet\":\".X\",", "rows must have equal lengths")]
    [InlineData("[{\"id\":\"a\",\"rows\":[\"?\"]}]", "\"alphabet\":\".X\",", "record 'a' row 0 column 0")]
    [InlineData("[{\"id\":\"a\",\"rows\":[]}]", "\"alphabet\":\".X\",", "1..255 rows")]
    [InlineData("[{\"id\":\"a\",\"rows\":[\"X\"]}]", "\"alphabet\":\"XX\",", "distinct ASCII")]
    public void Invalid_records_report_the_record_and_artifact(string records, string alphabet, string detail)
    {
        AssertError($$$"""{ {{{alphabet}}} "records":{{{records}}}, "tables":[{"name":"v","select":{"operation":"count","symbols":"X"}}] }""", detail);
    }

    [Theory]
    [InlineData("\"operation\":\"unknown\",\"symbols\":\"X\"", "operation 'unknown' is unsupported")]
    [InlineData("\"operation\":\"bits\",\"symbols\":\"X\",\"row\":1,\"offset\":0", "outside record 'a' dimensions")]
    [InlineData("\"operation\":\"bits\",\"symbols\":\"X\",\"row\":0,\"offset\":256", "'offset' must be a byte")]
    [InlineData("\"operation\":\"count\",\"symbols\":\"?\"", "distinct members of 'alphabet'")]
    [InlineData("\"operation\":\"count\",\"symbols\":\"X\",\"row\":0", "field 'row' is unsupported")]
    [InlineData("\"operation\":\"x\",\"symbols\":\"X\",\"occurrence\":0", "'default' must be a byte")]
    public void Invalid_fixed_projections_report_the_table_and_artifact(string select, string detail)
    {
        AssertError($$$"""{"alphabet":".X","records":[{"id":"a","rows":["X."]}],"tables":[{"name":"v","select":{ {{{select}}} }}]}""", detail);
    }

    [Fact]
    public void Fixed_projections_read_rows_offsets_and_occurrences_of_each_record()
    {
        const string source = """
            {"alphabet":".XY","records":[{"id":"a","rows":["X...",".XY."]},{"id":"b","rows":["..Y.","YX.X"]}],
             "tables":[
              {"name":"bits","select":{"operation":"bits","symbols":"XY","row":1,"offset":1}},
              {"name":"count","select":{"operation":"count","symbols":"XY"}},
              {"name":"x1","select":{"operation":"x","symbols":"XY","occurrence":1,"default":255}},
              {"name":"y1","select":{"operation":"y","symbols":"XY","occurrence":1,"default":255}},
              {"name":"x3","select":{"operation":"x","symbols":"XY","occurrence":3,"default":255}},
              {"name":"y3","select":{"operation":"y","symbols":"XY","occurrence":3,"default":255}}]}
            """;

        var tables = ProjectImmutableDataReader.Read("level", "assets/levels.json", source);

        (string Name, byte[] Bytes)[] expected =
        [
            ("level_bits", [0b011, 0b101]),
            ("level_count", [3, 4]),
            ("level_x1", [1, 0]),
            ("level_y1", [1, 1]),
            ("level_x3", [255, 3]),
            ("level_y3", [255, 1]),
        ];
        Assert.Equal(expected.Select(table => table.Name), tables.Select(table => table.FunctionName));
        Assert.Equal(expected.Select(table => table.Bytes), tables.Select(table => table.Data));
    }

    [Fact]
    public void Byte_and_record_size_limits_are_enforced()
    {
        AssertError("{\"tables\":[{\"name\":\"v\",\"values\":[" + string.Join(',', Enumerable.Repeat(0, 257)) + "]}]}", "got 257");
        AssertError("{\"alphabet\":\"X\",\"records\":[{\"id\":\"a\",\"rows\":[\"" + new string('X', 256) + "\"]}],\"tables\":[]}", "1..255 ASCII characters");
        var rows = string.Join(',', Enumerable.Repeat("\"XXXXXXXXXXXXXXXX\"", 16));
        AssertError($$$"""{"alphabet":"X","records":[{"id":"a","rows":[{{{rows}}}]}],"tables":[{"name":"v","select":{"operation":"count","symbols":"X"}}]}""", "count for record 'a' exceeds byte range");
        var accepted = ProjectImmutableDataReader.Read("data", "bytes.json", "{\"tables\":[{\"name\":\"v\",\"values\":[" + string.Join(',', Enumerable.Range(0, 256)) + "]}]}");
        Assert.Equal(256, Assert.Single(accepted).Data.Length);
    }

    [Theory]
    [InlineData("""{"note":"π","tables":[{"name":"v","values":[7,256]}]}""", "256")]
    [InlineData("""{"tables":[{"name":"v","values":[1],"values":[2]}]}""", "[2]")]
    [InlineData("""{"alphabet":"X","records":[{"id":"a","rows":["X","XX"]}],"tables":[]}""", "\"XX\"")]
    [InlineData("""{"alphabet":"X","records":[{"id":"a","rows":["X"]}],"tables":[{"name":"v","select":{"operation":"bits","symbols":"X","row":0,"offset":7}}]}""", "7")]
    public void A_data_error_marks_the_offending_value(string source, string located)
    {
        DiagnosticAssert.Throws(() => ProjectImmutableDataReader.Read("data", "assets/bytes.json", source),
            DiagnosticCodes.ProjectFieldInvalid, source, located);
    }

    [Theory]
    [InlineData("""{"tables":[{"name":"\uD800","values":[1]}]}""", "\"\\uD800\"")]
    [InlineData("""{"note":"π","tables":[{"\uDC00":"bad","name":"v","values":[1]}]}""", "\"\\uDC00\"")]
    [InlineData("""{"alphabet":"X","records":[{"id":"a","rows":["X\uD800"]}],"tables":[]}""", "\"X\\uD800\"")]
    public void An_unpaired_Unicode_escape_marks_the_string_or_property_name(string source, string located)
    {
        var error = DiagnosticAssert.Throws(() => ProjectImmutableDataReader.Read("data", "assets/bytes.json", source),
            DiagnosticCodes.ProjectManifestInvalid, source, located);
        Assert.Contains("Unicode", error.Message);
    }

    [Fact]
    public void Valid_Unicode_pairs_in_property_names_and_record_ids_preserve_the_projection()
    {
        const string source = """
            {"\uD83C\uDFAE":true,"alphabet":"X","records":[{"id":"\uD83C\uDFAE","rows":["X"]}],
             "tables":[{"name":"v","select":{"operation":"count","symbols":"X"}}]}
            """;

        var table = Assert.Single(ProjectImmutableDataReader.Read("data", "assets/bytes.json", source));
        Assert.Equal([1], table.Data);
    }

    private static void AssertError(string source, string detail, string code = DiagnosticCodes.ProjectFieldInvalid)
    {
        var error = DiagnosticAssert.ThrowsCode(() => ProjectImmutableDataReader.Read("data", "assets/bytes.json", source), code);
        Assert.Equal("assets/bytes.json", error.Diagnostics[0].Location.Document!.Path);
        Assert.Contains(detail, error.Message, StringComparison.Ordinal);
    }
}
