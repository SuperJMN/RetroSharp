namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Word_variable_vs_variable_relational_comparisons_do_not_clobber_the_left_operand()
    {
        // Regression: 16-bit relational compares loaded the left operand into A and then materialized
        // the right operand into A as well, degrading the comparison to right-vs-right (always equal).
        // The runner's Camera.FollowPlayer used `y < maxScrollY` (both i16), so the camera could scroll
        // up but never back down. Force runtime i16 values (so they are not folded to constants) and
        // check every relational operator resolves against the real operands.
        const string source = """
                              void Main() {
                                  Video.Init();
                                  i16 a = 10;   i8 da = 5;   a += da;   // a = 15
                                  i16 b = 40;   i8 db = 5;   b += db;   // b = 45
                                  u8 lt = 0;    if (a < b)  { lt = 1; }
                                  u8 le = 0;    if (a <= b) { le = 1; }
                                  u8 gt = 0;    if (a > b)  { gt = 1; }
                                  u8 ge = 0;    if (a >= b) { ge = 1; }
                                  u8 gtR = 0;   if (b > a)  { gtR = 1; }
                                  u8 ltR = 0;   if (b < a)  { ltR = 1; }
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(2);

        // a(C000/C001) da(C002) b(C003/C004) db(C005) lt(C006) le(C007) gt(C008) ge(C009) gtR(C00A) ltR(C00B)
        Assert.Equal(15, cpu.Wram(0xC000) | cpu.Wram(0xC001) << 8);
        Assert.Equal(45, cpu.Wram(0xC003) | cpu.Wram(0xC004) << 8);
        Assert.Equal(1, cpu.Wram(0xC006)); // 15 < 45
        Assert.Equal(1, cpu.Wram(0xC007)); // 15 <= 45
        Assert.Equal(0, cpu.Wram(0xC008)); // 15 > 45
        Assert.Equal(0, cpu.Wram(0xC009)); // 15 >= 45
        Assert.Equal(1, cpu.Wram(0xC00A)); // 45 > 15
        Assert.Equal(0, cpu.Wram(0xC00B)); // 45 < 15
    }

    [Fact]
    public void Compiles_vblank_wait_library_helper_over_game_boy_intrinsic_like_sdk_operation()
    {
        const string sdkSource = """
                                 void Main() {
                                     Video.WaitVBlank();
                                 }
                                 """;

        const string intrinsicSource = """
                                       [target("gb")]
                                       [intrinsic("vblank_wait")]
                                       extern void gb_vblank_wait();

                                       inline void vblank_wait() {
                                           gb_vblank_wait();
                                       }

                                       void Main() {
                                           vblank_wait();
                                       }
                                       """;

        Assert.Equal(GameBoyRomCompiler.CompileSource(sdkSource), GameBoyRomCompiler.CompileSource(intrinsicSource));
    }

    [Fact]
    public void Input_poll_is_supplied_by_the_external_plugin_not_a_target_intrinsic()
    {
        const string sdkSource = """
                                 void Main() {
                                     Input.Poll();
                                 }
                                 """;

        const string intrinsicSource = """
                                       [target("gb")]
                                       [intrinsic("poll_input")]
                                       extern void gb_poll_input();

                                       inline void poll_input() {
                                           gb_poll_input();
                                       }

                                       void Main() {
                                           poll_input();
                                       }
                                       """;

        _ = GameBoyRomCompiler.CompileSource(sdkSource);
        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(intrinsicSource), DiagnosticCodes.ExternIntrinsicDeclaration);
        Assert.Contains("poll_input", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Intrinsic_extern_return_type_must_match_descriptor()
    {
        const string source = """
                              [target("gb")]
                              [intrinsic("vblank_wait")]
                              extern i16 wrong_vblank_wait();

                              void Main() {
                                  i16 value = wrong_vblank_wait();
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal("Extern intrinsic 'wrong_vblank_wait' declares return type 'i16', but intrinsic 'vblank_wait' returns 'void'.", exception.Message);
    }

    // An extern takes a string where its intrinsic reads a compile-time operand; a run-time operand has no string to read.
    [Fact]
    public void A_string_at_a_run_time_operand_is_refused_at_it()
    {
        const string source = """
                              [target("gb")]
                              [intrinsic("vblank_palette_write")]
                              extern void write_palette(string entry, u8 color);

                              void Main() {
                                  write_palette("left", 3);
                              }
                              """;

        DiagnosticAssert.Throws(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.StringUse, source, "\"left\"");
    }
}
