namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemInputTests
{
    // The input-response signals the scenario reads, besides its tick count.
    private static readonly string[] Signals = ["rightFrames", "aPresses", "aReleases", "aHeld", "bPresses", "otherDirectionFrames"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Input_response_sample_passes_the_shared_input_scenario(bool gameGear)
    {
        var path = TestRepository.Path("samples/input-response/input.rcs");
        var result = Compile(File.ReadAllText(path), Path.GetDirectoryName(path), gameGear);
        var variables = Addresses(result);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path("validation/scenarios/input-response.sms.json"));
        var adapter = new MasterSystemFunctionalRomAdapter(
            new MasterSystemFunctionalRomMachineFactory(variables["ticks"], Signals.ToDictionary(signal => signal, signal => variables[signal]), gameGear: gameGear),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact(gameGear ? "samples/input-response/input.gg" : "samples/input-response/input.sms", result.Rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
    }

    // The pad's buttons by the names the machine gives them: A is button 2 and B button 1; Start is the Game Gear's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Button_state_answers_each_button_alone_together_and_held_past_255_polls(bool gameGear)
    {
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            ButtonStateScenario.Program,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        var variables = result.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(result.Rom, gameGear);
        var names = new Dictionary<string, string> { ["a"] = "2", ["b"] = "1", ["start"] = "start", ["right"] = "right", ["left"] = "left", ["up"] = "up", ["down"] = "down" };
        var pad = new ButtonStatePad(
            gameGear ? ["a", "b", "start", "right", "left", "up", "down"] : ["a", "b", "right", "left", "up", "down"],
            held =>
            {
                machine.Held.Clear();
                machine.Held.UnionWith(held.Select(button => names[button]));
            },
            polls =>
            {
                for (var frame = 0; frame < 400 && machine.Peek(variables["polls"].Address) != polls; frame++)
                {
                    machine.RunFrame();
                }

                Assert.Equal(polls, machine.Peek(variables["polls"].Address));
            },
            name => machine.Peek(variables[name].Address) | (variables[name].Size == 2 ? machine.Peek((ushort)(variables[name].Address + 1)) << 8 : 0));

        ButtonStateScenario.Run(pad);

        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Pause_is_start_held_for_one_poll_beside_the_buttons_held()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  Video.Init();
                                  u8 starts = 0;
                                  u8 startPolls = 0;
                                  u8 bPolls = 0;
                                  u8 ticks = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      ticks = ticks + 1;
                                      Input.Poll();
                                      if (Input.WasPressed(Button.Start)) {
                                          starts = starts + 1;
                                      }

                                      if (Input.IsDown(Button.Start)) {
                                          startPolls = startPolls + 1;
                                      }

                                      if (Input.IsDown(Button.B)) {
                                          bPolls = bPolls + 1;
                                      }
                                  }
                              }
                              """;
        var result = Compile(source, null);
        var variables = Addresses(result);
        var machine = new MasterSystemTestMachine(result.Rom);
        machine.RunFrames(20);

        var ticksBefore = machine.Peek(variables["ticks"]);

        machine.Held.UnionWith(["pause", "1"]);
        machine.RunFrames(5);
        machine.Held.Clear();
        machine.RunFrames(5);

        Assert.Equal(1, machine.Peek(variables["starts"]));
        Assert.Equal(1, machine.Peek(variables["startPolls"]));
        // The poll that reads the Pause press still reads B, held through it.
        Assert.Equal(5, machine.Peek(variables["bPolls"]));
        // The NMI does not disturb the frame: one tick per frame while Pause is pressed.
        Assert.Equal(10, (byte)(machine.Peek(variables["ticks"]) - ticksBefore));
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Select_reads_as_never_held_and_warns()
    {
        // Every read of Select answers 0, whatever the pad holds, while A still reads; a read of Down, which the pad has,
        // gets no warning.
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  u8 selects = 0;
                                  u8 selectTicks = 0;
                                  u8 aHeld = 0;
                                  u8 downHeld = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Input.Poll();
                                      if (Input.IsDown(Button.Select) || Input.WasPressed(Button.Select) || Input.WasReleased(Button.Select)) {
                                          selects = selects + 1;
                                      }
                                      selectTicks = selectTicks + (u8)Input.HoldTicks(Button.Select);
                                      if (Input.IsDown(Button.A)) {
                                          aHeld = aHeld + 1;
                                      }
                                      if (Input.IsDown(Button.Down)) {
                                          downHeld = downHeld + 1;
                                      }
                                  }
                              }
                              """;

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = result.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var machine = new MasterSystemTestMachine(result.Rom);
        machine.RunFrames(10);
        machine.Held.UnionWith(["up", "left", "1", "2", "pause"]);
        machine.RunFrames(10);
        machine.Held.Clear();
        machine.RunFrames(10);

        // One warning for each of the four reads, in the order of the source.
        Assert.Equal(
            new[] { "IsDown", "WasPressed", "WasReleased", "HoldTicks" }.Select(read =>
                $"The target's pad has no Select button: Button.Select reads as never held, so what Input.{read} triggers cannot happen on this target."),
            result.Warnings.Select(warning => warning.Message));
        Assert.Equal(result.Warnings.Select(warning => warning.Location.Start).Order(), result.Warnings.Select(warning => warning.Location.Start));
        Assert.Equal(0, machine.Peek(variables["selects"]));
        Assert.Equal(0, machine.Peek(variables["selectTicks"]));
        Assert.InRange(machine.Peek(variables["aHeld"]), 8, 10);
        Assert.Equal(0, machine.Peek(variables["downHeld"]));
    }

    // A Select that reaches a read through the parameters of helpers, inline or not, as a parameter's default or as a value
    // of a conditional, warns at the call that passes it; one that reaches no read, and a button the pad has, do not.
    [Fact]
    public void Select_through_a_helper_warns_at_the_call_that_passes_it()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              inline bool Pressed(Button button) { return Input.WasPressed(button); }
                              bool Held(Button button) { return Input.IsDown(button); }
                              bool Twice(Button button) { return Held(button); }
                              u8 Same(Button button) { return 1; }
                              bool First(Button button, Button other) { return Input.IsDown(button); }
                              inline bool Menu(Button button = Button.Select) { return Input.WasPressed(button); }

                              void Main() {
                                  bool flag = true;
                                  u8 result = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Input.Poll();
                                      if (Pressed(Button.Select)) { result = 1; }
                                      if (Twice(Button.Select)) { result = 2; }
                                      if (Menu() || Menu(Button.A)) { result = 4; }
                                      if (Pressed(Button.A) || Held(Button.Down) || First(Button.A, Button.Select)) { result = 3; }
                                      result = result + Input.HoldTicks(flag ? Button.Start : Button.Select) + Same(Button.Select);
                                  }
                              }
                              """;

        var result = Compile(source, null);

        Assert.Equal(
            new[]
            {
                ("Pressed(Button.Select)", "WasPressed"),
                ("Twice(Button.Select)", "IsDown"),
                ("Menu()", "WasPressed"),
                ("Input.HoldTicks(flag ? Button.Start : Button.Select)", "HoldTicks"),
            }.Select(expected => (expected.Item1,
                $"The target's pad has no Select button: Button.Select reads as never held, so what Input.{expected.Item2} triggers cannot happen on this target.")),
            result.Warnings
                .OrderBy(warning => warning.Location.Start)
                .Select(warning => (source.Substring(warning.Location.Start, warning.Location.Length), warning.Message)));
    }

    // A helper that passes the button to itself is recursion, which the language rejects; the analyzer does not follow it forever.
    [Fact]
    public void Select_through_a_recursive_helper_is_rejected_as_recursion()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              bool Deep(Button button, u8 depth) { return depth == 0 ? Input.IsDown(button) : Deep(button, depth - 1); }

                              void Main() {
                                  u8 result = 0;
                                  while (true) {
                                      Input.Poll();
                                      if (Deep(Button.Select, 2)) { result = 1; }
                                  }
                              }
                              """;

        var failure = Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source, null));

        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.RecursiveFunction);
    }

    [Fact]
    public void Managed_audio_builds_with_select_never_held()
    {
        var directory = TestRepository.Path("samples/managed-audio");
        var path = Path.Combine(directory, "src", "main.rcs");
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(path),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Contains(result.Warnings, warning => warning.Message.StartsWith("The target's pad has no Select button", StringComparison.Ordinal));
    }

    private static MasterSystemCompileResult Compile(string source, string? baseDirectory, bool gameGear = false) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

    private static Dictionary<string, ushort> Addresses(MasterSystemCompileResult result) =>
        result.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
}
