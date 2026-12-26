namespace RetroSharp.Cli.Tests;

using Xunit;

/// <summary>
/// Unit tests for <see cref="TargetBuildExecutor"/>'s validation branches, constructed directly
/// from a <see cref="RetroSharpBuildInput"/> instead of through full CLI argument parsing and
/// compilation. Before RetroSharp #548 these branches lived inside a static local function and
/// could only be reached by driving the whole CLI end-to-end.
/// </summary>
public sealed class TargetBuildExecutorTests
{
    [Fact]
    public void Missing_host_bundle_reports_its_selected_path_and_opt_out()
    {
        var selectedPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "retrosharp-library.json");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            SdkRegistryResolver.ResolveLibraries([], hostDefaultManifestPath: selectedPath));

        Assert.Contains(selectedPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("--no-default-libraries", exception.Message, StringComparison.Ordinal);
        Assert.Contains("--lib-path", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsupported_target_reports_error_and_exit_code_1()
    {
        var buildInput = CreateBuildInput(target: "z80");
        var stdout = new StringWriter();

        var result = Build(buildInput, stdout);

        Assert.True(result.Failed);
        Assert.Equal([TargetBuildExecutor.UnknownTargetMessage("z80")], result.Errors);
        Assert.Empty(stdout.ToString());
    }

    // What a build wrote and why it failed come back as data: the outputs written before the failure in order, and the
    // failure as one error, never read back out of printed text.
    [Fact]
    public void A_build_that_fails_after_writing_its_rom_returns_the_rom_written_and_the_failure_as_data()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-target-");
        try
        {
            var rom = Path.Combine(directory.FullName, "probe.gb");
            var symbols = Directory.CreateDirectory(Path.Combine(directory.FullName, "symbols")).FullName;
            var buildInput = CreateBuildInput("gb") with { OutputPath = rom, SymbolsOutputPath = symbols };

            var result = Build(buildInput, new StringWriter());

            Assert.True(result.Failed);
            Assert.Equal([new WrittenOutput("Game Boy ROM", rom) { IsRom = true }], result.Outputs);
            Assert.Contains(symbols, Assert.Single(result.Errors), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static TargetBuildResult Build(RetroSharpBuildInput buildInput, TextWriter stdout) =>
        TargetBuildExecutor.Execute(
            buildInput,
            SdkRegistryResolver.ResolvePlugins(buildInput.PluginPaths, includeHostPortable2D: !buildInput.NoDefaultLibraries),
            stdout);

    public static TheoryData<string> TargetNames =>
        new(SupportedTargets.All.SelectMany(target => target.Aliases.Prepend(target.Id)));

    [Theory]
    [MemberData(nameof(TargetNames))]
    public void Every_registered_target_name_builds_a_rom_with_its_extension(string name)
    {
        var target = SupportedTargets.Find(name)!;
        var directory = Directory.CreateTempSubdirectory("retrosharp-target-");
        try
        {
            var buildInput = CreateBuildInput(name) with { PrimaryPath = Path.Combine(directory.FullName, "probe.rcs") };

            var result = Build(buildInput, new StringWriter());

            var rom = Path.Combine(directory.FullName, "probe" + target.RomExtension);
            Assert.False(result.Failed, string.Join(Environment.NewLine, result.Errors));
            Assert.True(File.Exists(rom));
            Assert.Equal([new WrittenOutput($"{target.DisplayName} ROM", rom) { IsRom = true }], result.Outputs);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(TargetNames))]
    public void Sidecars_and_capacity_reports_are_accepted_exactly_where_the_registry_says(string name)
    {
        var target = SupportedTargets.Find(name)!;

        var runtimeAbiError = TargetBuildExecutor.ValidationError(CreateBuildInput(name, runtimeAbiOutputPath: "probe.abi"));
        var symbolsError = TargetBuildExecutor.ValidationError(CreateBuildInput(name, symbolsOutputPath: "probe.sym"));
        var capacityError = TargetBuildExecutor.ValidationError(CreateBuildInput(name, capacityReport: true));

        Assert.Equal(target.WritesRuntimeAbi, runtimeAbiError is null);
        Assert.Equal(target.WritesSymbols, symbolsError is null);
        Assert.Equal(target.SupportsCapacityReport, capacityError is null);
    }

    [Fact]
    public void The_supported_target_list_is_an_explicit_contract()
    {
        // Adding or removing a target changes what the CLI accepts, the targets its messages list and what every
        // "all targets" test covers. When this fails on purpose, follow the "Adding a target" checklist in
        // docs/workflow/AddingATarget.md, then update this list and these messages. Every other test takes them from the registry.
        Assert.Equal(["nes", "gb", "sms", "gg", "md"], SupportedTargets.Ids);
        Assert.Equal(["nes", "gb"], SupportedTargets.All.Where(target => target.WritesRuntimeAbi).Select(target => target.Id));
        Assert.Equal(["nes", "gb", "sms", "gg", "md"], SupportedTargets.All.Where(target => target.WritesSymbols).Select(target => target.Id));
        Assert.Equal("Unknown target 'z80'. Supported targets: nes, gb, sms, gg, md", TargetBuildExecutor.UnknownTargetMessage("z80"));
        Assert.Equal(["nes", "gb", "sms", "gg"], SupportedTargets.All.Where(target => target.SupportsCapacityReport).Select(target => target.Id));
        Assert.Equal(
            "No target has been specified. Use --target nes, --target gb, --target sms, --target gg or --target md.",
            ProjectBuildInputResolver.MissingTargetMessage);
    }

    private static RetroSharpBuildInput CreateBuildInput(
        string target,
        bool capacityReport = false,
        string? runtimeAbiOutputPath = null,
        string? symbolsOutputPath = null)
    {
        return new RetroSharpBuildInput(
            Sources: "void Main() { }",
            BaseDirectory: null,
            Target: target,
            OutputPath: null,
            RuntimeAbiOutputPath: runtimeAbiOutputPath,
            SymbolsOutputPath: symbolsOutputPath,
            LibraryPaths: [],
            LibraryImports: [],
            PrimaryPath: "probe.rcs",
            PluginPaths: [],
            AssetImports: [],
            CapacityReport: capacityReport);
    }
}
