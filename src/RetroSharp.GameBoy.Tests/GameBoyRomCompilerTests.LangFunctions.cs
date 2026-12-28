namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Banked_indexed_ref_preserves_signed_i8_state_across_continuations()
    {
        const string moveBody = """
                                scratch.value = probe.velocityX;
                                if (scratch.value != -3) { scratch.failures++; }
                                probe.x = 60;
                                scratch.value = probe.x;
                                probe.x = scratch.value + direction;
                                if (probe.x != 59) { scratch.failures++; }
                                """;
        // Small banks split Move across switchable banks, so its state crosses continuations.
        var repeatedMoves = string.Concat(Enumerable.Repeat(moveBody, 8));
        var source = $$"""
                              type Pixel = i16;
                              struct Probe { Pixel x; i8 velocityX; }
                              struct Scratch { Pixel value; u8 failures; }
                              void Move(ref Probe probe, i8 direction, ref Scratch scratch)
                              {
                                  {{repeatedMoves}}
                              }
                              void Main()
                              {
                                  Video.Init();
                                  Probe probes[2];
                                  Scratch scratch;
                                  i8 direction = 0;
                                  u8 index = 0;
                                  probes[index].velocityX = -3;
                                  probes[index].x = 60;
                                  direction = -1;
                                  Move(ref probes[index], direction, ref scratch);
                                  Pixel indexedResult = probes[index].x;
                                  u8 indexedFailures = scratch.failures;
                                  probes[1].velocityX = -3;
                                  Move(ref probes[1], direction, ref scratch);
                                  Pixel constantResult = probes[1].x;
                                  u8 done = 1;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.SmallBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, 2);
        var indexedResult = Assert.Single(build.Report.UserVariables, variable => variable.Name == "indexedResult");
        var constantResult = Assert.Single(build.Report.UserVariables, variable => variable.Name == "constantResult");
        var indexedFailures = Assert.Single(build.Report.UserVariables, variable => variable.Name == "indexedFailures");
        var done = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done");
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(done.Address, 1);

        GameBoyBankCrossing.AssertEnteredProgramBanks(cpu, build, 2);
        Assert.Equal(59, cpu.Wram(indexedResult.Address) | (cpu.Wram((ushort)(indexedResult.Address + 1)) << 8));
        Assert.Equal(59, cpu.Wram(constantResult.Address) | (cpu.Wram((ushort)(constantResult.Address + 1)) << 8));
        Assert.Equal(0, cpu.Wram(indexedFailures.Address));
    }

    [Fact]
    public void Compiles_const_conditional_expressions_as_immediates_without_runtime_branch()
    {
        const string source = """
                              const UseFast = true;
                              const Speed = UseFast ? 2 : 0;

                              void Main() {
                                  Video.Init();
                                  u8 speed = Speed;
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0x3E, 0x02, 0xEA, 0x00, 0xC0]), "Const conditional expression should fold to one immediate store with no runtime conditional.");
    }

    [Fact]
    public void Nested_differences_keep_their_left_operand_for_arithmetic_and_comparisons()
    {
        const string source = """
            void Main()
            {
                u8 a = 9;
                u8 b = 4;
                u8 c = 8;
                u8 d = 2;
                u8 result = a - (b - d);
                u8 flags = 0;
                if ((a - b) < (c - d)) { flags |= 1; }
                d = 3;
                if ((a - b) == (c - d)) { flags |= 2; }
                if ((a - b) != (c - d)) { flags |= 4; }
                u8 done = 1;
                while (true) { }
            }
            """;

        GameBoyCodegenRun.Run(source).AssertValues("result=7 flags=3");
    }

    [Fact]
    public void Compiles_switch_case_with_half_open_range_as_direct_bounds_checks()
    {
        const string source = """
                              void Main() {
                                  u8 state = 2;
                                  u8 value;
                                  switch (state) {
                                      case 1..4 {
                                          value = 10;
                                      }
                                      default {
                                          value = 30;
                                      }
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0x3E, 0x0A, 0xEA, 0x01, 0xC0]), "Range switch case should share one direct branch body.");
        Assert.True(ContainsSequence(rom, [0x3E, 0x1E, 0xEA, 0x01, 0xC0]), "Default switch case should remain a direct fallback body.");
    }

}
