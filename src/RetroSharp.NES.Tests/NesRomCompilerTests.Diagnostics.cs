namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Core;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Rejects_nes_switch_expression_that_would_re_evaluate_subject()
    {
        const string source = """
                              u8 next(u8 value) => value + 1;

                              void Main() {
                                  Video.Init();
                                  u8 one = 1;
                                  u8 speed = next(one) switch { 0 => 0, _ => 1 };
                                  return;
                              }
                              """;

        var exception = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source));
        Assert.Equal(DiagnosticCodes.InvalidSwitchExpression, exception.Diagnostics[0].Code);
        Assert.Equal("switch expression subject must be a simple value expression so lowering cannot re-evaluate a call or side effect.", exception.Message);
    }

    [Fact]
    public void Nes_executes_explicit_inline_statement_value_helper()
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

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(build.Rom);
        var result = Assert.Single(build.Report.UserVariables, variable => variable.Name == "result");
        var done = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done");

        cpu.RunFrames(4);

        Assert.Equal(1, cpu.Ram(done.Address));
        Assert.Equal(5, cpu.Ram(result.Address));
    }

    [Fact]
    public void Rejects_nes_assignment_to_immutable_let_binding()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  let speed = 2;
                                  speed = 3;
                                  return;
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(source), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", exception.Message);
    }

    [Fact]
    public void Rejects_nes_compound_and_postfix_mutation_of_immutable_let_binding()
    {
        var compound = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource("""
                                                                                                  void Main() {
                                                                                                      Video.Init();
                                                                                                      let speed = 2;
                                                                                                      speed += 1;
                                                                                                      return;
                                                                                                  }
                                                                                                  """), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", compound.Message);

        var postfix = DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource("""
                                                                                                 void Main() {
                                                                                                     Video.Init();
                                                                                                     let speed = 2;
                                                                                                     speed++;
                                                                                                     return;
                                                                                                 }
                                                                                                 """), DiagnosticCodes.ImmutableLocalWrite);
        Assert.Equal("Cannot assign to immutable local 'speed'.", postfix.Message);
    }

}
