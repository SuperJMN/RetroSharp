namespace RetroSharp.TestSupport;

using System.Text;
using Xunit;

/// <summary>
/// A camera that walks diagonally at its full step (#1791): a world wider and taller than the background of every
/// target, so the camera streams columns and rows, and a stop far down and right of the start, which the camera
/// walks toward as fast as its commits allow. Where one vertical blank writes a column or a row, never both, the
/// column goes first when both wait and the row that waited takes the next one, so neither axis stands still while
/// the other walks.
/// </summary>
internal static class DiagonalCameraWalkProgram
{
    public const int Width = 80;

    public const int Height = 72;

    /// <summary>Where the camera stops, inside the world on every target's screen.</summary>
    public const int StopX = 352;

    public const int StopY = 320;

    /// <summary>
    /// The frames an axis short of its stop may stand still while the other walks: the vertical blanks a column and a
    /// row take in turn. The slowest is a row on the NES, written in one stage behind a column's,
    /// so Y waits 2 - 1 frames; the bound stays loose for the other targets.
    /// </summary>
    public const int MostFramesStill = 9;

    /// <summary>
    /// The program: the camera placed every frame at <c>targetX</c> and <c>targetY</c>, which start at the stop, from
    /// the world's corner.
    /// </summary>
    public static string Source(int band = Height)
    {
        var source = new StringBuilder();
        source.AppendLine("void Main() {");
        source.AppendLine("    Video.Init();");
        for (var column = 0; column < Width; column++)
        {
            source.Append("    Scene.Column(").Append(column);
            for (var row = 0; row < Height; row++)
            {
                source.Append(", ").Append(Tile(column, row));
            }

            source.AppendLine(");");
        }

        source.AppendLine($$"""
                Scene.Map({{Width}}, 0, {{Height}});
                Camera.Init({{Width}}, 0, {{band}});
                i16 targetX = {{StopX}};
                i16 targetY = {{StopY}};
                while (true) {
                    Video.WaitVBlank();
                    Camera.SetPosition(targetX, targetY);
                    Camera.Apply();
                }
            }
            """);
        return source.ToString();
    }

    /// <summary>The world's tile at a cell: two different rows differ in every tile, and so do two different columns.</summary>
    public static int Tile(int column, int row) => ((column * 7) + (row * 3)) % 251 + 1;

    /// <summary>
    /// Asserts that the camera, at each frame's position from the first frame it moved, reached its stop and that
    /// neither axis stood still for more than <see cref="MostFramesStill"/> frames short of its stop.
    /// </summary>
    public static void AssertBothAxesWalk(IReadOnlyList<(int X, int Y)> cameras, string target)
    {
        var walk = cameras.SkipWhile(camera => camera == (0, 0)).ToList();
        Assert.True(walk.Count > 0 && walk[^1] == (StopX, StopY), $"{target}: the camera stopped at {(walk.Count > 0 ? walk[^1] : (0, 0))}, not at {(StopX, StopY)}.");
        AssertAxisWalks(walk.Select(camera => camera.X).ToList(), StopX, "X", target);
        AssertAxisWalks(walk.Select(camera => camera.Y).ToList(), StopY, "Y", target);
    }

    private static void AssertAxisWalks(List<int> positions, int stop, string axis, string target)
    {
        var still = 0;
        for (var frame = 1; frame < positions.Count && positions[frame] != stop; frame++)
        {
            still = positions[frame] == positions[frame - 1] ? still + 1 : 0;
            Assert.True(
                still <= MostFramesStill,
                $"{target}: the camera's {axis} stood still at {positions[frame]} for {still} frames, {stop - positions[frame]} pixels short of its stop, while the other axis walked.");
        }
    }
}
