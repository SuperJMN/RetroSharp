namespace RetroSharp.MegaDrive.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MegaDrive;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

public sealed class CartridgeTests
{
    private static IFrontendProgram Prepare(string source, SdkPluginRegistry? plugins = null, TargetIntrinsicCatalog? catalog = null, string? directory = null) => Portable2DFrontend.Instance.Prepare(
        new(source, catalog ?? MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities)
        {
            BaseDirectory = directory,
            BaseLibraryRegistry = Portable2DTestLibrary.Registry,
            PluginRegistry = Portable2DTestLibrary.WithPortable2D(plugins),
        });

    private static MegaDriveImage Build(string source, string? directory = null) => MegaDriveRomCompiler.Compile(Prepare(source, directory: directory), new Portable2DMegaDriveLowering());

    [Fact]
    public void The_save_sample_keeps_two_copies_on_the_odd_lane_across_power_cycles()
    {
        var program = Prepare(File.ReadAllText(TestRepository.File("samples/save/save.rcs")), directory: TestRepository.Directory("samples/save"));
        var image = MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering());
        Assert.Equal([0x52, 0x41, 0xF8, 0x20, 0, 0x20, 0, 1, 0, 0x20, 0x3F, 0xFF], image.Rom[0x1B0..0x1BC]);
        using var report = JsonDocument.Parse(image.Report(slot => slot));
        var ram = report.RootElement.GetProperty("batteryRam");
        Assert.Equal(8192, ram.GetProperty("bytes").GetInt32());
        Assert.Equal([6, 6, 4102, 4102], ram.GetProperty("storages").EnumerateArray().Select(s => s.GetProperty("at").GetInt32()));

        var variables = image.Variables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        MegaDriveMachine Play(byte[] battery, string expected, params string[] buttons)
        {
            var machine = new MegaDriveMachine(image.Rom, "ntsc");
            machine.Cartridge.RestoreSaveRam(battery);
            for (int i = 0; i < 20; i++) machine.RunWholeFrameFast();
            foreach (var button in buttons)
            {
                machine.SetController(button);
                machine.RunWholeFrameFast();
                machine.SetController("");
                machine.RunWholeFrameFast();
            }
            Assert.Equal(0, machine.PeekM68k(0xFF8000));
            var run = new CodegenRun<MegaDriveMachine>("Mega Drive", machine, variables, address => machine.PeekM68k((uint)address),
                [], machine.Cycles, null);
            run.AssertValues(expected);
            return machine;
        }

