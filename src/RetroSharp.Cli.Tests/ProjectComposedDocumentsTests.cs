namespace RetroSharp.Cli.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class ProjectComposedDocumentsTests
{
    // A physical-namespace project numbers its tile names in the manifest's order of its files, whatever their offsets in
    // the files are: a tile name of the second file, written after many lines, is numbered before the one the third file
    // writes at its top.
    [Fact]
    public void A_physical_namespace_project_numbers_tile_names_in_the_order_it_composes_its_files()
    {
        var directory = Directory.CreateTempSubdirectory("composed-documents").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "src", "main.rcs"), "void SetTile(i16 x, i16 y, [tile_name] i16 tile) { }\nvoid Main() { B(); C(); }\n");
            File.WriteAllText(Path.Combine(directory, "src", "b.rcs"), string.Concat(Enumerable.Repeat("// padding\n", 40)) + "void B() { SetTile(0, 0, \"switch-on\"); }\n");
            File.WriteAllText(Path.Combine(directory, "src", "c.rcs"), "void C() { SetTile(320, 112, \"sky\"); }\n");
            var project = Path.Combine(directory, "game.retrosharp.json");
            File.WriteAllText(project, """{ "targets": ["nes"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/main.rcs", "src/b.rcs", "src/c.rcs"] }""");

            var program = TargetFrontendPreparation.Prepare(new FrontendRequest(
                ProjectManifestReader.ReadSources(directory, ProjectManifestReader.ReadManifest(project)),
                NesTarget.Intrinsics,
                NesTarget.Capabilities)).LoweredProgram;

            Assert.Equal(["0", "1"], new[] { "Game_B", "Game_C" }.Select(function => TileArgument(program, function)));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string? TileArgument(ProgramSyntax program, string function) =>
        Convert.ToString(
            Assert.IsType<ConstantSyntax>(CastSyntax.AsWritten(program.Functions.Single(candidate => candidate.Name == function).Block.Statements
                .OfType<ExpressionStatementSyntax>().Select(statement => (FunctionCall)statement.Expression).Single().Parameters.ElementAt(2))).Value,
            System.Globalization.CultureInfo.InvariantCulture);
}
