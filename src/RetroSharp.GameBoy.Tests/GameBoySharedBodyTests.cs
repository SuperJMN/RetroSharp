namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.GameBoy;
using RetroSharp.Language.Frontend;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// The Game Boy emits once the functions the compiler's one decision shares (#3485), and its build report says what
/// was chosen for each function with two copies or more: one body, with what it saves, or a copy at each call, with
/// the reason, the SDK's among them.
/// </summary>
public sealed class GameBoySharedBodyTests
{
    // With a runtime argument the fold cannot collapse the chain. Visiting both copies of every
    // callee recursively would require more than 2^48 visits before the ROM could be emitted.
    [Fact]
    public void A_chain_of_value_helpers_calling_the_next_twice_compiles_with_a_runtime_argument()
    {
        var helpers = string.Concat(Enumerable.Range(1, 48).Select(i =>
            $"u8 Pick{i}(u8 value) {{ return Pick{i - 1}(value) | Pick{i - 1}(value); }} "));
        var source = $$"""
            u8 Pick0(u8 value) { return value; }
            {{helpers}}
            void Main() { u8 x = 0; x += 1; u8 picked = Pick48(x); }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        Assert.NotEmpty(build.Rom);
    }

    [Fact]
    public void Repeated_pad_reads_in_a_shared_body_observe_the_input_at_each_read()
    {
        const string source = """
            static class Samples { static u8 first; static u8 second; static u16 total; }
            struct Marker { u8 phase; }
            void Sample(ref Marker marker, u8 phase)
            {
                Samples.first = portable2d_pad_read();
                marker.phase = phase;
                Samples.second = portable2d_pad_read();
                Samples.total += Samples.first;
                Samples.total += Samples.second;
                Samples.total += phase;
                Samples.total += phase;
                Samples.total += phase;
                Samples.total += phase;
            }
            void Main()
            {
                Marker marker;
                Sample(ref marker, 1);
                Sample(ref marker, 2);
                u16 total = Samples.total;
                u8 done = 1;
                while (true) { }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        Assert.Contains(SharedBodies(build), body => body.GetProperty("function").GetString() == "Sample" && body.GetProperty("shared").GetBoolean());
        var cpu = new GameBoyTestCpu(build.Rom) { TraceIoReads = true };
        var phase = variables["marker.phase"];
        cpu.RunUntilWramEquals(phase, 1);
        cpu.Held.Add("a");
        cpu.RunUntilWramEquals(phase, 2);
        cpu.Held.Clear();
        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(14, cpu.Wram(variables["total"]));
        Assert.Equal(32, cpu.IoReads.Count(read => read.Register == 0xFF00));
        Assert.Equal(Enumerable.Repeat(new byte[] { 0x10, 0x20, 0x30 }, 4).SelectMany(row => row),
            cpu.IoWrites.Where(write => write.Register == 0xFF00).Select(write => write.Value));
    }

    [Fact]
    public void A_branch_observes_an_interrupt_write_after_a_store()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(LanguageFunctionTests.InterruptedRead);
        Assert.Contains(SharedBodies(build), body => body.GetProperty("shared").GetBoolean());
        var addresses = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(addresses["mailbox.signal"], 37);
        cpu.SetWram(addresses["mailbox.signal"], 42);
        cpu.RunUntilWramEquals(addresses["done"], 1);
        Assert.Equal(1, cpu.Wram(addresses["mailbox.seen"]));
    }

