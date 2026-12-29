namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

/// <summary>
/// SDK plugin values on the Game Boy: the cases every target shares come from <see cref="RetroSharp.TestSupport.SdkPluginValueLoweringTests"/>;
/// these are the Game Boy's own camera and result ports.
/// </summary>
public sealed class GameBoySdkPluginValueLoweringTests : RetroSharp.TestSupport.SdkPluginValueLoweringTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override void Preflight(string source, SdkPluginRegistry plugins)
    {
        var program = Prepare(source, plugins);
        PluginCallLowering.Preflight(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations,
            integerResult: new SdkPluginIntegerResultTargetPort(_ => { }, _ => { }));
    }

    internal override (Action Compile, Func<int> Emitted) RuntimeCompiler(string source, SdkPluginRegistry plugins)
    {
        var program = Prepare(source, plugins);
        var builder = new GbBuilder();
        return (() => _ = new GameBoyRuntimeCompiler(builder, program), () => builder.Length);
    }

    [Theory]
    [InlineData("u8 result = query();")]
    [InlineData("write(0, query());")]
    public void A_missing_library_emitter_fails_before_an_earlier_plugin_hook(string use)
    {
        var invocations = 0;
        var query = new SdkPluginOperationDescriptor("Test.Plugin.Forged", SdkPluginReturnKind.U8, 0,
            SdkPluginOperationCallKind.Value, [], []);
        var pulse = new SdkPluginOperationDescriptor("Test.Plugin.Pulse", SdkPluginReturnKind.U8, 0,
            SdkPluginOperationCallKind.Value, [], []);
        var registry = new SdkPluginRegistry([new SdkPluginDescriptor(
            "Test.Plugin", "1.0", SdkPluginDescriptor.StaticCompilerAbi, new("Test.Plugin", ""), [], [query, pulse], [], [],
            [
                SdkPluginTargetLoweringDescriptor.LibraryEmitter("gb", query.OperationId, []),
                SdkPluginTargetLoweringDescriptor.Integer("gb", pulse.OperationId, context =>
                {
                    invocations++;
                    context.Result.EmitByte(1);
                }, []),
            ], SdkPluginCompatibilityDescriptor.Unspecified)]);
        var source = $$"""
            [intrinsic("Test.Plugin.Forged")] extern u8 query();
            [intrinsic("Test.Plugin.Pulse")] extern u8 pulse();
            [intrinsic("vblank_palette_write")] extern void write(u8 index, u8 value);
            void Main() { u8 first = pulse(); {{use}} }
            """;

        var error = Assert.Throws<InternalCompilerError>(() => GameBoyRomCompiler.CompileSource(
            source, sdkLibraryRegistry: new SdkLibraryRegistry([]), sdkPluginRegistry: registry));

        Assert.Equal(0, invocations);
        Assert.Equal(
            "SDK plugin 'Test.Plugin' declares that its library's emitter lowers 'Test.Plugin.Forged', and its library has none.",
            error.Message);
    }

    [Theory]
    [InlineData(Portable2DPlugin.SpriteWidthOperationId, SdkPluginReturnKind.Void, "void", "query();",
        "SDK plugin feature 'RetroSharp.Portable2D.SpriteWidth' is emitted as a Statement its library's emitter does not lower.")]
    [InlineData(Portable2DPlugin.CameraApplyOperationId, SdkPluginReturnKind.U8, "u8", "u8 result = query();",
        "SDK plugin feature 'RetroSharp.Portable2D.CameraApply' has an unsupported statement result contract.")]
    public void An_inconsistent_library_statement_is_rejected_during_preparation(
        string operationId, SdkPluginReturnKind result, string type, string use, string message)
    {
        var operation = new SdkPluginOperationDescriptor(operationId, result, 0,
            SdkPluginOperationCallKind.Statement, [], []);
        var hook = SdkPluginTargetLoweringDescriptor.LibraryEmitter("gb", operation.OperationId, []);
        var registry = new SdkPluginRegistry([new SdkPluginDescriptor("RetroSharp.Portable2D", "1.0", SdkPluginDescriptor.StaticCompilerAbi,
            new("RetroSharp.Portable2D", ""), [], [operation], [], [], [hook], SdkPluginCompatibilityDescriptor.Unspecified)]);
        var error = Assert.Throws<InternalCompilerError>(() => Prepare(
            $"[intrinsic(\"{operation.OperationId}\")] extern {type} query(); void Main() {{ {use} }}", registry));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void An_integer_lowering_hook_that_breaks_the_plugin_contract_is_an_internal_error_naming_the_plugin()
    {
        const string operationId = "Test.Plugin.BrokenContract";
        var operation = new SdkPluginOperationDescriptor(operationId, SdkPluginReturnKind.U8, 0,
            SdkPluginOperationCallKind.Value, [], []);
        var hook = SdkPluginTargetLoweringDescriptor.Integer("gb", operationId, _ => throw new SdkPluginContractException("requires folded flags"), []);
        var error = Assert.Throws<InternalCompilerError>(() => GameBoyRomCompiler.CompileSource(
            $"[intrinsic(\"{operationId}\")] extern u8 query(); void Main() {{ u8 result = query(); }}",
            sdkPluginRegistry: Registry(operation, hook)));

        Assert.Equal("SDK plugin 'Test.Plugin' broke the plugin API's contract: requires folded flags", error.Message);
    }

    // A descriptor whose return kind is not the one its port's terminal emits is rejected before any byte: the
    // follow-limit port answers a word, the vertical-scroll-max port a byte.
    [Theory]
    [InlineData(Portable2DPlugin.CameraVerticalScrollMaxOperationId, SdkPluginReturnKind.I16, "extern i16 query(); void Main() { i16 result = query(); }", "The camera vertical-scroll-max port must be a zero-operand u8 value.")]
    [InlineData(Portable2DPlugin.CameraFollowVerticalLimitOperationId, SdkPluginReturnKind.U8, "extern u8 query(); void Main() { i16 result = query(); }", "The camera follow vertical-limit port must be a zero-operand i16 value.")]
    public void A_descriptor_of_the_wrong_return_kind_for_its_port_is_rejected_before_emission(
        string operationId, SdkPluginReturnKind kind, string declaration, string message)
    {
        var source = $"[intrinsic(\"{operationId}\")] {declaration}";
        var product = Portable2DPlugin.Create();
        var operation = product.Operations.Single(candidate => candidate.OperationId == operationId);
        var invalidOperation = new SdkPluginOperationDescriptor(
            operation.OperationId, kind, operation.RuntimeArity, operation.CallKind,
            operation.CompileTimeOperands, operation.RequiredCapabilities, operation.Effect);
        var registry = new SdkPluginRegistry([new SdkPluginDescriptor(
            product.Id, product.Version, product.RequiredCompilerAbi, product.SourcePackage,
            product.ResourceDeclarations, product.Operations.Where(candidate => candidate != operation).Append(invalidOperation).ToArray(), product.Capabilities,
            product.Validators, product.TargetLoweringHooks, product.Compatibility, product.AssetImporters)]);
        var exception = Assert.Throws<InternalCompilerError>(() => Prepare(source, registry));
        Assert.Equal(message, exception.Message);
    }

    private static SdkPluginRegistry Registry(SdkPluginOperationDescriptor operation, SdkPluginTargetLoweringDescriptor hook) =>
        new([new SdkPluginDescriptor("Test.Plugin", "1.0", SdkPluginDescriptor.StaticCompilerAbi,
            new("Test.Plugin", ""), [], [operation], [], [], [hook], SdkPluginCompatibilityDescriptor.Unspecified)]);

    private static GameBoyVideoProgram Prepare(string source, SdkPluginRegistry registry) =>
        RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, new SdkLibraryRegistry([]), null, registry);

    [Fact]
    public void Unbound_folded_constant_is_rejected_even_without_an_sdk_validator()
    {
        const string operationId = "Test.Plugin.Query";
        var operation = new SdkPluginOperationDescriptor(operationId, SdkPluginReturnKind.U8, 0,
            SdkPluginOperationCallKind.Value, [new(0, SdkPluginOperandRole.FoldedConstant)], []);
        var invocations = 0;
        var hook = SdkPluginTargetLoweringDescriptor.Integer("gb", operationId, _ => invocations++, []);
        var registry = Registry(operation, hook);
        var source = $"[intrinsic(\"{operationId}\")] extern u8 query(u8 value); void Main() {{ u8 runtime = 0; u8 result = query(runtime); }}";

        var exception = DiagnosticAssert.ThrowsCode(() => Prepare(source, registry), DiagnosticCodes.SdkArgumentNotConstant);

        Assert.Equal("query argument 1 is not a compile-time constant integer. Write the value directly as a literal or a constant expression.", exception.Message);
        Assert.Equal(0, invocations);
    }
}
