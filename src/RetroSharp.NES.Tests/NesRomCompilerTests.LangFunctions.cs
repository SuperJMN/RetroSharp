namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Compiles_const_conditional_expressions_as_immediates_without_runtime_branch()
    {
        const string source = """
                              const UseFast = true;
                              const Speed = UseFast ? 2 : 0;

                              void Main() {
                                  Video.Init();
                                  u8 speed = Speed;
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA9, 0x02, 0x85, 0x00]), "Const conditional expression should fold to one immediate store with no runtime conditional.");
    }

    // The runtime's expression scratch byte, which a nested expression must not reuse.

    private const byte Expression = NesRuntimeMemoryLayout.Runtime.ExpressionScratch;


    [Fact]
    public void Compiles_nested_variable_subtraction_without_reusing_expression_scratch()
    {
        const string source = """
                              void Main() {
                                  u8 a = 10;
                                  u8 b = 7;
                                  u8 c = 2;
                                  u8 result = a - (b - c);
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0x48, 0xA5, 0x01, 0x38, 0xE5, 0x02, 0x85, Expression, 0x68, 0x38, 0xE5, Expression, 0x85, 0x03]), "Nested subtraction should preserve the outer left operand on the CPU stack while evaluating the right operand.");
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
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0x38, 0xE5, 0x01, 0x48, 0xA5, 0x02, 0x38, 0xE5, 0x03, 0x85, Expression, 0x68, 0xC5, Expression]), "Nested relational compares should preserve the left expression on the CPU stack while evaluating the right expression.");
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
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0x38, 0xE5, 0x01, 0x48, 0xA5, 0x02, 0x38, 0xE5, 0x03, 0x85, Expression, 0x68, 0xC5, Expression, 0xD0]), "Nested == should preserve the left expression on the CPU stack before comparing.");
        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0x38, 0xE5, 0x01, 0x48, 0xA5, 0x02, 0x38, 0xE5, 0x03, 0x85, Expression, 0x68, 0xC5, Expression, 0xF0]), "Nested != should preserve the left expression on the CPU stack before comparing.");
    }

    [Fact]
    public void Compiles_runtime_indexed_array_access_without_helper_calls()
    {
        const string source = """
                              void Main() {
                                  u8 values[4];
                                  u8 i = 1;
                                  values[i] += 1;
                                  return;
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var prg = build.Rom.Skip(16).Take(32 * 1024).ToArray();
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        var indexAddr = vars["i"].Address;
        var baseAddr = vars["values[0]"].Address;

        Assert.True(indexAddr <= 0xFF, $"Expected scalar index 'i' in zero page, got ${indexAddr:X4}.");
        Assert.True(ContainsSequence(prg, [0xA5, (byte)indexAddr, 0xAA]), "runtime array indexing should transfer the byte index to X without a helper call or implicit bounds check.");
        if (baseAddr <= 0xFF)
        {
            Assert.True(ContainsSequence(prg, [0xB5, (byte)baseAddr, 0x18, 0x69, 0x01, 0x95, (byte)baseAddr]), "values[i] += 1 should use indexed load/add/store without a helper call.");
        }
        else
        {
            var lo = (byte)(baseAddr & 0xFF);
            var hi = (byte)(baseAddr >> 8);
            Assert.True(ContainsSequence(prg, [0xBD, lo, hi, 0x18, 0x69, 0x01, 0x9D, lo, hi]), "values[i] += 1 should use indexed load/add/store without a helper call.");
        }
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
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0xC9, 0x01, 0x90]), "Range switch case should compare the subject with the inclusive lower bound and branch out when subject < start.");
        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0xC9, 0x04, 0xB0]), "Range switch case should compare the subject with the exclusive upper bound and branch out when subject >= end.");
        Assert.True(ContainsSequence(prg, [0xA9, 0x0A, 0x85, 0x01]), "Range switch case should share one direct branch body.");
        Assert.True(ContainsSequence(prg, [0xA9, 0x1E, 0x85, 0x01]), "Default switch case should remain a direct fallback body.");
    }

    [Fact]
    public void Compiles_value_returning_user_functions_like_inline_expressions()
    {
        const string source = """
                              u8 set_flag(u8 flags, u8 mask) {
                                  return flags | mask;
                              }

                              u8 clear_flag(u8 flags, u8 mask) {
                                  return flags & ~mask;
                              }

                              void Main() {
                                  u8 flags = 0;
                                  flags = set_flag(flags, 1);
                                  flags = clear_flag(flags, 2);
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x00, 0x09, 0x01, 0x85, 0x00]), "set_flag(flags, 1) should inline as LDA/ORA immediate/STA with no call ABI.");
        // The mask is a u8 there, whose complement the target computes until #3526 folds it at the width it chooses.
        Assert.True(ContainsSequence(prg, [0x25, 0x00, 0x85, 0x00]), "clear_flag(flags, 2) should inline as AND/STA of flags with no call ABI.");
    }

    [Fact]
    public void Compiles_explicit_casts_as_zero_cost_expression_markers()
    {
        const string source = """
                              void Main() {
                                  u8 flags = 0;
                                  u16 wide = 1;
                                  flags = (u8)(wide | 2);
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA5, 0x01, 0x09, 0x02, 0x85, 0x00]), "Explicit casts should disappear before NES lowering and leave the direct expression sequence.");
    }
}
