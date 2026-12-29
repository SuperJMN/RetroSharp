namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

/// <summary>
/// How a program reaches the SDK, the same on every target: a program reads
/// <c>RetroSharp.Portable2D</c> only from an import or from the project's manifest, an unknown import is an
/// error, SDK calls bind as static or receiver calls whatever a local is named, an input predicate
/// lowers as its explicit check against 0, and the retired snake-case builtins and the SDK's own
/// merged helpers are rejected as user source.
/// </summary>
public abstract class SdkImportAndCallTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void A_program_without_imports_compiles_without_the_sdk() =>
        Assert.NotEmpty(Target.Compile("void Main() { }"));

    [Fact]
    public void Sdk_calls_require_the_portable2d_import()
    {
        const string source = "void Main() { Video.WaitVBlank(); }";
        var exception = DiagnosticAssert.Throws(
            () => Target.CompileWithoutSdkPlugins(source, SdkLibraryRegistry.Default, []),
            DiagnosticCodes.UndeclaredVariable, source, "Video");

        Assert.Equal("Use of undeclared name 'Video' in 'Main'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it.", exception.Message);
    }

    // An explicit registry drops the test host's manifest import, so the source import is the only path.
    [Fact]
    public void A_source_import_brings_in_the_portable2d_sdk() =>
        Assert.NotEmpty(Target.Compile("import RetroSharp.Portable2D; void Main() { Video.WaitVBlank(); }", libraries: Portable2DTestLibrary.Registry));

    // The test host declares RetroSharp.Portable2D as the project's manifest import.
    [Fact]
    public void A_manifest_import_brings_in_the_portable2d_sdk() =>
        Assert.NotEmpty(Target.Compile("void Main() { Video.WaitVBlank(); }"));

    [Fact]
    public void Rejects_unknown_imports()
    {
        const string source = "\n  import RetroSharp.Experimental; void Main() { }";
        var exception = DiagnosticAssert.Throws(() => Target.Compile(source),
            DiagnosticCodes.SdkUnknownImport, source, "import RetroSharp.Experimental;");

        Assert.Contains("Unknown import 'RetroSharp.Experimental'.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compiles_receiver_method_calls_inside_nested_blocks_and_sdk_name_shadows()
    {
        const string source = """
                              struct Actor { u8 x; }

                              inline void Move(this Actor actor, u8 dx) {
                                  actor.x += dx;
                              }

                              void Main() {
                                  Video.Init();
                                  Actor video;
                                  if (true) {
                                      Move(video, 2);
                                  }
                              }
                              """;

        Assert.Equal(Target.Compile(source), Target.Compile(source.Replace("Move(video, 2);", "video.Move(2);", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("video_wait_vblank();", "video_wait_vblank")]
    [InlineData("input_poll();", "input_poll")]
    [InlineData("audio_update();", "audio_update")]
    [InlineData("i16 down = button_down(Button.A);", "button_down")]
    [InlineData("i16 pressed = button_just_pressed(Button.A);", "button_just_pressed")]
    [InlineData("i16 released = button_just_released(Button.A);", "button_just_released")]
    [InlineData("i16 ticks = button_hold_ticks(Button.A);", "button_hold_ticks")]
    [InlineData("if (button_pressed(a) != 0) { }", "button_pressed")]
    public void Direct_legacy_sdk_builtins_are_rejected(string statement, string legacyName)
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile("void Main() { " + statement + " }"), DiagnosticCodes.UndeclaredCall);
        Assert.Contains(legacyName, exception.Message, StringComparison.Ordinal);
    }
}
