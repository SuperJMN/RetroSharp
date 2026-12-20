namespace RetroSharp.GameBoy.Tests;

internal static class FullStage1ValidationFixture
{
    public static string Directory => TestRepository.Directory("validation/fixtures/full-stage1-v1");

    public static string MapPath => Path.Combine(Directory, "assets", "stage1.tmx");

    public static string Source => File.ReadAllText(Path.Combine(Directory, "src", "main.rcs"));
}
