namespace RetroSharp.MegaDrive.Tests;

using System.Buffers.Binary;
using System.Text;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

public sealed class CartridgeTests
{
    private static IFrontendProgram Prepare(string source) => Portable2DFrontend.Instance.Prepare(
        new(source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities));

    private static MegaDriveImage Build(string source) => MegaDriveRomCompiler.Compile(Prepare(source));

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
