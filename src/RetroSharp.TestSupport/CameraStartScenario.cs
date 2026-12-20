namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A title screen that places the camera at x = 0 and applies it every frame and sets it up when play starts, its
/// Camera.Init first in the source (#1859): on a machine whose RAM holds garbage at power-on, the camera shows the
/// world from (0, 0) until Camera.Init runs, writes no tile meanwhile, and moves from there once play starts. The
/// Game Boy and NES projects each run it; the Master System's boot resets its camera with the rest of its state.
/// </summary>
internal static class CameraStartScenario
{
    private const int Columns = 64;
    // No target's camera starts above it (#3635, #3666): the Game Boy's and the Master System's screens are shorter, and
    // the one row it leaves free of the NES's 30 is less than the two rows its start is a multiple of.
    private const int Rows = 29;
    private const int TitleFrames = 40;
    private const int PlayFrames = 20;

    private static string Source() => $$"""
        void Main()
        {
            Video.Init();
            {{string.Join("\n    ", Enumerable.Range(0, Columns).Select(Column))}}
            Scene.Map({{Columns}}, 0, {{Rows}});
            u8 playing = 0;
            u8 frames = 0;
            i16 x = 0;
            while (true)
            {
                if (playing == 0)
                {
                    frames += 1;
                    if (frames == {{TitleFrames}}) { Camera.Init({{Columns}}, 0, {{Rows}}); playing = 1; }
                }
                else
                {
                    x += 1;
                }

                Camera.SetPosition(x, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    private static string Column(int column) =>
        $"Scene.Column({column}, {string.Join(", ", Enumerable.Range(0, Rows).Select(row => 1 + (column + row) % 3))});";

    public static void ShowsTheWorldFromItsStartUntilCameraInitRuns(ITargetUnderTest target)
    {
        var run = target.Run(Source());
        run.PowerOnWithUndefinedRam(seed: 1859);
        // Past the boot, which drew the world, the title counts its frames.
        run.RunFrames(4);
        var title = run.BackgroundCells;
        for (var frame = run.Byte("frames") + 1; frame < TitleFrames; frame++)
        {
            run.RunUntil("frames", frame);
            Assert.True(
                (run.ShownScrollX, run.ShownScrollY) == (0, 0),
                $"{target.Name}: title frame {frame} shows the scroll at ({run.ShownScrollX}, {run.ShownScrollY}), not at the camera's start (0, 0).");
            Assert.True(run.BackgroundCells.SequenceEqual(title), $"{target.Name}: title frame {frame} changed the background before Camera.Init ran.");
        }

        // Camera.Init puts the camera at its start, and play moves it from there a pixel a frame.
        run.RunUntil("x", PlayFrames);
        Assert.InRange(run.ShownScrollX, 1, PlayFrames);
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }
}
