namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Compiles_video_api_calls_to_an_ines_rom()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  Palette.Set(0, 15);
                                  Palette.Set(1, 39);
                                  Palette.Set(2, 22);
                                  Palette.Set(3, 48);
                                  Tilemap.Set(14, 12, 1);
                                  Tilemap.Set(15, 12, 2);
                                  Tilemap.Set(16, 12, 1);
                                  Tilemap.Set(15, 13, 3);
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        Assert.Equal(16 + (32 * 1_024) + (8 * 1_024), rom.Length);
        Assert.Equal((byte)'N', rom[0]);
        Assert.Equal((byte)'E', rom[1]);
        Assert.Equal((byte)'S', rom[2]);
        Assert.Equal(0x1A, rom[3]);
        Assert.Equal(2, rom[4]);
        Assert.Equal(1, rom[5]);

        var prg = rom.Skip(16).Take(32 * 1024).ToArray();
        var chr = rom.Skip(16 + 32 * 1024).Take(8 * 1024).ToArray();

        Assert.Equal(0x00, prg[^4]);
        Assert.Equal(0x80, prg[^3]);
        Assert.Contains(chr, b => b != 0);
    }

    [Fact]
    public void Compiles_while_with_large_body_using_far_condition_trampoline()
    {
        var repeatedBody = string.Join(Environment.NewLine, Enumerable.Repeat("x += 1;", 120));
        var source = $$"""
                       void Main() {
                           Video.Init();
                           u8 x = 0;
                           while (x != 1) {
                               {{repeatedBody}}
                           }
                       }
                       """;

        _ = ExplicitPortable2DTestHost.Nes.CompileSource(source);
    }

    [Fact]
    public void Struct_member_access_copies_between_adjacent_zero_page_word_fields()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport("""
            struct Vec2 {
                i16 x;
                i16 y;
            }

            void Main() {
                Video.Init();
                Vec2 position;
                position.x = -300;
                position.y = position.x;
                u8 done = 1;
                while (true) { }
            }
            """);

        NesCodegenRun.Run(build).AssertValues("position.x=-300 position.y=-300");
        AssertAdjacentZeroPageFields(build, "position.x", "position.y");
    }

    [Fact]
    public void Compiles_u16_i16_locals_and_struct_fields_as_adjacent_zero_page_words()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport("""
            struct Position {
                u8 tag;
                u16 x;
                i16 y;
            }

            void Main() {
                Position position = { tag: 1, x: 300u16, y: -2i16 };
                u16 total = position.x + 20u16;
                total -= 5u16;
                if (total == 315u16) {
                    position.y += 3i16;
                }
                if (position.y > 0i16) {
                    position.x = total;
                }
                u8 done = 1;
                while (true) { }
            }
            """);

        NesCodegenRun.Run(build).AssertValues("position.tag=1 position.x=315 position.y=1 total=315");
        AssertAdjacentZeroPageFields(build, "position.tag", "position.x", "position.y");
    }

    [Fact]
    public void Compiles_runtime_while_condition_as_direct_branching()
    {
        var run = NesCodegenRun.Run(CodegenResultCases.Fragment(
            "",
            "",
            """
            u8 x = 0;
            u8 passes = 0;
            while (x < 3) {
                x += 1;
                passes += 1;
            }
            """));

        run.AssertValues("x=3 passes=3");
        // About 113 cycles today for three passes and the test that leaves, with a quarter of
        // headroom; a helper call or a jump through a trampoline on each test costs more.
        run.AssertSpanWithin(140, "a three-pass while loop");
    }

    // The encoding of a loop's conditional branch is the contract here: a relative branch while its
    // target is in reach, a branch over a JMP once it is not. The loop runs, and the checks find the
    // compare by its bound in the code between the loop's labels, rather than by the address of the
    // loop variable, whichever way the loop is laid out.
    [Fact]
    public void Compiles_short_for_loop_condition_as_direct_relative_branch_without_trampoline()
    {
        const string source = """
                              void Main() {
                                  u8 x = 0;
                                  for (u8 i = 0; i < 3; i += 1) {
                                      x += 1;
                                  }
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        NesCodegenRun.Run(build).AssertValues("x=3");
        var prg = build.Rom.Skip(16).Take(32 * 1024).ToArray();

        var branch = LoopConditionBranch(build, prg, bound: 3);
        Assert.False(prg[branch + 1] == 0x03 && prg[branch + 2] == 0x4C, "a short loop needs no branch over a JMP.");
    }

    [Fact]
    public void Compiles_long_for_loop_condition_with_linker_relaxation()
    {
        var body = string.Join(Environment.NewLine, Enumerable.Repeat("x += 1;", 40));
        var source = $$"""
                       void Main() {
                           u8 x = 0;
                           for (u8 i = 0; i < 1; i += 1) {
                       {{body}}
                           }
                           u8 done = 1;
                           while (true) { }
                       }
                       """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        NesCodegenRun.Run(build).AssertValues("x=40");
        var prg = build.Rom.Skip(16).Take(32 * 1024).ToArray();

        var branch = LoopConditionBranch(build, prg, bound: 1);
        Assert.True(prg[branch + 1] == 0x03 && prg[branch + 2] == 0x4C, "the loop's branch past its 40-statement body should be relaxed to a branch over a JMP.");
        var jumpTarget = ReadLittleEndian16(prg, branch + 3);
        Assert.True(
            Math.Abs(jumpTarget - (0x8000 + branch)) > 127,
            "the relaxed branch should jump further than a relative branch reaches.");
    }

    // The offset in the PRG of the BCC or BCS that follows CMP #bound in the loop's code, which the
    // build report delimits with the loop's labels: the only such pair there.
    private static int LoopConditionBranch(NesRomBuildResult build, byte[] prg, byte bound)
    {
        var symbols = build.Report.CodeSymbols.Select(symbol => (symbol.Key, symbol.Value.PhysicalOffset)).ToList();
        var loop = SymbolBytes(
            prg,
            symbols,
            symbols.Single(symbol => symbol.Key.StartsWith("for_start_", StringComparison.Ordinal)).Key,
            symbols.Single(symbol => symbol.Key.StartsWith("for_end_", StringComparison.Ordinal)).Key);
        var branches = new List<int>();
        for (var compare = IndexOfSequence(loop, [0xC9, bound]); compare >= 0; compare = IndexOfSequence(loop, [0xC9, bound], compare + 1))
        {
            if (compare + 2 < loop.Count && loop[compare + 2] is 0x90 or 0xB0)
            {
                branches.Add(loop.Offset + compare + 2);
            }
        }

        Assert.True(
            branches.Count == 1,
            $"CMP #{bound} followed by BCC or BCS appears {branches.Count} times in the loop's code, not once: the test no longer finds the loop's condition.");
        return branches[0];
    }

    [Fact]
    public void Compiles_multiple_long_control_flow_branches_without_rebuilding_the_rom()
    {
        static string Increments(int count) =>
            string.Join(Environment.NewLine, Enumerable.Repeat("total += 1;", count));

        var source = $$"""
                       void Main() {
                           u8 total = 0;
                           for (u8 i = 0; i < 1; i += 1) {
                       {{Increments(24)}}
                           }
                           for (u8 j = 0; j < 1; j += 1) {
                       {{Increments(20)}}
                           }
                           u8 firstGuard = 0;
                           while (firstGuard < 1) {
                       {{Increments(20)}}
                               firstGuard += 1;
                           }
                           u8 secondGuard = 0;
                           while (secondGuard < 1) {
                       {{Increments(16)}}
                               secondGuard += 1;
                           }
                           if (total == 80) {
                       {{Increments(20)}}
                           } else {
                               total = 0;
                           }
                           if (total != 0) {
                       {{Increments(20)}}
                           }
                           u8 done = 1;
                           while (true) { }
                       }
                       """;

        var builds = new[]
        {
            ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source),
            ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source),
            ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(source),
        };

        foreach (var build in builds)
        {
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name);
            var cpu = new NesTestCpu(build.Rom);

            cpu.RunFrames(8);

            Assert.Equal(120, cpu.Ram(variables["total"].Address));
            Assert.Equal(1, cpu.Ram(variables["done"].Address));
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(
                cpu.PpuWrites,
                cpu.IsUnsafe);
            Assert.DoesNotContain(
                cpu.OamWrites,
                cpu.IsUnsafe);
        }
    }

    [Fact]
    public void Compiles_long_compound_boolean_conditions_without_relative_branch_overflow()
    {
        var trueLeaves = string.Join(
            " && ",
            Enumerable.Repeat(
                "byteValue == 7 && byteValue >= 7 && byteValue > 6 && byteValue <= 7 && wordValue == 300 && wordValue < 301 && wordValue > 299 && wordValue <= 300",
                6));
        var falseLeaves = string.Join(
            " || ",
            Enumerable.Repeat(
                "byteValue == 255 || byteValue < 7 || byteValue > 7 || byteValue <= 6 || wordValue != 300 || wordValue >= 301 || wordValue > 300 || wordValue <= 299",
                6));
        var source = $$"""
                       void Main() {
                           u8 byteValue = 7;
                           u16 wordValue = 300;
                           bool andValue = {{trueLeaves}};
                           bool orValue = {{falseLeaves}};
                           bool notValue = !({{falseLeaves}});
                           u8 branchValue = 0;
                           if ({{trueLeaves}}) {
                               branchValue += 1;
                           }
                           if ({{falseLeaves}}) {
                               branchValue += 8;
                           } else {
                               branchValue += 2;
                           }
                           u16 skippedAndRhs = 0x7BAD;
                           u16 skippedOrRhs = 0x6CAE;
                           u8 shortCircuitValue = 0;
                           if (byteValue != 7 && skippedAndRhs == wordValue) {
                               shortCircuitValue |= 1;
                           }
                           if (byteValue == 7 || skippedOrRhs == wordValue) {
                               shortCircuitValue |= 2;
                           }
                           u8 loopGuard = 1;
                           u8 loopCount = 0;
                           while (loopGuard != 0 && ({{trueLeaves}})) {
                               loopCount += 1;
                               loopGuard = 0;
                           }
                           u8 done = 1;
                           while (true) { }
                       }
                       """;

        var builds = new[]
        {
            ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source),
            ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(source),
        };

        Assert.Equal(0, (builds[0].Rom[6] >> 4) | (builds[0].Rom[7] & 0xF0));
        Assert.Equal(4, (builds[1].Rom[6] >> 4) | (builds[1].Rom[7] & 0xF0));
        foreach (var build in builds)
        {
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name);
            var skippedAndRhsAddress = variables["skippedAndRhs"].Address;
            var skippedOrRhsAddress = variables["skippedOrRhs"].Address;
            var cpu = new NesTestCpu(build.Rom)
            {
                TracedRamReadBytes = new HashSet<ushort>
                {
                    skippedAndRhsAddress,
                    checked((ushort)(skippedAndRhsAddress + 1)),
                    skippedOrRhsAddress,
                    checked((ushort)(skippedOrRhsAddress + 1)),
                },
            };

            cpu.RunFrames(12);

            Assert.Equal(1, cpu.Ram(variables["andValue"].Address));
            Assert.Equal(0, cpu.Ram(variables["orValue"].Address));
            Assert.Equal(1, cpu.Ram(variables["notValue"].Address));
            Assert.Equal(3, cpu.Ram(variables["branchValue"].Address));
            Assert.Equal(2, cpu.Ram(variables["shortCircuitValue"].Address));
            Assert.Empty(cpu.RamByteReads);
            Assert.Equal(1, cpu.Ram(variables["loopCount"].Address));
            Assert.Equal(1, cpu.Ram(variables["done"].Address));
        }
    }

    // The build placed the fields one after another in zero page, where direct addressing reaches them.
    private static void AssertAdjacentZeroPageFields(NesRomBuildResult build, params string[] fields)
    {
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        for (var index = 1; index < fields.Length; index++)
        {
            var previous = variables[fields[index - 1]];
            Assert.True(
                variables[fields[index]].Address == previous.Address + previous.Size,
                $"{fields[index]} is at ${variables[fields[index]].Address:X4}, not right after {fields[index - 1]} at ${previous.Address:X4}.");
        }

        var last = variables[fields[^1]];
        Assert.True(last.Address + last.Size <= 0x100, $"{fields[^1]} ends at ${last.Address + last.Size:X4}, outside zero page.");
    }
}
