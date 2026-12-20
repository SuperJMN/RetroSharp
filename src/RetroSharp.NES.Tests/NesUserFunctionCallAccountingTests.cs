namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

public sealed class NesUserFunctionCallAccountingTests
{
    private const string SharedHelperSource = """
                                              void Main() {
                                                  Video.Init();
                                                  u8 seed = 3;
                                                  while (true) {
                                                      Video.WaitVBlank();
                                                      Frame(seed);
                                                      Frame(seed);
                                                      seed++;
                                                  }
                                              }

                                              void Frame(u8 value) {
                                                  Bump(value);
                                                  return;
                                              }

                                              void Bump(u8 amount) {
                                                  u8 scratch = amount;
                                                  scratch += amount;
                                                  scratch += scratch;
                                                  Tilemap.Set(2, 2, scratch);
                                                  return;
                                              }
                                              """;

    private const string StartupOnlySource = """
                                             void Main() {
                                                 Video.Init();
                                                 u8 seed = 1;
                                                 Bump(seed);
                                                 Bump(seed);
                                                 return;
                                             }

                                             void Bump(u8 amount) {
                                                 u8 scratch = amount;
                                                 scratch += amount;
                                                 scratch += scratch;
                                                 return;
                                             }
                                             """;

    [Fact]
    public void Collected_projection_reports_one_body_while_runtime_work_counts_every_call()
    {
        var report = CompileSource(SharedHelperSource).Report.UserFunctionCalls;

        Assert.True(report.HasFrameLoop);
        Assert.Single(report.Collected, body => body.Function == "Bump");
        Assert.Single(report.Collected, body => body.Function == "Frame");
        Assert.Equal(2, report.ForRuntimeWork.Count(call => call.Function == "Frame"));
        Assert.Equal(2, report.ForRuntimeWork.Count(call => call.Function == "Bump"));
    }

    [Fact]
    public void A_shared_body_does_not_hide_the_calls_it_executes()
    {
        var report = CompileSource(SharedHelperSource).Report.UserFunctionCalls;

        // Bump is written once inside Frame, so the collected projection has a single body for it.
        var body = Assert.Single(report.Collected, body => body.Function == "Frame");
        Assert.Equal(["Bump"], body.Calls);

        // The runtime-work projection still charges one Bump per executed Frame.
        var bump = Assert.Single(report.Functions, function => function.Name == "Bump");
        Assert.Equal(NesUserFunctionPhase.Hot, bump.Phase);
        Assert.Equal(2, bump.Calls);
        Assert.Equal(2, bump.CallsPerFrame);
        Assert.False(bump.RepeatsPerFrame);
        Assert.All(
            report.ForRuntimeWork.Where(call => call.Function == "Bump"),
            call => Assert.Equal("Frame", call.Caller));
    }

    [Fact]
    public void Duplicated_bytes_measure_what_inline_expansion_spends_beyond_one_body()
    {
        var report = CompileSource(SharedHelperSource).Report.UserFunctionCalls;
        var bump = Assert.Single(report.Functions, function => function.Name == "Bump");

        Assert.Equal(2, bump.EmittedCopies);
        Assert.True(bump.EmittedBodyBytes > 0);
        Assert.Equal(bump.TotalEmittedBytes - bump.EmittedBodyBytes, bump.DuplicatedBytes);
        Assert.Equal(bump.EmittedBodyBytes, bump.DuplicatedBytes);
        Assert.Equal(1, bump.Arguments.RuntimeBytes);
        Assert.Equal(0, bump.Arguments.ReferenceArguments);
    }

    [Fact]
    public void A_program_without_a_frame_loop_reports_one_shot_work_instead_of_a_hot_phase()
    {
        var report = CompileSource(StartupOnlySource).Report.UserFunctionCalls;
        var bump = Assert.Single(report.Functions, function => function.Name == "Bump");

        Assert.False(report.HasFrameLoop);
        Assert.Equal(NesUserFunctionPhase.OneShot, bump.Phase);
        Assert.Equal(2, bump.Calls);
        Assert.Equal(0, bump.CallsPerFrame);
        Assert.DoesNotContain(report.Functions, function => function.Phase is NesUserFunctionPhase.Hot);
    }

    [Fact]
    public void A_helper_called_in_a_loop_inside_the_frame_says_it_repeats_instead_of_claiming_an_exact_count()
    {
        var report = CompileSource("""
                                   void Main() {
                                       Video.Init();
                                       u8 count = 1;
                                       while (true) {
                                           Video.WaitVBlank();
                                           for (u8 x = 0; x < count; x++) {
                                               Bump(x);
                                           }

                                           count++;
                                       }
                                   }

                                   void Bump(u8 amount) {
                                       Tilemap.Set(amount, 2, amount);
                                       return;
                                   }
                                   """).Report.UserFunctionCalls;
        var bump = Assert.Single(report.Functions, function => function.Name == "Bump");

        Assert.Equal(NesUserFunctionPhase.Hot, bump.Phase);
        Assert.True(bump.RepeatsPerFrame);
    }

    private static NesRomBuildResult CompileSource(string source) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            null,
            null,
            [Portable2DTestLibrary.Import],
            null);
}
