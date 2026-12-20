namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Core;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Rejects_game_boy_switch_expression_that_would_re_evaluate_subject()
    {
        const string source = """
                              u8 next(u8 value) => value + 1;

                              void Main() {
                                  Video.Init();
                                  u8 one = 1;
                                  u8 speed = next(one) switch { 0 => 0, _ => 1 };
                              }
                              """;

        var exception = Assert.Throws<CompilerDiagnosticException>(() => GameBoyRomCompiler.CompileSource(source));
        Assert.Equal(DiagnosticCodes.InvalidSwitchExpression, exception.Diagnostics[0].Code);
        Assert.Equal("switch expression subject must be a simple value expression so lowering cannot re-evaluate a call or side effect.", exception.Message);
    }

    [Fact]
    public void Game_boy_executes_explicit_inline_statement_value_helper()
    {
        const string source = """
                              inline u8 step(u8 value) {
                                  u8 next = value + 1;
                                  return next;
                              }

                              void Main() {
                                  Video.Init();
                                  u8 result = step(4);
                                  u8 done = 1;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, null, null, [Portable2DTestLibrary.Import], null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var cpu = new GameBoyTestCpu(build.Rom);
        var result = Assert.Single(build.Report.UserVariables, variable => variable.Name == "result");
        var done = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done");

        cpu.RunUntilWramEquals(done.Address, 1);

        Assert.Equal(5, cpu.Wram(result.Address));
    }

    [Fact]
    public void Rejects_game_boy_assignment_to_immutable_let_binding()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  let speed = 2;
                                  speed = 3;
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", exception.Message);
    }

    [Fact]
    public void Rejects_game_boy_compound_and_postfix_mutation_of_immutable_let_binding()
    {
        var compound = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource("""
                                                                                                      void Main() {
                                                                                                          Video.Init();
                                                                                                          let speed = 2;
                                                                                                          speed += 1;
                                                                                                      }
                                                                                                      """), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", compound.Message);

        var postfix = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource("""
                                                                                                     void Main() {
                                                                                                         Video.Init();
                                                                                                         let speed = 2;
                                                                                                         speed++;
                                                                                                     }
                                                                                                     """), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", postfix.Message);
    }

    // A let that reads the local it hides takes a name of its own (#2995); the message names it as written.
    [Fact]
    public void Rejects_an_assignment_to_a_let_that_hides_a_local_naming_the_let_as_written()
    {
        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource("""
            void Main() {
                Video.Init();
                u8 speed = 2;
                { let speed = speed + 1; speed = 3; }
            }
            """), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", exception.Message);
    }

    // A let holds its value as written: one of a union is an aggregate local given a value, as a struct's is.
    [Fact]
    public void Rejects_a_let_of_a_union_as_an_aggregate_given_a_value()
    {
        const string source = """
                              struct Playing { u8 m; } struct Paused { u8 m; } union State(Playing, Paused);
                              void Main() {
                                  State s;
                                  let t = s;
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.InvalidLocalInitializer);
        Assert.StartsWith("The local struct 't' takes a struct initializer, not a value", exception.Message);
    }

    // A case designation is a value of its case type, so a let of one is reported as a let of a struct local is.
    [Fact]
    public void Rejects_a_let_of_a_case_designation_as_an_aggregate_given_a_value()
    {
        const string source = """
                              struct Playing { u8 m; } struct Paused { u8 m; } union State(Playing, Paused);
                              void Main() {
                                  State s;
                                  switch (s) { case Playing p { let t = p; } case Paused q { } }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.InvalidLocalInitializer);
        Assert.StartsWith("The local struct 't' takes a struct initializer, not a value", exception.Message);
    }
}
