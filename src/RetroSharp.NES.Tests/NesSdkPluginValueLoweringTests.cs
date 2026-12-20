namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>SDK plugin values on the NES: every case comes from <see cref="RetroSharp.TestSupport.SdkPluginValueLoweringTests"/>.</summary>
public sealed class NesSdkPluginValueLoweringTests : RetroSharp.TestSupport.SdkPluginValueLoweringTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override void Preflight(string source, SdkPluginRegistry plugins)
    {
        var program = Prepare(source, plugins);
        PluginCallLowering.Preflight(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations,
            integerResult: new SdkPluginIntegerResultTargetPort(_ => { }, _ => { }));
    }

    internal override (Action Compile, Func<int> Emitted) RuntimeCompiler(string source, SdkPluginRegistry plugins)
    {
        var program = Prepare(source, plugins);
        var builder = new PrgBuilder();
        return (() => _ = new NesRuntimeCompiler(builder, program), () => builder.EmittedByteCursor);
    }

    private static NesVideoProgram Prepare(string source, SdkPluginRegistry registry) =>
        RetroSharp.NES.NesRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, new SdkLibraryRegistry([]), null, registry).VideoProgram;
}
