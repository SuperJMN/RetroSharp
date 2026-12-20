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
                              class Probe { Pixel x; i8 velocityX; }
                              class Scratch { Pixel value; u8 failures; }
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
    public void Compiles_nested_variable_subtraction_without_reusing_expression_scratch()
    {
        const string source = """
                              void Main() {
                                  u8 a = 10;
                                  u8 b = 7;
                                  u8 c = 2;
                                  u8 result = a - (b - c);
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0xFA, 0x00, 0xC0, 0xF5, 0xFA, 0x01, 0xC0, 0xF5, 0xFA, 0x02, 0xC0, 0x47, 0xF1, 0x90, 0x47, 0xF1, 0x90, 0xEA, 0x03, 0xC0]), "Nested subtraction should preserve each left operand on the CPU stack while evaluating the right operand.");
        Assert.False(ContainsSequence(rom, [0xEA, 0x1C, 0xC1]), "Nested subtraction must not store operands in the shared expression scratch address.");
    }

    [Fact]
    public void Compiles_nested_variable_relational_compare_without_reusing_expression_scratch()
    {
        const string source = """
                              void Main() {
                                  u8 a = 9;
                                  u8 b = 4;
                                  u8 c = 8;
                                  u8 d = 2;
                                  u8 result = 0;
                                  if ((a - b) < (c - d)) {
                                      result = 1;
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0xFA, 0x00, 0xC0, 0xF5, 0xFA, 0x01, 0xC0, 0x47, 0xF1, 0x90, 0xF5, 0xFA, 0x02, 0xC0, 0xF5, 0xFA, 0x03, 0xC0, 0x47, 0xF1, 0x90, 0x47, 0xF1, 0xB8]), "Nested relational compares should preserve the left expression on the CPU stack while evaluating the right expression.");
        Assert.False(ContainsSequence(rom, [0xEA, 0x1C, 0xC1]), "Nested relational compare must not store operands in the shared expression scratch address.");
    }

    [Fact]
    public void Compiles_nested_variable_equality_compare_without_reusing_expression_scratch()
    {
        const string source = """
                              void Main() {
                                  u8 a = 9;
                                  u8 b = 4;
                                  u8 c = 8;
                                  u8 d = 3;
                                  u8 result = 0;
                                  if ((a - b) == (c - d)) {
                                      result = 1;
                                  }
                                  if ((a - b) != (c - d)) {
                                      result = 2;
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0xFA, 0x00, 0xC0, 0xF5, 0xFA, 0x01, 0xC0, 0x47, 0xF1, 0x90, 0xF5, 0xFA, 0x02, 0xC0, 0xF5, 0xFA, 0x03, 0xC0, 0x47, 0xF1, 0x90, 0x47, 0xF1, 0xB8]), "Nested == and != should preserve the left expression on the CPU stack before comparing.");
        Assert.False(ContainsSequence(rom, [0xEA, 0x1C, 0xC1]), "Nested equality compares must not store operands in the shared expression scratch address.");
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

    [Fact]
    public void Compiles_explicit_casts_as_zero_cost_expression_markers()
    {
        const string source = """
                              void Main() {
                                  u8 flags = 0;
                                  u16 wide = 1;
                                  flags = (u8)(wide | 2);
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0xFA, 0x01, 0xC0, 0xF6, 0x02, 0xEA, 0x00, 0xC0]), "Explicit casts should disappear before Game Boy lowering and leave the direct expression sequence.");
    }
}