        const string empty = "progress.coins=0 progress.saves=0 shown=0";
        const string first = "progress.coins=3 progress.saves=1 shown=3";
        var fresh = Play(Enumerable.Repeat((byte)255, 8192).ToArray(), empty);
        var stored = Play(fresh.Cartridge.CaptureSaveRam(), "progress.coins=4 progress.saves=1", "a", "a", "a", "start", "a");
        var battery = stored.Cartridge.CaptureSaveRam();
        // The same record as the Game Boy cartridge after three coins and one store.
        Assert.Equal([0xA5, 0xAD, 0xFE, 1, 3, 0, 3, 1, 0], battery[..9]);
        var loaded = Play(battery, first);
        battery[6] ^= 1;
        Play(battery, empty);
        const string second = "progress.coins=4 progress.saves=2 shown=4";
        var twice = Play(loaded.Cartridge.CaptureSaveRam(), second, "a", "start");
        var both = twice.Cartridge.CaptureSaveRam();
        var resumed = Play(both, second);
        var erased = Play(resumed.Cartridge.CaptureSaveRam(), "shown=0", "b");
        Play(erased.Cartridge.CaptureSaveRam(), empty);
        both[4096 + 6] ^= 1;
        Play(both, first);
    }

    [Fact]
    public void Asking_for_battery_capacity_alone_keeps_the_plain_cartridge()
    {
        var image = Build("""
            [intrinsic("battery_ram_bytes")] pure extern i16 Capacity();
            void Main() { i16 bytes = Capacity(); }
            """);
        Assert.Equal(Build("void Main() { i16 bytes = 8192; }").Rom, image.Rom);
        Assert.Equal(new string(' ', 12), Encoding.ASCII.GetString(image.Rom, 0x1B0, 12));
        using var report = JsonDocument.Parse(image.Report(slot => slot));
        Assert.False(report.RootElement.TryGetProperty("batteryRam", out _));
    }

    [Fact]
    public void A_save_call_removed_by_inlining_leaves_no_battery_or_extra_code()
    {
        var image = Build("""
            [intrinsic("battery_ram_write")] extern void Write(u16 at, u8 value);
            inline void Maybe(bool use) { if (use) { Write(0, 7); } }
            void Main() { Maybe(false); u8 done = 1; }
            """);
        Assert.Equal(Build("void Main() { u8 done = 1; }").Rom, image.Rom);
        using var report = JsonDocument.Parse(image.Report(slot => slot));
        Assert.False(report.RootElement.TryGetProperty("batteryRam", out _));
    }

    [Theory]
    [InlineData("battery_ram_in", "ref ")]
    [InlineData("battery_ram_out", "")]
    public void A_signed_transfer_cannot_start_before_battery_ram(string intrinsic, string modifier)
    {
        var error = Assert.Throws<RetroSharp.Core.CompilerDiagnosticException>(() => Build($$"""
            [intrinsic("{{intrinsic}}")] extern void Copy<T>(i16 at, {{modifier}}T data);
            struct Pair { u8 first; u8 second; }
            void Main() { Pair pair; Copy(-1, {{modifier}}pair); }
            """));
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, Assert.Single(error.Diagnostics).Code);
    }

    [Fact]
    public void Battery_byte_access_wraps_within_the_declared_lane_and_rom_cannot_overlap_it()
    {
        const string source = """
            [intrinsic("battery_ram_read")] extern u8 Read(u16 at);
            [intrinsic("battery_ram_write")] extern void Write(u16 at, u8 value);
            void Main()
            {
                Write(65535, 7);
                u8 last = Read(8191);
                Write(0, 9);
                u8 first = Read(8192);
                u8 done = 1;
            }
            """;
        var run = AssertResults(source, "last=7 first=9");
        Assert.Equal(7, run.Machine.PeekM68k(0x203FFF));
        Assert.Equal(9, run.Machine.PeekM68k(0x200001));
        var error = Assert.Throws<RetroSharp.Core.CompilerDiagnosticException>(() =>
            MegaDriveRomCompiler.Compile(Prepare(source), origin: 0x200000));
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded, Assert.Single(error.Diagnostics).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    public void A_short_branch_must_reach_its_target_without_an_extension_word(int distance)
    {
        var rom = new Cartridge(0x200);
        rom.Boot();
        rom.Branch(0x6700, "end");
        rom.Data(new byte[distance]);
        rom.Label("end");

        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => rom.Link([], [], [], []));
        Assert.Contains("branch", error.Message);
    }

    [Fact]
    public void A_counter_loop_must_fit_a_signed_word()
    {
        var rom = new Cartridge(0x200);
        rom.Boot();
        rom.Label("loop");
        rom.Data(new byte[32768]);
        rom.Dbcc(0x51C8, "loop");

        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => rom.Link([], [], [], []));
        Assert.Contains("branch", error.Message);
    }

    [Fact]
    public void A_live_expression_survives_a_pad_read_that_clobbers_data_registers()
    {
        var image = Build("""
            [intrinsic("pad_read")]
            extern u8 Pad();
            void Main()
            {
                u8 x = 20;
                u8 result = (x + 7) + Pad();
            }
            """);
        // Give the primitive a legal clobber in place of its two settling NOPs.
        int main = image.Symbols.Single(s => s.Name == "Main()").Address;
        int delay = ByteSequences.IndexOfSequence(image.Rom, [0x4E, 0x71, 0x4E, 0x71], main);
        Assert.True(delay >= 0, "The pad read needs a delay where the test can clobber data registers.");
        BinaryPrimitives.WriteUInt32BigEndian(image.Rom.AsSpan(delay), 0x74007600); // MOVEQ #0,D2 and D3

        var read = Run(image);
        Assert.Equal(0, read("$fault"));
        Assert.Equal(27, read("result"));
    }

    public static TheoryData<string> Cases => CodegenResultCases.Names;

    private sealed class Capture : MegaDriveMachineExtension
    {
        public override string Id => "Tests.Capture";

        public override bool TryEmitCall(Parser.FunctionCall call, M68kOperands operands)
        {
            operands.Word(0, 0);
            operands.Word(1, 1);
            operands.Rom.Instruction(0x31C1, 0x8102); // MOVE.W D1,abs.W
            operands.Word(2, 1);
            operands.Rom.Instruction(0x31C1, 0x8104);
            operands.Rom.Instruction(0x31C0, 0x8100);
            return true;
        }
    }

    [Theory]
    [InlineData("i8", -7, 0xFFF9)]
    [InlineData("u8", 201, 201)]
    public void A_primitive_receives_two_words_and_a_byte_widened_in_D1(string type, int value, int expected)
    {
        var program = Prepare($$"""
            [intrinsic("capture")]
            extern void Capture(u16 a, u16 b, i16 c);
            void Main()
            {
                u16 x = 4608;
                {{type}} small = {{value}};
                Capture(x + 52, 22136, small);
            }
            """, catalog: new("md", "Mega Drive", [new TargetIntrinsicDescriptor("capture",
                TargetIntrinsicOperation.SetScroll, TargetIntrinsicReturnKind.Void, runtimeArity: 3)]));
        var session = new MegaDriveDebugSession();
        session.LoadRomBytes(MegaDriveRomCompiler.Compile(program, new Capture()).Rom, standard: "ntsc");
        session.RunFrame(3);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x56, 0x78, (byte)(expected >> 8), (byte)expected },
            session.ReadMemory(0xFF8100, 6).Bytes);
    }

    [Fact]
    public void Flat_ROM_tables_accept_unsigned_offsets_through_the_last_byte_of_64_KiB()
    {
        var data = new byte[65536];
        data[255] = 17;
        data[32768] = 66;
        data[65535] = 201;
        var plugins = SdkPluginRegistry.Empty.Register(new SdkPluginDescriptor(
            "Tests.Data", "1", SdkPluginDescriptor.StaticCompilerAbi, new("Tests.Data", ""),
            [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer("Tests.Data.Table", a => a.DeclareBankedData("payload", data))]));
        var program = Prepare("""
            [intrinsic("bank_read")]
            pure extern u8 Read(string table, u16 offset);
            void Main()
            {
                u8 index = 255;
                i8 last = -1;
                u16 top = 65535;
                u8 high = Read("payload", top);
                u8 low = Read("payload", index);
                u8 middle = Read("payload", 32768);
                u8 fromSigned = Read("payload", (u16)last);
            }
            """, plugins);
        var read = Run(MegaDriveRomCompiler.Compile(program));
        Assert.Equal(0, read("$fault"));
        Assert.Equal(17, read("low"));
        Assert.Equal(66, read("middle"));
        Assert.Equal(201, read("high"));
        Assert.Equal(201, read("fromSigned"));
    }

    [Fact]
    public void Shared_calls_charge_the_68000_jump_return_and_packed_argument_stores()
    {
        var image = Build("""
            static class G { static u16 sum; }
            void Add(u16 x, u8 y) { G.sum += x; G.sum += y; }
            void Main()
            {
                u16 value = 513;
                u8 step = 2;
                while (true) { Add(value, step); Add(value, step); }
            }
            """);
        using var report = JsonDocument.Parse(image.Report(slot => slot));
        var choice = Assert.Single(report.RootElement.GetProperty("sharedBodies").EnumerateArray());
        Assert.Equal(2 * (20 + 16 + 46 + 12), choice.GetProperty("cyclesAFrame").GetInt32());
    }

    [Fact]
    public void A_whole_struct_copy_preserves_fields_beyond_256_bytes()
    {
        var fields = string.Join(" ", Enumerable.Range(0, 130).Select(i => $"u16 n{i};"));
        AssertResults($$"""
            struct Packet { {{fields}} }
            void Main()
            {
                Packet source;
                Packet copy;
                source.n0 = 17;
                source.n127 = 255;
                source.n128 = 256;
                source.n129 = 52719;
                copy = source;
                source.n129 = 0;
                u8 done = 1;
            }
            """, "copy.n0=17 copy.n127=255 copy.n128=256 copy.n129=52719");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_cartridge_leaves_the_shared_results(string name)
    {
        var test = CodegenResultCases.Named(name);
        AssertResults(test.DisplayOffSource ?? test.Source, test.Expected, test.Directory);
    }

    public static TheoryData<string, string, int> Arithmetic => RuntimeArithmeticCases.All;

    [Fact]
    public void The_shared_value_function_and_its_inlined_copy_agree()
    {
        var (source, inline, _, _, values) = CodegenResultCases.SharedValueFunctionProgram;
        var shared = AssertResults(source, values);
        var expanded = AssertResults(inline, values);
        Assert.True(shared.ProgramBytes < expanded.ProgramBytes);
    }

    [Fact]
    public void Aliases_and_low_lane_conversions_preserve_values()
    {
        var (alias, plain, longer) = CodegenResultCases.AliasPrograms;
        CodegenResultCases.AssertAliasesCostNothing(RunToDone(alias), RunToDone(plain), RunToDone(longer));
        CodegenResultCases.AssertLowLane(RunToDone(CodegenResultCases.LowLane("u16")), RunToDone(CodegenResultCases.LowLane("u8")));
        AssertResults(CodegenResultCases.PositionScan(6141), "hits=2");
    }

    [Fact]
    public void Four_slot_fixed_collection_keeps_the_selected_element_and_evaluates_each_index_once() =>
        AssertResults(CodegenResultCases.FourSlots, CodegenResultCases.FourSlotResults);

    public static IEnumerable<object[]> EquivalentPrograms()
    {
        (string Source, string ByHand, string Expected, string What)[] pairs =
        [
            CodegenResultCases.StructCopyPrograms, CodegenResultCases.InitializerAssignmentPrograms,
            CodegenResultCases.DeclarationInitializerPrograms, CodegenResultCases.ReceiverReadPrograms,
            CodegenResultCases.UnionNestedAggregatePrograms, CodegenResultCases.InlineResultPrograms,
            CodegenResultCases.AggregateResultPrograms, CodegenResultCases.ConstArrayConstantIndexPrograms,
            CodegenResultCases.BoundArgumentPrograms, CodegenResultCases.RepeatedLoopAndValueHelperPrograms,
            .. new[] { "constant", "named constant", "constant expression", "runtime", "in a helper", "nested field",
                "value helper", "value helper at a parameter index", "runtime, written after" }.Select(CodegenResultCases.RefLocalPrograms),
        ];
        foreach (var pair in pairs) yield return [pair.Source, pair.ByHand, pair.Expected];
    }

    [Theory]
    [MemberData(nameof(EquivalentPrograms))]
    public void Equivalent_programs_agree(string source, string byHand, string expected)
    {
        AssertResults(source, expected);
        AssertResults(byHand, expected);
    }

    [Theory]
    [MemberData(nameof(Arithmetic))]
    public void Runtime_arithmetic_returns_the_language_result(string type, string expression, int expected) =>
        AssertResults(RuntimeArithmeticCases.Source(type, expression), $"result={expected}");

    private static CodegenRun<MegaDriveMachine> AssertResults(string source, string expected, string? directory = null)
    {
        var run = RunToDone(source, directory);
        run.AssertValues(expected);
        return run;
    }

    private static CodegenRun<MegaDriveMachine> RunToDone(string source, string? directory = null)
    {
        var image = Build(source, directory);
        var session = new MegaDriveDebugSession();
        session.LoadRomBytes(image.Rom, standard: "ntsc");
        var machine = session.CurrentMachine!;
        var bus = machine.Core.Bus;
        var variables = image.Variables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        var done = variables.Single(v => CodegenRun<MegaDriveMachine>.IsDone(v.Name));
        session.WriteMemory(0xFF8000, Enumerable.Repeat((byte)0x99, 0x8000).ToArray());
        for (int i = 0; i < 1_000_000 && bus.ReadByte((uint)done.Address) != 1; ++i)
            machine.StepInstruction(out _);
        Assert.Equal(0, bus.ReadByte(0xFF8000));
        var run = new CodegenRun<MegaDriveMachine>("Mega Drive", machine, variables, address => bus.ReadByte((uint)address),
            [], machine.Cycles, image.Owners.Sum(owner => owner.Length));
        run.AssertValues("done=1");
        return run;
    }

    [Fact]
    public void Word_arithmetic_keeps_the_full_count_and_handles_signed_overflow_and_zero()
    {
        AssertResults("""
            void Main()
            {
                i16 min = -32768; i16 minus = -1; i16 zero = 0;
                i16 quotient = min / minus; i16 rest = min % minus;
                i16 q = min / zero; i16 r = min % zero;
                u16 count = 256; u16 n = 40001; u16 d = 3;
                i16 sign = min >> count; u16 shifted = n << count;
                u16 product = n * d; u16 whole = n / d; u16 part = n % d;
                u8 done = 1;
            }
            """, "quotient=-32768 rest=0 q=1 r=-32768 sign=-1 shifted=0 product=54467 whole=13333 part=2");
    }

    [Fact]
    public void Packed_fields_and_array_elements_work_at_odd_addresses_and_copy_past_byte_256()
    {
        var run = AssertResults("""
            struct Packet { u8 tag; u16 value; }
            void Main()
            {
                Packet packets[2];
                u16 a[130];
                u16 b[130];
                u8 i = 1;
                packets[i].value = 4660;
                a[0] = packets[i].value;
                a[129] = 43981;
                for (u8 k = 0; k < 130; k++) { b[k] = a[k]; }
                i = 129;
                b[i] += 1;
                u16 result = b[i];
                u8 done = 1;
            }
            """, "packets[0].value=0 packets[1].value=4660 b[0]=4660 b[128]=0 a[129]=43981 result=43982");
        var field = run.Variables["packets[1].value"].Address;
        var element = run.Variables["b[129]"].Address;
        Assert.True((field & element & 1) != 0, "The test needs odd addresses for both words.");
        Assert.Equal(0xCE, run.Machine.Core.Bus.ReadByte((uint)element));
        Assert.Equal(0xAB, run.Machine.Core.Bus.ReadByte((uint)element + 1));
    }

    private static Func<string, byte> Run(MegaDriveImage image)
    {
        var session = new MegaDriveDebugSession();
        session.LoadRomBytes(image.Rom, standard: "ntsc");
        session.RunFrame(3);
        var symbols = SymbolFileProjection.ParseSymbols(image.SymbolFile());
        return name => session.ReadMemory((uint)symbols[name].Address, 1).Bytes[0];
    }

    [Fact]
    public void The_cartridge_boots_and_a_shared_body_updates_a_static_field_from_an_array()
    {
        var image = Build(File.ReadAllText(TestRepository.File("samples/byte-checksum/checksum.rcs")));
        var rom = image.Rom;
        Assert.Equal("SEGA MEGA DRIVE", Encoding.ASCII.GetString(rom, 0x100, 15));
        Assert.Equal(rom.Length - 1, BinaryPrimitives.ReadInt32BigEndian(rom.AsSpan(0x1A4)));
        int sum = 0;
        for (int i = 0x200; i < rom.Length; i += 2) sum += rom[i] * 256 + rom[i + 1];
        Assert.Equal((ushort)sum, BinaryPrimitives.ReadUInt16BigEndian(rom.AsSpan(0x18E)));
        Assert.Equal(1, image.Costs.Functions.Single(f => f.Function == "Checksum.Add").Copies);

        var read = Run(image);
        Assert.Equal(0, read("$fault"));
        Assert.Equal(34, read("packet[3]"));
        Assert.Equal(221, read("Checksum.sum"));
        Assert.Equal(image.Symbols.Single(s => s.Name == "Checksum.sum").Address, Assert.Single(image.Storage).Address);
        Assert.Equal(221, read("result"));
    }

    [Fact]
    public void Startup_unlocks_the_video_ports_on_a_console_with_TMSS()
    {
        var session = new MegaDriveDebugSession();
        session.LoadRomBytes(Build("void Main() { }").Rom);
        Assert.True((session.CurrentMachine!.Core.Bus.ReadByte(0xA10001) & 15) != 0, "The emulator no longer models a console with TMSS.");

        session.RunFrame();

        Assert.Equal("SEGA"u8.ToArray(), session.CurrentMachine!.Core.Bus.TmssRegister.ToArray());
    }

    [Fact]
    public void An_illegal_instruction_reports_a_fault_instead_of_returning_to_the_program()
    {
        var image = Build("void Main() { u8 finished = 1; }");
        int entry = image.Symbols.Single(symbol => symbol.Name == "Main()").Address;
        BinaryPrimitives.WriteUInt16BigEndian(image.Rom.AsSpan(entry), 0x4AFC); // ILLEGAL

        var read = Run(image);
        Assert.Equal(1, read("$fault"));
        Assert.Equal(0, read("finished"));
    }

    [Fact]
    public void Indexed_reads_and_branches_keep_bytes_live_without_expression_scratch()
    {
        var image = Build("""
            const u8 Price[] = [60, 90, 130];
            inline u8 Cost(u8 n) => Price[n] + 5;
            void Main()
            {
                u8 index = 2;
                u8 items[3];
                items[index] = Cost(index);
                bool expensive = items[index] > 100;
                u8 result = expensive && items[0] == 0 ? items[index] - 3 : 1;
                i8 delta = -8;
                if (delta < 0 && result != 0) { result ^= 5; }
                u8 mask = (result & 15) | 16;
            }
            """);
        var read = Run(image);
        Assert.Equal(0, read("$fault"));
        Assert.Equal(1, read("expensive"));
        Assert.Equal(129, read("result"));
        Assert.Equal(17, read("mask"));
        Assert.DoesNotContain(image.Storage, slot => slot.Construct == "expression value");
    }

    [Fact]
    public void Indexed_fields_use_the_element_stride()
    {
        var read = Run(Build("""
            struct Point { u8 x; u8 y; }
            void Main()
            {
                Point path[3];
                u8 index = 2;
                path[index].y = 63;
                u8 result = path[2].y;
            }
            """));

        Assert.Equal(63, read("result"));
    }

    [Fact]
    public void A_caller_and_callee_keep_their_own_live_values_when_registers_run_out()
    {
        var image = Build("""
            u8 Mix(u8 x) => (x + 1) ^ ((x + 2) | ((x + 3) & ((x + 4) ^ ((x + 5) | ((x + 6) & (x + 7))))));
            void Main()
            {
                u8 user_fn_Mix = 21;
                u8 result = user_fn_Mix + Mix(user_fn_Mix) + Mix(user_fn_Mix) + Mix(user_fn_Mix);
            }
            """);
        Assert.Single(image.Costs.Functions, f => f.Function == "Mix" && f.Copies == 1);
        Assert.Contains(image.Storage, slot => slot.Function == "Main" && slot.Construct == "expression value");
        Assert.Contains(image.Storage, slot => slot.Function == "Mix" && slot.Construct == "expression value");

        var read = Run(image);
        Assert.Equal(0, read("$fault"));
        Assert.Equal(24, read("result"));
    }

    [Fact]
    public void The_reset_vector_shared_calls_and_symbols_reach_code_above_64_KiB()
    {
        var program = Prepare(File.ReadAllText(TestRepository.File("samples/byte-checksum/checksum.rcs")));
        var image = MegaDriveRomCompiler.Compile(program, origin: 0x10000);
        var symbols = SymbolFileProjection.ParseSymbols(image.SymbolFile());
        Assert.True(symbols["Main()"].Address > ushort.MaxValue);
        Assert.All(image.Owners, run => Assert.True(run.Address > ushort.MaxValue));

        var read = Run(image);
        Assert.Equal(0, read("$fault"));
        Assert.Equal(221, read("result"));
    }

    [Fact]
    public void Byte_arithmetic_wraps_and_handles_large_counts_and_zero_divisors()
    {
        var read = Run(Build("""
            void Main()
            {
                u8 a = 200; u8 b = 7; u8 zero = 0; u8 count = 64;
                i8 x = -100; i8 y = 7;
                u8 product = a * b;
                u8 quotient = a / b;
                u8 rest = a % b;
                i8 divided = x / y;
                i8 remainder = x % y;
                i8 negative = x >> 2;
                u8 large = a << count;
                u8 overflow = a / zero;
                u8 original = a % zero;
                i8 positive = x / zero;
                i8 minusOne = y / zero;
                i8 unchanged = x % zero;
            }
            """));
        Assert.Equal(0, read("$fault"));
        Assert.Equal(120, read("product"));
        Assert.Equal(28, read("quotient"));
        Assert.Equal(4, read("rest"));
        Assert.Equal(242, read("divided"));
        Assert.Equal(254, read("remainder"));
        Assert.Equal(231, read("negative"));
        Assert.Equal(0, read("large"));
        Assert.Equal(255, read("overflow"));
        Assert.Equal(200, read("original"));
        Assert.Equal(1, read("positive"));
        Assert.Equal(255, read("minusOne"));
        Assert.Equal(156, read("unchanged"));
    }
}
