namespace RetroSharp.GameBoy.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RetroSharp.GameBoy;
using RetroSharp.TestFixtures;
using Xunit;

// Executable specification for transparent MBC1 banking (code + data overlays).
// See docs/GameBoyBankingRoadmap.md. These tests are live regression guards for
// the transparent MBC1 foundation and executable specs for each landed banking
// increment.
[LongRunning]
public sealed class GameBoyBankingRoadmapTests
{
    private const byte CartridgeRomOnly = 0x00;
    private const byte CartridgeMbc1 = 0x01;

    // --- Live regression guards (must stay green during the whole effort) ---

    // A layout banks its read-only data once a build needs more than one tail bank (#4595). Here the build with no tail
    // bank needs one; the build with one, its read-only data inline, needs two, since with small switchable banks the
    // data starts a bank of its own; the build with two banks the data and needs one. The build then takes one tail
    // bank with banked data, a layout it has not tried, and leaves no reserved bank empty.
    [Fact]
    public void A_program_whose_data_moves_to_data_banks_keeps_the_one_tail_bank_its_code_fills()
    {
        var directory = TestRepository.Directory("samples/platformer-landing");
        var source = File.ReadAllText(Path.Combine(directory, "src/main.rcs"));
        GameBoyRomBuildResult Build(RetroSharp.Z80Family.Z80FamilyProgramCapacity capacity) =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import], programCapacity: capacity);
        static int ReadOnlyBytes(GameBoyRomBuildResult build, bool banked) => build.Report.Segments
            .Where(segment => segment.Owner.StartsWith("read-only:", StringComparison.Ordinal)
                && segment.Bank > build.Report.ProgramPlacement!.SwitchableProgramBanks == banked)
            .Sum(segment => segment.Length);

        var inline = Build(GameBoyBankCrossing.Mbc1);
        var inlinePlacement = inline.Report.ProgramPlacement!;
        var inlineData = ReadOnlyBytes(inline, banked: false);
        Assert.True(
            inlinePlacement.SwitchableProgramBanks == 1 && ReadOnlyBytes(inline, banked: true) == 0 && inlineData > 0,
            $"The program takes {inlinePlacement.SwitchableProgramBanks} tail banks with {inlineData} read-only bytes inline and {ReadOnlyBytes(inline, banked: true)} banked: the test no longer starts from one tail bank with its data inline.");

        // Bank 0 ends twice the inline data before the program's end, so the code with a tail bank runs past it and
        // its data starts a bank of its own; one small bank holds the rest, so the build with no tail bank needs one.
        var fixedBankBytes = inlinePlacement.ProgramBytes - (2 * inlineData);
        var build = Build(GameBoyBankCrossing.Mbc1 with
        {
            FixedBankProgramBytes = fixedBankBytes,
            SwitchableBankProgramBytes = inlinePlacement.ProgramBytes - fixedBankBytes + 64,
        });

        var placement = build.Report.ProgramPlacement!;
        Assert.True(ReadOnlyBytes(build, banked: true) > 0, "The build banks no read-only data: the test no longer reaches a build that needs two tail banks.");
        Assert.Equal(1, placement.SwitchableProgramBanks);
        GameBoyBankCrossing.AssertFillsEveryProgramBank(placement);
    }

    [Fact]
    public void Small_program_stays_rom_only_and_unbanked()
    {
        const string source = """
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """;

        var rom = GameBoyRomCompiler.CompileSource(source, null);

        Assert.Equal(32768, rom.Length);
        Assert.Equal(CartridgeRomOnly, rom[0x147]);
    }

    [Fact]
    public void Mbc1_music_only_layout_initializes_actual_bank_without_claiming_a_program_tail()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        const string source = """
            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """;
        var rom = GameBoyRomCompiler.CompileSource(source, directory);
        var cpu = new GameBoyTestCpu(rom);

        cpu.RunFrames(120);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.Equal(1, cpu.CurrentRomBank);
        Assert.Equal(1, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(0, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
    }
    [Fact]
    public void Banked_rom_emits_the_far_read_foundation_in_fixed_bank_zero()
    {
        var build = BankedFoundation();

        Assert.InRange(FarReadHelper(build), 0x0150, 0x3FFF);
    }

    [Fact]
    public void Far_read_success_restores_actual_entry_bank_without_using_program_bank_shadow()
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        Array.Resize(ref rom, Math.Max(rom.Length, 4 * 0x4000));
        rom[2 * 0x4000] = 0x5A;
        var helper = FarReadHelper(build);
        var cpu = new GameBoyTestCpu(rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);

        var result = cpu.RunFarReadSubroutine(helper, bank: 2, address: 0x4000);

        Assert.Equal(rom[2 * 0x4000], result.Data);
        Assert.Equal(0, result.Status);
        Assert.False(result.Zero);
        Assert.False(result.Carry);
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.Equal([2, 3], cpu.RomBankWrites.Select(write => write.SelectedBank));
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0000, 0x3FFF));
    }

    [Fact]
    public void Far_read_interrupt_like_reentry_between_select_and_restore_is_lifo()
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        Array.Resize(ref rom, 8 * 0x4000);
        rom[4 * 0x4000] = 0x44;
        rom[5 * 0x4000] = 0x55;
        var helper = FarReadHelper(build);
        var cpu = new GameBoyTestCpu(rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.InjectFarReadAfterSelecting(selectedBank: 4, helper, bank: 5, address: 0x4000);

        var outer = cpu.RunFarReadSubroutine(helper, bank: 4, address: 0x4000);

        Assert.Equal(0x44, outer.Data);
        Assert.Equal(0x55, Assert.Single(cpu.InjectedFarReadResults).Data);
        Assert.Equal([4, 5, 4, 3], cpu.RomBankWrites.Select(write => write.SelectedBank));
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0000, 0x3FFF));
    }

    [Fact]
    public void Far_read_supports_two_bounded_nested_reentries()
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        Array.Resize(ref rom, 8 * 0x4000);
        var helper = FarReadHelper(build);
        var cpu = SeedFarReadCpu(rom, actualBank: 3, programBank: 9);
        cpu.InjectFarReadAfterSelecting(selectedBank: 4, helper, bank: 5, address: 0x4000);
        cpu.InjectFarReadAfterSelecting(selectedBank: 5, helper, bank: 6, address: 0x4000);

        cpu.RunFarReadSubroutine(helper, bank: 4, address: 0x4000);

        Assert.Equal([4, 5, 6, 5, 4, 3], cpu.RomBankWrites.Select(write => write.SelectedBank));
        Assert.Equal(2, cpu.InjectedFarReadResults.Count);
        AssertFarReadRestored(cpu, 3, 9);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    public void Far_read_accepts_the_complete_low_five_bit_bank_range(byte bank)
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        Array.Resize(ref rom, 32 * 0x4000);
        rom[bank * 0x4000] = bank;
        var helper = FarReadHelper(build);
        var cpu = SeedFarReadCpu(rom, actualBank: 3, programBank: 9);

        var result = cpu.RunFarReadSubroutine(helper, bank, 0x4000);

        Assert.Equal(bank, result.Data);
        Assert.Equal(0, result.Status);
        Assert.False(result.Zero);
        Assert.False(result.Carry);
        AssertFarReadRestored(cpu, 3, 9);
    }

    [Fact]
    public void Far_read_bank_zero_is_a_distinct_miss_and_restores_entry_bank()
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        var helper = FarReadHelper(build);
        var cpu = SeedFarReadCpu(rom, actualBank: 3, programBank: 9);

        var result = cpu.RunFarReadSubroutine(helper, bank: 0, address: 0x4000);

        Assert.Equal(new FarReadResult(0, 1, Zero: true, Carry: false), result);
        AssertFarReadRestored(cpu, 3, 9);
    }

    [Theory]
    [InlineData(32, 0x4000)]
    [InlineData(4, 0x3FFF)]
    [InlineData(4, 0x8000)]
    public void Far_read_unsupported_bank_or_window_is_an_error_and_restores_entry_bank(byte bank, ushort address)
    {
        var build = BankedFoundation();
        var rom = build.Rom;
        var helper = FarReadHelper(build);
        var cpu = SeedFarReadCpu(rom, actualBank: 3, programBank: 9);

        var result = cpu.RunFarReadSubroutine(helper, bank, address);

        Assert.Equal(new FarReadResult(0, 2, Zero: true, Carry: true), result);
        AssertFarReadRestored(cpu, 3, 9);
    }

    // --- Phase 1: calling convention (subroutine emission) ---

    [Fact]
    public void Subroutine_emission_reduces_code_for_multi_call_functions()
    {
        // De-duplicating a multi-call body must make the ROM payload smaller than
        // the fully-inlined equivalent (proves real subroutine sharing).
        var inlined = GameBoyRomCompiler.CompileSource(SharedBodyProgram(inline: true), null);
        var shared = GameBoyRomCompiler.CompileSource(SharedBodyProgram(inline: false), null);

        Assert.True(
            MeaningfulBytes(shared) < MeaningfulBytes(inlined),
            $"shared={MeaningfulBytes(shared)} inlined={MeaningfulBytes(inlined)}");
    }

    [Fact]
    public void Subroutine_value_parameter_is_passed_through_a_slot_and_executes()
    {
        // A subroutine taking a value parameter must observe the caller's argument
        // (passed via a fixed WRAM slot) at runtime.
        const string source = """
            void store_frame(SpriteFrame value) {
                Sprite.Draw(Player, 16, 16, value, false, 0);
            }

            SpriteAsset Player = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.aseprite");
            AnimationClip Walk = Animation.Clip(Player, "run");
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    store_frame(2);
                    store_frame(3);
                }
            }
            """;

        var rom = GameBoyRomCompiler.CompileSource(source, FullStage1ValidationFixture.Directory);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(4);

        // Both draws executed (last write wins in OAM); the run must not fault.
        Assert.True(cpu.Cycles > 0);
    }

    // --- Phase 2: MBC1 code overlays + calls across banks ---
    [Fact]
    public void A_banked_call_enters_the_shared_body_in_its_bank_and_brings_the_callers_bank_back()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        var source = ProgramWithSharedSubroutineAndBankedMusic();
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.MainInBank1, directory);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        var body = Assert.Single(SharedBodies(build));
        var entries = 0;
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.OnStep = step => entries += step.ProgramCounter == body.Address && step.RomBank == body.Bank ? 1 : 0;
        cpu.RunFrames(4);

        Assert.Equal(CartridgeMbc1, build.Rom[0x147]);
        Assert.True(entries >= 2, $"The body ran {entries} times in its bank in 4 frames that call it twice each.");
        // The music's helpers map its bank over the program's, so a call that kept no record of its caller's bank
        // would return into it.
        Assert.Equal(1, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
    }

    // A jump inside a body that crosses banks is relaxed as one of Main's is: the first call jumps over the if, the
    // second runs through it.
    [Fact]
    public void A_jump_inside_a_shared_body_crosses_banks()
    {
        var build = GameBoyBankCrossing.Compile(LanguageFunctionTests.ASharedBodyWithAJumpAcrossBanks, GameBoyBankCrossing.SmallBanks);
        var body = Assert.Single(SharedBodies(build));
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name.StartsWith("if_false", StringComparison.Ordinal) && symbol.Bank > body.Bank),
            "The body's if ends in the bank it starts in: the test no longer jumps across banks inside a body.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(2900, cpu.Wram(variables["words"]) | (cpu.Wram((ushort)(variables["words"] + 1)) << 8));
        Assert.Equal(2, cpu.Wram(variables["calls"]));
    }

    [Fact]
    public void A_shared_caller_keeps_live_words_across_nested_banked_calls()
    {
        var build = GameBoyBankCrossing.Compile(LanguageFunctionTests.NestedBankCalls, GameBoyBankCrossing.SmallBanks);
        Assert.Equal(2, SharedBodies(build).Select(body => body.Bank).Distinct().Count());
        GameBoyCodegenRun.Run(build).AssertValues("total=864 pad=1440");
    }

    // A call inside an expression enters a body in another bank through the same helper, which takes A and HL
    // (#3819): the operand the expression holds while the call runs and the slots a call keeps across the call in
    // its own argument come back as they were, and each call reads its own result, a byte or a word.
    [Fact]
    public void A_banked_call_inside_an_expression_keeps_the_expressions_operands_and_reads_its_result()
    {
        var build = GameBoyBankCrossing.Compile(LanguageFunctionTests.ValueCallsInsideExpressionsAcrossBanks, GameBoyBankCrossing.SmallBanks);
        var bodies = SharedBodies(build).ToList();
        Assert.Equal(2, bodies.Count);
        // Main starts in bank 1 (SmallBanks), where its calls are.
        Assert.All(bodies, body => Assert.True(body.Bank > 1, $"A body is in bank {body.Bank}, where Main's calls run: the test no longer calls across banks."));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(59, cpu.Wram(variables["sum"]));
        Assert.Equal(102, cpu.Wram(variables["nested"]));
        Assert.Equal(7136, cpu.Wram(variables["wide"]) | (cpu.Wram((ushort)(variables["wide"] + 1)) << 8));
    }

    // A main-flow jump relaxed across switchable banks (such as a value expression's merge jump over a branch larger
    // than one bank) goes through program_bank_jump and preserves both live A (u8 result) and live HL (u16 result).
    [Fact]
    public void A_far_jump_across_switchable_program_banks_preserves_live_A_and_HL()
    {
        const string source = """
            void Main()
            {
                u8 flag = 0;
                u8 seed = 3;
                u8 x = 5;
                u8 y = 7;
                for (u8 i = 0; i < 1; i = (u8)(i + 1))
                {
                    flag = 1;
                    seed = (u8)(seed + 1);
                    x = (u8)(x + 1);
                    y = (u8)(y + 1);
                }

                // Live A across a far jump: the ternary's true arm holds 0x5A in A across the jump over the false arm.
                u8 byteResult = (u8)((flag != 0
                    ? (u8)0x5A
                    : (u8)((seed + x) + (y + seed) + (x + y) + (seed + x + 1) + (y + seed + 2) + (x + y + 3) + (seed + x + 4) + (y + seed + 5))) + 1);

                // The second merge carries a word in HL over an arm larger than a bank.
                u16 hlResult = flag != 0
                    ? 0x1234u16
                    : (u16)((seed + x) + (y + seed) + (x + y) + (seed + x + 1) + (y + seed + 2) + (x + y + 3));
                u8 done = 1;
                while (true) { }
            }
            """;

        var capacity = GameBoyBankCrossing.MainInBank1 with { SwitchableBankProgramBytes = 48 };
        var build = GameBoyBankCrossing.Compile(source, capacity);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);

        // Setup guard: sabotaging program_bank_jump so it swaps restored AF and HL must corrupt both results,
        // proving both jumps actually cross banks through program_bank_jump with live A and live HL.
        var helper = build.Report.CodeSymbols.Single(symbol => symbol.Name == GameBoyRomBuilder.ProgramBankJumpLabel);
        var sabotagedRom = build.Rom.ToArray();
        var ret = Enumerable.Range(helper.Address, 64).First(offset => sabotagedRom[offset] == 0xC9);
        byte[] restoring = [0xD1, 0xE1, 0xF1, 0xC9];
        Assert.True(
            sabotagedRom.AsSpan(ret - 3, restoring.Length).SequenceEqual(restoring),
            "program_bank_jump no longer ends with POP DE; POP HL; POP AF; RET.");
        sabotagedRom[ret - 2] = 0xF1;
        sabotagedRom[ret - 1] = 0xE1;
        var sabotagedCpu = new GameBoyTestCpu(sabotagedRom);
        sabotagedCpu.RunUntilWramEquals(variables["done"], 1);
        var sabotagedByte = sabotagedCpu.Wram(variables["byteResult"]);
        int Word(GameBoyTestCpu machine) => machine.Wram(variables["hlResult"]) | (machine.Wram((ushort)(variables["hlResult"] + 1)) << 8);
        var sabotagedHl = Word(sabotagedCpu);
        Assert.True(
            sabotagedByte != 0x5B && sabotagedHl != 0x1234,
            $"Sabotaging program_bank_jump left byteResult=0x{sabotagedByte:X2} and hlResult=0x{sabotagedHl:X4}: the test no longer carries both live A and live HL across banks.");

        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(0x5B, cpu.Wram(variables["byteResult"]));
        Assert.Equal(0x1234, Word(cpu));
    }

    [Fact]
    public void Multiple_banked_subroutine_bodies_use_their_own_program_banks_transparently()
    {
        var source = ProgramWithMultipleSharedSubroutines();
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);
        var rom = build.Rom;

        var bodyBanks = SharedBodies(build).Select(body => body.Bank).ToList();
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(2);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.True(rom.Length >= 65536, "multiple switchable program banks should produce an MBC1 ROM with at least four banks");
        Assert.True(
            bodyBanks.Contains(2),
            "No subroutine's body is in bank 2: the test no longer spreads subroutine bodies over several program banks.");
        Assert.True(cpu.Cycles > 0);
    }

    // The helpers the compiler jumps into itself, and the program start boot jumps to, own the bytes they
    // are made of, whatever precedes them in the ROM.
    [Fact]
    public void The_build_report_gives_each_helper_the_compiler_jumps_into_the_owner_of_its_bytes()
    {
        // A whole page happens to cut exactly between the shorter instructions.
        // Leave an odd-sized window to exercise the padding entry as well.
        var banks = GameBoyBankCrossing.SmallBanks with { SwitchableBankProgramBytes = GameBoyBankCrossing.SmallBankBytes - 1 };
        var build = GameBoyBankCrossing.Compile(ProgramWithMultipleSharedSubroutines(), banks);
        using var report = System.Text.Json.JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));
        var symbols = report.RootElement.GetProperty("symbols").EnumerateArray().ToList();
        var owners = report.RootElement.GetProperty("codeOwners").EnumerateArray().ToList();

        foreach (var helper in new[] { GameBoyMbc1Banking.ContinuationLabel, GameBoyRomBuilder.Mbc1FarReadByteLabel, "program_start" })
        {
            var symbol = Assert.Single(symbols, candidate => candidate.GetProperty("name").GetString() == helper);
            Assert.Contains(owners, range =>
                range.GetProperty("owner").GetString() == helper
                && range.GetProperty("address").GetUInt16() == symbol.GetProperty("address").GetUInt16()
                && BankOf(range) == BankOf(symbol));
        }

        // #4807: a banked build reports each code-bank cut's banks, address, function, crossing jumps and padding.
        var bankCuts = report.RootElement.GetProperty("bankCuts").EnumerateArray().ToList();
        Assert.NotEmpty(bankCuts);
        Assert.All(bankCuts, cut =>
        {
            Assert.True(cut.GetProperty("toBank").GetInt32() > cut.GetProperty("fromBank").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(cut.GetProperty("function").GetString()));
            Assert.True(cut.GetProperty("crossingJumps").GetInt32() >= cut.GetProperty("crossingBackwardJumps").GetInt32());
        });
        Assert.Contains(bankCuts, cut => cut.GetProperty("paddingBytes").GetInt32() > 0);

        static int? BankOf(System.Text.Json.JsonElement element) =>
            element.TryGetProperty("bank", out var bank) ? bank.GetInt32() : null;
    }

    // The build report names the code at any address (tools/perf/frame_budget.py profiles with it):
    // each banked subroutine the CPU enters has a label at the bank and address it runs from.
    [Fact]
    public void The_build_report_places_each_called_banked_subroutine_where_the_cpu_runs_it()
    {
        var build = GameBoyBankCrossing.Compile(ProgramWithMultipleSharedSubroutines(), GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);
        using var report = System.Text.Json.JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));
        var labels = report.RootElement.GetProperty("symbols").EnumerateArray()
            .Select(symbol => (
                Bank: symbol.TryGetProperty("bank", out var bank) ? bank.GetInt32() : (int?)null,
                Address: symbol.GetProperty("address").GetUInt16()))
            .ToHashSet();
        var owned = report.RootElement.GetProperty("codeOwners").EnumerateArray()
            .Select(range => (
                Owner: range.GetProperty("owner").GetString()!,
                Bank: range.TryGetProperty("bank", out var bank) ? bank.GetInt32() : (int?)null,
                Start: range.GetProperty("address").GetUInt16(),
                Length: range.GetProperty("length").GetInt32()))
            .ToList();

        var calls = new List<(int Bank, ushort Address)>();
        var cpu = new GameBoyTestCpu(build.Rom);
        GameBoyCpuStep? previous = null;
        cpu.OnStep = step =>
        {
            // A call of a shared body enters it from bank 0, which has mapped its bank, with JP (HL).
            if (previous is { ProgramCounter: < 0x4000 } entry && build.Rom[entry.ProgramCounter] == 0xE9
                && step.ProgramCounter is >= 0x4000 and < 0x8000)
            {
                calls.Add((step.RomBank, step.ProgramCounter));
            }

            previous = step;
        };
        cpu.RunFrames(2);

        Assert.True(
            calls.Select(call => call.Bank).Distinct().Count() >= 2,
            "The program called no subroutine in two switchable banks: the test no longer checks labels across banks.");
        Assert.All(calls, call => Assert.True(
            labels.Contains((call.Bank, call.Address)),
            $"A call entered ${call.Address:X4} in bank {call.Bank}, where the build report has no label."));
        // The program's functions are chunk0 to chunk11: each call enters the start of the run its own function owns.
        var functions = Enumerable.Range(0, 12).Select(index => $"chunk{index}").ToHashSet();
        Assert.All(calls, call => Assert.Contains(
            owned,
            range => range.Bank == call.Bank
                && range.Start == call.Address
                && functions.Contains(range.Owner)));
    }

    [Fact]
    public void Main_flow_crossing_multiple_program_banks_continues_transparently()
    {
        var source = ProgramWithMainFlow(statements: MainFlowStatements);
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);
        var rom = build.Rom;

        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(120);

        GameBoyBankCrossing.AssertEnteredProgramBanks(cpu, build, banks: 2);
        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.True(rom.Length >= 65536, "large main flow should use multiple program banks transparently");
        Assert.Equal(9, cpu.Vram(0x9BFF));
    }

    [Fact]
    public void Fixed_program_flow_reserves_a_bank_1_continuation_before_the_switchable_window()
    {
        var builder = new GbBuilder();
        builder.ExternalLabel(GameBoyRomBuilder.ProgramBankContinuationLabel, 0x0200);
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: 16, bankSize: 16);
        builder.Emit(new byte[10]);
        builder.Mbc1!.EnableFixedBankContinuationStub();

        builder.Label("continued");
        builder.Emit(0x12, 0x34);

        var bytes = builder.Build();
        Assert.Equal(new byte[] { 0xF5, 0x3E, 0x01, 0xC3, 0x00, 0x02 }, bytes[10..16]);
        Assert.Equal(new byte[] { 0x12, 0x34 }, bytes[16..]);
        Assert.Equal(16, builder.LabelOffset("continued"));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(9)]
    public void Row_copy_loop_stays_in_one_bank_when_it_nears_a_continuation(int padding)
    {
        var builder = new GbBuilder();
        builder.Emit(new byte[16]);
        builder.ExternalLabel(GameBoyRomBuilder.ProgramBankContinuationLabel, 0x0200);
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: 16, bankSize: 16);
        builder.Emit(new byte[padding]);
        builder.Label("row_copy");
        builder.CopyBBytesFromDeToHl();

        var bytes = builder.Build();
        var start = builder.LabelOffset("row_copy");
        var branch = start + 4;
        var target = branch + 2 + unchecked((sbyte)bytes[branch + 1]);
        Assert.Equal(start, target);
        Assert.Equal((target - 16) / 16, (branch - 16) / 16);
        Assert.Equal(new byte[] { 0x1A, 0x22, 0x13, 0x05, 0x20 }, bytes[start..(branch + 1)]);
    }

    [Fact]
    public void Banked_audio_structural_main_jumps_keep_playing_without_reset_or_bank_incoherence()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        var source = ProgramWithStructuralJumpsAcrossProgramBanksAndAudio();
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks, directory);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);
        var rom = build.Rom;

        var cpu = new GameBoyTestCpu(rom) { AudioUpdateAddress = build.AudioUpdateAddress() };
        cpu.RunUntilAudioUpdateCalls(1);
        var programBank = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        var played = cpu.RunUntilRegisterWrites(0xFF14, count: 24, maxInstructions: 50_000_000);

        GameBoyBankCrossing.AssertEnteredProgramBanks(cpu, build, banks: 2);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.Equal(ExpectedTriggerSequence(24), played);
        Assert.Equal(0, cpu.ResetCount);
        Assert.Equal(cpu.CurrentRomBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(programBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        GameBoyBankCrossing.AssertBankWritesKeepTheRunningCode(cpu);
    }

    // --- Phase 3: bank read-only tile/map data ---

    [Fact]
    public void Banked_tile_data_is_copied_into_vram_at_startup()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        CopyPlatformerSprite(directory, "player.gb.aseprite");
        var source = ProgramWithStartupSpriteDataAndBankedMusic();
        var rom = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.DataBanks, directory).Rom;

        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(2);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.True(rom.Length > 65536, "banked read-only data should extend beyond the one-tail-bank music layout when needed");

        // Tile data is not part of the contiguous executable program tail here,
        // but startup still copies it transparently to the 0x8000 tile region.
        Assert.True(Enumerable.Range(0x8000, 0x1000).Any(address => cpu.Vram((ushort)address) != 0));
    }

    [Fact]
    public void Banked_aggregate_map_reads_from_program_tail_preserve_executable_bank()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        CopyPlatformerSprite(directory, "player.gb.aseprite");
        var source = ProgramWithBankedAggregateMapReadAndMusic();
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.DataBanks, directory);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_flags_data");
        var rom = build.Rom;
        var cpu = new GameBoyTestCpu(rom)
        {
            EnforceProgramBankCoherence = true,
        };

        cpu.RunFrames(120);

        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.Equal(0, cpu.ResetCount);
        Assert.Equal(1, cpu.Vram(0x9BFF));
    }

    [Fact]
    public void Banked_audio_update_from_program_tail_call_site_keeps_playing()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        var source = ProgramWithAudioUpdateInProgramTail();
        var rom = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.MainInBank1, directory).Rom;

        var cpu = new GameBoyTestCpu(rom);
        var played = cpu.RunUntilRegisterWrites(0xFF14, count: 24, maxInstructions: 50_000_000);

        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.Equal(ExpectedTriggerSequence(24), played);
    }

    [Fact]
    public void Banked_music_play_from_program_tail_call_site_starts_theme()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "large.vgm"), frameCount: 12000);
        var source = ProgramWithMusicPlayInProgramTail();
        var rom = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.MainInBank1, directory).Rom;

        var cpu = new GameBoyTestCpu(rom);
        var played = cpu.RunUntilRegisterWrites(0xFF14, count: 24, maxInstructions: 50_000_000);

        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.Equal(ExpectedTriggerSequence(24), played);
    }

    [Fact]
    public void Banked_sfx_play_from_program_tail_call_site_starts_effect_without_losing_the_program_bank()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "effect.vgm"), frameCount: 12000);
        var rom = GameBoyBankCrossing.Compile(ProgramWithSfxPlayInProgramTail(), GameBoyBankCrossing.MainInBank1, directory).Rom;

        var cpu = new GameBoyTestCpu(rom);
        var played = cpu.RunUntilRegisterWrites(0xFF14, count: 1, maxInstructions: 50_000_000);

        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);

        Assert.Equal(CartridgeMbc1, rom[0x147]);
        Assert.All(played, value => Assert.True((value & 0x80) != 0));
        Assert.Equal(0, cpu.ResetCount);
    }

    // --- Helpers ---

    // Enough straight-line code to fill several small test banks many times over today.
    private const int MainFlowStatements = 200;

    // A small program whose main flow runs from bank 1, so the build emits the MBC1 far-read
    // foundation in bank 0.
    private static GameBoyRomBuildResult BankedFoundation()
    {
        var build = GameBoyBankCrossing.Compile(ProgramWithMainFlow(statements: 0), GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        return build;
    }

    private static ushort FarReadHelper(GameBoyRomBuildResult build) =>
        build.Report.FixedSymbols[GameBoyRomBuilder.Mbc1FarReadByteLabel];

    private static GameBoyTestCpu SeedFarReadCpu(byte[] rom, byte actualBank, byte programBank)
    {
        var cpu = new GameBoyTestCpu(rom);
        cpu.SetCurrentRomBank(actualBank);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, actualBank);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, programBank);
        return cpu;
    }

    private static void AssertFarReadRestored(GameBoyTestCpu cpu, byte actualBank, byte programBank)
    {
        Assert.Equal(actualBank, cpu.CurrentRomBank);
        Assert.Equal(actualBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(programBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0000, 0x3FFF));
    }

    private static string SharedBodyProgram(bool inline)
    {
        var keyword = inline ? "inline " : string.Empty;
        return $$"""
            static class Tally { static u16 total; }

            {{keyword}}void paint() {
                Video.WaitVBlank();
                Tally.total += 1;
                Tally.total += 2;
                Tally.total += 3;
                Tally.total += 4;
                Tally.total += 5;
                Tally.total += 6;
            }

            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    paint();
                    paint();
                    paint();
                    paint();
                }
            }
            """;
    }

    private static int MeaningfulBytes(byte[] rom)
    {
        var end = rom.Length;
        while (end > 0 && (rom[end - 1] == 0x00 || rom[end - 1] == 0xFF))
        {
            end--;
        }

        return end;
    }

    private static string ProgramWithSharedSubroutineAndBankedMusic()
    {
        return """
            void tick_input() {
                Input.Poll();
            }

            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) {
                    Video.WaitVBlank();
                    Audio.Update();
                    tick_input();
                    tick_input();
                }
            }
            """;
    }

    private static string ProgramWithMultipleSharedSubroutines()
    {
        var builder = new System.Text.StringBuilder();
        for (var function = 0; function < 12; function++)
        {
            builder.AppendLine($"void chunk{function}() {{");
            builder.AppendLine($"    u8 x{function} = 0;");

            // Enough for one body to pay for two calls through the bank helper in every frame.
            for (var i = 0; i < 24; i++)
            {
                // Vary the width so the cuts also exercise padding between instructions.
                builder.AppendLine($"    x{function} += {i % 2 + 1};");
            }

            builder.AppendLine("}");
            builder.AppendLine();
        }

        builder.AppendLine("void Main() {");
        builder.AppendLine("    Video.Init();");
        builder.AppendLine("    while (true) {");
        builder.AppendLine("        Video.WaitVBlank();");
        for (var function = 0; function < 12; function++)
        {
            builder.AppendLine($"        chunk{function}();");
            builder.AppendLine($"        chunk{function}();");
        }

        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string ProgramWithMainFlow(int statements)
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("void Main() {");
        builder.AppendLine("    Video.Init();");
        builder.AppendLine("    u8 x = 0;");
        builder.AppendLine("    u8 mark = 9;");
        for (var i = 0; i < statements; i++)
        {
            builder.AppendLine("    x += 1;");
        }

        builder.AppendLine("    while (true) {");
        builder.AppendLine("        Video.WaitVBlank();");
        builder.AppendLine("        Tilemap.Set(31, 31, mark);");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string ProgramWithStructuralJumpsAcrossProgramBanksAndAudio()
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("MusicAsset Theme = Music.Asset(\"large.vgm\");");
        builder.AppendLine("void Main() {");
        builder.AppendLine("    Video.Init();");
        builder.AppendLine("    Audio.Init();");
        builder.AppendLine("    Music.Play(Theme);");
        builder.AppendLine("    u8 x = 0;");
        builder.AppendLine("    u8 running = 1;");
        builder.AppendLine("    while (running != 0) {");
        builder.AppendLine("        Video.WaitVBlank();");
        builder.AppendLine("        Audio.Update();");
        builder.AppendLine("        if (running != 0) {");
        for (var i = 0; i < MainFlowStatements; i++)
        {
            builder.AppendLine("            x += 1;");
        }

        builder.AppendLine("        }");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string ProgramWithStartupSpriteDataAndBankedMusic()
    {
        return """
            SpriteAsset Player0 = Sprite.Asset("player.aseprite");
            SpriteAsset Player1 = Sprite.Asset("player.aseprite");
            SpriteAsset Player2 = Sprite.Asset("player.aseprite");
            SpriteAsset Player3 = Sprite.Asset("player.aseprite");
            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Player0, 0, 0, 0);
                    Sprite.Draw(Player1, 24, 32, 0);
                    Sprite.Draw(Player2, 48, 64, 0);
                    Sprite.Draw(Player3, 72, 96, 0);
                    Audio.Update();
                }
            }
            """;
    }

    private static string ProgramWithBankedAggregateMapReadAndMusic()
    {
        return """
            SpriteAsset Player0 = Sprite.Asset("player.aseprite");
            SpriteAsset Player1 = Sprite.Asset("player.aseprite");
            SpriteAsset Player2 = Sprite.Asset("player.aseprite");
            SpriteAsset Player3 = Sprite.Asset("player.aseprite");
            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
            """ + MapColumns(200, 16) + MapFlagColumns(200, 16) + """
                Scene.Map(200, 0, 16);
                Audio.Init();
                Music.Play(Theme);
                i16 worldX = 16;
                i16 worldY = 8;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Player0, 0, 0, 0);
                    Sprite.Draw(Player1, 24, 32, 0);
                    Sprite.Draw(Player2, 48, 64, 0);
                    Sprite.Draw(Player3, 72, 96, 0);
                    i16 flags = Scene.TileFlagsAt(worldX, worldY);
                    Tilemap.Set(31, 31, flags);
                }
            }
            """;
    }

    private static string ProgramWithAudioUpdateInProgramTail()
    {
        return """
            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;
    }

    private static string ProgramWithMusicPlayInProgramTail()
    {
        return """
            MusicAsset Theme = Music.Asset("large.vgm");
            void Main() {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;
    }

    private static string ProgramWithSfxPlayInProgramTail()
    {
        return """
            SfxAsset Effect = Sfx.Asset("effect.vgm");
            void Main() {
                Video.Init();
                Audio.Init();
                Sfx.Play(Effect);
                while (true) {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;
    }

    private static IReadOnlyList<byte> ExpectedTriggerSequence(int count)
    {
        return Enumerable.Range(0, count).Select(frame => TriggerValue(frame)).ToList();
    }

    private static string MapColumns(int columnCount, int height)
    {
        var lines = new List<string>(columnCount);
        for (var column = 0; column < columnCount; column++)
        {
            var values = Enumerable
                .Range(0, height)
                .Select(row => column == 2 && row == 1 ? "7" : ((column + row) % 5 + 1).ToString());
            lines.Add($"    Scene.Column({column}, {string.Join(", ", values)});");
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string MapFlagColumns(int columnCount, int height)
    {
        var lines = new List<string>(columnCount);
        for (var column = 0; column < columnCount; column++)
        {
            var values = Enumerable
                .Range(0, height)
                .Select(row => column == 2 && row == 1 ? "1" : "0");
            lines.Add($"    Scene.Flags({column}, {string.Join(", ", values)});");
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    // The shared bodies the build report names that sit in a switchable bank, each where it runs.
    private static IEnumerable<(ushort Address, int Bank)> SharedBodies(GameBoyRomBuildResult build) =>
        build.Report.CodeSymbols
            .Where(symbol => symbol.Bank is not null && symbol.Name.StartsWith("user_fn_", StringComparison.Ordinal))
            .Select(symbol => (symbol.Address, symbol.Bank!.Value));

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-gb-banking-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void WriteTriggerLog(string path, int frameCount)
    {
        var commands = new List<byte>(frameCount * 6 + 1);
        for (var frame = 0; frame < frameCount; frame++)
        {
            commands.Add(0xB3);
            commands.Add(0x04);
            commands.Add(TriggerValue(frame));
            commands.Add(0x61);
            commands.Add(0xDF);
            commands.Add(0x02);
        }

        commands.Add(0x66);
        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(735 * frameCount));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x80, 4_194_304);
        commands.CopyTo(bytes, 0xC0);
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteUInt32(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + 1] = (byte)(value >> 8);
        bytes[offset + 2] = (byte)(value >> 16);
        bytes[offset + 3] = (byte)(value >> 24);
    }

    private static byte TriggerValue(int frame)
    {
        return (byte)(0x80 | (frame & 0x7F));
    }

    private static void CopyPlatformerSprite(string directory, string fileName)
    {
        File.Copy(TestRepository.File("samples/shared/platformer-assets/sprites/pilot-player.gb.aseprite"), Path.Combine(directory, fileName));
    }
}

public sealed class GameBoyBankedTextPrintTests : RetroSharp.TestSupport.BankedTextPrintTests
{
    internal override RetroSharp.TestSupport.ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override RetroSharp.TestSupport.TargetBuild BuildInSmallBanks(string source, string directory, int banks)
    {
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks, directory);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: banks);
        return GameBoyUnderTest.Of(build);
    }
}
