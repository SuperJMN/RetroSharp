namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// Portable2D's compile-time assembly compares Portable2D ids through <see cref="Portable2DIds"/>, a copy of the
/// plugin's constants it may reference. These keep the copy equal to the plugin and keep the ids out of the compiler's
/// sources.
/// </summary>
/// <remarks>
/// The ids cannot live in one place. The plugin may reference only RetroSharp.Sdk.Plugin.Abstractions, and the frozen
/// external build of the plugin (<c>FrozenSdkConsumerFixture</c>) compiles it against that contract alone, while the
/// compile-time assembly reaches the plugin only as the targets load it; the only home both could share is a new
/// public type in Abstractions, which would be a new plugin contract. So the compile-time assembly keeps a copy, and
/// these tests keep it equal.
/// </remarks>
public sealed class Portable2DIdsArchitectureTests
{
    // The only production sources that spell a Portable2D id: the plugin that declares them, the plugin contract
    // it compiles against, and the copy. Every other project under src/ except the tests names them
    // through the copy.
    private static readonly string[] OwnersOfTheSpelling =
    [
        "src/RetroSharp.Sdk.Plugins.Portable2D/",
        "src/RetroSharp.Sdk.Plugin.Abstractions/",
        "src/RetroSharp.Sdk.Portable2D/OperationModel/Portable2DIds.cs",
    ];

    [Fact]
    public void Every_compiler_copy_of_a_portable2d_id_equals_the_plugin_constant_of_the_same_name()
    {
        var plugin = StringConstants(typeof(Portable2DPlugin));
        var copies = StringConstants(typeof(Portable2DIds));

        Assert.NotEmpty(copies);
        Assert.All(copies, copy =>
        {
            Assert.True(plugin.TryGetValue(copy.Key, out var value), $"Portable2DPlugin declares no '{copy.Key}'.");
            Assert.Equal(value, copy.Value);
        });
    }

    [Fact]
    public void Every_compiler_copy_of_an_operation_id_names_an_operation_the_plugin_declares()
    {
        var declared = Portable2DPlugin.Create().Operations.Select(operation => operation.OperationId).ToHashSet(StringComparer.Ordinal);
        var operationIds = StringConstants(typeof(Portable2DIds))
            .Where(constant => constant.Key.EndsWith("OperationId", StringComparison.Ordinal))
            .Select(constant => constant.Value)
            .ToArray();

        Assert.NotEmpty(operationIds);
        Assert.All(operationIds, id => Assert.Contains(id, declared));
    }

    [Fact]
    public void Production_sources_name_portable2d_ids_through_the_compiler_copy()
    {
        var root = TestRepository.Root();
        var files = ProductionSources()
            .Where(file => !OwnersOfTheSpelling.Any(owner => file.StartsWith(owner, StringComparison.Ordinal)))
            .ToArray();
        Assert.Contains("src/RetroSharp.Sdk.Portable2D/Portable2DAnalysis.cs", files);
        Assert.Contains("src/RetroSharp.Cli/CliRunner.cs", files);

        var spelled = files
            .SelectMany(file => File.ReadLines(Path.Combine(root, file)).Select((line, index) => (file, line, index)))
            .Where(entry => entry.line.Contains("\"RetroSharp.Portable2D.", StringComparison.Ordinal))
            .Select(entry => $"{entry.file}:{entry.index + 1}: {entry.line.Trim()}")
            .ToArray();

        Assert.True(
            spelled.Length == 0,
            "Compare Portable2D ids through Portable2DIds instead of spelling them:" + Environment.NewLine
            + string.Join(Environment.NewLine, spelled));
    }

    // The code that collects Portable2D's operations reads the copy; the targets and the storage report get what the
    // copy would tell them as a datum of what they consume (#3344). The tests' shared support reads it as tests do.
    private static readonly string[] ReadersOfTheCopy =
    [
        "src/RetroSharp.Sdk.Portable2D/",
        "src/RetroSharp.TestSupport/",
    ];

    [Fact]
    public void Only_the_code_that_collects_portable2d_operations_reads_the_compiler_copy()
    {
        var files = ProductionSources()
            .Where(file => !OwnersOfTheSpelling.Concat(ReadersOfTheCopy).Any(owner => file.StartsWith(owner, StringComparison.Ordinal)))
            .ToArray();
        Assert.Contains("src/RetroSharp.GameBoy/GameBoyRuntimeCompiler.cs", files);
        Assert.Contains("src/RetroSharp.Sdk.CompilerModel/Targeting/UserStorageBreakdown.cs", files);

        var root = TestRepository.Root();
        var readers = files
            .SelectMany(file => File.ReadLines(Path.Combine(root, file)).Select((line, index) => (file, line, index)))
            .Where(entry => entry.line.Contains(nameof(Portable2DIds), StringComparison.Ordinal))
            .Select(entry => $"{entry.file}:{entry.index + 1}: {entry.line.Trim()}")
            .ToArray();

        Assert.True(
            readers.Length == 0,
            "Only the code that collects Portable2D's operations reads Portable2DIds; pass what it tells as a datum instead:" + Environment.NewLine
            + string.Join(Environment.NewLine, readers));
    }

    // The host decides by what a library declares of a resource (its factory contract, its bindings), never by its id
    // (#3556): a Portable2D resource id written whole, or the last part of a dotted one matched as a suffix.
    [Fact]
    public void The_sdk_host_spells_no_portable2d_resource_id()
    {
        string[] hostCompiler = ["src/RetroSharp.Sdk.Frontend/", "src/RetroSharp.Sdk.CompilerModel/"];
        var root = TestRepository.Root();
        var files = ProductionSources()
            .Where(file => hostCompiler.Any(project => file.StartsWith(project, StringComparison.Ordinal)))
            .ToArray();
        Assert.Contains("src/RetroSharp.Sdk.CompilerModel/Sdk/TargetIntrinsicCatalog.cs", files);
        var spellings = StringConstants(typeof(Portable2DIds))
            .Where(constant => constant.Key.EndsWith("ResourceId", StringComparison.Ordinal))
            .SelectMany(constant => new[] { $"\"{constant.Value}\"", $"\".{constant.Value.Split('.')[^1]}\"" })
            .ToArray();
        Assert.Contains("\"world_load\"", spellings);

        var spelled = files
            .SelectMany(file => File.ReadLines(Path.Combine(root, file)).Select((line, index) => (file, line, index)))
            .Where(entry => spellings.Any(spelling => entry.line.Contains(spelling, StringComparison.Ordinal)))
            .Select(entry => $"{entry.file}:{entry.index + 1}: {entry.line.Trim()}")
            .ToArray();

        Assert.True(
            spelled.Length == 0,
            "The SDK host reads a resource's declaration type and expected kind from what its library declares instead of its id:"
            + Environment.NewLine + string.Join(Environment.NewLine, spelled));
    }

    // The C# sources of every project under src/ but the tests, relative to the repository with '/'.
    private static string[] ProductionSources()
    {
        var root = TestRepository.Root();
        return Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Where(project => !Path.GetFileName(project).EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(file => !file.Split('/').Any(part => part is "bin" or "obj"))
            .ToArray();
    }

    private static Dictionary<string, string> StringConstants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .ToDictionary(field => field.Name, field => (string)field.GetRawConstantValue()!, StringComparer.Ordinal);
}
