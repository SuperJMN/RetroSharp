namespace RetroSharp.TestSupport;

using Xunit;

// Camera AABB overlap written with the bool predicates and with the i16 tile queries compared to 0.
internal static class CameraAabbOverlapProgram
{
    internal static TheoryData<string, string> Comparisons => new()
    {
        { "Camera.AabbOverlaps(72, footY, 16, 8, 1)", "Camera.AabbTiles(72, footY, 16, 8, 1) != 0" },
        { "!Camera.AabbOverlaps(72, footY, 16, 8, 1)", "Camera.AabbTiles(72, footY, 16, 8, 1) == 0" },
    };

    internal static string Source(string condition) => $$"""
        void Main() {
            Scene.Column(0, 1, 2);
            Scene.Flags(0, 0, 1);
            Scene.Map(1, 10, 2);
            Camera.Init(1, 10, 2);
            u8 r = 0;
            i16 footY = 16;
            while (true) {
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                if ({{condition}}) { r += 1; }
            }
        }
        """;
}
