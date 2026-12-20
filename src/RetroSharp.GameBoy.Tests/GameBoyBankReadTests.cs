namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>bank_read</c> hardware work on the Game Boy (#3346, #4821): inherits the cross-target observable contract and
/// verifies MBC1 cross-bank reads from switchable code banks into switchable data banks with flow-bank restoration.
/// </summary>
public sealed class GameBoyBankReadTests : BankReadTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Bank_read_from_switchable_code_banks_switches_to_data_bank_and_restores_flow_bank()
    {
        var payload = PatternBytes(600);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("payload", payload));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 before = 11;
                u8 a = read_bank("payload", 0);
                u8 a1 = read_bank("payload", 41);
                u8 a2 = read_bank("payload", 83);
                u8 a3 = read_bank("payload", 127);
                u8 a4 = read_bank("payload", 173);
                u8 mid = 22;
                u8 b = read_bank("payload", 299);
                u8 b1 = read_bank("payload", 331);
                u8 b2 = read_bank("payload", 379);
                u8 b3 = read_bank("payload", 421);
                u8 b4 = read_bank("payload", 467);
                u8 c = read_bank("payload", 599);
                u16 sum = 0;
                u16 i = 250;
                while (i < 260)
                {
                    sum += read_bank("payload", i);
                    i += 1;
                }
                u8 combo = (u8)(read_bank("payload", 10) + read_bank("payload", 300));
                u8 nested = read_bank("payload", read_bank("payload", 0));
                u16 widened = (u16)read_bank("payload", 599) + 256;
                u8 cond = 0;
                if (read_bank("payload", 123) == 206)
                {
                    cond = 1;
                }
                u8 check = (u8)(a1 + a2 + a3 + a4 + b1 + b2 + b3 + b4);
                u8 after = 33;
                u8 done = 1;
            }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sdkPluginRegistry: plugins,
            programCapacity: GameBoyBankCrossing.SmallBanks);

        // Precondition: code spans multiple switchable banks and payload sits in a separate data bank after them.
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:generated_rom_table_payload");

        var cpu = new GameBoyTestCpu(build.Rom);
        var doneAddress = build.Report.UserVariables.Single(v => v.Name == "done").Address;
        cpu.RunFrames(4);

        Assert.Equal(1, cpu.Wram(doneAddress));
        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);
        GameBoyBankCrossing.AssertSelectedDataBanks(cpu, build, fromWrite: 0);
        GameBoyBankCrossing.AssertBankWritesKeepTheRunningCode(cpu);
        GameBoyBankCrossing.AssertEnteredProgramBanks(cpu, build, banks: 2);

        int ByteOf(string name) => cpu.Wram(build.Report.UserVariables.Single(v => v.Name == name).Address);
        int WordOf(string name)
        {
            var address = build.Report.UserVariables.Single(v => v.Name == name).Address;
            return cpu.Wram(address) | (cpu.Wram((ushort)(address + 1)) << 8);
        }

        var expectedSum = 0;
        for (var i = 250; i < 260; i++) expectedSum += payload[i];

        Assert.Equal(11, ByteOf("before"));
        Assert.Equal(payload[0], ByteOf("a"));
        Assert.Equal(22, ByteOf("mid"));
        Assert.Equal(payload[299], ByteOf("b"));
        Assert.Equal(payload[599], ByteOf("c"));
        Assert.Equal(expectedSum, WordOf("sum"));
        Assert.Equal((byte)(payload[10] + payload[300]), ByteOf("combo"));
        Assert.Equal(payload[payload[0]], ByteOf("nested"));
        Assert.Equal(payload[599] + 256, WordOf("widened"));
        Assert.Equal(1, ByteOf("cond"));
        Assert.Equal(
            (byte)(payload[41] + payload[83] + payload[127] + payload[173] + payload[331] + payload[379] + payload[421] + payload[467]),
            ByteOf("check"));
        Assert.Equal(33, ByteOf("after"));
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Multi_bank_read_from_switchable_code_banks_switches_chunks_and_restores_flow_bank()
    {
        var big = PatternBytes(20_000);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("big_data", big));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 c0 = read_bank("big_data", 0);
                u8 c1 = read_bank("big_data", 2048);
                u8 c2 = read_bank("big_data", 4096);
                u8 c3 = read_bank("big_data", 6144);
                u8 c4 = read_bank("big_data", 8192);
                u8 c5 = read_bank("big_data", 10240);
                u8 c6 = read_bank("big_data", 12288);
                u8 c7 = read_bank("big_data", 14336);
                u8 c16383 = read_bank("big_data", 16383);
                u8 c16384 = read_bank("big_data", 16384);
                u8 c8 = read_bank("big_data", 17408);
                u8 c9 = read_bank("big_data", 18432);
                u8 cLast = read_bank("big_data", 19999);
                u16 sum = 0;
                u16 i = 16380;
                while (i < 16388)
                {
                    sum += read_bank("big_data", i);
                    i += 1;
                }
                u8 combo = (u8)(read_bank("big_data", 16383) + read_bank("big_data", 16384));
                u8 nested = read_bank("big_data", (u16)read_bank("big_data", 16384) + 16384);
                u8 check = (u8)(c1 + c2 + c3 + c4 + c5 + c6 + c7 + c8 + c9);
                u8 done = 1;
            }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sdkPluginRegistry: plugins,
            programCapacity: GameBoyBankCrossing.SmallBanks);

        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 2);

        var cpu = new GameBoyTestCpu(build.Rom);
        var doneAddress = build.Report.UserVariables.Single(v => v.Name == "done").Address;
        cpu.RunFrames(4);

        Assert.Equal(1, cpu.Wram(doneAddress));
        GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);
        GameBoyBankCrossing.AssertSelectedDataBanks(cpu, build, fromWrite: 0);
        GameBoyBankCrossing.AssertBankWritesKeepTheRunningCode(cpu);
        GameBoyBankCrossing.AssertEnteredProgramBanks(cpu, build, banks: 2);

        int ByteOf(string name) => cpu.Wram(build.Report.UserVariables.Single(v => v.Name == name).Address);
        int WordOf(string name)
        {
            var address = build.Report.UserVariables.Single(v => v.Name == name).Address;
            return cpu.Wram(address) | (cpu.Wram((ushort)(address + 1)) << 8);
        }

        var expectedSum = 0;
        for (var i = 16380; i < 16388; i++) expectedSum += big[i];

        Assert.Equal(big[0], ByteOf("c0"));
        Assert.Equal(big[16383], ByteOf("c16383"));
        Assert.Equal(big[16384], ByteOf("c16384"));
        Assert.Equal(big[19999], ByteOf("cLast"));
        Assert.Equal(expectedSum, WordOf("sum"));
        Assert.Equal((byte)(big[16383] + big[16384]), ByteOf("combo"));
        Assert.Equal(big[big[16384] + 16384], ByteOf("nested"));
        Assert.Equal(
            (byte)(big[2048] + big[4096] + big[6144] + big[8192] + big[10240] + big[12288] + big[14336] + big[17408] + big[18432]),
            ByteOf("check"));
        Assert.Equal(0, cpu.ResetCount);
    }
}
