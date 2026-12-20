namespace RetroSharp.Architecture.Tests;

using System.Xml.Linq;
using RetroSharp.TestSupport;

/// <summary>
/// Every file the CLI's build reads goes through <c>RetroSharp.Core.InputFiles</c>, which notes it in the record
/// <c>--inputs-out</c> writes (#4382). Each project the CLI references sets <c>ReadsThroughInputFiles</c>, for which
/// Directory.Build.targets gives it Microsoft.CodeAnalysis.BannedApiAnalyzers with
/// src/RetroSharp.Core/BannedSymbols.InputFiles.txt: its build fails on any other read, found by its symbol, so an
/// asset reader of any kind cannot leave its file out of the record. These tests run that analyzer and that list on
/// each form.
/// </summary>
public sealed class InputFilesArchitectureTests
{
    private const string BannedSymbols = "src/RetroSharp.Core/BannedSymbols.InputFiles.txt";

    [Fact]
    public void Every_project_of_the_cli_build_reads_files_only_through_InputFiles()
    {
        var root = TestRepository.Root();
        var projects = CliClosure(root);
        Assert.Contains("src/RetroSharp.Sdk.Portable2D/RetroSharp.Sdk.Portable2D.csproj", projects.Keys);

        Assert.Empty(projects.Where(project => project.Value.Descendants("ReadsThroughInputFiles").All(flag => flag.Value != "true"))
            .Select(project => project.Key));
    }

    [Theory]
    [InlineData("var bytes = File.ReadAllBytes(path);")]
    [InlineData("var text = System.IO.File.ReadAllText(path, Encoding.UTF8);")]
    [InlineData("var lines = await File.ReadAllLinesAsync(path);")]
    [InlineData("foreach (var line in File.ReadLines(path)) { }")]
    [InlineData("await foreach (var line in File.ReadLinesAsync(path)) { }")]
    [InlineData("using var stream = File.OpenRead(path);")]
    [InlineData("using var stream = File.Open(path, FileMode.Open);")]
    [InlineData("using var reader = File.OpenText(path);")]
    [InlineData("using var handle = File.OpenHandle(path);")]
    [InlineData("using var stream = new FileInfo(path).OpenRead();")]
    [InlineData("using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);")]
    [InlineData("using var reader = new StreamReader(path);")]
    [InlineData("using var archive = ZipFile.OpenRead(path);")]
    [InlineData("var map = XDocument.Load(path, LoadOptions.SetLineInfo);")]
    [InlineData("var map = XElement.Load(path);")]
    [InlineData("using var reader = XmlReader.Create(path);")]
    [InlineData("var bytes = ReadAllBytes(path);")]
    public async Task A_read_past_InputFiles_fails_the_build(string statement) =>
        Assert.NotEmpty(await Banned(statement));

    [Theory]
    [InlineData("if (File.Exists(path)) File.WriteAllText(path, \"text\");")]
    [InlineData("using var stream = File.OpenWrite(path);")]
    [InlineData("using var reader = new StreamReader(new MemoryStream());")]
    [InlineData("var map = XDocument.Load(new StringReader(\"<map/>\"));")]
    public async Task A_write_or_a_read_of_what_is_already_in_memory_builds(string statement) =>
        Assert.Empty(await Banned(statement));

    // The statement in a method with a path, compiled against the runtime's assemblies.
    private static Task<System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> Banned(string statement) =>
        BannedSymbolsProbe.Banned(
            $$"""
            using System.IO;
            using System.IO.Compression;
            using System.Text;
            using System.Threading.Tasks;
            using System.Xml;
            using System.Xml.Linq;
            using static System.IO.File;

            class C
            {
                async Task M(string path)
                {
                    {{statement}}
                }
            }
            """,
            BannedSymbols);

    // The project files RetroSharp.Cli references, itself included, transitively, by repository path.
    private static Dictionary<string, XDocument> CliClosure(string root)
    {
        var seen = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        var pending = new Stack<string>([Path.Combine(root, "src/RetroSharp.Cli/RetroSharp.Cli.csproj")]);
        while (pending.TryPop(out var project))
        {
            var key = Path.GetRelativePath(root, project).Replace('\\', '/');
            if (seen.ContainsKey(key)) continue;
            var document = XDocument.Load(project);
            seen[key] = document;
            foreach (var reference in document.Descendants("ProjectReference"))
            {
                pending.Push(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, reference.Attribute("Include")!.Value.Replace('\\', '/'))));
            }
        }

        return seen;
    }
}
