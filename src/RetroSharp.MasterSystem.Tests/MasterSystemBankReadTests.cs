namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>bank_read</c> hardware work on the Master System and Game Gear (#3346, #4821): inherits the cross-target
/// observable contract and verifies Sega mapper slot 2 cross-bank reads from switchable code banks into data banks.
/// </summary>
public abstract class MasterSystemBankReadTestBase : BankReadTests
{
    protected abstract MasterSystemProfile Profile { get; }

    [Fact]
    public void Bank_read_from_switchable_code_banks_switches_slot2_and_restores_flow_bank()
    {
        var payload = PatternBytes(600);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("payload", payload));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            u8 Mix(u16 x, u16 y)
            {
                u8 p = read_bank("payload", x);
                u8 q = read_bank("payload", y);
                if (p > q)
                {
                    return (u8)(p - q);
                }

                return (u8)(q - p);
            }

            void Main()
            {
                u8 before = 11;
                u8 a = read_bank("payload", 0);
                u8 a1 = read_bank("payload", 41);
                u8 a2 = read_bank("payload", 83);
                u8 a3 = read_bank("payload", 127);
                u8 a4 = read_bank("payload", 173);
                u8 a5 = read_bank("payload", 211);
                u8 a6 = read_bank("payload", 233);
                u8 m1 = Mix(10, 310);
                u8 m2 = Mix(50, 350);
                u8 mid = 22;
                u8 b = read_bank("payload", 299);
                u8 b1 = read_bank("payload", 331);
                u8 b2 = read_bank("payload", 379);
                u8 b3 = read_bank("payload", 421);
                u8 b4 = read_bank("payload", 467);
                u8 b5 = read_bank("payload", 509);
                u8 b6 = read_bank("payload", 547);
                u8 m3 = Mix(90, 490);
                u8 m4 = Mix(130, 530);
                u8 c = read_bank("payload", 599);
                u16 sum = 0;
                u16 i = 250;
                while (i < 260)
                {
                    sum += read_bank("payload", i);
                    i += 1;
                }
                u16 sum2 = 0;
                u16 j = 560;
                while (j < 570)
                {
                    sum2 += read_bank("payload", j);
                    j += 1;
                }
                u8 combo = (u8)(read_bank("payload", 10) + read_bank("payload", 300));
                u8 nested = read_bank("payload", read_bank("payload", 0));
                u16 widened = (u16)read_bank("payload", 599) + 256;
                u8 cond = 0;
                if (read_bank("payload", 123) == 206)
                {
                    cond = 1;
                }
                u8 check = (u8)(a1 + a2 + a3 + a4 + a5 + a6 + b1 + b2 + b3 + b4 + b5 + b6 + m1 + m2 + m3 + m4);
                u8 after = 33;
                u8 done = 1;
            }
            """;

        var result = MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
            source,
            MasterSystemBankCrossing.SmallBanks,
            sdkPluginRegistry: plugins,
            profile: Profile);

        // Precondition: code spans multiple switchable code banks and payload lives in a data bank below FirstCodeBank.
        MasterSystemBankCrossing.AssertMainInCodeBank(result);
        MasterSystemBankCrossing.AssertCodeBanks(result, banks: 2);
        Assert.True(result.CodeMap!.FirstCodeBank > MasterSystemSegaMapperBanking.FirstSwitchableBank,
            "Expected banked data bank before FirstCodeBank; the test no longer reads from a separate data bank.");

        var variables = result.UserVariables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        var run = Target.Run(new TargetBuild(result.Rom, variables, CpuWorkUpper: null, CodeBytes: 0));
        run.RunUntil("done", 1);

        var expectedSum = 0;
        for (var i = 250; i < 260; i++) expectedSum += payload[i];
        var expectedSum2 = 0;
        for (var j = 560; j < 570; j++) expectedSum2 += payload[j];

        Assert.Equal(11, run.Byte("before"));
        Assert.Equal(payload[0], run.Byte("a"));
        Assert.Equal(22, run.Byte("mid"));
        Assert.Equal(payload[299], run.Byte("b"));
        Assert.Equal(payload[599], run.Byte("c"));
        Assert.Equal(expectedSum, run.Word("sum"));
        Assert.Equal(expectedSum2, run.Word("sum2"));
        Assert.Equal((byte)(payload[10] + payload[300]), run.Byte("combo"));
        Assert.Equal(payload[payload[0]], run.Byte("nested"));
        Assert.Equal(payload[599] + 256, run.Word("widened"));
        Assert.Equal(1, run.Byte("cond"));
        byte MixOf(int x, int y) => payload[x] > payload[y] ? (byte)(payload[x] - payload[y]) : (byte)(payload[y] - payload[x]);
        Assert.Equal(
            (byte)(payload[41] + payload[83] + payload[127] + payload[173] + payload[211] + payload[233]
                   + payload[331] + payload[379] + payload[421] + payload[467] + payload[509] + payload[547]
                   + MixOf(10, 310) + MixOf(50, 350) + MixOf(90, 490) + MixOf(130, 530)),
            run.Byte("check"));
        Assert.Equal(33, run.Byte("after"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Multi_bank_read_from_switchable_code_banks_switches_chunks_and_restores_flow_bank()
    {
        var big = PatternBytes(20_000);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("big_data", big));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            u8 Mix(u16 x, u16 y)
            {
                u8 p = read_bank("big_data", x);
                u8 q = read_bank("big_data", y);
                if (p > q)
                {
                    return (u8)(p - q);
                }

                return (u8)(q - p);
            }

            void Main()
            {
                u8 c0 = read_bank("big_data", 0);
                u8 c1 = read_bank("big_data", 2048);
                u8 c2 = read_bank("big_data", 4096);
                u8 c3 = read_bank("big_data", 6144);
                u8 c4 = read_bank("big_data", 8192);
                u8 c5 = read_bank("big_data", 10240);
                u8 c6 = read_bank("big_data", 12288);
                u8 c16383 = read_bank("big_data", 16383);
                u8 c16384 = read_bank("big_data", 16384);
                u8 cLast = read_bank("big_data", 19999);
                u8 m1 = Mix(10, 16390);
                u8 m2 = Mix(4096, 18000);
                u8 m3 = Mix(8192, 19000);
                u8 m4 = Mix(12288, 19900);
                u8 combo = (u8)(read_bank("big_data", 16383) + read_bank("big_data", 16384));
                u8 nested = read_bank("big_data", (u16)read_bank("big_data", 16384) + 16384);
                u16 sum = 0;
                u16 i = 16380;
                while (i < 16388)
                {
                    sum += read_bank("big_data", i);
                    i += 1;
                }
                u16 sum2 = 0;
                u16 j = 19990;
                while (j < 19998)
                {
                    sum2 += read_bank("big_data", j);
                    j += 1;
                }
                u8 check = (u8)(c1 + c2 + c3 + c4 + c5 + c6 + m1 + m2 + m3 + m4);
                u8 done = 1;
            }
            """;

        var result = MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
            source,
            MasterSystemBankCrossing.SmallBanks,
            sdkPluginRegistry: plugins,
            profile: Profile);

        MasterSystemBankCrossing.AssertMainInCodeBank(result);
        MasterSystemBankCrossing.AssertCodeBanks(result, banks: 2);
        Assert.True(result.CodeMap!.FirstCodeBank >= MasterSystemSegaMapperBanking.FirstSwitchableBank + 2,
            "Expected 2 multi-bank data banks before FirstCodeBank.");

        var variables = result.UserVariables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        var run = Target.Run(new TargetBuild(result.Rom, variables, CpuWorkUpper: null, CodeBytes: 0));
        run.RunUntil("done", 1);

        byte MixOf(int x, int y) => big[x] > big[y] ? (byte)(big[x] - big[y]) : (byte)(big[y] - big[x]);
        var expectedSum = 0;
        for (var i = 16380; i < 16388; i++) expectedSum += big[i];
        var expectedSum2 = 0;
        for (var j = 19990; j < 19998; j++) expectedSum2 += big[j];

        Assert.Equal(big[0], run.Byte("c0"));
        Assert.Equal(big[16383], run.Byte("c16383"));
        Assert.Equal(big[16384], run.Byte("c16384"));
        Assert.Equal(big[19999], run.Byte("cLast"));
        Assert.Equal((byte)(big[16383] + big[16384]), run.Byte("combo"));
        Assert.Equal(big[big[16384] + 16384], run.Byte("nested"));
        Assert.Equal(expectedSum, run.Word("sum"));
        Assert.Equal(expectedSum2, run.Word("sum2"));
        Assert.Equal(
            (byte)(big[2048] + big[4096] + big[6144] + big[8192] + big[10240] + big[12288]
                   + MixOf(10, 16390) + MixOf(4096, 18000) + MixOf(8192, 19000) + MixOf(12288, 19900)),
            run.Byte("check"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }
}

public sealed class MasterSystemBankReadTests : MasterSystemBankReadTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    protected override MasterSystemProfile Profile => MasterSystemProfile.MasterSystem;
}

public sealed class GameGearBankReadTests : MasterSystemBankReadTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    protected override MasterSystemProfile Profile => MasterSystemProfile.GameGear;
}
