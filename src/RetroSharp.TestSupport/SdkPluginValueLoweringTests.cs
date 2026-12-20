namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

/// <summary>
/// How a target lowers an SDK plugin's value operation, the same on every target: a value contract no
/// target lowers, a hook for an unknown target or an operation that claims a reserved capability fails
/// before the target emits a byte or runs the plugin's hook.
/// Each target project derives a sealed class that prepares its program; its machine's own ports stay
/// in that class.
/// </summary>
public abstract class SdkPluginValueLoweringTests
{
    private const string OperationId = "Test.Values.Query";

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>Prepares a source with these plugins and no SDK library, and preflights its plugin values.</summary>
    internal abstract void Preflight(string source, SdkPluginRegistry plugins);

    /// <summary>Prepares a source with these plugins and no SDK library: the build of the target's runtime compiler over it, and the bytes its builder holds.</summary>
    internal abstract (Action Compile, Func<int> Emitted) RuntimeCompiler(string source, SdkPluginRegistry plugins);

    [Theory]
    [InlineData("i16", 0, true, false)]
    [InlineData("i16", 1, false, false)]
    [InlineData("i16", 0, false, true)]
    public void Unsupported_value_contracts_fail_before_target_bytes_or_hooks(string returnType, int runtimeArity, bool rawHook, bool statementKind)
    {
        var invocations = 0;
        var (compile, emitted) = RuntimeCompiler(
            Source(returnType, runtimeArity), Registry(SdkPluginReturnKind.I16, runtimeArity, rawHook, statementKind, () => invocations++));

        var exception = Assert.Throws<InternalCompilerError>(compile);

        Assert.Equal($"SDK plugin feature '{OperationId}' has an unsupported value result contract.", exception.Message);
        Assert.Equal(0, emitted());
        Assert.Equal(0, invocations);
    }

    [Theory]
    [InlineData("i16", SdkPluginReturnKind.I16, true)]
    [InlineData("void", SdkPluginReturnKind.Void, false)]
    public void An_inconsistent_plugin_statement_fails_before_emission(string type, SdkPluginReturnKind result, bool rawHook)
    {
        var invocations = 0;
        var (compile, emitted) = RuntimeCompiler(
            $"[intrinsic(\"{OperationId}\")] extern {type} query(); void Main() {{ query(); }}",
            Registry(result, 0, rawHook, true, () => invocations++));

        var exception = Assert.Throws<InternalCompilerError>(compile);

        Assert.Equal($"SDK plugin feature '{OperationId}' has an unsupported statement result contract.", exception.Message);
        Assert.Equal(0, emitted());
        Assert.Equal(0, invocations);
    }

    [Fact]
    public void Valid_port_preflight_checks_returned_helpers_without_emitting()
    {
        var invocations = 0;
        var registry = Registry(SdkPluginReturnKind.I16, 0, false, false, () => invocations++);

        Preflight(Source("i16", 0), registry);
        var (compile, compiled) = RuntimeCompiler(Source("i16", 0), registry);
        compile();

        Assert.Equal(0, compiled());
        Assert.Equal(0, invocations);
    }

    [Fact]
    public void Unknown_target_fails_before_hook_or_emission()
    {
        var invocations = 0;

        var exception = DiagnosticAssert.ThrowsCode(
            () => RuntimeCompiler(Source("i16", 0), Registry(SdkPluginReturnKind.I16, 0, false, false, () => invocations++, "unknown")), DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Contains($"does not support SDK plugin feature '{OperationId}'", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, invocations);
    }

    private static string Source(string returnType, int runtimeArity) =>
        $"[intrinsic(\"{OperationId}\")] extern {returnType} query({(runtimeArity == 0 ? "" : "u8 value")}); " +
        $"{returnType} Returned() => query({(runtimeArity == 0 ? "" : "0")}); void Main() {{ {returnType} result = Returned(); }}";

    private SdkPluginRegistry Registry(SdkPluginReturnKind result, int runtimeArity, bool rawHook, bool statementKind, Action invoked, string? targetId = null)
    {
        targetId ??= Target.Id;
        var operation = new SdkPluginOperationDescriptor(OperationId, result, runtimeArity,
            statementKind ? SdkPluginOperationCallKind.Statement : SdkPluginOperationCallKind.Value, [], []);
        var hook = rawHook
            ? new SdkPluginTargetLoweringDescriptor(targetId, OperationId, context => { invoked(); context.Emitter.Emit(0); })
            : SdkPluginTargetLoweringDescriptor.Integer(targetId, OperationId, context => { invoked(); context.Result.EmitWord(0); }, []);
        return new SdkPluginRegistry([new SdkPluginDescriptor("Test.Values", "1.0", SdkPluginDescriptor.StaticCompilerAbi,
            new SdkPluginSourcePackageDescriptor("Test.Values", ""), [], [operation], [], [], [hook], SdkPluginCompatibilityDescriptor.Unspecified)]);
    }
}
