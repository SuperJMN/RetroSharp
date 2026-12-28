namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The Master System and the Game Gear emit once the functions the compiler's one decision shares (#3761), in a flat
/// ROM and in a banked one, where a call maps the body's bank and brings the caller's back.
/// </summary>
public sealed class MasterSystemSharedBodyTests
{
    // Where RAM mirrors the last bank written to the mapper's slot 2 register ($FFFF).
    private const ushort MapperBankMirror = 0xDFFF;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Sharing_a_hot_body_must_save_a_cartridge_size(bool gameGear, bool flat)
    {
        var source = $$"""
            static class Tally { static u8 total; }
            void Add() { {{string.Concat(Enumerable.Repeat("Tally.total += 1;", 8))}} }
            void Main()
            {
                u8 count = 0;
                u8 done = 0;
                while (true)
                {
                    Tally.total = 0;
                    {{string.Concat(Enumerable.Repeat("Add();", 24))}}
                    count = Tally.total;
                    done = 1;
                }
            }
            """;
        var profile = Profile(gameGear);
        var normal = MasterSystemCodegenRun.Compile(source, profile);
        var bytes = normal.CodeMap!.OwnerRuns.Max(run => run.Start + run.Length);
        var capacity = flat
            ? MasterSystemBankCrossing.MainInCodeBank with { UnbankedProgramBytes = bytes - 1 }
            : MasterSystemBankCrossing.SmallBanks;
        var expanded = MasterSystemBankCrossing.Compile(source.Replace("void Add", "inline void Add"), capacity: capacity, profile: profile);
        var compact = MasterSystemBankCrossing.Compile(source, capacity: capacity, profile: profile);

        Assert.False(Assert.Single(normal.SharedBodies).Shared);
        Assert.True(compact.Rom.Length < expanded.Rom.Length);
        Assert.Equal(flat, compact.CodeMap!.FirstCodeBank is null);
        AssertShared(compact, gameGear, "Add");
        MasterSystemCodegenRun.Run(compact, gameGear: gameGear).AssertValues("count=192");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_branch_observes_an_interrupt_write_after_a_store(bool gameGear)
    {
        var compiled = Compile(LanguageFunctionTests.InterruptedRead, gameGear);
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(compiled, Profile(gameGear)));
        Assert.Contains(report.RootElement.GetProperty("sharedBodies").EnumerateArray(), body => body.GetProperty("shared").GetBoolean());
        var addresses = compiled.UserVariables.ToDictionary(v => v.Name, v => (ushort)v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var signal = addresses["mailbox.signal"];
        machine.TraceWritesTo(signal);
        machine.OnTracedWrite = write =>
        {
            if (write.Value == 37)
            {
                machine.Poke(signal, 42);
            }
        };
        machine.RunFrames(12);
        Assert.Equal(1, machine.Peek(addresses["done"]));
        Assert.Equal(1, machine.Peek(addresses["mailbox.seen"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shared_loop_compares_signed_and_unsigned_words_by_value(bool gameGear)
    {
        var compiled = Compile(LanguageFunctionTests.SharedLoop, gameGear);
        AssertShared(compiled, gameGear, "Collect");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("total=133 last=-108 count=4");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shared_function_extends_signed_table_entries_before_adding_them(bool gameGear)
    {
        var compiled = Compile(LanguageFunctionTests.SignedTable, gameGear);
        AssertShared(compiled, gameGear, "Collect");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("total=2 pad=6");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_nested_default_reads_the_outer_argument_and_casts_keep_their_width(bool gameGear)
    {
        var compiled = Compile(LanguageFunctionTests.NestedDefault, gameGear);
        AssertShared(compiled, gameGear, "Collect");
        AssertShared(compiled, gameGear, "Mix");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("total=148 pad=180 converted=255");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_function_the_decision_shares_is_one_body_that_keeps_two_calls_arguments_apart(bool gameGear)
    {
        var compiled = Compile(LanguageFunctionTests.TwoCallsOfOneFunction, gameGear);

        AssertShared(compiled, gameGear, "Add");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("words=2900 bytes=19 calls=2");
    }

    // Main starts in the first code bank and runs on into the next ones, and the body follows it: each of the two
    // calls enters another bank than its own. While the body runs, and once Main goes on after a call, the bank the
    // mapper shows and the bank the flow records, which the fixed region's helpers map back, are the code's own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_banked_call_enters_the_body_in_its_bank_and_returns_to_the_callers(bool gameGear)
    {
        var filler = string.Concat(Enumerable.Repeat("    pad += 2;\n    pad -= 2;\n", 60));
        var source = LanguageFunctionTests.TwoCallsOfOneFunction
            .Replace("void Add(u16 far, u8 near, bool twice)\n{", "void Add(u16 far, u8 near, bool twice)\n{\n    u8 inBody = 1;")
            .Replace("Add(first, step, false);", "u8 pad = 0;\n    u8 back = 0;\n    Add(first, step, false);\n    back = 1;")
            .Replace("    u16 words = Tally.words;", "    back = 2;\n" + filler + "    u16 words = Tally.words;");
        var compiled = MasterSystemBankCrossing.Compile(source, capacity: MasterSystemBankCrossing.SmallBanks, profile: Profile(gameGear));

        MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
        AssertShared(compiled, gameGear, "Add");
        var callerBank = compiled.CodeMap!.FirstCodeBank!.Value;
        var bodyBank = compiled.CodeMap.Symbols().Single(symbol => symbol.Name == "user_fn_Add").Bank!.Value;
        Assert.True(bodyBank > callerBank, $"The body is in bank {bodyBank}, the bank Main's calls run in: the test no longer calls across banks.");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("words=2900 bytes=19 calls=2");

        var inBody = (ushort)compiled.UserVariables.Single(variable => variable.Name.EndsWith("inBody", StringComparison.Ordinal)).Address;
        var back = (ushort)compiled.UserVariables.Single(variable => variable.Name.EndsWith("back", StringComparison.Ordinal)).Address;
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var banks = new List<(bool InBody, int Mapped, int Recorded)>();
        machine.TraceWritesTo(inBody, back);
        machine.OnTracedWrite = write =>
        {
            // Boot clears RAM, and Main starts 'back' at 0: the program's own marks are not zero.
            if (write.Value != 0)
            {
                banks.Add((write.Address == inBody, machine.Peek(MapperBankMirror), machine.Peek(Layout.ProgramBank.Current)));
            }
        };
        machine.RunFrames(12);

        // The body's first run, Main's first statement after it, the body's second run and Main after it.
        Assert.Equal(
            [(true, bodyBank, bodyBank), (false, callerBank, callerBank), (true, bodyBank, bodyBank), (false, callerBank, callerBank)],
            banks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shared_caller_keeps_live_words_across_nested_banked_calls(bool gameGear)
    {
        var compiled = MasterSystemBankCrossing.Compile(LanguageFunctionTests.NestedBankCalls,
            capacity: MasterSystemBankCrossing.SmallBanks, profile: Profile(gameGear));
        var bodies = compiled.CodeMap!.Symbols().Where(symbol => symbol.Name is "user_fn_Collect" or "user_fn_Combine");
        Assert.Equal(2, bodies.Select(body => body.Bank).Distinct().Count());
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("total=864 pad=1440");
    }

    // A call inside an expression enters a body in another bank through the same helper, which takes A and HL
    // (#3819): the operand the expression holds while the call runs and the slots a call keeps across the call in
    // its own argument come back as they were, and each call reads its own result, a byte or a word.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_banked_call_inside_an_expression_keeps_the_expressions_operands_and_reads_its_result(bool gameGear)
    {
        var compiled = MasterSystemBankCrossing.Compile(
            LanguageFunctionTests.ValueCallsInsideExpressionsAcrossBanks,
            capacity: MasterSystemBankCrossing.SmallBanks,
            profile: Profile(gameGear));

        MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
        AssertShared(compiled, gameGear, "Mix");
        AssertShared(compiled, gameGear, "Wide");
        var callerBank = compiled.CodeMap!.FirstCodeBank!.Value;
        Assert.All(
            compiled.CodeMap.Symbols().Where(symbol => symbol.Name is "user_fn_Mix" or "user_fn_Wide"),
            body => Assert.True(body.Bank > callerBank, $"{body.Name} is in bank {body.Bank}, the bank Main's calls run in: the test no longer calls across banks."));
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("sum=59 nested=102 wide=7136");
    }

    // A jump inside a body that crosses banks is relaxed as one of Main's is: the first call jumps over the if, the
    // second runs through it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_jump_inside_a_shared_body_crosses_banks(bool gameGear)
    {
        var compiled = MasterSystemBankCrossing.Compile(
            LanguageFunctionTests.ASharedBodyWithAJumpAcrossBanks,
            capacity: MasterSystemBankCrossing.SmallBanks,
            profile: Profile(gameGear));

        MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
        AssertShared(compiled, gameGear, "Add");
        var symbols = compiled.CodeMap!.Symbols().ToList();
        var body = symbols.Single(symbol => symbol.Name == "user_fn_Add").Bank;
        Assert.True(
            symbols.Any(symbol => symbol.Name.StartsWith("if_false", StringComparison.Ordinal) && symbol.Bank > body),
            "The body's if ends in the bank it starts in: the test no longer jumps across banks inside a body.");
        MasterSystemCodegenRun.Run(compiled, gameGear: gameGear).AssertValues("words=2900 calls=2");
    }

    // The body's SDK operations are collected once, in its own stream, which the body consumes and each call accounts for.
    [Fact]
    public void A_shared_body_with_an_sdk_operation_builds_and_runs()
    {
        const string source = """
            static class Tally { static u8 frames; }
            void Step(u8 by)
            {
                Video.WaitVBlank();
                Tally.frames += by;
                Video.WaitVBlank();
                Tally.frames += by;
                Tally.frames += by;
            }
            void Main()
            {
                Video.Init();
                u8 one = 1;
                Step(one);
                Step(one + 1);
                u8 frames = Tally.frames;
                u8 done = 1;
                while (true) { }
            }
            """;
        var compiled = Compile(source, gameGear: false);

        AssertShared(compiled, gameGear: false, "Step");
        MasterSystemCodegenRun.Run(compiled).AssertValues("frames=9");
    }

    // What the build plans from the program's operations, here the scene's flags a query reads, it plans from a
    // shared body's too: the only query of this program is in one.
    [Fact]
    public void An_operation_only_a_shared_body_holds_gets_what_the_build_plans_for_it()
    {
        var world = string.Concat(Enumerable.Range(0, 6).Select(column =>
            $"    Scene.Column({column}, 1, 2, 3, 4);\n    Scene.Flags({column}, 0, 0, 0, {(column == 5 ? 1 : 0)});\n"));
        var source = $$"""
            static class Tally { static u8 hits; static u8 probes; }
            void Probe(i16 x)
            {
                if (Scene.AabbTiles(x, 24, 8, 8, 1) != 0) { Tally.hits++; }
                Tally.probes++;
                Tally.probes++;
                Tally.probes++;
                Tally.probes -= 2;
            }
            void Main()
            {
                Video.Init();
            {{world}}
                Scene.Map(32, 0, 4);
                i16 at = 40;
                Probe(at);
                Probe(at + 8);
                u8 hits = Tally.hits;
                u8 probes = Tally.probes;
                u8 done = 1;
                while (true) { }
            }
            """;
        var compiled = Compile(source, gameGear: false);

        AssertShared(compiled, gameGear: false, "Probe");
        MasterSystemCodegenRun.Run(compiled).AssertValues("hits=1 probes=2");
    }

    [Fact]
    public void The_build_report_names_a_function_as_its_author_spells_it()
    {
        var source = LanguageFunctionTests.TwoCallsOfOneFunction
            .Replace("void Add(", "static class Sums { static void Add(")
            .Replace("    Tally.calls++;\n}", "    Tally.calls++;\n} }")
            .Replace("Add(first", "Sums.Add(first");

        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(Compile(source, gameGear: false), MasterSystemProfile.MasterSystem));

        Assert.Contains(
            report.RootElement.GetProperty("sharedBodies").EnumerateArray(),
            choice => choice.GetProperty("function").GetString() == "Sums.Add" && choice.GetProperty("shared").GetBoolean());
    }

    [Fact]
    public void A_program_with_no_function_copied_twice_writes_no_section()
    {
        var compiled = Compile("void Main() { while (true) { } }", gameGear: false);
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(compiled, MasterSystemProfile.MasterSystem));

        Assert.False(report.RootElement.TryGetProperty("sharedBodies", out _));
    }

    private static MasterSystemProfile Profile(bool gameGear) => gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    // A call goes through the bank helper, so the decision is given what that costs a frame.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_call_of_a_shared_body_is_priced_as_one_through_the_bank_helper(bool gameGear)
    {
        var compiled = Compile(
            "static class Tally { static u16 words; }\nvoid Add(u8 near) { Tally.words += near; }\nvoid Main() { while (true) { Add(1); Add(2); } }", gameGear);

        Assert.Equal(2 * (50 + 4), Assert.Single(compiled.SharedBodies).CyclesAFrame);
    }

    private static MasterSystemCompileResult Compile(string source, bool gameGear) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: Profile(gameGear));

    // The build report says the function has one shared body.
    private static void AssertShared(MasterSystemCompileResult compiled, bool gameGear, string function)
    {
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(compiled, Profile(gameGear)));
        var choice = Assert.Single(
            report.RootElement.GetProperty("sharedBodies").EnumerateArray(),
            choice => choice.GetProperty("function").GetString() == function);
        Assert.True(choice.GetProperty("shared").GetBoolean());
        Assert.Single(compiled.CodeMap!.Symbols(), symbol => symbol.Name == $"user_fn_{function}");
    }
}
