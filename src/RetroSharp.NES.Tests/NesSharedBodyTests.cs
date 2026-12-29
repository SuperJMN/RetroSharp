namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The NES emits once the functions the compiler's one decision shares (#3485, #3762): each call writes its arguments
/// to the parameters' slots and enters the body, wherever the call sits, and the build report says what was chosen.
/// </summary>
public sealed class NesSharedBodyTests
{
    // The scenarios every target runs to show that calls into one body keep their arguments apart do share a body
    // here; expanded at each call, they would show nothing of the slots.
    [Theory]
    [InlineData(LanguageFunctionTests.TwoCallsOfOneFunction, "Add")]
    [InlineData(LanguageFunctionTests.AnArgumentCallsTheSameFunction, "Put")]
    public void The_scenarios_that_keep_two_calls_arguments_apart_share_one_body(string source, string function)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        var body = Assert.Single(build.Report.SharedUserBodies, body => body.Function == function);
        Assert.Equal(2, body.CallSites);
        Assert.Equal(1, Assert.Single(build.Report.UserFunctionCalls.Functions, calls => calls.Name == function).EmittedCopies);
    }

    [Fact]
    public void Moving_shared_slots_to_user_storage_can_fill_both_regions_exactly()
    {
        var source = LanguageFunctionTests.TwoCallsOfOneFunction
            .Replace("u16 first = 300;", "u8 extra[184]; extra[0] = 17; extra[183] = 23; u16 first = 300;")
            .Replace("u8 done = 1;", "{ u8 pad[233]; pad[0] = step; pad[232] = step; } u8 done = 1;");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        Assert.Single(build.Report.SharedUserBodies, body => body.Function == "Add");
        Assert.Equal(build.Report.UserLocalsRange.Length, build.Report.UserLocalBytes);
        Assert.Equal(build.Report.UserStorageRange.Length, build.Report.UserStorageBytes);
        NesCodegenRun.Run(build).AssertValues("words=2900 bytes=19 calls=2");
    }

    [Fact]
    public void The_build_report_lists_a_shared_body_with_its_slots_and_why_a_function_stays_expanded()
    {
        var source = "inline void Twice(u8 near) { Tally.bytes += near; }\n"
            + LanguageFunctionTests.TwoCallsOfOneFunction.Replace("u8 done = 1;", "Twice(1); Twice(2); u8 done = 1;");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        var choices = SharedBodies(build);

        var add = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "Add");
        Assert.True(add.GetProperty("shared").GetBoolean());
        Assert.Equal(2, add.GetProperty("copies").GetInt32());
        Assert.False(add.TryGetProperty("reason", out _));
        Assert.Equal(
            ["u16:2", "u8:1", "bool:1"],
            new[] { "far", "near", "twice" }.Select(parameter => Assert.Single(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Add", parameter))).Select(slot => $"{slot.Type}:{slot.Size}"));
        var twice = Assert.Single(choices, choice => choice.GetProperty("function").GetString() == "Twice");
        Assert.False(twice.GetProperty("shared").GetBoolean());
        Assert.Equal(SharedBodyChoice.Inline, twice.GetProperty("reason").GetString());
        Assert.DoesNotContain(build.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("Twice", "near"));
    }

    // A shared body that outgrows fixed PRG promotes to code-banked R6 and stays shared across R6 banks
    // without collapsing into inline expansion (#4573).
    [Fact]
    public void A_function_whose_body_does_not_fit_fixed_prg_stays_shared_in_r6_banks()
    {
        var steps = Enumerable.Range(0, 1500).ToList();
        var source = $$"""
            struct Game
            {
                u16 total;
                void Big()
                {
            {{string.Concat(steps.Select(step => $"        total += {(step % 200) + 2};\n        total -= {(step % 100) + 1};\n"))}}
                }
            }
            void Main()
            {
                Game game;
                game.Big();
                game.Big();
                u16 total = game.total;
                u8 done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        NesBankCrossing.AssertCodeBanked(build);
        var big = Assert.Single(SharedBodies(build));
        Assert.True(big.GetProperty("shared").GetBoolean());
        var body = Assert.Single(build.Report.SharedUserBodies, entry => entry.Function == "Big@game");
        Assert.Equal(2, body.CallSites);
        Assert.Equal(NesPrgResidence.ProgramR6, build.Report.CodeSymbols[body.Label].Residence);
        Assert.True(body.PhysicalBanks.Count > 1, "Big should span multiple R6 banks.");
        NesCodegenRun.Run(build).AssertValues($"total={(ushort)(2 * steps.Sum(step => (step % 200) + 2 - ((step % 100) + 1)))}");
    }

    // The scratch of the first multiply is storage every later multiply uses, so inside a shared body it goes above
    // every byte used so far, not beside the body's locals: the reserve is checked there. Main's block fills the
    // reserve, so the program does not fit, shared or expanded, and says so instead of writing past the reserve.
    [Fact]
    public void Scratch_a_shared_body_allocates_for_the_program_is_checked_where_it_goes()
    {
        const string source = """
            struct Counter
            {
                u16 total;
                u8 calls;
                void Scale(u8 by)
                {
                    u8 local = by;
                    total += local * by;
                    total += 1; total -= 1; total += 2; total -= 2; total += 3; total -= 3; calls++;
                }
            }
            void Main()
            {
                Counter c;
                u8 step = 3;
                u16 total = 0;
                u8 done = 0;
                c.Scale(step);
                c.Scale(step + 1);
                {
                    u8 fill[238];
                    fill[0] = step;
                    fill[237] = step;
                }
                total = c.total;
                done = 1;
                while (true) { }
            }
            """;

        var full = Assert.Throws<RetroSharp.Sdk.CompilerModel.CapacityExceededException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source));

        Assert.NotNull(full.UserStorage);
    }

    // A fixed-program build reaches shared bodies in fixed PRG/pinned R7 by plain JSR, whereas a code-banked build
    // replans at the far-call veneer cost so hot-loop helpers are priced honestly without changing fixed-program ROMs.
    [Fact]
    public void A_call_of_a_shared_body_is_priced_as_a_plain_call_on_fixed_builds_and_as_a_far_call_on_code_banked_builds()
    {
        const string source = "static class Tally { static u16 words; }\nvoid Add(u8 near) { Tally.words += near; }\nvoid Main() { while (true) { Add(1); Add(2); } }";

        var fixedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var bankedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg);

        NesBankCrossing.AssertCodeBanked(bankedBuild);
        var fixedCycles = Assert.Single(SharedBodies(fixedBuild)).GetProperty("cyclesAFrame").GetInt32();
        var bankedCycles = Assert.Single(SharedBodies(bankedBuild)).GetProperty("cyclesAFrame").GetInt32();
        Assert.Equal(2 * (LanguageFrontend.PlainCallCycles + 4), fixedCycles);
        Assert.True(bankedCycles > fixedCycles, $"Expected code-banked call pricing ({bankedCycles}) > fixed ({fixedCycles}).");
        Assert.Equal(2 * (NesPrgLinker.FarCallCycles + 4), bankedCycles);
    }

    [Fact]
    public void A_program_with_no_function_copied_twice_writes_no_section()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport("void Main() { while (true) { } }");
        using var report = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));

        Assert.False(report.RootElement.TryGetProperty("sharedBodies", out _));
    }

    // The frame's code calls the body twice a frame, with arguments computed there.
    [Fact]
    public void A_function_the_frame_reaches_is_one_body_and_each_frames_calls_are_counted()
    {
        // Large enough for one body to pay for two calls in every frame.
        var source = $$"""
            static class Tally { static u16 words; static u8 frames; }
            void Add(u16 far, u8 near)
            {
                Tally.words += far;
                Tally.words += near;
            {{string.Concat(Enumerable.Repeat("    Tally.words += far;\n    Tally.words -= far;\n", 10))}}
            }
            void Main()
            {
                Video.Init();
                u8 seed = 3;
                u16 wide = 300;
                while (true)
                {
                    Video.WaitVBlank();
                    if (Tally.frames < 2)
                    {
                        Add(wide + 1000, seed);
                        Add(wide, seed + 1);
                        Tally.frames++;
                        seed++;
                        wide++;
                    }
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var calls = Assert.Single(build.Report.UserFunctionCalls.Functions, function => function.Name == "Add");
        var words = Assert.Single(build.Report.UserVariables, variable => variable.Name == "Tally::words").Address;
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(6);

        Assert.Equal(NesUserFunctionPhase.Hot, calls.Phase);
        Assert.Equal(1, calls.EmittedCopies);
        Assert.Equal(2, calls.CallsPerFrame);
        // (1300 + 3) + (300 + 4), then (1301 + 4) + (301 + 5).
        Assert.Equal(3218, cpu.Ram(words) | (cpu.Ram((ushort)(words + 1)) << 8));
        Assert.Equal(1, cpu.ResetCount);
    }

    // The body's wait is an SDK operation, read from the body's own stream: each call waits the frames it was given,
    // as a copy at each call does.
    [Fact]
    public void A_shared_body_runs_its_sdk_operations_at_each_call_with_that_calls_arguments()
    {
        const string source = """
            static class Tally { static u8 pauses; }
            INLINE void Pause(u8 frames)
            {
                for (u8 passed = 0; passed < frames; passed++)
                {
                    Video.WaitVBlank();
                }
                Tally.pauses++;
            }
            void Main()
            {
                Video.Init();
                u8 short = 10;
                Pause(short);
                Pause(short + 40);
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var shared = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source.Replace("INLINE ", string.Empty));
        var expanded = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source.Replace("INLINE", "inline"));

        Assert.Contains(shared.Report.SharedUserBodies, body => body.Function == "Pause");
        var frames = PauseFrames(shared);
        Assert.Equal(PauseFrames(expanded), frames);
        Assert.Equal(50, frames.Second - frames.First);
    }

    // The frames after which the program has ended its first pause and its second.
    private static (int First, int Second) PauseFrames(NesRomBuildResult build)
    {
        var pauses = Assert.Single(build.Report.UserVariables, variable => variable.Name == "Tally::pauses").Address;
        var cpu = new NesTestCpu(build.Rom);
        var ended = new List<int>();
        for (var frame = 1; frame <= 200 && ended.Count < 2; frame++)
        {
            cpu.RunFrames(frame);
            if (cpu.Ram(pauses) > ended.Count)
            {
                ended.Add(frame);
            }
        }

        Assert.Equal(1, cpu.ResetCount);
        return (ended.ElementAtOrDefault(0), ended.ElementAtOrDefault(1));
    }

    // An SDK operation of the body names a parameter, also one the body has written, as the screen's palette writes do:
    // it reads the parameter's slot, which holds what this call gave.
    [Fact]
    public void An_sdk_operation_of_a_shared_body_reads_the_parameter_each_call_gave()
    {
        const string source = """
            void Keep(u8 color)
            {
                if (color == 0) { color = 1; }
                portable2d_palette_write(1, color);
            }
            void Main()
            {
                Video.Init();
                u8 none = 0;
                Keep(none);
                Video.WaitVBlank();
                u8 first = 1;
                Keep(none + 2);
                Video.WaitVBlank();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, null, null, [Portable2DTestLibrary.Import], null);
        var cpu = new NesTestCpu(build.Rom);
        ushort Address(string name) => (ushort)build.Report.UserVariables.Single(variable => variable.Name == name).Address;

        Assert.Contains(build.Report.SharedUserBodies, body => body.Function == "Keep");
        cpu.RunUntilRamEquals(Address("first"), 1);
        Assert.Equal(1, cpu.PpuVram(0x3F01));
        cpu.RunUntilRamEquals(Address("done"), 1);
        Assert.Equal(2, cpu.PpuVram(0x3F01));
    }

    // In code-banked builds, shared user bodies live in switchable R6 banks; calls from different program banks
    // reach the one R6 body through cross-bank call veneers and return to each caller's bank (#4573).
    [Fact]
    public void Calls_from_two_program_banks_reach_one_r6_shared_body()
    {
        var source = LanguageFunctionTests.TwoCallsOfOneFunction.Replace(
            "Add(first + 1000, step + 2, true);",
            string.Concat(Enumerable.Repeat("step += 1; step -= 1; ", 40)) + "Add(first + 1000, step + 2, true);");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg with { R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes });
        NesBankCrossing.AssertCodeBanked(build);
        NesBankCrossing.AssertProgramBanks(build, banks: 2);

        var body = Assert.Single(build.Report.SharedUserBodies, body => body.Function == "Add");
        var symbol = build.Report.CodeSymbols[body.Label];
        Assert.Equal(NesPrgResidence.ProgramR6, symbol.Residence);
        Assert.NotNull(symbol.Location.PhysicalBank);
        NesCodegenRun.Run(build).AssertValues("words=2900 bytes=19 calls=2");
    }

    // Nested cross-bank shared calls (caller -> Outer -> Inner) across distinct R6 banks preserve every caller's
    // R6 bank and RAM shadow on every return.
    [Fact]
    public void Nested_cross_bank_shared_body_calls_restore_every_callers_r6_bank()
    {
        const string source = """
            static class State { static u16 total; static u8 calls; }
            void Inner(u8 delta)
            {
                State.total += delta;
                State.total += 1; State.total -= 1;
                State.total += 2; State.total -= 2;
                State.total += 3; State.total -= 3;
                State.calls++;
            }
            void Outer(u8 seed)
            {
                Inner(seed);
                State.total += 10;
                Inner(seed + 5);
                State.total += 4; State.total -= 4;
                State.total += 5; State.total -= 5;
            }
            void Main()
            {
                u8 baseVal = 3;
                Outer(baseVal);
                baseVal += 1; baseVal -= 1;
                baseVal += 2; baseVal -= 2;
                baseVal += 3; baseVal -= 3;
                baseVal += 4; baseVal -= 4;
                baseVal += 5; baseVal -= 5;
                Outer(baseVal + 7);
                u16 total = State.total;
                u8 calls = State.calls;
                u8 done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg with { R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes });
        NesBankCrossing.AssertCodeBanked(build);
        NesBankCrossing.AssertProgramBanks(build, banks: 3);

        var outer = Assert.Single(build.Report.SharedUserBodies, entry => entry.Function == "Outer");
        var inner = Assert.Single(build.Report.SharedUserBodies, entry => entry.Function == "Inner");
        var outerBank = build.Report.CodeSymbols[outer.Label].Location.PhysicalBank;
        var innerBank = build.Report.CodeSymbols[inner.Label].Location.PhysicalBank;
        Assert.NotNull(outerBank);
        Assert.NotNull(innerBank);
        Assert.NotEqual(outerBank, innerBank);

        // Outer(3) = (3 + 10 + 8) = 21; Outer(10) = (10 + 10 + 15) = 35; total = 56, calls = 4.
        NesCodegenRun.Run(build).AssertValues("total=56 calls=4");
    }

    // A shared body running in a switchable R6 bank calls a fixed/pinned-R7 WorldPack lookup (which switches R6 to
    // the scene's data bank and restores Mmc3R6Shadow) while taking an NMI in the body's bank: both the lookup and
    // the cross-bank return restore every bank accurately.
    [Fact]
    public void Cross_bank_shared_body_calling_worldpack_lookup_and_taking_nmi_restores_r6_banks()
    {
        var pack = NesWorldPackReaderTests.CreateGridFixture(chunkColumns: 1, chunkRows: 2, lastWidth: 6, solids: [(Chunk: 0, Cell: 0)]);
        var width = pack.Pack.Descriptor.HardwareWidth;
        var rows = pack.Pack.Descriptor.HardwareHeight;
        var source = $$"""
            static class Probe { static u8 hits; }
            void Check(i16 x, i16 y)
            {
                if (Scene.AabbTiles(x, y, 8, 8, 1))
                {
                    Probe.hits += 1;
                }
                Probe.hits += 2;
                Probe.hits -= 2;
                Probe.hits += 3;
                Probe.hits -= 3;
            }
            void Main()
            {
                Video.Init();
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, rows))}});
                Scene.Flags(0, 1, {{string.Join(", ", Enumerable.Repeat(0, rows - 1))}});
                Scene.Map({{width}}, 0, {{rows}});
                Camera.Init({{width}}, 0, 30);
                Check(0, 0);
                u8 pad = 0;
                {{string.Concat(Enumerable.Repeat("pad += 1; pad -= 1; ", 30))}}
                Check(0, 64);
                Check(0, 0);
                u8 hits = Probe.hits;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Camera.Apply(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg with { R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes });
        NesBankCrossing.AssertCodeBanked(build);
        var checkBody = Assert.Single(build.Report.SharedUserBodies, entry => entry.Function == "Check");
        var checkBank = Assert.IsType<int>(build.Report.CodeSymbols[checkBody.Label].Location.PhysicalBank);
        Assert.Contains(build.Report.Segments, segment => segment.Owner == "worldpack:default");

        var hitsAddr = Assert.Single(build.Report.UserVariables, variable => variable.Name == "hits").Address;
        var doneAddr = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done").Address;
        var cpu = new NesTestCpu(build.Rom);
        cpu.InjectNmiAfterSelecting(checked((byte)checkBank));
        var r6Diverged = false;
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter is >= 0x8000 and <= 0x9FFF)
            {
                r6Diverged |= cpu.CurrentR6Bank != cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
            }
        };

        for (var frame = 0; frame < 30 && cpu.Ram(doneAddr) != 1; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.Equal(1, cpu.Ram(doneAddr));
        Assert.Equal(2, cpu.Ram(hitsAddr));
        Assert.False(r6Diverged, "Hardware R6 diverged from Mmc3R6Shadow during cross-bank shared body / WorldPack execution.");
        Assert.True(cpu.NmiCount >= 1);
        Assert.Equal(1, cpu.ResetCount);
    }

    // A receiver and a ref parameter are the variable the calls name (#1479): one body for it, and the values hold.
    [Theory]
    [InlineData("struct Counter { u8 value; void Step() { value += 1; value += 3; value += 5; value += 7; } }", "counter.Step();")]
    [InlineData("struct Counter { u8 value; } void Step(ref Counter counter) { counter.value += 1; counter.value += 3; counter.value += 5; counter.value += 7; }", "Step(ref counter);")]
    public void A_function_with_a_receiver_or_a_ref_parameter_is_one_body_for_the_variable_its_calls_name(string declarations, string call)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            $"{declarations}\nvoid Main() {{ Counter counter; {call} {call} u8 value = counter.value; u8 done = 1; while (true) {{ }} }}");

        var body = Assert.Single(build.Report.SharedUserBodies);
        Assert.EndsWith("Step@counter", body.Function, StringComparison.Ordinal);
        Assert.Equal(2, body.CallSites);
        Assert.Equal(["counter"], Assert.Single(SharedBodies(build)).GetProperty("storage").EnumerateArray().Select(path => path.GetString()));
        NesCodegenRun.Run(build).AssertValues("value=32");
    }

    // A non-inline wrapper holding the frame loop (such as Game.Run without inline) is expanded in Main when called
    // once, so the phase analyzer still splits Main into cold init and hot frame phases.
    [Fact]
    public void A_non_inline_frame_loop_helper_still_splits_main_into_init_and_frame_phases()
    {
        const string source = """
            static class Tally { static u8 started; static u8 ticks; }
            void InitWork() { Tally.started += 1; Tally.started += 2; Tally.started += 3; }
            void FrameWork() { Tally.ticks += 1; Tally.ticks += 2; Tally.ticks += 3; }
            void RunLoop()
            {
                InitWork();
                while (true)
                {
                    Video.WaitVBlank();
                    FrameWork();
                }
            }
            void Main()
            {
                Video.Init();
                RunLoop();
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        Assert.Equal(NesUserFunctionPhase.Cold, Assert.Single(build.Report.UserFunctionCalls.Functions, function => function.Name == "InitWork").Phase);
        Assert.Equal(NesUserFunctionPhase.Hot, Assert.Single(build.Report.UserFunctionCalls.Functions, function => function.Name == "FrameWork").Phase);
    }

    private static List<JsonElement> SharedBodies(NesRomBuildResult build)
    {
        using var report = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        return report.RootElement.GetProperty("sharedBodies").EnumerateArray().Select(choice => choice.Clone()).ToList();
    }
}
