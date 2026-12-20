namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

public sealed class SdkSourceExtensionTests
{
    // The plugin's source package joins a physical library as a virtual document named by the plugin, not as a path (#2475, #2712).
    [Fact]
    public void A_plugin_source_package_in_a_physical_library_maps_to_its_own_virtual_document()
    {
        var root = Path.Combine(Path.GetTempPath(), "retrosharp-plugin-origins", "src");
        var group = new PhysicalNamespaceSourceGroup(
            [new PhysicalNamespaceSourceFile(Path.Combine(root, "api.rcs"), "u8 Api() { return 1; }\n")], "Lib", root);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        var registry = new SdkLibraryRegistry([new SdkLibrary(Portable2DTestLibrary.Import, _ => SdkLibrarySourceSet.Of(group))])
            .WithSdkPlugins(plugins);

        var merged = SdkLibrarySource.Merge(
            GameBoyTarget.Intrinsics.WithSdkPlugins(plugins),
            SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(root, "..", "main.rcs"), "import RetroSharp.Portable2D;\nvoid Main() { }\n")]),
            registry);

        var width = Assert.Single(merged.Program.Functions, function => function.Name.EndsWith("portable2d_sprite_width", StringComparison.Ordinal));
        Assert.Equal($"<sdk plugin {Portable2DTestLibrary.Import}>", width.Span.Document!.Path);
        Assert.Contains("portable2d_sprite_width", width.Span.Document.Text.Substring(width.Span.Start, width.Span.Length), StringComparison.Ordinal);
    }

    // The follow reads the native camera's vertical limit through a hook each target provides.
    [Fact]
    public void Follow_cannot_compile_without_its_target_hook()
    {
        using var fixture = new CameraFollowFixture();
        var product = Portable2DPlugin.Create();
        var replacement = new SdkPluginDescriptor(product.Id, product.Version, product.RequiredCompilerAbi,
            product.SourcePackage, product.ResourceDeclarations, product.Operations, product.Capabilities,
            product.Validators, product.TargetLoweringHooks
                .Where(hook => hook.OperationId != Portable2DPlugin.CameraFollowVerticalLimitOperationId).ToArray(),
            product.Compatibility, product.AssetImporters, product.ProgramAnalyzers);
        DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.GameBoy.CompileSource(
            CameraFollowFixture.Source, fixture.DirectoryPath, sdkPluginRegistry: new SdkPluginRegistry([replacement])), DiagnosticCodes.ExternIntrinsicDeclaration);
    }

    // Without Camera.Follow the camera's position is the native camera's, which reaches where Camera.SetPosition asks.
    [Fact]
    public void Camera_X_without_a_follow_reads_the_native_camera()
    {
        const string source = """
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Scene.Column(0, 0, 4);
                Scene.Map(64, 11, 2);
                Camera.Init(64, 11, 2);
                i16 cameraX = 0;
                i16 screenX = 0;
                while (true)
                {
                    Camera.SetPosition(40, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    cameraX = Camera.X();
                    screenX = Camera.ScreenX(50);
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        cpu.RunFrames(120);
        int Word(string name)
        {
            var address = build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            return (short)(cpu.Wram(address) | cpu.Wram((ushort)(address + 1)) << 8);
        }

        Assert.Equal(40, Word("cameraX"));
        Assert.Equal(10, Word("screenX"));
    }

    // A method named Main on a class of the game is that class's own, and the game that follows a target still builds.
    [Fact]
    public void A_class_method_named_Main_is_no_program_entry_for_the_follow()
    {
        var directory = TestRepository.Directory("samples/actor-slots-spawn");
        var sample = File.ReadAllText(Path.Combine(directory, "spawns.rcs"));
        var source = sample.Replace("    pure i16 Height() => 16;\n}", "    pure i16 Height() => 16;\n    void Main() { speed = 1; }\n}", StringComparison.Ordinal);
        Assert.NotEqual(sample, source);

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.NotEmpty(build.Rom);
    }

    // A registration in each arm of a condition the target decides is one registration on each target.
    [Fact]
    public void A_follow_in_each_arm_of_a_condition_the_target_decides_registers_once()
    {
        using var fixture = new CameraFollowFixture();
        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(CameraFollowFixture.SingleWorldSource.Replace(
            "Camera.Follow(enemy);", "if (Viewport.Height == 144) { Camera.Follow(enemy); } else { Camera.Follow(enemy); }", StringComparison.Ordinal), fixture.DirectoryPath);

        Assert.Equal(ExplicitPortable2DTestHost.GameBoy.CompileSource(CameraFollowFixture.SingleWorldSource, fixture.DirectoryPath), rom);
    }

    [Theory]
    [InlineData("Camera.Follow(enemy); Camera.Follow(enemy);", "exactly one")]
    [InlineData("if (enemy.x > 0) { Camera.Follow(enemy); }", "unconditional")]
    [InlineData("Camera.Follow(enemy.X());", "stable field")]
    [InlineData("Enemy local; Camera.Follow(local);", "not a local of Start")]
    public void Invalid_follow_registration_is_a_product_diagnostic_before_cartridge_output(string registration, string diagnostic)
    {
        using var fixture = new CameraFollowFixture();
        var exception = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.GameBoy.CompileSource(
            CameraFollowFixture.SingleWorldSource.Replace("Camera.Follow(enemy);", registration, StringComparison.Ordinal), fixture.DirectoryPath), DiagnosticCodes.PluginSourceError);
        Assert.Contains("Portable2D camera follow:", exception.Message, StringComparison.Ordinal);
        Assert.Contains(diagnostic, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_must_explicitly_implement_the_position_contract()
    {
        using var fixture = new CameraFollowFixture();
        var exception = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.GameBoy.CompileSource(
            CameraFollowFixture.SingleWorldSource.Replace("Enemy : ICameraTarget", "Enemy", StringComparison.Ordinal), fixture.DirectoryPath),
            DiagnosticCodes.GenericTypeArgument);
        Assert.Contains("ICameraTarget", exception.Message, StringComparison.Ordinal);
    }
}
