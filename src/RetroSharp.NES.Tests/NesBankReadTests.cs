namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>bank_read</c> hardware work on the NES (#3346, #4821): inherits the cross-target observable contract and
/// verifies MMC3 R6 cross-bank reads from switchable R6 program banks into R6 data banks with R6 restoration.
/// </summary>
public sealed class NesBankReadTests : BankReadTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void Bank_read_from_banked_r6_code_switches_r6_and_restores_caller_bank()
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

        var capacity = NesBankCrossing.ProgramOutgrowsFixedPrg with
        {
            R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes,
        };
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sdkPluginRegistry: plugins,
            programCapacity: capacity);

        // Precondition: code spans multiple R6 program banks and payload is placed in a separate R6 data bank.
        NesBankCrossing.AssertCodeBanked(build);
        var programSegments = NesBankCrossing.AssertProgramBanks(build, banks: 2);
        var dataSegment = Assert.Single(build.Report.Segments, segment => segment.Owner == "banked-data:payload");
        Assert.DoesNotContain(programSegments, segment => segment.PhysicalBank == dataSegment.PhysicalBank);

        var variables = build.Report.UserVariables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        var run = Target.Run(new TargetBuild(build.Rom, variables, CpuWorkUpper: null, CodeBytes: 0));
        run.RunUntil("done", 1);

        var expectedSum = 0;
        for (var i = 250; i < 260; i++) expectedSum += payload[i];

        Assert.Equal(11, run.Byte("before"));
        Assert.Equal(payload[0], run.Byte("a"));
        Assert.Equal(22, run.Byte("mid"));
        Assert.Equal(payload[299], run.Byte("b"));
        Assert.Equal(payload[599], run.Byte("c"));
        Assert.Equal(expectedSum, run.Word("sum"));
        Assert.Equal((byte)(payload[10] + payload[300]), run.Byte("combo"));
        Assert.Equal(payload[payload[0]], run.Byte("nested"));
        Assert.Equal(payload[599] + 256, run.Word("widened"));
        Assert.Equal(1, run.Byte("cond"));
        Assert.Equal(
            (byte)(payload[41] + payload[83] + payload[127] + payload[173] + payload[331] + payload[379] + payload[421] + payload[467]),
            run.Byte("check"));
        Assert.Equal(33, run.Byte("after"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Multi_bank_read_from_banked_r6_code_reports_segments_and_restores_caller_bank()
    {
        var big = PatternBytes(20_000);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("big_data", big));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 c0 = read_bank("big_data", 0);
                u8 c8191 = read_bank("big_data", 8191);
                u8 c8192 = read_bank("big_data", 8192);
                u8 c16383 = read_bank("big_data", 16383);
                u8 c16384 = read_bank("big_data", 16384);
                u8 cLast = read_bank("big_data", 19999);
                u8 combo = (u8)(read_bank("big_data", 8191) + read_bank("big_data", 16384));
                u8 nested = read_bank("big_data", (u16)read_bank("big_data", 8192) + 16384);
                u8 done = 1;
            }
            """;

        var capacity = NesBankCrossing.ProgramOutgrowsFixedPrg with
        {
            R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes,
        };
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sdkPluginRegistry: plugins,
            programCapacity: capacity);

        NesBankCrossing.AssertCodeBanked(build);
        var programSegments = NesBankCrossing.AssertProgramBanks(build, banks: 2);
        var dataSegments = build.Report.Segments.Where(segment => segment.Owner == "banked-data:big_data").ToArray();
        Assert.Equal(3, dataSegments.Length);
        Assert.Equal(big.Length, dataSegments.Sum(segment => segment.Length));
        var programBanks = programSegments.Select(segment => segment.PhysicalBank).ToHashSet();
        Assert.All(dataSegments, segment => Assert.DoesNotContain(segment.PhysicalBank, programBanks));

        var variables = build.Report.UserVariables.Select(v => new CodegenVariable(v.Name, v.Type, v.Address, v.Size)).ToArray();
        var run = Target.Run(new TargetBuild(build.Rom, variables, CpuWorkUpper: null, CodeBytes: 0));
        run.RunUntil("done", 1);

        Assert.Equal(big[0], run.Byte("c0"));
        Assert.Equal(big[8191], run.Byte("c8191"));
        Assert.Equal(big[8192], run.Byte("c8192"));
        Assert.Equal(big[16383], run.Byte("c16383"));
        Assert.Equal(big[16384], run.Byte("c16384"));
        Assert.Equal(big[19999], run.Byte("cLast"));
        Assert.Equal((byte)(big[8191] + big[16384]), run.Byte("combo"));
        Assert.Equal(big[big[8192] + 16384], run.Byte("nested"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }
}