    [Fact]
    public void Statements_after_a_shared_return_take_no_cartridge_space()
    {
        var source = LanguageFunctionTests.SharedLoop;
        var withUnreachableStore = source.Replace("return;", "return; Tally.total += seed;");
        var original = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);
        var extra = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(withUnreachableStore);
        Assert.Equal(original.Rom, extra.Rom);
    }

    [Fact]
    public void A_shared_loop_compares_signed_and_unsigned_words_by_value()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(LanguageFunctionTests.SharedLoop);
        Assert.Contains(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Collect", "seed"));
        GameBoyCodegenRun.Run(build).AssertValues("total=133 last=-108 count=4");
    }

    [Fact]
    public void A_shared_function_extends_signed_table_entries_before_adding_them()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(LanguageFunctionTests.SignedTable);
        Assert.Contains(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Collect", "seed"));
        GameBoyCodegenRun.Run(build).AssertValues("total=2 pad=6");
    }

    [Fact]
    public void A_nested_default_reads_the_outer_argument_and_casts_keep_their_width()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(LanguageFunctionTests.NestedDefault);
        Assert.Contains(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Collect", "seed"));
        Assert.Contains(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Mix", "a"));
        GameBoyCodegenRun.Run(build).AssertValues("total=148 pad=180 converted=255");
    }

    // Statements that make a body large enough to be worth one copy and two calls.
    private const string Padding = """
            u8 pad = 1;
            pad += 2;
            pad += 3;
            pad += 4;
            pad += 5;

        """;

    [Fact]
    public void The_build_report_lists_a_shared_body_and_why_a_function_stays_expanded()
    {
        var source = "inline void Twice(u8 near) { Tally.bytes += near; }\n"
            + LanguageFunctionTests.TwoCallsOfOneFunction.Replace("u8 done = 1;", "Twice(1); Twice(2); u8 done = 1;");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        var choices = SharedBodies(build);

        var add = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "Add");
        Assert.True(add.GetProperty("shared").GetBoolean());
        Assert.Equal(2, add.GetProperty("copies").GetInt32());
        Assert.True(add.GetProperty("savedBytes").GetInt32() > 0);
        Assert.False(add.TryGetProperty("reason", out _));
        Assert.Contains(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Add", "far"));
        var twice = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "Twice");
        Assert.False(twice.GetProperty("shared").GetBoolean());
        Assert.Equal(SharedBodyChoice.Inline, twice.GetProperty("reason").GetString());
        Assert.DoesNotContain(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Twice", "near"));
    }

    // Each body is large enough, and its two calls are outside every loop, so only the SDK's reason keeps it expanded.
    [Theory]
    [InlineData("Sprite.Draw(Player, 16, 16, value, false, 0);", SdkSharedBodies.DrawsSprites)]
    [InlineData("Tilemap.Set((i16)value, 2, 1);", SdkSharedBodies.WritesTilemap)]
    public void A_function_the_sdk_cannot_share_stays_expanded_with_its_reason(string sdkCall, string reason)
    {
        var source = $$"""
            SpriteAsset Player = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.aseprite");
            void Work(u8 value)
            {
            {{Padding}}    {{sdkCall}}
            }
            void Main()
            {
                Video.Init();
                Work(2);
                Work(3);
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, FullStage1ValidationFixture.Directory);

        var work = Assert.Single(SharedBodies(build), choice => choice.GetProperty("function").GetString() == "Work");

        Assert.True(work.GetProperty("savedBytes").GetInt32() > 0, "Work no longer saves bytes as one body, so the test no longer shows the SDK's reason.");
        Assert.False(work.GetProperty("shared").GetBoolean());
        Assert.Equal(reason, work.GetProperty("reason").GetString());
    }

    // Keeping Draws expanded gives Mid its two copies, and keeping Mid expanded gives them to Deep, which draws: each
    // is found only once the one before it is expanded, and Inner, which draws nothing, is still shared.
    [Fact]
    public void A_function_that_draws_through_functions_shared_only_once_their_caller_is_expanded_stays_expanded()
    {
        var source = $$"""
            SpriteAsset Player = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.aseprite");
            void Inner(u8 value)
            {
            {{Padding}}}
            void Deep(u8 value)
            {
            {{Padding}}    Sprite.Draw(Player, 40, 40, value, false, 0);
            }
            void Mid(u8 value)
            {
            {{Padding}}    Deep(value);
            }
            void Draws(u8 value)
            {
            {{Padding}}    Inner(value);
                Mid(value);
            }
            void Main()
            {
                Video.Init();
                Draws(2);
                Draws(3);
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, FullStage1ValidationFixture.Directory);

        var choices = SharedBodies(build).ToDictionary(choice => choice.GetProperty("function").GetString()!);

        Assert.True(choices["Inner"].GetProperty("shared").GetBoolean());
        Assert.All(new[] { "Draws", "Mid", "Deep" }, name =>
            Assert.Equal(SdkSharedBodies.DrawsSprites, choices[name].GetProperty("reason").GetString()));
    }

    private const string Collecting = """
        enum TileKind { None, Coin }
        static class Bag { static u16 coins; }

        """;

    // The scene a Scene.Collect needs, of Scene.Map, as Main's first statements.
    private const string ShownScene = "Scene.Column(0, 0, 4); Scene.Map(1, 11, 2); ";

    // A parameter read from a shared body's slot is no constant, so a function whose parameter reaches an operand an
    // SDK operation reads at compile time is expanded at each call, where the argument is one (#3760): directly,
    // through a function it calls, for an operand the collector reads as a constant though its descriptor calls it
    // runtime, and when its two copies come from one written call inside a function expanded twice.
    public static TheoryData<string, string, string> FunctionsWithACompileTimeParameter => new()
    {
        {
            "a width Scene.Collect reads",
            "Bag.coins += Scene.Collect(x, y, w, 16, TileKind.Coin);",
            "Grab(x, y, 16); Grab(x, y, 8);"
        },
        {
            "a width handed on to a function that passes it to Scene.Collect",
            "Take(x, y, w); } void Take(i16 x, i16 y, u8 width) { Bag.coins += Scene.Collect(x, y, width, 16, TileKind.Coin);",
            "Grab(x, y, 16); Grab(x, y, 8);"
        },
        {
            "a box query's height",
            "if (Scene.AabbTiles(x, y, 16, w, CollisionFlag.Solid)) { Bag.coins += 1; }",
            "Grab(x, y, 16); Grab(x, y, 8);"
        },
        {
            "the height of the camera's band",
            "Camera.Init(32, 0, w);",
            "Grab(x, y, 16); Grab(x, y, 8);"
        },
        {
            "a width, in a function written with one call inside an inline function called twice",
            "Bag.coins += Scene.Collect(x, y, w, 16, TileKind.Coin); } inline void Sweep(i16 x, i16 y, u8 w) { Grab(x, y, w);",
            "Sweep(x, y, 16); Sweep(x, y, 8);"
        },
    };

    [Theory]
    [MemberData(nameof(FunctionsWithACompileTimeParameter))]
    public void A_function_whose_parameter_an_operation_reads_at_compile_time_is_expanded_with_each_calls_value(
        string operand,
        string work,
        string calls)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            $"{Collecting}void Grab(i16 x, i16 y, u8 w)\n{{\n{Padding}    {work}\n}}\nvoid Main() {{ {ShownScene}i16 x = 0; i16 y = 0; {calls} }}",
            null,
            null,
            null,
            null);

        var grab = Assert.Single(program.SharedBodies, choice => choice.Function == "Grab");
        Assert.True(grab.SavedBytes > 0, "Grab no longer saves bytes as one body, so the test no longer shows the SDK's reason.");
        Assert.True(grab.Reason == SdkSharedBodies.ReadsAtCompileTime(["w"]), $"'Grab' got '{grab.Reason}', though its parameter is {operand}.");
        Assert.DoesNotContain("Grab", program.SharedBodyPlan.Bodies.Select(body => body.Name));
        var operations = Portable2DGameBoyLowering.OperationsOf(program.MachineExtensions);
        Assert.Equal(
            [16, 8],
            operations.TileChangeProgram.InCallOrder().OfType<SdkCollectWorldTilesCall>().Select(collect => collect.Width)
              .Concat(operations.CollisionProgram.InCallOrder().OfType<SdkWorldAabbCall>().Select(box => box.Height))
              .Concat(operations.CameraProgram.InitsInCallOrder().Select(camera => camera.Height))
              .Where(size => size != 0));
    }

    [Fact]
    public void A_function_whose_parameters_an_operation_reads_at_run_time_shares_one_body()
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            $"{Collecting}void Grab(i16 x, i16 y)\n{{\n{Padding}    Bag.coins += Scene.Collect(x, y, 16, 16, TileKind.Coin);\n}}\nvoid Main() {{ {ShownScene}i16 x = 0; i16 y = 0; Grab(x, y); Grab(y, x); }}",
            null,
            null,
            null,
            null);

        Assert.Contains("Grab", program.SharedBodyPlan.Bodies.Select(body => body.Name));
    }

    [Fact]
    public void A_function_with_no_run_time_work_stays_expanded()
    {
        const string source = """
            void Idle(u8 value)
            {
                if (value == 1) { }
                if (value == 2) { }
                if (value == 3) { }
            }
            void Main()
            {
                u8 value = 1;
                Idle(value);
                Idle(value + 1);
                while (true) { }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        var idle = Assert.Single(SharedBodies(build), choice => choice.GetProperty("function").GetString() == "Idle");

        Assert.True(idle.GetProperty("savedBytes").GetInt32() > 0, "Idle no longer saves bytes as one body, so the test no longer shows the SDK's reason.");
        Assert.Equal(SdkSharedBodies.NoRuntimeWork, idle.GetProperty("reason").GetString());
    }

    // The scenarios every target runs to show that calls into one body keep their arguments apart do share a body
    // here; expanded at each call, they would show nothing of the slots.
    [Theory]
    [InlineData(LanguageFunctionTests.TwoCallsOfOneFunction, "Add")]
    [InlineData(LanguageFunctionTests.AnArgumentCallsTheSameFunction, "Put")]
    public void The_scenarios_that_keep_two_calls_arguments_apart_share_one_body(string source, string function)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, null, null, null, null);

        Assert.Contains(function, program.SharedBodyPlan.Bodies.Select(body => body.Name));
    }

    [Fact]
    public void The_build_report_names_a_function_as_its_author_spells_it()
    {
        var source = LanguageFunctionTests.TwoCallsOfOneFunction
            .Replace("void Add(", "static class Sums { static void Add(")
            .Replace("    Tally.calls++;\n}", "    Tally.calls++;\n} }")
            .Replace("Add(first", "Sums.Add(first");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        Assert.Contains(SharedBodies(build), choice => choice.GetProperty("function").GetString() == "Sums.Add" && choice.GetProperty("shared").GetBoolean());
    }

    // A banked program calls a shared body through a helper, so the decision is given what that costs a frame.
    [Fact]
    public void A_call_of_a_shared_body_is_priced_as_one_through_the_bank_helper()
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            "static class Tally { static u16 words; }\nvoid Add(u8 near) { Tally.words += near; }\nvoid Main() { while (true) { Add(1); Add(2); } }", null, null, null, null);

        Assert.Equal(2 * (50 + 4), Assert.Single(program.SharedBodies).CyclesAFrame);
    }

    // A method called on a static field of a class: the report names the storage as the program does.
    [Fact]
    public void The_build_report_names_the_storage_of_a_body_as_its_author_spells_it()
    {
        const string source = """
            struct Counter { u8 value; void Step() { value += 1; value += 3; value += 5; value += 7; } }
            static class Game { static Counter counter; }
            void Main() { Game.counter.Step(); Game.counter.Step(); u8 done = 1; while (true) { } }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        var step = Assert.Single(SharedBodies(build));

        Assert.True(step.GetProperty("shared").GetBoolean());
        Assert.Equal(["Game.counter"], step.GetProperty("storage").EnumerateArray().Select(path => path.GetString()));
    }

    // Each call of a method that draws owns the sprites it reserves, whatever variable it is called on.
    [Fact]
    public void A_method_that_draws_sprites_stays_expanded_on_the_variable_it_is_called_on()
    {
        var source = $$"""
            SpriteAsset Player = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.aseprite");
            struct Hero
            {
                u8 frame;
                void Show()
                {
            {{Padding}}        Sprite.Draw(Player, 16, 16, frame, false, 0);
                }
            }
            void Main()
            {
                Video.Init();
                Hero hero;
                hero.Show();
                hero.Show();
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, FullStage1ValidationFixture.Directory);

        var show = Assert.Single(SharedBodies(build), choice => choice.GetProperty("function").GetString() == "Show");

        Assert.Equal(["hero"], show.GetProperty("storage").EnumerateArray().Select(path => path.GetString()));
        Assert.False(show.GetProperty("shared").GetBoolean());
        Assert.Equal(SdkSharedBodies.DrawsSprites, show.GetProperty("reason").GetString());
    }

    [Fact]
    public void A_program_with_no_function_copied_twice_writes_no_section()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport("void Main() { while (true) { } }");
        using var report = JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));

        Assert.False(report.RootElement.TryGetProperty("sharedBodies", out _));
    }

    // Without inline in Portable2D (#3486), the target's inline intrinsic sizes make Camera.Present one shared body
    // on Game Boy while constant-button Input.Count stays expanded.
    [Fact]
    public void Camera_Present_is_one_shared_body_in_a_follow_game_and_Input_Count_stays_expanded()
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = File.ReadAllText(Path.Combine(directory, "main.rcs"));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var choices = SharedBodies(build);
        var present = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "__rs_follow_Camera.Present");
        Assert.True(present.GetProperty("shared").GetBoolean());
        Assert.True(present.GetProperty("bytes").GetInt32() >= 1500);
        Assert.True(present.GetProperty("savedBytes").GetInt32() >= 1500);

        var count = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "Input.Count");
        Assert.False(count.GetProperty("shared").GetBoolean());
    }

    // A helper that forwards to TextLine print parts writes the tilemap and stays expanded without needing inline (#3486).
    [Fact]
    public void A_text_line_print_helper_stays_expanded_without_inline()
    {
        var directory = TestRepository.Path("samples/hud");
        var source = File.ReadAllText(Path.Combine(directory, "hud.rcs"));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var choices = SharedBodies(build);
        var printParts = choices.Where(choice =>
            choice.GetProperty("function").GetString() is "HudLine.Unsigned" or "TextLine.Unsigned").ToList();
        Assert.Equal(2, printParts.Count);
        Assert.All(printParts, part =>
        {
            Assert.False(part.GetProperty("shared").GetBoolean());
            Assert.Equal(SdkSharedBodies.WritesTilemap, part.GetProperty("reason").GetString());
        });
    }

    private static List<JsonElement> SharedBodies(GameBoyRomBuildResult build)
    {
        using var report = JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));
        return report.RootElement.GetProperty("sharedBodies").EnumerateArray().Select(choice => choice.Clone()).ToList();
    }
}
