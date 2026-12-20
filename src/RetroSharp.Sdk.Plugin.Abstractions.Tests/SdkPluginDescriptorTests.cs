namespace RetroSharp.Sdk.Plugin.Abstractions.Tests;

using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginDescriptorTests
{
    [Fact]
    public void Entry_point_contract_exposes_only_descriptor_creation()
    {
        ISdkPluginEntryPoint entryPoint = new TestEntryPoint();

        Assert.Equal("Test.Plugin", entryPoint.CreateDescriptor().Id);
        var method = Assert.Single(typeof(ISdkPluginEntryPoint).GetMethods());
        Assert.Equal(nameof(ISdkPluginEntryPoint.CreateDescriptor), method.Name);
        Assert.Equal(typeof(SdkPluginDescriptor), method.ReturnType);
        Assert.Empty(method.GetParameters());
    }

    [Fact]
    public void Descriptor_defensively_snapshots_author_collections()
    {
        var operations = new List<SdkPluginOperationDescriptor>();
        var descriptor = Plugin(operations: operations);
        operations.Add(Operation());

        Assert.Empty(descriptor.Operations);
        Assert.False(descriptor.Operations is SdkPluginOperationDescriptor[]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Descriptor_requires_text(string value)
    {
        var exception = Assert.Throws<ArgumentException>(() => new SdkPluginDescriptor(
            value, "1.0", SdkPluginDescriptor.StaticCompilerAbi, new("Test.Plugin", ""), [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified));

        Assert.Equal("Id", exception.ParamName);
    }

    [Fact]
    public void Operation_rejects_duplicate_compile_time_slots()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => new SdkPluginOperationDescriptor(
            "Test.Plugin.Operation", SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
            [new(0, SdkPluginOperandRole.AssetRef), new(0, SdkPluginOperandRole.FoldedConstant)], []));

        Assert.Contains("slot 1 more than once", exception.Message);
    }

    [Fact]
    public void Result_terminal_restricts_a_lowering_context_to_its_declared_kind()
    {
        var words = new List<ushort>();
        var port = new SdkPluginIntegerResultTargetPort(emitWord: words.Add);
        var complete = port.For(SdkPluginReturnKind.I16);

        complete.EmitWord(0xffff);
        Assert.Throws<NotSupportedException>(() => complete.EmitByte(0xff));
        Assert.Equal(new ushort[] { 0xffff }, words);
    }

    [Fact]
    public void Descriptor_rejects_hook_for_unknown_operation()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => Plugin(hooks: [new("gb", "Test.Plugin.Missing", _ => { })]));

        Assert.Contains("does not match an operation", exception.Message);
    }

    [Fact]
    public void Descriptor_rejects_undeclared_provided_capability()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => Plugin(
            operations: [Operation()],
            hooks: [new("gb", "Test.Plugin.Operation", _ => { }, ["Test.Plugin.Capability"])]));

        Assert.Contains("does not declare", exception.Message);
    }

    [Theory]
    [InlineData("Other.Analyzer")]
    [InlineData("Test.Plugins.Analyzer")]
    public void Descriptor_rejects_a_program_analyzer_outside_its_plugin_namespace(string analyzerId)
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => new SdkPluginDescriptor(
            "Test.Plugin", "1.0", SdkPluginDescriptor.StaticCompilerAbi, new("Test.Plugin", ""), [], [], [], [], [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer(analyzerId, _ => { })]));

        Assert.Contains("must declare unique namespaced program analyzers", exception.Message, StringComparison.Ordinal);
    }

    private static SdkPluginDescriptor Plugin(
        IReadOnlyList<SdkPluginOperationDescriptor>? operations = null,
        IReadOnlyList<SdkPluginTargetLoweringDescriptor>? hooks = null,
        IReadOnlyList<SdkPluginAssetImporterDescriptor>? importers = null) => new(
        "Test.Plugin", "1.0", SdkPluginDescriptor.StaticCompilerAbi, new("Test.Plugin", ""), [], operations ?? [],
        [], [], hooks ?? [], SdkPluginCompatibilityDescriptor.Unspecified, importers);

    private static SdkPluginOperationDescriptor Operation() => new(
        "Test.Plugin.Operation", SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], []);

    private sealed class TestEntryPoint : ISdkPluginEntryPoint
    {
        public SdkPluginDescriptor CreateDescriptor() => Plugin();
    }
}
