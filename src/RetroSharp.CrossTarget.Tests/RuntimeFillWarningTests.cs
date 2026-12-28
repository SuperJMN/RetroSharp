namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A setup Tilemap.Fill whose cells follow a run-time Tilemap.Set that may write them is written at run time, which
/// costs code: a build warns once those cells are many, and says where the fill goes instead (#2350).
/// </summary>
public sealed class RuntimeFillWarningTests
{
    private static string Program(int width, int height, string extraFill = "", string earlierFill = "") => $$"""
        import RetroSharp.Portable2D;

        struct G : IGame
        {
            u8 t;

            void Start()
            {
                Tilemap.Fill(0, 20, 2, 1, 4);
                {{earlierFill}}
                t = 5;
                u8 a = t;
                Tilemap.Set((i16)a, (i16)a, 1);
                Tilemap.Fill(0, 0, {{width}}, {{height}}, 2);
                {{extraFill}}
            }

            void Update() { }

            void Draw() { }
        }

        void Main() { G g; Game.Run(ref g); }
        """;

    [Fact]
    public void A_fill_with_many_run_time_cells_warns_and_a_fill_with_few_does_not()
    {
        var many = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(Program(20, 18), null);
        var few = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(Program(4, 2), null);

        var warning = Assert.Single(many.Report.Warnings).Message;
        Assert.Contains("'Tilemap.Fill(0, 0, 20, 18, 2)' in function 'Start' writes 360 cells at run time", warning);
        Assert.DoesNotContain("Tilemap.Fill(0, 20", warning);
        Assert.Contains("Put it before the run-time Tilemap.Set", warning);
        Assert.Empty(few.Report.Warnings);
    }

    [Fact]
    public void Fills_that_are_many_together_warn_once_with_their_total()
    {
        var report = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(Program(5, 5, "Tilemap.Fill(0, 6, 5, 5, 3);", "Tilemap.Fill(0, 0, 5, 5, 4);"), null);

        var warning = Assert.Single(report.Report.Warnings).Message;
        Assert.Contains("'Tilemap.Fill(0, 0, 5, 5, 2)' in function 'Start' and 1 other fill write 50 cells in all at run time", warning);
        Assert.DoesNotContain("5, 5, 4)", warning);
    }

    // A helper's fill, which Start calls before and after a run-time Set that may write its cells: only the later call's
    // cells run at run time, the earlier one's are drawn with the setup (#2410).
    [Fact]
    public void Only_the_fill_of_the_helper_call_after_the_run_time_set_runs_at_run_time()
    {
        const string source = """
            import RetroSharp.Portable2D;

            struct G : IGame
            {
                u8 t;

                void Clear() { Tilemap.Fill(0, 0, 8, 8, 2); }

                void Start() { t = 5; u8 a = t; Clear(); Tilemap.Set((i16)a, (i16)a, 1); Clear(); }

                void Update() { }

                void Draw() { }
            }

            void Main() { G g; Game.Run(ref g); }
            """;

        var warning = Assert.Single(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, null).Report.Warnings).Message;

        Assert.Contains("'Tilemap.Fill(0, 0, 8, 8, 2)' in function 'Clear' writes 64 cells at run time", warning);
    }
}
